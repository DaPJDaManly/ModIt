using System.Runtime.Versioning;
using ModIt.Platform.Windows;
using ModIt.Plugins.Host;

namespace ModIt.Plugins.Tests;

/// <summary>
/// Opt-in (MODIT_LIVE_NEXUS=1): a few read-only searches against Nexus Mods' real public GraphQL API through the
/// sandboxed plugin, to catch API changes. No sign-in, no downloads; one thumbnail is fetched and checked.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class LiveNexusCheck : IAsyncDisposable
{
    private const string Source = "modit.source.nexus";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "live-nx-" + Guid.NewGuid().ToString("N")[..10]);
    private PluginManager? _manager;

    [Fact]
    public async Task Browse_SkyrimAndMorrowind_AgainstTheRealApi()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("MODIT_LIVE_NEXUS") == "1", "Set MODIT_LIVE_NEXUS=1 to query Nexus Mods' real GraphQL API (read-only).");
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

        var morrowind = sources.SearchPage(Source, "modit.game.morrowind:morrowind", "", 10, CancellationToken.None);
        Assert.Equal(10, morrowind.Packages.Count);
        Assert.True(morrowind.Total > 10_000);
        Assert.Contains(morrowind.Categories, c => c.Id == "Gameplay");
        Assert.All(morrowind.Packages, p => Assert.StartsWith("https://www.nexusmods.com/morrowind/mods/", p.WebsiteUrl, StringComparison.Ordinal));
        Assert.All(morrowind.Packages, p => Assert.True(p.Endorsements > 0));

        var armour = sources.SearchPage(Source, "modit.game.skyrimse:skyrimse", "armor", 20, CancellationToken.None,
            new Dictionary<string, string> { ["sort"] = "downloads", ["category"] = "Armour" });
        Assert.NotEmpty(armour.Packages);
        Assert.All(armour.Packages, p => Assert.Equal(["Armour"], p.Categories));
        Assert.True(armour.Packages.Zip(armour.Packages.Skip(1)).All(pair => pair.First.Downloads >= pair.Second.Downloads));
        Assert.Contains(armour.Categories, c => c.Id == "Gameplay"); // the other categories stay listed while one is chosen

        var filtered = sources.SearchPage(Source, "modit.game.skyrimse:skyrimse", "", 20, CancellationToken.None, new Dictionary<string, string>
        {
            ["filter.category"] = "Armour\nWeapons", ["filter.language"] = "English", ["filter.size.max"] = "50", ["filter.endorsements.min"] = "1000",
        });
        Assert.NotEmpty(filtered.Packages);
        Assert.All(filtered.Packages, p => Assert.True(p.Endorsements >= 1000 && p.Categories[0] is "Armour" or "Weapons" && !p.Nsfw));
        Assert.True(filtered.FilterChoices["tag"].Count > 10 && filtered.FilterChoices["language"].Count > 3);
        Assert.NotEmpty(sources.SearchPage(Source, "modit.game.chernobylite:chernobylite", "", 10, CancellationToken.None).Packages);

        var withIcon = armour.Packages.First(p => p.IconUrl is not null);
        Assert.NotNull(sources.Image(Source, withIcon.IconUrl!, CancellationToken.None));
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
