using System.Runtime.Versioning;
using ModIt.Platform.Windows;
using ModIt.Plugins.Host;

namespace ModIt.Plugins.Tests;

/// <summary>
/// Opt-in (MODIT_LIVE_MODRINTH=1): read-only search and resolve against the real Modrinth API through the sandboxed
/// plugin, to catch API shape changes. Downloads nothing.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class LiveModrinthCheck : IAsyncDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "live-mr-" + Guid.NewGuid().ToString("N")[..10]);
    private PluginManager? _manager;

    [Fact]
    public async Task SearchAndResolve_AgainstTheRealApi()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("MODIT_LIVE_MODRINTH") == "1", "Set MODIT_LIVE_MODRINTH=1 to query the real Modrinth API (read-only).");
        _manager = new PluginManager(new PluginHostOptions
        {
            PluginsRoot = Path.Combine(_root, "plugins"),
            DataRoot = Path.Combine(_root, "plugin-data"),
            LogsRoot = Path.Combine(_root, "logs"),
            BundledDirectories = [Path.Combine(AppContext.BaseDirectory, "plugins")],
            Sandbox = new AppContainerSandbox(),
        });
        _manager.InstallBundledAndDiscover();
        var sources = new PluginModSources(_manager);
        await sources.RefreshAsync();

        var context = new Dictionary<string, string> { ["loader"] = "fabric", ["gameVersion"] = "1.21.1" };
        var found = sources.Search("modit.source.modrinth", "modit.game.minecraft:instance", "sodium", 10, CancellationToken.None, context);
        var sodium = Assert.Single(found, p => p.PackageId == "sodium");
        Assert.False(string.IsNullOrEmpty(sodium.LatestVersion));

        var release = sources.Resolve("modit.source.modrinth", "modit.game.minecraft:instance", "sodium", null, CancellationToken.None, context);
        Assert.Equal("sodium", release.PackageId);
        Assert.Contains("1.21.1", release.Version, StringComparison.Ordinal);
        Assert.True(release.FileSize > 0);

        // Shader packs and resource packs, with pictures (a small icon and one screenshot are downloaded and checked).
        var shaderContext = new Dictionary<string, string>(context) { ["contentType"] = "shader" };
        var shaders = sources.Search("modit.source.modrinth", "modit.game.minecraft:instance", "complementary", 10, CancellationToken.None, shaderContext);
        var shader = shaders.First(p => p.PackageId.Contains("complementary", StringComparison.OrdinalIgnoreCase) && p.Images.Count > 0);
        Assert.StartsWith("https://modrinth.com/shader/", shader.WebsiteUrl);
        var icon = sources.Image("modit.source.modrinth", shader.IconUrl!, CancellationToken.None);
        var picture = sources.Image("modit.source.modrinth", shader.Images[0], CancellationToken.None);
        Assert.NotNull(icon);
        Assert.NotNull(picture);
        var packs = sources.Search("modit.source.modrinth", "modit.game.minecraft:instance", "faithful", 10, CancellationToken.None,
            new Dictionary<string, string>(context) { ["contentType"] = "resourcepack" });
        Assert.Contains(packs, p => p.WebsiteUrl!.StartsWith("https://modrinth.com/resourcepack/", StringComparison.Ordinal));
        var shaderRelease = sources.Resolve("modit.source.modrinth", "modit.game.minecraft:instance", shader.PackageId, null, CancellationToken.None, shaderContext);

        // A mod with required libraries names them (Bosses of Mass Destruction on NeoForge needs three).
        var neo = new Dictionary<string, string> { ["loader"] = "neoforge", ["gameVersion"] = "1.21.1" };
        var bomd = sources.Resolve("modit.source.modrinth", "modit.game.minecraft:instance", "bosses-of-mass-destruction-forge", null, CancellationToken.None, neo);
        Assert.Superset(new HashSet<string> { "geckolib", "cerbons-api", "cloth-config" }, bomd.Dependencies.Select(d => d.PackageId).ToHashSet());

        // Versions with their files, and a jar's own description read from Modrinth's CDN with range requests.
        var sodiumVersions = sources.Versions("modit.source.modrinth", "modit.game.minecraft:instance", "sodium", CancellationToken.None, neo);
        Assert.NotEmpty(sodiumVersions);
        var file = Assert.IsType<string>(sodiumVersions[0].FileUrl);
        Assert.StartsWith("https://cdn.modrinth.com/", file);
        string[] names = ["fabric.mod.json", "quilt.mod.json", "META-INF/neoforge.mods.toml", "META-INF/mods.toml", "META-INF/MANIFEST.MF"];
        var peekWatch = System.Diagnostics.Stopwatch.StartNew();
        var inside = sources.PeekArchive("modit.source.modrinth", file, names, CancellationToken.None);
        peekWatch.Stop();
        Assert.NotNull(inside);
        Assert.Contains("META-INF/neoforge.mods.toml", inside!.Keys);
        Assert.Contains("modId", inside["META-INF/neoforge.mods.toml"], StringComparison.Ordinal);

        var log = $"peek: {sodiumVersions[0].Version} {string.Join(", ", inside.Keys)} in {peekWatch.ElapsedMilliseconds} ms\nsearch: {string.Join(", ", found.Select(f => $"{f.PackageId} {f.LatestVersion}"))}\nresolve: {release.PackageId} {release.Version} deps [{string.Join(", ", release.Dependencies.Select(d => $"{d.PackageId} '{d.Version}'"))}] size {release.FileSize}" +
                  $"\nshader: {shader.PackageId} {shaderRelease.Version} icon {Path.GetFileName(icon)} picture {Path.GetFileName(picture)} ({shader.Images.Count} pictures)" +
                  $"\npacks: {string.Join(", ", packs.Take(5).Select(p => p.PackageId))}";
        await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(), "modit-live-modrinth.log"), log);
    }

    /// <summary>
    /// Opt-in (MODIT_LIVE_MODRINTH=1): the recommended version for a real conflict (Nostalgic Tweaks needs Sodium
    /// [0.6,0.7-alpha) on NeoForge 1.21.1), judged from the version inside each candidate jar on Modrinth's CDN.
    /// Downloads one Sodium build (about 1.3 MB) into a temporary instance.
    /// </summary>
    [Fact]
    public async Task RecommendedVersion_FromTheRealJars()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("MODIT_LIVE_MODRINTH") == "1", "Set MODIT_LIVE_MODRINTH=1 to query the real Modrinth API.");
        _manager = new PluginManager(new PluginHostOptions
        {
            PluginsRoot = Path.Combine(_root, "plugins"),
            DataRoot = Path.Combine(_root, "plugin-data"),
            LogsRoot = Path.Combine(_root, "logs"),
            BundledDirectories = [Path.Combine(AppContext.BaseDirectory, "plugins")],
            Sandbox = new AppContainerSandbox(),
        });
        _manager.InstallBundledAndDiscover();
        var games = new PluginGameIntegrations(_manager);
        var sources = new PluginModSources(_manager);
        await games.RefreshAsync();
        await sources.RefreshAsync();
        var core = ModIt.Core.ModItApp.Open(Path.Combine(_root, "home"), PlatformFactory.CreateForCurrentOs(), integrations: games, services: new ModIt.Core.ModItServices { Sources = sources });
        var type = games.GameTypes.Single(t => t.PluginId == "modit.game.minecraft");
        var instance = Path.Combine(_root, "instance");
        Directory.CreateDirectory(instance);
        core.AddGame(type, "Live", instance, "live", new Dictionary<string, string> { ["loader"] = "neoforge", ["gameVersion"] = "1.21.1" });
        core.CreateProfile("live", "Main");
        core.InstallFromSource("live", "modit.source.modrinth", "sodium", null, "Main");

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var options = core.VersionChoices("live", "Main", new ModIt.Core.GameDiagnosticAction("change-version", "Change Sodium version", ["sodium"], "sodium", "[0.6,0.7-alpha)"));
        watch.Stop();
        Assert.True(options.Exact);
        Assert.Matches(@"0\.6\.\d", options.Recommended);

        // The real Sodium vs the Veil bundled in Sable: found before deploying, with fixes judged from real jars.
        core.InstallFromSource("live", "modit.source.modrinth", "sodium", "mc1.21.1-0.8.14-beta.3-neoforge", "Main"); // the build from the real crash
        core.InstallFromSource("live", "modit.source.modrinth", "sable", null, "Main");
        var clash = core.PreviewDeploy("live", "Main").Generated!.Diagnostics.FirstOrDefault(d => d.Code == "incompatible" && d.Message.Contains("Veil", StringComparison.Ordinal));
        var veilLog = clash is null ? "no Sodium/Veil clash (the newest Sodium and Sable may already agree)" : clash.Message;
        foreach (var fix in clash?.Actions.Where(a => a.Kind == "change-version") ?? [])
        {
            var pick = core.VersionChoices("live", "Main", fix);
            veilLog += $"\n  {fix.Label} [{fix.Range}]: {pick.Recommended ?? "none fits"} (exact {pick.Exact}, of {pick.Choices.Count})";
        }
        await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(), "modit-live-recommend.log"),
            $"recommended for [0.6,0.7-alpha): {options.Recommended} (exact {options.Exact}) of {options.Choices.Count} in {watch.ElapsedMilliseconds} ms\n{veilLog}");
        ModIt.Storage.SqliteDatabase.ClearAllPools();
    }

    public async ValueTask DisposeAsync()
    {
        if (_manager is not null)
        {
            await _manager.DisposeAsync();
        }

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
