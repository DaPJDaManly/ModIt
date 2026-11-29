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

        var log = $"search: {string.Join(", ", found.Select(f => $"{f.PackageId} {f.LatestVersion}"))}\nresolve: {release.PackageId} {release.Version} deps [{string.Join(", ", release.Dependencies.Select(d => $"{d.PackageId} '{d.Version}'"))}] size {release.FileSize}";
        await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(), "modit-live-modrinth.log"), log);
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
