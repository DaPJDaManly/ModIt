using System.IO.Compression;
using ModIt.Core;
using ModIt.Desktop.Services;
using ModIt.Desktop.ViewModels;
using ModIt.Installation;

namespace ModIt.Desktop.Tests;

/// <summary>
/// What a modlist's page says beyond deploying: tools to run again when mods they work on change, required mods that
/// couldn't be added with where to get them, crash logs, a site's filters, and adult mods only when they're allowed.
/// </summary>
public sealed class WorkspaceAdviceTests
{
    private static readonly GameTypeDescriptor Type = new("test.game", "tg", "Test Game", null, new Dictionary<string, string> { ["game"] = "", ["data"] = "Data" }, "folder")
    {
        LogsFolder = "${known:Documents}/Test Game/Logs",
        Tools =
        [
            new GameTool("sorter", "Sorter", "Sorts plugins.") { Package = "someone/sorter", Asset = "^s$", Exe = "Sorter.exe", Rerun = new ToolRerun("order", "mods with plugins", ["data/*.plug"], [], false, false) },
            new GameTool("engine", "Motion Engine", "Builds animations. Installed as a mod.")
            {
                PageUrl = "https://mods.example.test/60", ModExe = ("data", "Engine/Engine.exe"), Mod = ("test.site", "Motion-Engine-60"),
                Rerun = new ToolRerun("motion", "animation mods", ["data/Engine/mod/**"], ["Motion Engine"], true, true),
            },
        ],
    };

    private static DesktopTestEnv Env(Site site, Types? types = null)
    {
        var env = new DesktopTestEnv(gameTypes: types ?? new Types(), sources: site);
        Directory.CreateDirectory(Path.Combine(env.GameDir, "Data"));
        env.Core.AddGame(Type, "Test Game", env.GameDir, "tg");
        env.Core.CreateProfile("tg", "Main");
        return env;
    }

    private static GameWorkspaceViewModel Open(DesktopTestEnv env)
    {
        var ws = new GameWorkspaceViewModel(env.Services, "tg", "Main");
        Ui.Wait(ws.LoadAsync());
        return ws;
    }

    private static void Until(Func<bool> condition, string what)
    {
        for (var i = 0; i < 400 && !condition(); i++)
        {
            Ui.Pump(TimeSpan.FromMilliseconds(25));
        }

        Assert.True(condition(), what);
    }

    private static void Add(DesktopTestEnv env, string name, params string[] files)
    {
        env.Core.InstallMod("tg", env.MakeZip(name, files.Append(name + ".txt").Select(f => (f, name + f)).ToArray()), name, "1", InstallPlan.Everything("data"));
        env.Core.AddModToProfile("tg", "Main", name);
    }

    private static List<string> Reminders(DesktopTestEnv env) => env.Core.ModlistAdvice("tg", "Main").Where(d => d.Code.StartsWith(ModItApp.ToolRerunCode, StringComparison.Ordinal)).Select(d => d.Message).ToList();

    [Fact]
    public Task ToolReminders_FollowTheMods_AndRunningOrDismissingAnswersThem() => Ui.Run(() =>
    {
        using var env = Env(new Site());
        Add(env, "Plain", "x.txt");
        Add(env, "Dodge", "Engine/mod/dodge/info.ini");
        Add(env, "Quest", "quest.plug");
        Assert.Equal(["Dodge needs Motion Engine to work. Get one on the Tools page and run it before you play."], Reminders(env)); // no tip for a sorter that isn't there

        // The engine installed as a mod is found on the Tools page and runs from the modlist's game folder.
        Add(env, "Motion Engine", "Engine/Engine.exe", "Engine/mod/base/info.ini");
        Assert.Equal(["Run Motion Engine before you play: Dodge needs it."], Reminders(env));
        var page = new ToolsViewModel(env.Services, "tg", "Main");
        Ui.Wait(page.LoadAsync());
        var engine = page.Tools[1];
        Assert.True(engine is { IsInstalled: true, HasOwnCopy: false, IsNotInstalled: false });
        Assert.Equal("In this modlist as a mod (1)", engine.StatusText);
        env.Dialogs.Confirms.Enqueue(true); // run it
        env.Dialogs.Confirms.Enqueue(true); // deploy first
        Ui.Wait(page.RunCommand.ExecuteAsync(engine));
        Assert.Equal(Path.Combine(env.GameDir, "Data", "Engine", "Engine.exe"), Assert.Single(env.Dialogs.Started).ExePath);
        Assert.Empty(Reminders(env));

        // More, changed or removed animation mods bring it back; dismissing it lasts until the next one.
        var ws = Open(env);
        Until(() => ws.Diagnostics.Count == 0, "nothing to say");
        Ui.Pump(TimeSpan.FromMilliseconds(200));
        Add(env, "Roll", "Engine/mod/roll/info.ini");
        Ui.Wait(ws.RefreshProfileAsync());
        Until(() => env.Services.Notifications.History.Any(n => n.Title == "Run a tool before you play"), "a notification says so too");
        var item = Assert.Single(ws.Diagnostics);
        Assert.Equal("Run Motion Engine again before you play: Roll needs it.", item.Message);
        Assert.Equal("Open Tools", Assert.Single(item.Actions).Label);
        Ui.Wait(ws.DismissProblemCommand.ExecuteAsync(item));
        Assert.Empty(Reminders(env));
        env.Core.RemoveModFromProfile("tg", "Main", "Dodge");
        Assert.Equal(["Run Motion Engine again before you play: animation mods it was run with have changed."], Reminders(env));

        // The sorter, once ModIt has it: a tip when plugins came, again when more do.
        env.Core.Tools.Install(Type, Type.Tools[0]);
        Assert.Contains("Running Sorter is recommended: this modlist has Quest it hasn't been run with.", Reminders(env));
        env.Core.MarkToolRun("tg", "Main", Type.Tools[0]);
        Add(env, "Island", "island.plug");
        Assert.Contains("Running Sorter again is recommended: Island was added since.", Reminders(env));
    });

    [Fact]
    public Task RequiredMods_AreInstalledToo_OrListedWithTheirPages() => Ui.Run(() =>
    {
        var site = new Site();
        using var env = Env(site);
        var ws = Open(env);
        ws.SelectedSection = ws.Sections.Single(s => s.Kind == "browse");
        Until(() => ws.BrowseResults.Count > 0 && !ws.IsSearching, "results");

        // Everything can be downloaded: the mod, what it needs, and what that needs. The optional one is left out.
        Ui.Wait(ws.InstallPackageCommand.ExecuteAsync(ws.BrowseResults.Single(r => r.PackageId == "Big-Mod-10")));
        Assert.Equal(["Base-12", "Big-Mod-10", "Lib-11"], ws.Mods.Select(m => m.Name).Order(StringComparer.Ordinal));
        var panel = ws.Requirements!;
        Assert.Equal(["Outside Tool"], panel.Rows.Select(r => r.Name)); // on another site: only its page
        Assert.False(panel.Rows[0].CanGet);
        ws.OpenRequirementPageCommand.Execute(panel.Rows[0]);
        Assert.Equal(["https://elsewhere.example.test/tool"], env.Dialogs.OpenedPages);
        ws.CloseOverlayCommand.Execute(null);
        Assert.False(ws.IsShowingRequirements);

    });

    /// <summary>An account that may only download from the site's pages: each missing mod is listed with a way to get it.</summary>
    [Fact]
    public Task RequiredMods_TheSiteOnlyGivesOnItsPages_StayListedUntilTheyreThere() => Ui.Run(() =>
    {
        var site = new Site { PageOnly = id => id != "Big-Mod-10" };
        using var env = Env(site);
        var ws = Open(env);
        ws.SelectedSection = ws.Sections.Single(s => s.Kind == "browse");
        Until(() => ws.BrowseResults.Count > 0 && !ws.IsSearching, "results");
        Ui.Wait(ws.InstallPackageCommand.ExecuteAsync(ws.BrowseResults.Single(r => r.PackageId == "Big-Mod-10")));
        Assert.Equal(["Lib", "Outside Tool"], ws.Requirements!.Rows.Select(r => r.Name));
        Assert.Contains("only lets your account download from its own pages", ws.Requirements.Note, StringComparison.Ordinal);
        Until(() => ws.Diagnostics.Count(d => d.Problem?.Code == ModItApp.RequirementMissing) == 2, "the Overview lists them");
        var lib = ws.Diagnostics.Single(d => d.Message == "A required mod is missing: Lib.");
        Assert.Equal(["Get it in ModIt", "Open its page"], lib.Actions.Select(a => a.Label));

        var window = new Avalonia.Controls.Window { Content = new Views.GameWorkspaceView { DataContext = ws }, Width = 1280, Height = 860 };
        window.Show();
        RenderingTests.Capture(window, "required-mods");
        RenderingTests.AssertInteractiveControlsLabelled(window, "required mods");
        ws.CloseOverlayCommand.Execute(null);
        ws.SelectedSection = ws.Sections.Single(s => s.Kind == "overview");
        RenderingTests.Capture(window, "overview-advice");
        window.Close();

        // "Get it" opens the page when the site won't allow the download here.
        Ui.Wait(ws.ApplyFixCommand.ExecuteAsync(lib.Actions[0]));
        Assert.Equal("https://mods.example.test/11", env.Dialogs.OpenedPages[^1]);
        site.PageOnly = _ => false;
        Ui.Wait(ws.ApplyFixCommand.ExecuteAsync(lib.Actions[0]));
        Assert.Contains(ws.Mods, m => m.Name == "Base-12"); // with what it needs in turn
        Until(() => ws.Diagnostics.All(d => d.Message != "A required mod is missing: Lib."), "got it");
    });

    [Fact]
    public Task Filters_AreSentWithTheSearch_AndAdultModsShowOnlyWhenAllowed() => Ui.Run(() =>
    {
        var site = new Site();
        using var env = Env(site);
        var ws = Open(env);
        ws.SelectedSection = ws.Sections.Single(s => s.Kind == "browse");
        Until(() => ws.BrowseResults.Count > 0 && !ws.IsSearching, "results");
        Assert.DoesNotContain(ws.BrowseResults, r => r.Name == "Adult Mod");
        Assert.False(ws.HasBrowseCategories); // they're tick boxes in Filters
        Assert.DoesNotContain(ws.Filters!.Filters, f => f.Filter.Adult);

        ws.OpenFiltersCommand.Execute(null);
        var filters = ws.Filters.Filters.ToDictionary(f => f.Filter.Id);
        foreach (var c in filters["category"].Shown.Where(c => c.Id is "Armour" or "Weapons"))
        {
            c.Included = true;
        }

        var tags = filters["tag"].Shown;
        tags[0].CycleCommand.Execute(null);
        tags[1].CycleCommand.Execute(null);
        tags[1].CycleCommand.Execute(null);
        Assert.Equal(["+ Lore", "− Translation"], tags.Take(2).Select(t => t.TagText));
        filters["tag"].IsOpen = true;
        filters["size"].Min = "1,000";
        filters["size"].Max = "lots"; // not a number: ignored
        filters["author"].Text = " someone ";
        filters["updated"].IsOn = true;

        var window = new Avalonia.Controls.Window { Content = new Views.GameWorkspaceView { DataContext = ws }, Width = 1280, Height = 860 };
        window.Show();
        RenderingTests.Capture(window, "browse-filters");
        RenderingTests.AssertInteractiveControlsLabelled(window, "filters");
        Ui.Wait(ws.ApplyFiltersCommand.ExecuteAsync(null));
        RenderingTests.Capture(window, "browse-filtered");
        window.Close();

        var sent = site.Contexts[^1];
        Assert.Equal("Armour\nWeapons", sent["filter.category"]);
        Assert.Equal(("Lore", "Translation"), (sent["filter.tag"], sent["filter.tag.not"]));
        Assert.Equal(("1000", "someone", "1"), (sent["filter.size.min"], sent["filter.author"], sent["filter.updated"]));
        Assert.False(sent.ContainsKey("filter.size.max") || sent.ContainsKey(ModSourcesExtensions.AdultKey));
        Assert.Equal("Filters (5)", ws.FiltersText);
        Ui.Wait(ws.ClearFiltersCommand.ExecuteAsync(null));
        Assert.DoesNotContain(site.Contexts[^1].Keys, k => k.StartsWith("filter.", StringComparison.Ordinal));
        Assert.Equal("Filters", ws.FiltersText);

        var settings = new SettingsViewModel(env.Services);
        Assert.False(settings.AllowAdultMods);
        settings.AllowAdultMods = true;
        ws = Open(env);
        ws.SelectedSection = ws.Sections.Single(s => s.Kind == "browse");
        Until(() => ws.BrowseResults.Any(r => r.Name == "Adult Mod"), "allowed now");
        Assert.Equal("1", site.Contexts[^1][ModSourcesExtensions.AdultKey]);
        Assert.Contains(ws.Filters!.Filters, f => f.Filter.Adult);
    });

    [Fact]
    public Task CrashLogs_AreReadFromTheOverview() => Ui.Run(() =>
    {
        var types = new Types();
        using var env = Env(new Site(), types);
        var folder = Path.Combine(env.Root, "logs");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "crash-1.log"), "CRASH TIME: today\nUnhandled exception in Mod.dll");
        var ws = Open(env);
        Ui.Pump(TimeSpan.FromMilliseconds(200));
        Assert.False(ws.HasCrashLogger); // the logs folder isn't there: nothing is asked or shown

        var panel = new CrashLogPanel([new CrashLogItem(new CrashReport("crash-1.log", DateTimeOffset.Now, "Crash in Mod.dll (Some Mod)", "The game crashed inside Mod.dll, from Some Mod."))],
            file => File.ReadAllTextAsync(Path.Combine(folder, file)));
        ws.CrashLogger = "Crash Logger";
        ws.CrashPanel = panel;
        Until(() => panel.Text.StartsWith("CRASH TIME", StringComparison.Ordinal), "the full text");
        var window = new Avalonia.Controls.Window { Content = new Views.GameWorkspaceView { DataContext = ws }, Width = 1280, Height = 860 };
        window.Show();
        RenderingTests.Capture(window, "crash-log");
        RenderingTests.AssertInteractiveControlsLabelled(window, "crash log");
        Ui.Wait(ws.CopyCrashLogCommand.ExecuteAsync(null));
        Assert.StartsWith("CRASH TIME", env.Dialogs.CopiedText, StringComparison.Ordinal);
        ws.CloseOverlayCommand.Execute(null);
        RenderingTests.Capture(window, "overview-crash-card");
        window.Close();
        Assert.Contains("No crashes logged", ws.CrashText, StringComparison.Ordinal);
    });

    private sealed class Types : IGameIntegrations
    {
        public IReadOnlyList<GameTypeDescriptor> GameTypes => [Type];

        public bool IsAvailable(string pluginId) => true;

        public InstallPlanProposal PlanInstall(string pluginId, string gameType, string extractedRoot, IReadOnlyList<string> files, string archiveFileName, string? packageHint,
            IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken) => new(InstallPlan.Everything("data"), null, null, []);
    }

    /// <summary>A mod site with filters, whose pages list requirements, and which may refuse downloads outside its pages.</summary>
    private sealed class Site : IModSources
    {
        public List<IReadOnlyDictionary<string, string>> Contexts { get; } = [];

        public Func<string, bool> PageOnly { get; set; } = _ => false;

        private static SourcePackage Page(string id, string name, params ModRequirement[] needs) =>
            new(id, name, "Test", null, "1.0", 1, [], false, false, "https://mods.example.test/" + id[(id.LastIndexOf('-') + 1)..]) { Requirements = needs };

        private static readonly SourcePackage[] All =
        [
            Page("Big-Mod-10", "Big Mod", new("Lib", "Lib-11", "https://mods.example.test/11", null), new("Extra", "Extra-13", "https://mods.example.test/13", "Optional"), new("Outside Tool", null, "https://elsewhere.example.test/tool", null)),
            Page("Lib-11", "Lib", new ModRequirement("Base", "Base-12", "https://mods.example.test/12", null)),
            Page("Base-12", "Base"),
            Page("Adult-Mod-18", "Adult Mod") with { Nsfw = true },
        ];

        public IReadOnlyList<ModSourceInfo> SourcesFor(string gameKey) =>
        [
            new("test.site", "Mod Site", gameKey)
            {
                BrowseOptions = new Dictionary<string, BrowseOptions>
                {
                    ["mod"] = new([new("popular", "Popular"), new("new", "Newest")], [])
                    {
                        Filters =
                        [
                            new("category", "Categories", "choices"), new("tag", "Tags", "tags") { Hint = "Click once to include a tag, twice to leave it out." }, new("size", "File size", "range") { Unit = "MB" },
                            new("downloads", "Downloads", "range"), new("endorsements", "Endorsements", "range"),
                            new("author", "Author", "text"), new("updated", "Only updated mods", "toggle"), new("adult-only", "Only adult mods", "toggle") { Adult = true },
                        ],
                    },
                },
            },
            new("test.tools", "Tools", "*") { ContentTypes = ["tool"] },
        ];

        public IReadOnlyList<SourcePackage> Search(string sourcePluginId, string gameKey, string query, int limit, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) => All;

        public SourceSearchPage SearchPage(string sourcePluginId, string gameKey, string query, int limit, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null)
        {
            Contexts.Add(new Dictionary<string, string>(context ?? new Dictionary<string, string>()));
            BrowseChoice[] categories = [new("Armour", "Armour"), new("Gameplay", "Gameplay"), new("Weapons", "Weapons")];
            return new SourceSearchPage(All, categories, 400)
            {
                FilterChoices = new Dictionary<string, IReadOnlyList<BrowseChoice>>
                {
                    ["category"] = categories,
                    ["tag"] = [new("Lore", "Lore"), new("Translation", "Translation"), .. Enumerable.Range(1, 30).Select(i => new BrowseChoice($"Tag {i}", $"Tag {i}"))],
                },
            };
        }

        public PackageRelease Resolve(string sourcePluginId, string gameKey, string packageId, string? version, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) => new(packageId, "1.0", [], null);

        public IReadOnlyList<SourceVersion> Versions(string sourcePluginId, string gameKey, string packageId, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) => [new("1.0", null)];

        public IReadOnlyList<SourcePackage> Packages(string sourcePluginId, string gameKey, IReadOnlyList<string> packageIds, CancellationToken cancellationToken) => All.Where(p => packageIds.Contains(p.PackageId)).ToList();

        public ForeignProfile ReadForeignProfile(string sourcePluginId, string gameKey, string folder, CancellationToken cancellationToken) => throw new NotSupportedException();

        public string Download(string sourcePluginId, string gameKey, PackageRelease release, string targetDirectory, IProgress<JobProgress>? progress, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null)
        {
            if (PageOnly(release.PackageId))
            {
                throw new ModItException("Only from the site's own page.") { SiteOnly = true };
            }

            var tool = sourcePluginId == "test.tools";
            var path = Path.Combine(targetDirectory, "download.zip");
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            using var w = new StreamWriter(zip.CreateEntry(tool ? "Sorter.exe" : release.PackageId + ".txt").Open());
            w.Write(release.PackageId);
            return path;
        }
    }
}
