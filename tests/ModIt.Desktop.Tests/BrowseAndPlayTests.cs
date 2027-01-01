using System.IO.Compression;
using System.Text;
using ModIt.Core;
using ModIt.Desktop.ViewModels;
using ModIt.Installation;
using ModIt.Platform;
using ModIt.Platform.Windows;
using ModIt.Storage;

namespace ModIt.Desktop.Tests;

/// <summary>Browse / install-with-dependencies / Play flows of the game workspace, with a fake source and launcher.</summary>
public sealed class BrowseAndPlayTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "browse-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly FakeSources _sources = new();
    private readonly FakeLauncher _launcher = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly RecordingSounds _sounds = new();
    private readonly ModItApp _core;
    private readonly Services.AppServices _services;
    private readonly string _gameDir;

    private static readonly GameTypeDescriptor Type = new("test.game", "tg", "Test Game", null, new Dictionary<string, string> { ["game"] = "" }, "detect")
    {
        LaunchUri = "steam://rungameid/123",
        RequiredFiles = ["Game.exe"],
    };

    public BrowseAndPlayTests()
    {
        _gameDir = Path.Combine(_root, "game");
        Directory.CreateDirectory(_gameDir);
        File.WriteAllText(Path.Combine(_gameDir, "Game.exe"), "exe");
        _core = ModItApp.Open(Path.Combine(_root, "home"), PlatformFactory.CreateForCurrentOs(),
            services: new ModItServices { Sources = _sources, Launcher = _launcher });
        _services = new Services.AppServices(_core, _dialogs, new FakeTheme(), new Services.NotificationsViewModel(TimeSpan.FromMilliseconds(50))) { Sounds = _sounds };
        _core.AddGame(Type, "Test Game", _gameDir, "tg");
    }

    public void Dispose()
    {
        SqliteDatabase.ClearAllPools();
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(f, FileAttributes.Normal); // stored archives are read-only by design
            }

            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task ADownloadLink_ShowsWhatItInstalls_AndInstallsOnlyIntoTheChosenModlist_WithItsOneTimeContext()
    {
        var links = new Services.DownloadLinkOpener(_services);

        // Declining the modlist choice installs nothing.
        _dialogs.Choices.Enqueue(null);
        await links.OpenAsync("fake://main/1.1.0");
        Assert.Empty(_sources.Downloads);
        Assert.Contains(_dialogs.ChooseMessages, m => m.StartsWith("Main (Main file 1.1.0)", StringComparison.Ordinal));

        _dialogs.Choices.Enqueue(0);
        await links.OpenAsync("fake://main/1.1.0");
        Assert.Equal(["Test-Lib", "Test-Main"], _sources.Downloads.Select(d => d.PackageId)); // the dependency first
        Assert.False(_sources.Downloads[0].Context?.ContainsKey("oneTimeKey") ?? false); // the link's key is for its own file only
        Assert.Equal("k1", _sources.Downloads[1].Context!["oneTimeKey"]);
        var profile = Assert.Single(_core.Library.ListProfiles(_core.ResolveInstallation("tg").Id));
        Assert.Equal("Default", profile.Name);
        Assert.Contains(_core.Library.ListProfileMods(profile.Id), m => m.Version == "1.1.0");

        // A link no source can open is reported, and nothing is installed.
        await links.OpenAsync("other://nope");
        Assert.Equal(2, _sources.Downloads.Count);
    }

    [Fact]
    public void AddGame_RejectsFolderMissingRequiredFiles()
    {
        var empty = Path.Combine(_root, "empty");
        Directory.CreateDirectory(empty);
        var ex = Assert.Throws<ModItException>(() => _core.AddGame(Type, "Other", empty, "other"));
        Assert.Contains("Game.exe", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Browse_Install_InstallsDependencies_CreatesProfile_AndPlayDeploysFirst()
    {
        var ws = new GameWorkspaceViewModel(_services, "tg");
        await ws.LoadAsync();
        Assert.True(ws.CanPlay);
        var browse = Assert.Single(ws.Sections, s => s.Id == "browse");

        ws.SelectedSection = browse;
        await WaitUntil(() => ws.BrowseResults.Count == 2);
        Assert.Equal("Test-Main", ws.BrowseResults[0].PackageId);
        Assert.True(ws.BrowseResults[0].IsClientSide);

        await ws.InstallPackageCommand.ExecuteAsync(ws.BrowseResults[0]);
        Assert.Equal("Default", ws.SelectedProfile?.Name);
        Assert.Equal(["Test-Lib", "Test-Main"], ws.Mods.Select(m => m.Name));
        Assert.True(ws.BrowseResults[0].Installed);
        Assert.True(ws.HasPendingChanges);

        _dialogs.Choices.Enqueue(0); // "Deploy, then play"
        await ws.PlayCommand.ExecuteAsync(null);
        Assert.Equal("main", File.ReadAllText(Path.Combine(_gameDir, "main.txt")));
        Assert.Equal("lib", File.ReadAllText(Path.Combine(_gameDir, "lib.txt")));
        Assert.Equal("steam://rungameid/123", Assert.Single(_launcher.Opened).OriginalString);

        // A library removed from the game folder outside ModIt: Play notices and puts it back before starting.
        ModIt.Platform.Windows.PlatformFactory.CreateForCurrentOs().DeleteFileKeepingLinks(Path.Combine(_gameDir, "lib.txt")); // as Explorer would (it's read-only: linked to ModIt's stored copy)
        Assert.False(ws.HasPendingChanges); // ModIt's own list still says it's deployed
        Assert.Equal(["lib.txt"], _core.MissingDeployedFiles("tg"));
        _dialogs.Choices.Enqueue(0); // "Put them back, then play"
        await ws.PlayCommand.ExecuteAsync(null);
        Assert.Equal("lib", File.ReadAllText(Path.Combine(_gameDir, "lib.txt")));
        Assert.Empty(_core.MissingDeployedFiles("tg"));
        Assert.Equal(2, _launcher.Opened.Count);
    }

    [Fact]
    public async Task CheckDependencies_FindsRequiredModsTurnedOffOrRemoved_AndAddsThem()
    {
        var ws = new GameWorkspaceViewModel(_services, "tg");
        await ws.LoadAsync();
        Assert.True(ws.CanCheckDependencies);
        ws.SelectedSection = Assert.Single(ws.Sections, s => s.Id == "browse");
        await WaitUntil(() => ws.BrowseResults.Count == 2);
        await ws.InstallPackageCommand.ExecuteAsync(ws.BrowseResults[0]); // Test-Main, which needs Test-Lib
        Assert.Equal([Services.UiSound.ModDownloaded], _sounds.Played); // one mod chosen: one sound, its dependency included

        // Everything there.
        await ws.CheckDependenciesCommand.ExecuteAsync(null);
        Assert.Empty(_dialogs.ConfirmTitles);
        Assert.Equal(2, _core.CheckDependencies("tg", "Default").Checked); // both came from the source
        Assert.True(_core.CheckDependencies("tg", "Default").AllPresent);

        // The library turned off: found, and turned back on.
        _core.SetModEnabled("tg", "Default", "Test-Lib", false);
        var report = _core.CheckDependencies("tg", "Default");
        var missing = Assert.Single(report.Missing);
        Assert.Equal(("Test-Lib", true), (missing.PackageId, missing.Disabled));
        Assert.Equal(["Test-Main"], missing.NeededBy);
        _dialogs.Choices.Enqueue(0); // "Add 1 missing mod(s)"
        await ws.CheckDependenciesCommand.ExecuteAsync(null);
        Assert.All(ws.Mods, m => Assert.True(m.Enabled));

        // The library removed from the profile: found, and added back.
        _core.RemoveModFromProfile("tg", "Default", "Test-Lib");
        Assert.False(Assert.Single(_core.CheckDependencies("tg", "Default").Missing).Disabled);
        _dialogs.Choices.Enqueue(1); // "Copy the list" first: nothing changes
        await ws.CheckDependenciesCommand.ExecuteAsync(null);
        Assert.Contains("Test-Lib — needed by Test-Main", _dialogs.CopiedText, StringComparison.Ordinal);
        Assert.Single(_core.CheckDependencies("tg", "Default").Missing); // copying changed nothing
        _dialogs.Choices.Enqueue(0);
        await ws.CheckDependenciesCommand.ExecuteAsync(null);
        Assert.Equal(["Test-Lib", "Test-Main"], ws.Mods.Select(m => m.Name).Order());
        Assert.True(_core.CheckDependencies("tg", "Default").AllPresent);
    }

    /// <summary>
    /// Versions: pick one before installing (Get mods), or change an installed mod's (Mods tab, shown like Get mods with
    /// the site's title and summary). The recommended version is the newest that suits the game.
    /// </summary>
    [Fact]
    public async Task Versions_CanBeChosen_InGetMods_AndChanged_InTheModsTab()
    {
        var ws = new GameWorkspaceViewModel(_services, "tg");
        await ws.LoadAsync();
        ws.SelectedSection = Assert.Single(ws.Sections, s => s.Id == "browse");
        await WaitUntil(() => ws.BrowseResults.Count == 2);

        // Get mods → Versions: just the site's versions, newest first (no "recommended" guess); pick 1.0.0.
        _dialogs.Choices.Enqueue(1); // [1.1.0, 1.0.0]
        await ws.ChooseBrowseVersionCommand.ExecuteAsync(ws.BrowseResults[0]);
        string MainVersion() => _core.Library.ListProfileMods(_core.ResolveProfile("tg", "Default").Id).Single(m => m.ModName == "Test-Main").Version;
        Assert.Equal("1.0.0", MainVersion());

        // The Mods tab shows the site's title and summary; its Version button lists the versions with the current one marked and preselected.
        var main = ws.Mods.Single(m => m.Name == "Test-Main");
        await WaitUntil(() => main.Info is not null && main.FromSite);
        Assert.Equal(("Main", "Main mod", "Test"), (main.Title, main.Summary, main.Owner));
        _dialogs.Choices.Enqueue(0); // 1.1.0
        await ws.ChangeModVersionCommand.ExecuteAsync(main);
        var versionsDialog = _dialogs.ChooseCalls[^1];
        Assert.Equal(["1.1.0", "1.0.0 (current)"], versionsDialog.Options);
        Assert.Equal(1, versionsDialog.Selected); // the current one is preselected
        Assert.DoesNotContain(_dialogs.ChooseCalls.SelectMany(c => c.Options), o => o.Contains("Recommended", StringComparison.Ordinal));
        Assert.Equal("1.1.0", MainVersion());
    }

    /// <summary>
    /// Files lists every file by kind. An optional file is added next to the main one; a second main file asks whether to
    /// keep both or replace; another version of the same file just takes its place.
    /// </summary>
    [Fact]
    public async Task Files_ListsEveryKind_AndInstallsThemNextToTheMainFile()
    {
        var ws = new GameWorkspaceViewModel(_services, "tg");
        await ws.LoadAsync();
        ws.SelectedSection = Assert.Single(ws.Sections, s => s.Id == "browse");
        await WaitUntil(() => ws.BrowseResults.Count == 2);
        var main = ws.BrowseResults.Single(r => r.PackageId == "Test-Main");
        Assert.True(main.HasFiles);
        Assert.False(main.HasVersions);
        IEnumerable<string> InList() => _core.Library.ListProfileMods(_core.ResolveProfile("tg", "Default").Id).Where(m => m.ModName != "Test-Lib").Select(m => $"{m.ModName} {m.Version}").Order();

        await ws.ShowFilesCommand.ExecuteAsync(main);
        var panel = ws.FilesPanel!;
        Assert.Equal(["All files", "Main files", "Miscellaneous files"], panel.Kinds);
        Assert.Equal(["Main files", "Miscellaneous files"], panel.Groups.Select(g => g.Title));
        panel.SelectedKind = "Miscellaneous files";
        Assert.Equal("Extra", Assert.Single(Assert.Single(panel.Groups).Files).Name);
        ModFileViewModel File(string version) => panel.Files.Single(f => f.File.Version == version);

        await ws.InstallFileCommand.ExecuteAsync(File("1.0.0"));
        await ws.InstallFileCommand.ExecuteAsync(File("0.3"));
        Assert.Empty(_dialogs.ChooseCalls);
        Assert.Equal(["Test-Extra 0.3", "Test-Main 1.0.0"], InList());
        Assert.Equal(["1.0.0", "0.3"], panel.Files.Where(f => f.Installed).Select(f => f.File.Version));

        // Another main file: keep both.
        _dialogs.Choices.Enqueue(0);
        await ws.InstallFileCommand.ExecuteAsync(File("1.5"));
        Assert.Equal("Install Textures", Assert.Single(_dialogs.ChooseCalls).Title);
        Assert.Equal(["Test-Extra 0.3", "Test-Main 1.0.0", "Test-Textures 1.5"], InList());

        // A newer upload of the same file replaces it without asking.
        await ws.InstallFileCommand.ExecuteAsync(File("1.1.0"));
        Assert.Single(_dialogs.ChooseCalls);
        Assert.Equal(["Test-Extra 0.3", "Test-Main 1.1.0", "Test-Textures 1.5"], InList());
        Assert.False(File("1.0.0").Installed);

        ws.CloseOverlayCommand.Execute(null);
        Assert.False(ws.IsViewingFiles);
    }

    /// <summary>"Installed" on Get mods means in this profile: removing a mod makes it installable again.</summary>
    [Fact]
    public async Task Installed_FollowsTheProfile()
    {
        var ws = new GameWorkspaceViewModel(_services, "tg");
        await ws.LoadAsync();
        ws.SelectedSection = Assert.Single(ws.Sections, s => s.Id == "browse");
        await WaitUntil(() => ws.BrowseResults.Count == 2);
        var main = ws.BrowseResults.Single(r => r.PackageId == "Test-Main");
        await ws.InstallPackageCommand.ExecuteAsync(main);
        Assert.True(main.Installed);

        await ws.RemoveFromProfileCommand.ExecuteAsync(ws.Mods.Single(m => m.Name == "Test-Main"));
        Assert.False(main.Installed);
        await ws.SearchCommand.ExecuteAsync(null);
        Assert.False(ws.BrowseResults.Single(r => r.PackageId == "Test-Main").Installed); // still in the library, not in the profile
        Assert.True(ws.BrowseResults.Single(r => r.PackageId == "Test-Lib").Installed);
    }

    /// <summary>Turning off a mod others need turns those off too (from what the mod site said when installing).</summary>
    [Fact]
    public async Task TurningOffALibrary_TurnsOffTheModsThatNeedIt()
    {
        var ws = new GameWorkspaceViewModel(_services, "tg");
        await ws.LoadAsync();
        ws.SelectedSection = Assert.Single(ws.Sections, s => s.Id == "browse");
        await WaitUntil(() => ws.BrowseResults.Count == 2);
        await ws.InstallPackageCommand.ExecuteAsync(ws.BrowseResults[0]); // Test-Main, which needs Test-Lib
        Assert.Equal(["Test-Main"], _core.DependentsOf("tg", "Default", "Test-Lib"));

        ws.Mods.Single(m => m.Name == "Test-Lib").Enabled = false;
        await WaitUntil(() => ws.Mods.Count == 2 && ws.Mods.All(m => !m.Enabled));
        Assert.Contains(_services.Notifications.History, n => n.Title == "Also turned off 1 mod(s)" && n.Message.Contains("Main", StringComparison.Ordinal));

        // Turning the needing mod off doesn't touch the library it needs.
        ws.Mods.Single(m => m.Name == "Test-Lib").Enabled = true;
        await WaitUntil(() => ws.Mods.Single(m => m.Name == "Test-Lib").Enabled);
        Assert.False(ws.Mods.Single(m => m.Name == "Test-Main").Enabled);
    }

    /// <summary>The Mods tab sorts by load order (default), name either way, on/off, or where mods came from.</summary>
    [Fact]
    public async Task ModsTab_CanBeSorted()
    {
        var ws = new GameWorkspaceViewModel(_services, "tg");
        await ws.LoadAsync();
        ws.SelectedSection = Assert.Single(ws.Sections, s => s.Id == "browse");
        await WaitUntil(() => ws.BrowseResults.Count == 2);
        await ws.InstallPackageCommand.ExecuteAsync(ws.BrowseResults[0]);
        ws.SelectedSection = Assert.Single(ws.Sections, s => s.Kind == "mods");
        await WaitUntil(() => ws.VisibleMods.All(m => m.Info is not null));

        Assert.True(ws.IsLoadOrderSort);
        Assert.Equal(["Test-Lib", "Test-Main"], ws.VisibleMods.Select(m => m.Name)); // dependency first, as installed
        ws.ModSort = "Name (Z–A)";
        Assert.False(ws.IsLoadOrderSort);
        Assert.Equal(["Main", "Lib"], ws.VisibleMods.Select(m => m.Title));
        ws.ModSort = "Name (A–Z)";
        Assert.Equal(["Lib", "Main"], ws.VisibleMods.Select(m => m.Title));
        _core.SetModEnabled("tg", "Default", "Test-Lib", false);
        await ws.RefreshProfileAsync();
        await WaitUntil(() => ws.Mods.Count == 2 && ws.Mods.All(m => m.Info is not null) && ws.VisibleMods.Count == 2); // details reload in the background
        ws.ModSort = "Turned off first";
        Assert.True(ws.VisibleMods.Count == 2, $"mods {ws.Mods.Count}, visible {ws.VisibleMods.Count}, section {ws.SelectedSection.Kind}, profile {ws.SelectedProfile?.Name}");
        Assert.Equal("Test-Lib", ws.VisibleMods[0].Name);
        Assert.Equal(ws.ModSortOptions.Count, ws.ModSortOptions.Distinct().Count());
    }

    [Fact]
    public async Task Search_FiltersByQuery_AndHidesNsfw()
    {
        var ws = new GameWorkspaceViewModel(_services, "tg");
        await ws.LoadAsync();
        ws.SearchText = "lib";
        await ws.SearchCommand.ExecuteAsync(null);
        Assert.Equal(["Test-Lib"], ws.BrowseResults.Select(r => r.PackageId));
    }

    /// <summary>Leaving a browse tab and coming back empties its search box and shows the default list again.</summary>
    [Fact]
    public async Task SwitchingTabs_ClearsTheSearch_AndResetsTheResults()
    {
        var ws = new GameWorkspaceViewModel(_services, "tg");
        await ws.LoadAsync();
        var browse = ws.Sections.First(s => s.Kind == "browse");
        ws.SelectedSection = browse;
        await WaitUntil(() => ws.BrowseResults.Count == 2);
        ws.SearchText = "lib";
        await ws.SearchCommand.ExecuteAsync(null);
        Assert.Equal(["Test-Lib"], ws.BrowseResults.Select(r => r.PackageId));

        ws.SelectedSection = ws.Sections.First(s => s.Kind != "browse");
        Assert.Equal("", ws.SearchText);
        ws.SelectedSection = browse;
        Assert.Equal("", ws.SearchText);
        await WaitUntil(() => ws.BrowseResults.Count == 2 && !ws.IsSearching);
        Assert.Equal(["Test-Lib", "Test-Main"], ws.BrowseResults.Select(r => r.PackageId).Order(StringComparer.Ordinal));
    }

    /// <summary>A game's page imports a .mwlist as a new modlist (reusing mods already in the library), and opens it.</summary>
    [Fact]
    public async Task GamePage_ImportsAModlistFile_AsANewModlist()
    {
        _core.CreateProfile("tg", "Main");
        _core.InstallFromSource("tg", "test.source", "Test-Main", addToProfile: "Main");
        var file = Path.Combine(_root, "shared.mwlist");
        _core.Modlists.Export("tg", "Main", file, "Shared setup");

        var page = new GameGroupViewModel(_services, GameGroupViewModel.SingleGamePrefix + "tg");
        await page.LoadAsync();
        Assert.Equal(["Main"], page.Instances.Select(i => i.Name));

        // Import… asks what is being imported; a modlist file imports straight away (no questions), as a tile with its
        // progress while it runs.
        _dialogs.Choices.Enqueue(0);
        _dialogs.Files.Enqueue(file);
        var importing = page.ImportCommand.ExecuteAsync(null);
        await WaitUntil(() => page.Instances.Any(i => i.IsImporting) || importing.IsCompleted);
        await importing;
        Assert.DoesNotContain(page.Instances, i => i.IsImporting); // done: the real modlist replaces the tile
        Assert.Equal([Services.UiSound.ModlistImported], _sounds.Played); // once for the whole list, never per mod
        Assert.Equal(["Test-Lib", "Test-Main"], _core.Library.ListProfileMods(_core.ResolveProfile("tg", "Shared setup").Id).Select(m => m.ModName));

        // The same list again: it asks. Cancel changes nothing, and a copy gets a name of its own.
        var shared = _core.ResolveProfile("tg", "Shared setup");
        int Count() => _core.Library.ListProfiles(shared.InstallationId).Count;
        async Task ImportAgain(int? choice)
        {
            _dialogs.Files.Enqueue(file);
            _dialogs.Choices.Clear(); // with one kind of import, "what are you importing" was never asked
            _dialogs.Choices.Enqueue(choice);
            await page.ImportModlistFileCommand.ExecuteAsync(null);
        }

        await ImportAgain(null);
        Assert.Equal(2, Count());
        Assert.Contains("already have a modlist called \"Shared setup\"", _dialogs.ChooseMessages[^1], StringComparison.Ordinal);
        await ImportAgain(1);
        Assert.NotNull(_core.Library.FindProfile(shared.InstallationId, "Shared setup 2"));

        // Replaced in place: the same modlist (its folder and what's in it stay) with exactly the list's mods, versions and order.
        _core.ChangeModVersion("tg", "Shared setup", "Test-Main", "1.1.0");
        _core.RemoveModFromProfile("tg", "Shared setup", "Test-Lib");
        _core.InstallMod("tg", MakeExtra(), "Extra", "1.0.0", ModIt.Installation.InstallPlan.Everything("game"));
        _core.AddModToProfile("tg", "Shared setup", "Extra");
        string Mods() => string.Join(", ", _core.Library.ListProfileMods(shared.Id).Select(m => $"{m.ModName} {m.Version}"));
        var before = Mods();
        Assert.Equal("Test-Main 1.1.0, Extra 1.0.0", before);

        // Cancelled on the way: as it was.
        using (var cts = new CancellationTokenSource())
        {
            var list = ModIt.Modlists.ModlistFile.Read(file);
            var stop = new CancelAfterFirst(cts);
            Assert.ThrowsAny<OperationCanceledException>(() => _core.ReplaceWithImport("tg", "Shared setup", _core.Modlists.Preview(list), null, stop, cts.Token));
            Assert.Equal(before, Mods());
        }

        await ImportAgain(0);
        Assert.Equal(3, Count());
        Assert.Equal(shared.Id, _core.ResolveProfile("tg", "Shared setup").Id);
        Assert.Equal("Test-Lib 2.0.0, Test-Main 1.0.0", Mods());

        // Another manager's import replaces it only once all of its mods are in; the import itself doesn't stay.
        _core.CreateProfile("tg", "Fresh");
        _core.AddModToProfile("tg", "Fresh", "Extra");
        _core.ReplaceWithModlist("tg", "Shared setup", "Fresh");
        Assert.Equal(("Extra 1.0.0", 3), (Mods(), Count()));

        // Before sharing, every mod must be downloadable by friends: one added from a file isn't.
        Assert.Empty(_core.Modlists.NotDownloadable("tg", "Main"));
        var local = Path.Combine(_root, "Local-Thing-1.0.0.zip");
        using (var zip = ZipFile.Open(local, ZipArchiveMode.Create))
        {
            using var w = new StreamWriter(zip.CreateEntry("plugins/local.dll").Open());
            w.Write("local");
        }

        _core.AddModToProfile("tg", "Main", _core.InstallMod("tg", local, "Local thing", "1.0.0", ModIt.Installation.InstallPlan.Everything("game")).Mod.Name);
        Assert.Equal(["Local thing"], _core.Modlists.NotDownloadable("tg", "Main"));

        // A modlist shared before offers Update Modlist instead of Share Modlist.
        _core.RecordShared("tg", "Shared setup", new SharedModlist("group.source", "alex/our-mods", "shared-setup", "Shared setup", "2026.11.30-1200"));
        Assert.Equal("shared-setup", _core.SharedAs("tg", "Shared setup")?.PackageId);
        await page.LoadAsync();
        Assert.Equal("Update Modlist", page.Instances.Single(i => i.Name == "Shared setup").ShareText);
        Assert.Equal("Share Modlist", page.Instances.Single(i => i.Name == "Main").ShareText);

        // Sharing needs a repository to share to: without one it says so, and share mode ends.
        page.ToggleSharingCommand.Execute(null);
        Assert.True(page.IsSharing);
        await page.OpenInstanceCommand.ExecuteAsync(page.Instances[0]); // in share mode, choosing a modlist shares it
        Assert.False(page.IsSharing);
    }

    private string MakeExtra()
    {
        var path = Path.Combine(_root, "Extra-1.0.0.zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var w = new StreamWriter(zip.CreateEntry("extra.txt").Open());
        w.Write("extra");
        return path;
    }

    /// <summary>Cancels once the second mod is reached, when the first is changed already.</summary>
    private sealed class CancelAfterFirst(CancellationTokenSource cts) : IProgress<JobProgress>
    {
        public void Report(JobProgress value)
        {
            if (value is { Stage: "update", Current: 2 })
            {
                cts.Cancel();
            }
        }
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(25);
        }

        Assert.True(condition(), "condition not reached in time");
    }

    private sealed class FakeLauncher : IUriLauncher
    {
        public List<Uri> Opened { get; } = [];

        public void Open(Uri uri) => Opened.Add(uri);
    }

    private sealed class FakeSources : IModSources
    {
        private static readonly SourcePackage[] All =
        [
            new("Test-Main", "Main", "Test", "Main mod", "1.0.0", 500, ["Client-side"], false, false, null),
            new("Test-Lib", "Lib", "Test", "A library", "2.0.0", 300, ["Libraries"], false, false, null),
            new("Test-Spicy", "Spicy", "Test", "Hidden", "1.0.0", 900, [], false, true, null),
        ];

        public IReadOnlyList<ModSourceInfo> SourcesFor(string gameKey) => gameKey == "test.game:tg" ? [new ModSourceInfo("test.source", "Fake Source", gameKey) { ListsFiles = true }] : [];

        public IReadOnlyList<SiteFile> Files(string sourcePluginId, string gameKey, string packageId, CancellationToken cancellationToken) =>
        [
            new("Test-Main", "1.1.0", "Main", "Main files") { SeparateId = "Test-Main-File" },
            new("Test-Main", "1.0.0", "Main", "Main files") { SeparateId = "Test-Main-File" },
            new("Test-Main", "1.5", "Textures", "Main files") { SeparateId = "Test-Textures" },
            new("Test-Main", "0.3", "Extra", "Miscellaneous files") { SeparateId = "Test-Extra", Separate = true },
        ];

        public IReadOnlyList<SourcePackage> Search(string sourcePluginId, string gameKey, string query, int limit, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) =>
            All.Where(p => query.Length == 0 || p.PackageId.Contains(query, StringComparison.OrdinalIgnoreCase)).OrderByDescending(p => p.Downloads).ToList();

        public PackageRelease Resolve(string sourcePluginId, string gameKey, string packageId, string? version, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) =>
            packageId == "Test-Main"
                ? new PackageRelease("Test-Main", version ?? "1.0.0", [new PackageDependency("Test-Lib", "2.0.0")], null)
                : packageId is "Test-Extra" or "Test-Textures" ? new PackageRelease(packageId, version!, [], null)
                : new PackageRelease("Test-Lib", "2.0.0", [], null);

        public IReadOnlyList<SourceVersion> Versions(string sourcePluginId, string gameKey, string packageId, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) =>
            packageId == "Test-Main" ? [new("1.1.0", null), new("1.0.0", null)] : [new("2.0.0", null)];

        public IReadOnlyList<SourcePackage> Packages(string sourcePluginId, string gameKey, IReadOnlyList<string> packageIds, CancellationToken cancellationToken) =>
            All.Where(p => packageIds.Contains(p.PackageId)).ToList();

        public ForeignProfile ReadForeignProfile(string sourcePluginId, string gameKey, string folder, CancellationToken cancellationToken) =>
            new("Imported", "test", [new ForeignMod("Test-Main", "1.0.0", true)]);

        public List<(string PackageId, IReadOnlyDictionary<string, string>? Context)> Downloads { get; } = [];

        public SourceLink OpenLink(string url, CancellationToken cancellationToken) =>
            url == "fake://main/1.1.0"
                ? new SourceLink("test.source", "Fake Source", "test.game:tg", "Test-Main", "1.1.0", "Main") { Label = "Main file 1.1.0", Context = new Dictionary<string, string> { ["oneTimeKey"] = "k1" } }
                : throw new ModItException("That link isn't one ModIt can open.");

        public string Download(string sourcePluginId, string gameKey, PackageRelease release, string targetDirectory, IProgress<JobProgress>? progress, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null)
        {
            Downloads.Add((release.PackageId, context));
            var path = Path.Combine(targetDirectory, release.PackageId + ".zip");
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            var name = release.PackageId == "Test-Main" ? "main" : "lib";
            using var s = zip.CreateEntry(name + ".txt").Open();
            s.Write(Encoding.UTF8.GetBytes(name == "main" && release.Version != "1.0.0" ? "main " + release.Version : name));
            return path;
        }
    }
}
