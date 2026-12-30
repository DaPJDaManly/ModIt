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
    public async Task GetModpacks_SearchesWithFiltersSortAndTags_OffersEachBuild_AndChecksBeforeCreating()
    {
        var page = new ModpacksViewModel(_services, Type.Key);
        await page.LoadAsync();
        Assert.Equal(["loader", "gameVersion"], page.Filters.Select(f => f.Key)); // the settings chosen once per instance
        Assert.True(page.Filters[0].HasChoices);
        Assert.Equal(["Any mod loader", "fabric", "quilt", "neoforge"], page.Filters[0].Choices);
        Assert.True(page.Filters[1].IsText);
        Assert.Equal(["Relevance", "Downloads"], page.Sorts.Select(s => s.Label)); // the site's own sort orders and tags
        Assert.Equal("relevance", page.SelectedSort?.Id);
        Assert.Equal(["Adventure", "Magic", "Quests"], page.Tags.Select(t => t.Label));
        Assert.Equal(["Cozy Pack"], page.Results.Select(r => r.Item.Name));
        Assert.Equal(new Dictionary<string, string> { ["contentType"] = "modpack", ["sort"] = "relevance" }, _sources.LastSearch);

        page.Filters[0].Choice = "fabric"; // searches again with the filter
        page.Filters[1].Text = "1.21.1";
        page.SelectedSort = page.Sorts[1];
        page.Tags[0].IsSelected = true; // several tags: packs with all of them
        page.Tags[1].IsSelected = true;
        await page.SearchCommand.ExecuteAsync(null);
        Assert.Contains(new Dictionary<string, string>
        {
            ["contentType"] = "modpack", ["loader"] = "fabric", ["gameVersion"] = "1.21.1", ["sort"] = "downloads", ["tags"] = "adventure,magic",
        }, _sources.Searches);
        Assert.True(page.HasSelectedTags);
        _sources.Searches.Clear();
        await page.ClearTagsCommand.ExecuteAsync(null);
        Assert.Contains(_sources.Searches, s => s.GetValueOrDefault("sort") == "downloads" && !s.ContainsKey("tags"));

        // Pictures: the pack's gallery opens over the page.
        var pack = page.Results[0];
        Assert.True(pack.Item.HasImages);
        await page.ShowPicturesCommand.ExecuteAsync(pack);
        Assert.Equal("Cozy Pack · 1 of 2", page.PictureCaption);
        await page.NextPictureCommand.ExecuteAsync(null);
        Assert.Equal("Cozy Pack · 2 of 2", page.PictureCaption);
        page.ClosePicturesCommand.Execute(null);
        Assert.False(page.IsViewingPictures);

        // The version list: "Newest release" until it's opened, then every build on the site with what it's for.
        Assert.Equal([PackItemViewModel.NewestLabel], pack.Versions.Select(v => v.Label));
        pack.IsVersionListOpen = true;
        await WaitUntil(() => pack.Versions.Count == 3);
        Assert.Null(_sources.LastVersionsContext!.GetValueOrDefault("loader")); // every build, whatever the filters
        Assert.Equal([PackItemViewModel.NewestLabel, "2.0 · Fabric · 1.21.1", "1.0 · NeoForge · 1.21.1"], pack.Versions.Select(v => v.Label));

        // A build made for a loader ModIt can't set up is refused (nothing made).
        pack.SelectedVersion = pack.Versions[2];
        await page.InstallCommand.ExecuteAsync(pack);
        Assert.Equal("NEO1", _sources.Downloaded[^1]);
        Assert.Contains(_services.Notifications.History, n => n.Title == "ModIt can't set up \"Cozy Pack\"" && n.Message.Contains("found no mod loader version", StringComparison.Ordinal));
        Assert.Empty(_dialogs.ConfirmTitles);
        Assert.Empty(_core.Library.ListGames());

        // "Newest release" takes the newest build that suits the filters, then asks before creating anything (declined here).
        pack.SelectedVersion = pack.Versions[0];
        _dialogs.Confirms.Enqueue(false);
        await page.InstallCommand.ExecuteAsync(pack);
        Assert.Equal("FAB2", _sources.Downloaded[^1]);
        Assert.Equal("fabric", _sources.LastVersionsContext!["loader"]);
        Assert.Equal(["Create \"Cozy Pack\"?"], _dialogs.ConfirmTitles);
        Assert.Empty(_core.Library.ListGames());
        Assert.False(Directory.EnumerateDirectories(_core.Paths.TempDir, "modpack-*").Any()); // the download is cleaned up
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition(), "condition not reached in time");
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
        // Packs start collapsed; the arrow of one shows its description, page and versions, and another hides them.
        Assert.NotEmpty(page.Results);
        Assert.All(page.Results, r => Assert.False(r.Item.IsExpanded));
        RenderingTests.Capture(window, "page-modpacks-collapsed");
        RenderingTests.AssertInteractiveControlsLabelled(window, "modpacks page, collapsed");
        var row = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<Avalonia.Controls.Presenters.ContentPresenter>()
            .First(c => c.Content == page.Results[0]);
        RenderingTests.ClickMiddle(window, row);
        Assert.False(page.Results[0].Item.IsExpanded);
        RenderingTests.ClickMiddle(window, RenderingTests.ArrowOf(row));
        Assert.True(page.Results[0].Item.IsExpanded);
        RenderingTests.Capture(window, "page-modpacks");
        RenderingTests.AssertInteractiveControlsLabelled(window, "modpacks page");
        page.Results[0].Item.ToggleDetailsCommand.Execute(null);
        Assert.False(page.Results[0].Item.IsExpanded);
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

        /// <summary>Every search, as it ran: each change starts one in the background, so the last to run needn't be the last asked.</summary>
        public System.Collections.Concurrent.ConcurrentQueue<Dictionary<string, string>> Searches { get; } = new();

        public Dictionary<string, string>? LastVersionsContext { get; private set; }

        public List<string> Downloaded { get; } = [];

        public IReadOnlyList<ModSourceInfo> SourcesFor(string gameKey) =>
            gameKey == Type.Key ? [new ModSourceInfo("test.packs", "Pack Site", gameKey) { ContentTypes = ["mod", "modpack"],
                BrowseOptions = new Dictionary<string, BrowseOptions>
                {
                    ["modpack"] = new([new("relevance", "Relevance"), new("downloads", "Downloads")], [new("adventure", "Adventure"), new("magic", "Magic"), new("quests", "Quests")]),
                },
                ProfileImportLabel = "modpack", ProfileImportPatterns = ["*.mrpack"] }] : [];

        public IReadOnlyList<SourcePackage> Search(string sourcePluginId, string gameKey, string query, int limit, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null)
        {
            LastSearch = context?.ToDictionary();
            if (LastSearch is { } ran)
            {
                Searches.Enqueue(ran);
            }

            return context?.GetValueOrDefault("contentType") == "modpack" ? [new("cozy-pack", "Cozy Pack", "pat", "A cozy pack", "2.0", 1200, [], false, false, null) { Images = ["https://example.test/1.png", "https://example.test/2.png"] }] : [];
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
