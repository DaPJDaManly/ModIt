using System.IO.Compression;
using ModIt.Core;
using ModIt.Desktop.ViewModels;
using ModIt.Installation;
using ModIt.Platform.Windows;
using ModIt.Storage;

namespace ModIt.Desktop.Tests;

/// <summary>
/// Get modpacks: a game's packs are searched with its own settings as filters, each build is offered with what it's
/// made for, and installing one first checks ModIt can set up what the pack was made for (game version, mod loader and
/// loader build), refusing what it can't and warning about a loader build it will replace.
/// </summary>
public sealed class ModpackTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "packs-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly FakeDialogs _dialogs = new();
    private readonly PackSource _sources = new();
    private readonly ModItApp _core;
    private readonly Services.AppServices _services;

    private static readonly GameTypeDescriptor Type = new("test.blocks", "instance", "Block Game", null, new Dictionary<string, string> { ["instance"] = "" }, "folder")
    {
        ManagedFolder = "BlockGame",
        InstanceTerm = "Instance",
        Settings =
        [
            new GameSetting("loader", "Mod loader", ["fabric", "quilt", "neoforge"], "fabric", null) { Locked = true },
            new GameSetting("gameVersion", "Game version", [], "1.21.1", null) { Locked = true },
            new GameSetting("loaderVersion", "Mod loader version", [], "", null) { OptionsFrom = ["loader", "gameVersion"], NeedsSetup = true },
            new GameSetting("memory", "Memory (GB)", ["2", "4", "6", "8"], "4", null) { Kind = "memory" },
        ],
    };

    public ModpackTests()
    {
        _core = ModItApp.Open(Path.Combine(_root, "home"), PlatformFactory.CreateForCurrentOs(), integrations: new TypesOnly(), services: new ModItServices { Sources = _sources });
        _services = new Services.AppServices(_core, _dialogs, new FakeTheme(), new Services.NotificationsViewModel(TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void PackSettings_AreCheckedAgainstWhatTheGamePluginCanSetUp()
    {
        Dictionary<string, string> Pack(string loader, string? version = "1.21.1", string? build = null)
        {
            var s = new Dictionary<string, string> { ["loader"] = loader };
            if (version is not null)
            {
                s["gameVersion"] = version;
            }

            if (build is not null)
            {
                s["loaderVersion"] = build;
            }

            return s;
        }

        Assert.Equal((null, 0), GameAdding.CheckPackSettings(_core, Type, Pack("fabric", build: "0.16.9")) is var (b1, w1) ? (b1, w1.Count) : default);
        Assert.Contains("\"forge\"", GameAdding.CheckPackSettings(_core, Type, Pack("forge")).Blocking, StringComparison.Ordinal); // a loader ModIt can't set up
        Assert.Contains("game version", GameAdding.CheckPackSettings(_core, Type, Pack("fabric", version: null)).Blocking, StringComparison.Ordinal); // not said
        Assert.Contains("found no mod loader version for neoforge 1.21.1", GameAdding.CheckPackSettings(_core, Type, Pack("neoforge")).Blocking, StringComparison.Ordinal);
        var (blocking, warnings) = GameAdding.CheckPackSettings(_core, Type, Pack("fabric", build: "0.15.0")); // a build that isn't offered
        Assert.Null(blocking);
        Assert.Contains("ModIt will use 0.16.9", Assert.Single(warnings), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetModpacks_SearchesWithFilters_OffersEachBuild_AndChecksBeforeCreating()
    {
        var page = new ModpacksViewModel(_services, Type.Key);
        await page.LoadAsync();
        Assert.Equal(["loader", "gameVersion"], page.Filters.Select(f => f.Key)); // the settings chosen once per instance
        Assert.True(page.Filters[0].HasChoices);
        Assert.Equal(["Any mod loader", "fabric", "quilt", "neoforge"], page.Filters[0].Choices);
        Assert.True(page.Filters[1].IsText);
        Assert.Equal(["Cozy Pack"], page.Results.Select(r => r.Name));
        Assert.Equal(new Dictionary<string, string> { ["contentType"] = "modpack" }, _sources.LastSearch);

        page.Filters[0].Choice = "fabric"; // searches again with the filter
        page.Filters[1].Text = "1.21.1";
        await page.SearchCommand.ExecuteAsync(null);
        Assert.Equal(new Dictionary<string, string> { ["contentType"] = "modpack", ["loader"] = "fabric", ["gameVersion"] = "1.21.1" }, _sources.LastSearch);

        // Versions lists every build with what it's for; one made for a loader ModIt can't set up is refused (nothing made).
        _dialogs.Choices.Enqueue(1);
        await page.ChooseVersionCommand.ExecuteAsync(page.Results[0]);
        Assert.Null(_sources.LastVersionsContext!.GetValueOrDefault("loader")); // every build, whatever the filters
        Assert.Equal("NEO1", _sources.Downloaded[^1]);
        Assert.Contains(_services.Notifications.History, n => n.Title == "ModIt can't set up \"Cozy Pack\"" && n.Message.Contains("found no mod loader version", StringComparison.Ordinal));
        Assert.Empty(_dialogs.ConfirmTitles);
        Assert.Empty(_core.Library.ListGames());

        // Install takes the newest build that suits the filters, then asks before creating anything (declined here).
        _dialogs.Confirms.Enqueue(false);
        await page.InstallCommand.ExecuteAsync(page.Results[0]);
        Assert.Equal("FAB2", _sources.Downloaded[^1]);
        Assert.Equal("fabric", _sources.LastVersionsContext!["loader"]);
        Assert.Equal(["Create \"Cozy Pack\"?"], _dialogs.ConfirmTitles);
        Assert.Empty(_core.Library.ListGames());
        Assert.False(Directory.EnumerateDirectories(_core.Paths.TempDir, "modpack-*").Any()); // the download is cleaned up
    }

    /// <summary>The game's page offers Get modpacks; the page renders with its filters and results (MODIT_SCREENSHOTS saves page-modpacks.png).</summary>
    [Fact]
    public Task GetModpacks_Renders() => Ui.Run(() =>
    {
        var group = new GameGroupViewModel(_services, Type.Key);
        Ui.Wait(group.LoadAsync());
        Assert.True(group.CanGetModpacks);

        var page = new ModpacksViewModel(_services, Type.Key);
        Ui.Wait(page.LoadAsync());
        var window = new Avalonia.Controls.Window { Content = new Views.ModpacksView { DataContext = page }, Width = 1100, Height = 700 };
        window.Show();
        RenderingTests.Capture(window, "page-modpacks");
        RenderingTests.AssertInteractiveControlsLabelled(window, "modpacks page");
        window.Close();
    });

    public void Dispose()
    {
        SqliteDatabase.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class TypesOnly : IGameIntegrations
    {
        public IReadOnlyList<GameTypeDescriptor> GameTypes => [Type];

        public bool IsAvailable(string pluginId) => true;

        public GeneratedFiles? GenerateFiles(string pluginId, string gameType, GenerationContext context, CancellationToken cancellationToken) => null;

        /// <summary>Loader builds: fabric has some for 1.21.1; neoforge has none.</summary>
        public IReadOnlyList<(string Value, string Label)> SettingOptions(string pluginId, string gameType, string key, IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken) =>
            settings.GetValueOrDefault("loader") == "fabric" && settings.GetValueOrDefault("gameVersion") == "1.21.1" ? [("0.16.9", "0.16.9")] : [];

        public InstallPlanProposal PlanInstall(string pluginId, string gameType, string extractedRoot, IReadOnlyList<string> files, string archiveFileName, string? packageHint,
            IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>A mod site with one modpack: a fabric build (newest) and a neoforge one.</summary>
    private sealed class PackSource : IModSources
    {
        public Dictionary<string, string>? LastSearch { get; private set; }

        public Dictionary<string, string>? LastVersionsContext { get; private set; }

        public List<string> Downloaded { get; } = [];

        public IReadOnlyList<ModSourceInfo> SourcesFor(string gameKey) =>
            gameKey == Type.Key ? [new ModSourceInfo("test.packs", "Pack Site", gameKey) { ContentTypes = ["mod", "modpack"], ProfileImportLabel = "modpack", ProfileImportPatterns = ["*.mrpack"] }] : [];

        public IReadOnlyList<SourcePackage> Search(string sourcePluginId, string gameKey, string query, int limit, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null)
        {
            LastSearch = context?.ToDictionary();
            return context?.GetValueOrDefault("contentType") == "modpack" ? [new("cozy-pack", "Cozy Pack", "pat", "A cozy pack", "2.0", 1200, [], false, false, null)] : [];
        }

        public IReadOnlyList<SourceVersion> Versions(string sourcePluginId, string gameKey, string packageId, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null)
        {
            LastVersionsContext = context?.ToDictionary();
            List<SourceVersion> all = [new("FAB2", null) { Label = "2.0 · Fabric · 1.21.1" }, new("NEO1", null) { Label = "1.0 · NeoForge · 1.21.1" }];
            return context?.GetValueOrDefault("loader") is { } loader ? all.Where(v => v.Label!.Contains(loader, StringComparison.OrdinalIgnoreCase)).ToList() : all;
        }

        public PackageRelease Resolve(string sourcePluginId, string gameKey, string packageId, string? version, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) =>
            new(packageId, version!, [], null);

        public string Download(string sourcePluginId, string gameKey, PackageRelease release, string targetDirectory, IProgress<JobProgress>? progress, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null)
        {
            Downloaded.Add(release.Version);
            var path = Path.Combine(targetDirectory, $"cozy-{release.Version}.mrpack");
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            using (var s = zip.CreateEntry("index.json").Open())
            {
                s.Write(System.Text.Encoding.UTF8.GetBytes(release.Version));
            }

            return path;
        }

        public ForeignProfile ReadForeignProfile(string sourcePluginId, string gameKey, string folder, CancellationToken cancellationToken)
        {
            var build = File.ReadAllText(Path.Combine(folder, "index.json"));
            return new ForeignProfile("Cozy Pack", "Test pack", [new ForeignMod("cozy-mod", "1.0", true)])
            {
                Settings = new Dictionary<string, string> { ["loader"] = build == "FAB2" ? "fabric" : "neoforge", ["gameVersion"] = "1.21.1" },
            };
        }
    }
}
