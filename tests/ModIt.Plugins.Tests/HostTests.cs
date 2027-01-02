using System.IO.Compression;
using System.Runtime.Versioning;
using System.Text.Json.Nodes;
using ModIt.Core;
using ModIt.Platform.Windows;
using ModIt.Plugins.Host;
using ModIt.Plugins.Protocol;

namespace ModIt.Plugins.Tests;

/// <summary>A temporary ModIt home with a plugin manager using the real AppContainer sandbox.</summary>
[SupportedOSPlatform("windows")]
public sealed class HostEnv : IAsyncDisposable
{
    public HostEnv(TimeSpan? handshake = null, TimeSpan? request = null)
    {
        Root = Path.Combine(Path.GetTempPath(), "modit-tests", "host-" + Guid.NewGuid().ToString("N")[..10]);
        Home = Path.Combine(Root, "home");
        ExtraBundled = Path.Combine(Root, "bundled");
        Directory.CreateDirectory(ExtraBundled);
        Options = new PluginHostOptions
        {
            PluginsRoot = Path.Combine(Home, "plugins"),
            DataRoot = Path.Combine(Home, "plugin-data"),
            LogsRoot = Path.Combine(Home, "logs", "plugins"),
            BundledDirectories = [Path.Combine(AppContext.BaseDirectory, "plugins"), ExtraBundled],
            Sandbox = new AppContainerSandbox(),
            HandshakeTimeout = handshake ?? TimeSpan.FromSeconds(15),
            RequestTimeout = request ?? TimeSpan.FromSeconds(20),
            MemoryLimitBytes = 512L * 1024 * 1024,
        };
        Manager = new PluginManager(Options);
    }

    public string Root { get; }

    public string Home { get; }

    public string ExtraBundled { get; }

    public PluginHostOptions Options { get; }

    public PluginManager Manager { get; private set; }

    /// <summary>Creates a bundled chaos-plugin variant with its own id, publisher, permissions and startup arguments.</summary>
    public string AddChaosVariant(string id, string publisher = "modit", string[]? args = null, string[]? permissions = null, string api = "^1.0")
    {
        var source = Path.Combine(AppContext.BaseDirectory, "plugins", "ModIt.TestPlugins.Chaos");
        _profiles.Add(id);
        var dir = Path.Combine(ExtraBundled, id);
        Directory.CreateDirectory(dir);
        foreach (var f in Directory.GetFiles(source))
        {
            File.Copy(f, Path.Combine(dir, Path.GetFileName(f)), overwrite: true);
        }

        var manifest = new JsonObject
        {
            ["id"] = id,
            ["kind"] = "game",
            ["name"] = "Chaos " + id,
            ["version"] = "1.0.0",
            ["publisher"] = new JsonObject { ["id"] = publisher, ["name"] = publisher },
            ["api"] = new JsonObject { ["version"] = api },
            ["entry"] = new JsonObject
            {
                ["runtime"] = "dotnet",
                ["path"] = "ModIt.TestPlugins.Chaos.dll",
                ["arguments"] = new JsonArray((args ?? []).Select(a => (JsonNode)a!).ToArray()),
            },
            ["permissions"] = new JsonArray((permissions ?? [Permissions.ArchiveRead, Permissions.Storage]).Select(p => (JsonNode)new JsonObject { ["name"] = p }).ToArray()),
        };
        File.WriteAllText(Path.Combine(dir, "plugin.json"), manifest.ToJsonString());
        return id;
    }

    public async Task<string> Call(string pluginId, string method, string arg = "") =>
        (await Manager.RequestAsync(pluginId, method, new { arg }))?.ToJsonString() ?? "null";

    private readonly List<string> _profiles = [];

    public async ValueTask DisposeAsync()
    {
        await Manager.DisposeAsync();
        foreach (var id in _profiles)
        {
            AppContainerSandbox.DeleteProfile(id); // don't leave test sandbox profiles on the machine
        }

        ModIt.Storage.SqliteDatabase.ClearAllPools();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

[SupportedOSPlatform("windows")]
public sealed class HostTests
{
    [Fact]
    public async Task GenericPlugin_IsInstalledEnabledAndRunsSandboxed()
    {
        await using var env = new HostEnv();
        env.Manager.InstallBundledAndDiscover();

        var info = Assert.Single(env.Manager.List(), p => p.Id == "modit.game.generic");
        Assert.True(info.Enabled);
        Assert.Empty(info.Problems);
        Assert.All(info.Permissions, p => Assert.True(p.Granted));

        var describe = await env.Manager.RequestAsync("modit.game.generic", Methods.GameDescribe, null);
        Assert.Equal("folder", describe!["games"]![0]!["gameType"]!.GetValue<string>());
        Assert.Equal(ModIt.Platform.IsolationLevel.Sandboxed, env.Manager.Get("modit.game.generic")!.Isolation);
        Assert.Equal(PluginRunState.Running, env.Manager.Get("modit.game.generic")!.State);
    }

    [Fact]
    public async Task EndToEnd_CoreInstallsThroughSandboxedGamePlugin()
    {
        await using var env = new HostEnv();
        env.Manager.InstallBundledAndDiscover();
        var integrations = new PluginGameIntegrations(env.Manager);
        await integrations.RefreshAsync();
        var folderType = Assert.Single(integrations.GameTypes, t => t.PluginId == "modit.game.generic");

        var gameDir = Path.Combine(env.Root, "game");
        Directory.CreateDirectory(gameDir);
        var core = ModItApp.Open(env.Home, PlatformFactory.CreateForCurrentOs(), integrations: integrations);
        core.AddGame(folderType, "My Folder Game", gameDir, "my-folder-game");

        var zip = Path.Combine(env.Root, "CoolMod.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            foreach (var (name, text) in new[] { ("CoolMod/data/cool.txt", "cool"), ("CoolMod/README.md", "Read me first, please.") })
            {
                using var s = archive.CreateEntry(name).Open();
                s.Write(System.Text.Encoding.UTF8.GetBytes(text));
            }
        }

        var result = core.InstallMod("my-folder-game", zip);
        var files = core.Library.GetStagingFiles(result.Staging.Id).Select(f => f.RelPath).Order(StringComparer.OrdinalIgnoreCase).ToList();
        Assert.Equal(["data/cool.txt", "README.md"], files);
        Assert.Contains(result.Notes, n => n.Contains("wrapper folder 'CoolMod'", StringComparison.Ordinal));
        // The plugin read README.md through the host broker using the per-request archive handle.
        Assert.Contains(result.Notes, n => n.Contains("README.md", StringComparison.Ordinal));
        Assert.Contains(env.Manager.Audit.Recent("modit.game.generic"), a => a.Method == Methods.HostFsReadText && a.Outcome == "allowed");

        core.CreateProfile("my-folder-game", "Main");
        core.AddModToProfile("my-folder-game", "Main", result.Mod.Name);
        core.DeployAndSettle("my-folder-game", "Main");
        Assert.Equal("cool", File.ReadAllText(Path.Combine(gameDir, "data", "cool.txt")));
    }

    [Fact]
    public async Task PluginCannotReadUserFilesDirectly()
    {
        await using var env = new HostEnv();
        env.AddChaosVariant("test.chaos.escape");
        env.Manager.InstallBundledAndDiscover();
        var secret = Path.Combine(env.Root, "secret.txt");
        File.WriteAllText(secret, "user data");

        var answer = await env.Call("test.chaos.escape", "test/escapeRead", secret);
        Assert.StartsWith("\"DENIED:", answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HostBroker_RejectsForgedHandles_Traversal_AndOtherPluginsHandles()
    {
        await using var env = new HostEnv();
        env.AddChaosVariant("test.chaos.a");
        env.AddChaosVariant("test.chaos.b");
        env.Manager.InstallBundledAndDiscover();

        var shared = Path.Combine(env.Root, "extracted");
        Directory.CreateDirectory(shared);
        File.WriteAllText(Path.Combine(shared, "ok.txt"), "fine");
        File.WriteAllText(Path.Combine(env.Root, "secret.txt"), "user data");
        var handleForA = env.Manager.Handles.Register("test.chaos.a", shared);

        Assert.Equal("\"fine\"", await env.Call("test.chaos.a", "test/hostRead", $"{handleForA}|ok.txt"));

        var denied = new[]
        {
            ("test.chaos.a", $"{handleForA}|../secret.txt"),
            ("test.chaos.a", $"{handleForA}|{Path.Combine(env.Root, "secret.txt")}"),
            ("test.chaos.a", "archive:00000000000000000000000000000000|ok.txt"),
            ("test.chaos.b", $"{handleForA}|ok.txt"), // handle issued to another plugin
        };
        foreach (var (plugin, arg) in denied)
        {
            var ex = await Assert.ThrowsAsync<RemoteRpcException>(() => env.Call(plugin, "test/hostRead", arg));
            Assert.Contains("Denied", ex.Message, StringComparison.Ordinal);
        }

        env.Manager.Handles.Revoke(handleForA);
        await Assert.ThrowsAsync<RemoteRpcException>(() => env.Call("test.chaos.a", "test/hostRead", $"{handleForA}|ok.txt"));
        Assert.True(env.Manager.Audit.Recent("test.chaos.a").Count(e => e.Outcome == "denied") >= 3);
    }

    [Fact]
    public async Task RevokedPermission_IsEnforced_AndRestoringItWorks()
    {
        await using var env = new HostEnv();
        env.AddChaosVariant("test.chaos.kv");
        env.Manager.InstallBundledAndDiscover();

        Assert.Equal("\"hello\"", await env.Call("test.chaos.kv", "test/kv", "hello"));

        await env.Manager.SetPermissionAsync("test.chaos.kv", Permissions.Storage, false);
        var ex = await Assert.ThrowsAsync<RemoteRpcException>(() => env.Call("test.chaos.kv", "test/kv", "again"));
        Assert.Contains("storage", ex.Message, StringComparison.Ordinal);

        await env.Manager.SetPermissionAsync("test.chaos.kv", Permissions.Storage, true);
        Assert.Equal("\"again\"", await env.Call("test.chaos.kv", "test/kv", "again"));
    }

    [Fact]
    public async Task UndeclaredPermission_IsNeverGranted_EvenIfStateSaysSo()
    {
        await using var env = new HostEnv();
        env.AddChaosVariant("test.chaos.nostorage", permissions: [Permissions.ArchiveRead]);
        env.Manager.InstallBundledAndDiscover();

        await env.Manager.SetPermissionAsync("test.chaos.nostorage", Permissions.Storage, true); // not in its manifest
        await Assert.ThrowsAsync<RemoteRpcException>(() => env.Call("test.chaos.nostorage", "test/kv", "x"));
    }

    [Fact]
    public async Task HangingPlugin_TimesOut_IsKilled_AndRestartsOnNextRequest()
    {
        await using var env = new HostEnv(request: TimeSpan.FromSeconds(3));
        env.AddChaosVariant("test.chaos.hang");
        env.Manager.InstallBundledAndDiscover();

        await Assert.ThrowsAsync<PluginUnavailableException>(() => env.Call("test.chaos.hang", "test/hang"));
        Assert.Equal(PluginRunState.Faulted, env.Manager.Get("test.chaos.hang")!.State);

        var describe = await env.Manager.RequestAsync("test.chaos.hang", Methods.GameDescribe, null);
        Assert.NotNull(describe);
        Assert.Equal(PluginRunState.Running, env.Manager.Get("test.chaos.hang")!.State);
    }

    [Fact]
    public async Task CrashingPlugin_IsDisabledAfterRepeatedCrashes_AndCanBeReenabled()
    {
        await using var env = new HostEnv();
        env.AddChaosVariant("test.chaos.crash");
        env.Manager.InstallBundledAndDiscover();

        for (var i = 0; i < 3; i++)
        {
            await Assert.ThrowsAsync<PluginUnavailableException>(() => env.Call("test.chaos.crash", "test/crash"));
        }

        Assert.Equal(PluginRunState.Disabled, env.Manager.Get("test.chaos.crash")!.State);
        Assert.False(env.Manager.IsUsable("test.chaos.crash"));
        await Assert.ThrowsAsync<PluginUnavailableException>(() => env.Manager.RequestAsync("test.chaos.crash", Methods.GameDescribe, null));

        await env.Manager.SetEnabledAsync("test.chaos.crash", true);
        Assert.NotNull(await env.Manager.RequestAsync("test.chaos.crash", Methods.GameDescribe, null));
    }

    [Theory]
    [InlineData("--no-handshake")]
    [InlineData("--garbage")]
    [InlineData("--exit-immediately")]
    public async Task BrokenStartup_FailsCleanly(string mode)
    {
        await using var env = new HostEnv(handshake: TimeSpan.FromSeconds(4));
        var id = env.AddChaosVariant("test.chaos.start" + mode.Replace("-", ""), args: [mode]);
        env.Manager.InstallBundledAndDiscover();

        var ex = await Assert.ThrowsAsync<PluginUnavailableException>(() => env.Manager.RequestAsync(id, Methods.GameDescribe, null));
        Assert.Contains("could not start", ex.Message, StringComparison.Ordinal);
        Assert.Equal(PluginRunState.Faulted, env.Manager.Get(id)!.State);
    }

    [Fact]
    public async Task FloodingPlugin_IsRateLimited_AndHostStaysResponsive()
    {
        await using var env = new HostEnv();
        env.AddChaosVariant("test.chaos.flood");
        env.Manager.InstallBundledAndDiscover();

        var denied = int.Parse(await env.Call("test.chaos.flood", "test/flood", "600"));
        Assert.True(denied > 0, "rate limit should reject part of a 600-call burst");
        Assert.NotNull(await env.Manager.RequestAsync("test.chaos.flood", Methods.GameDescribe, null));
    }

    [Fact]
    public async Task InvalidManifests_AreReported_AndNeverRun()
    {
        await using var env = new HostEnv();
        var bad = Path.Combine(env.Options.PluginsRoot, "test.bad.api", "1.0.0");
        Directory.CreateDirectory(bad);
        File.WriteAllText(Path.Combine(bad, "plugin.json"),
            """{"id":"test.bad.api","kind":"game","name":"Bad","version":"1.0.0","api":{"version":"^2.0"},"entry":{"runtime":"dotnet","path":"../../evil.dll"},"permissions":[{"name":"everything"}]}""");
        env.Manager.Discover();

        var info = Assert.Single(env.Manager.List(), p => p.Id == "test.bad.api");
        Assert.Contains(info.Problems, p => p.Contains("API", StringComparison.Ordinal));
        Assert.Contains(info.Problems, p => p.Contains("entry.path", StringComparison.Ordinal));
        Assert.Contains(info.Problems, p => p.Contains("unknown permission", StringComparison.Ordinal));
        await Assert.ThrowsAsync<PluginUnavailableException>(() => env.Manager.RequestAsync("test.bad.api", Methods.GameDescribe, null));
    }

    [Fact]
    public async Task ThirdPartyBundledPlugin_IsNotEnabledAutomatically()
    {
        await using var env = new HostEnv();
        env.AddChaosVariant("test.thirdparty.game", publisher: "someone-else");
        env.Manager.InstallBundledAndDiscover();

        var info = env.Manager.Get("test.thirdparty.game")!;
        Assert.False(info.Enabled);
        Assert.All(info.Permissions, p => Assert.False(p.Granted));
        await Assert.ThrowsAsync<PluginUnavailableException>(() => env.Manager.RequestAsync("test.thirdparty.game", Methods.GameDescribe, null));
    }

    [Fact]
    public async Task NoSandboxAndNoDeveloperMode_RefusesToRunPlugins()
    {
        await using var env = new HostEnv();
        var options = env.Options with { Sandbox = null, AllowUnsandboxed = false };
        await using var manager = new PluginManager(options);
        manager.InstallBundledAndDiscover();
        var ex = await Assert.ThrowsAsync<PluginUnavailableException>(() => manager.RequestAsync("modit.game.generic", Methods.GameDescribe, null));
        Assert.Contains("developer mode", ex.Message, StringComparison.Ordinal);
    }
}
