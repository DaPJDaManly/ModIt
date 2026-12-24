using System.Runtime.Versioning;
using System.Text.Json.Nodes;
using ModIt.Core;
using ModIt.Platform.Windows;
using ModIt.Plugins.Host;

namespace ModIt.Plugins.Tests;

/// <summary>
/// Opt-in (MODIT_LIVE_MINECRAFT=1): sets up a Fabric and a NeoForge instance in a temporary folder against the real
/// Mojang, Fabric and NeoForge sites, with real Authenticode checking. It downloads a few hundred MB and runs the real
/// NeoForge installer. Nothing touches .minecraft or ModIt's real data folder, and Minecraft itself isn't started.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class LiveMinecraftSetupCheck : IAsyncDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "live-mc-" + Guid.NewGuid().ToString("N")[..10]);
    private PluginManager? _manager;

    [Fact]
    public async Task FabricAndNeoForge_AgainstTheRealSites()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("MODIT_LIVE_MINECRAFT") == "1",
            "Set MODIT_LIVE_MINECRAFT=1 to download the real launcher, Java and loaders into a temp folder.");
        var home = Path.Combine(_root, "home");
        _manager = new PluginManager(new PluginHostOptions
        {
            PluginsRoot = Path.Combine(home, "plugins"),
            DataRoot = Path.Combine(home, "plugin-data"),
            LogsRoot = Path.Combine(home, "logs"),
            BundledDirectories = [Path.Combine(AppContext.BaseDirectory, "plugins")],
            Sandbox = new AppContainerSandbox(),
            FileSigner = AuthenticodeSigner.SignerOf,
        });
        _manager.InstallBundledAndDiscover();
        var games = new PluginGameIntegrations(_manager);
        await games.RefreshAsync();
        var core = ModItApp.Open(home, PlatformFactory.CreateForCurrentOs(), integrations: games);
        var type = games.GameTypes.Single(t => t.PluginId == "modit.game.minecraft");
        var install = Path.Combine(home, "runtimes", "Minecraft", "Install");

        core.CreateManagedGame(type, "Live Fabric", "live-fabric", new Dictionary<string, string> { ["loader"] = "fabric", ["gameVersion"] = "1.21.1" });
        core.SetUpManagedGame("live-fabric");
        Assert.Equal("Mojang AB", AuthenticodeSigner.SignerOf(Path.Combine(install, "minecraft.exe")));
        Assert.True(File.Exists(Path.Combine(install, "java", "java-runtime-delta", "bin", "javaw.exe")));
        Assert.Single(Directory.GetDirectories(Path.Combine(install, "versions"), "fabric-loader-*-1.21.1"));

        core.CreateManagedGame(type, "Live NeoForge", "live-neo", new Dictionary<string, string> { ["loader"] = "neoforge", ["gameVersion"] = "1.21.1" });
        core.SetUpManagedGame("live-neo");
        var neo = Assert.Single(Directory.GetDirectories(Path.Combine(install, "versions"), "neoforge-21.1.*"));
        Assert.True(File.Exists(Path.Combine(neo, Path.GetFileName(neo) + ".json")), "the NeoForge installer wrote its version");
        var profiles = JsonNode.Parse(File.ReadAllText(Path.Combine(install, "launcher_profiles.json")))!["profiles"]!;
        Assert.Equal(Path.GetFileName(neo), (string?)profiles[ModItApp.ManagedInstanceId("live-neo")]!["lastVersionId"]);
        Assert.True(core.CanLaunch("live-neo"));
    }

    public async ValueTask DisposeAsync()
    {
        if (_manager is not null)
        {
            await _manager.DisposeAsync();
        }

        ModIt.Storage.SqliteDatabase.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
