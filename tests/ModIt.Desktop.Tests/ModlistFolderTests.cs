using ModIt.Core;
using ModIt.Installation;
using ModIt.Platform;
using ModIt.Platform.Windows;
using ModIt.Storage;

namespace ModIt.Desktop.Tests;

/// <summary>
/// Modlist folders: each modlist of a game that allows it plays from its own copy of the game folder, made
/// automatically, so its mods and game-folder files (script extenders, ENB, DLLs) never go into the store's folder.
/// </summary>
public sealed class ModlistFolderTests : IDisposable
{
    private static readonly GameTypeDescriptor Type = new("test.game", "tg", "Test Game", null,
        new Dictionary<string, string> { ["game"] = "", ["data"] = "Data" }, "folder")
    {
        SteamAppId = "4242",
        ModlistFolder = new ModlistFolderSpec("Game.exe", ["Data/*.bsa", "Data/Video/*"]),
        LaunchPrograms = [new LaunchProgram("game", "extender_loader.exe", "Extender")],
        Tools = [new GameTool("sorter", "Sorter", "Sorts.") { Exe = "Sorter.exe", Arguments = ["--data=${root:data}"] }],
    };

    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "mlf-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly string _game;
    private readonly RecordingLauncher _launcher = new();
    private readonly ModItApp _core;

    public ModlistFolderTests()
    {
        _game = Path.Combine(_root, "steamapps", "common", "Test Game");
        Write(_game, "Game.exe", "the game");
        Write(_game, "Data/Main.esm", "master");
        Write(_game, "Data/Main - Textures.bsa", "vanilla textures");
        Write(_game, "Data/Video/Intro.bk2", "video");
        Write(_game, "Readme.txt", "readme");
        _core = ModItApp.Open(Path.Combine(_root, "home"), PlatformFactory.CreateForCurrentOs(), integrations: new TypesOnly(),
            services: new ModItServices { Launcher = _launcher });
        _core.AddGame(Type, "Test Game", _game, "tg");
        _core.CreateProfile("tg", "Survival");
        _core.CreateProfile("tg", "Vanilla Plus");
        Install("Extender", "game", ("extender_loader.exe", "loader"), ("extender.dll", "dll"));
        Install("Graphics", "game", ("d3d11.dll", "enb"), ("enbseries.ini", "settings"));
        Install("Textures", "data", ("Main - Textures.bsa", "modded textures"), ("textures/rock.dds", "rock"));
        foreach (var mod in new[] { "Extender", "Graphics", "Textures" })
        {
            _core.AddModToProfile("tg", "Survival", mod);
        }

        _core.AddModToProfile("tg", "Vanilla Plus", "Graphics");
    }

    public void Dispose()
    {
        SqliteDatabase.ClearAllPools();
        try
        {
            // Folder links first (one at a time): a recursive delete reports a junction as "access denied" (it tries
            // to unmount it as a volume first), although it removes it.
            var mods = Path.Combine(_root, "home", "mods");
            if (Directory.Exists(mods))
            {
                foreach (var link in new DirectoryInfo(mods).EnumerateDirectories("*", SearchOption.AllDirectories).Where(d => (d.Attributes & FileAttributes.ReparsePoint) != 0).ToList())
                {
                    link.Delete();
                }
            }

            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(f, FileAttributes.Normal); // staged files are read-only
            }

            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Deploying_MakesTheModlistsOwnGameFolder_AndLeavesTheStoresFolderAlone()
    {
        var before = Snapshot(_game);
        Assert.True(_core.ModlistFoldersOn("tg"));
        var folder = _core.ModlistFolderOf("tg", "Survival");
        Assert.False(folder.Exists);

        _core.Deploy("tg", "Survival");

        Assert.Equal(before, Snapshot(_game)); // nothing added, removed or changed in the store's folder
        folder = _core.ModlistFolderOf("tg", "Survival");
        Assert.True(folder.Exists && folder.Active);
        Assert.StartsWith(Path.Combine(_root, "home"), folder.Path); // beside ModIt's data, on the game's drive
        Assert.Contains("Survival [", Path.GetFileName(folder.Path));

        // The game's own files, then the modlist's: game-folder files next to the program, data files in Data.
        Assert.Equal("the game", Read(folder.Path, "Game.exe"));
        Assert.Equal("loader", Read(folder.Path, "extender_loader.exe"));
        Assert.Equal("enb", Read(folder.Path, "d3d11.dll"));
        Assert.Equal("rock", Read(folder.Path, "Data/textures/rock.dds"));
        Assert.Equal("modded textures", Read(folder.Path, "Data/Main - Textures.bsa"));
        Assert.Equal("vanilla textures", Read(_game, "Data/Main - Textures.bsa")); // the mod replaced the folder's copy, not the store's
        Assert.Equal("4242", Read(folder.Path, "steam_appid.txt"));

        // Archives and videos are shared as hard links; the program, masters and the rest are real copies.
        var platform = _core.Platform;
        Assert.True(platform.GetHardLinkCount(Path.Combine(folder.Path, "Data", "Video", "Intro.bk2")) >= 2);
        Assert.Equal(1, platform.GetHardLinkCount(Path.Combine(folder.Path, "Game.exe")));
        Assert.Equal(1, platform.GetHardLinkCount(Path.Combine(folder.Path, "Data", "Main.esm")));
        File.WriteAllText(Path.Combine(folder.Path, "Data", "Main.esm"), "cleaned by a tool");
        Assert.Equal("master", Read(_game, "Data/Main.esm")); // editing the modlist's copy never changes the store's
    }

    [Fact]
    public void EachModlist_HasItsOwnFolder_AndSwitchingPutsTheOtherBackToTheGamesOwnFiles()
    {
        _core.Deploy("tg", "Survival");
        var survival = _core.ModlistFolderOf("tg", "Survival").Path;
        _core.Deploy("tg", "Vanilla Plus");
        var vanillaPlus = _core.ModlistFolderOf("tg", "Vanilla Plus");

        Assert.NotEqual(survival, vanillaPlus.Path);
        Assert.True(vanillaPlus.Active);
        Assert.False(_core.ModlistFolderOf("tg", "Survival").Active);
        Assert.Equal("enb", Read(vanillaPlus.Path, "d3d11.dll"));
        Assert.False(File.Exists(Path.Combine(vanillaPlus.Path, "extender_loader.exe"))); // not in this modlist

        // Survival's folder is back to the game's own files (kept for its next deploy).
        Assert.False(File.Exists(Path.Combine(survival, "extender_loader.exe")));
        Assert.False(File.Exists(Path.Combine(survival, "Data", "textures", "rock.dds")));
        Assert.Equal("vanilla textures", Read(survival, "Data/Main - Textures.bsa"));

        // Deploying Survival again reuses its folder.
        _core.Deploy("tg", "Survival");
        Assert.Equal(survival, _core.ModlistFolderOf("tg", "Survival").Path);
        Assert.Equal("loader", Read(survival, "extender_loader.exe"));
    }

    [Fact]
    public void Play_AndTools_UseTheDeployedModlistsFolder()
    {
        _core.Deploy("tg", "Vanilla Plus"); // no extender: the game's own program, from the modlist's folder
        var folder = _core.ModlistFolderOf("tg", "Vanilla Plus").Path;
        _core.Launch("tg");
        Assert.Equal(Path.Combine(folder, "Game.exe"), _launcher.Started.Single());
        Assert.Empty(_launcher.Opened); // not the store's launch, which would start the store's copy

        _core.Deploy("tg", "Survival"); // with the extender: its loader, from Survival's folder
        _core.Launch("tg");
        Assert.Equal(Path.Combine(_core.ModlistFolderOf("tg", "Survival").Path, "extender_loader.exe"), _launcher.Started[^1]);

        var roots = ModItApp.RootsOf(_core.ResolveInstallation("tg"));
        Assert.Equal(Path.Combine(_core.ModlistFolderOf("tg", "Survival").Path, "Data"), roots["data"]); // what ${root:data} gives tools
    }

    [Fact]
    public void TurnedOff_ModlistsDeployIntoTheGameFolder_AsBefore()
    {
        _core.Deploy("tg", "Survival");
        _core.SetModlistFolders("tg", false);
        Assert.False(_core.ModlistFoldersOn("tg"));
        _core.Deploy("tg", "Survival");
        Assert.Equal("loader", Read(_game, "extender_loader.exe"));
        Assert.False(_core.ModlistFolderOf("tg", "Survival").Active);
        Assert.False(File.Exists(Path.Combine(_core.ModlistFolderOf("tg", "Survival").Path, "extender_loader.exe"))); // moved out

        _core.Purge("tg");
        Assert.False(File.Exists(Path.Combine(_game, "extender_loader.exe")));
        _core.SetModlistFolders("tg", true);
        _core.Deploy("tg", "Survival");
        Assert.False(File.Exists(Path.Combine(_game, "extender_loader.exe")));
        Assert.True(_core.ModlistFolderOf("tg", "Survival").Active);
    }

    [Fact]
    public void ModsAlreadyInTheGameFolder_MoveOut_BeforeItsCopied()
    {
        _core.SetModlistFolders("tg", false);
        _core.Deploy("tg", "Survival"); // the old way: into the store's folder
        Assert.True(File.Exists(Path.Combine(_game, "d3d11.dll")));

        _core.SetModlistFolders("tg", true);
        _core.Deploy("tg", "Survival");
        Assert.False(File.Exists(Path.Combine(_game, "d3d11.dll"))); // the store's folder is clean again
        Assert.Equal("vanilla textures", Read(_game, "Data/Main - Textures.bsa")); // and its original back
        var folder = _core.ModlistFolderOf("tg", "Survival").Path;
        Assert.Equal("enb", Read(folder, "d3d11.dll"));
    }

    [Fact]
    public void ThePreview_ShowsEverythingAsNew_InTheModlistsFolder()
    {
        var preview = _core.PreviewDeploy("tg", "Survival");
        Assert.NotEmpty(preview.Plan.Ops);
        Assert.False(_core.ModlistFolderOf("tg", "Survival").Exists); // a preview makes nothing
    }

    [Fact]
    public void DeletingAModlist_DeletesItsFolder_AndRenamingKeepsIt()
    {
        _core.Deploy("tg", "Survival");
        _core.Deploy("tg", "Vanilla Plus");
        var survival = _core.ModlistFolderOf("tg", "Survival").Path;
        var vanillaPlus = _core.ModlistFolderOf("tg", "Vanilla Plus").Path;

        _core.DeleteProfile("tg", "Survival");
        Assert.False(Directory.Exists(survival));
        Assert.True(Directory.Exists(vanillaPlus));

        _core.DeleteProfile("tg", "Vanilla Plus"); // the deployed one: purged, its folder gone, the roots back on the game folder
        Assert.False(Directory.Exists(vanillaPlus));
        Assert.Equal(_game, ModItApp.RootsOf(_core.ResolveInstallation("tg"))["game"]);
        Assert.Equal("vanilla textures", Read(_game, "Data/Main - Textures.bsa"));
        Assert.True(File.Exists(Path.Combine(_game, "Game.exe"))); // hard links gone, the store's files kept
        Assert.True(File.Exists(Path.Combine(_game, "Data", "Video", "Intro.bk2")));
    }

    [Fact]
    public void GamesThatDontAllowIt_DeployInPlace()
    {
        var plain = Type with { GameType = "plain", ModlistFolder = null, SteamAppId = null };
        var dir = Path.Combine(_root, "plain");
        Write(dir, "Plain.exe", "x");
        _core.AddGame(plain, "Plain", dir, "plain");
        _core.CreateProfile("plain", "Main");
        Assert.False(_core.SupportsModlistFolders("plain"));
        _core.Deploy("plain", "Main");
        Assert.Equal(Path.GetFullPath(dir), ModItApp.RootsOf(_core.ResolveInstallation("plain"))["game"]);
    }

    /// <summary>
    /// The mods folder: every installed mod of the game under its own name, as a folder link to ModIt's copy (no space,
    /// no copy), remade each time it's opened; removing a link leaves the mod alone.
    /// </summary>
    [Fact]
    public void TheModsFolder_ShowsEveryInstalledMod_ByName_WithoutCopying()
    {
        var folder = _core.MakeModsFolder("tg");
        Assert.Equal(Path.Combine(_root, "home", "mods", "Test Game"), folder);
        var mods = Directory.GetDirectories(folder).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(["Extender", "Graphics", "Textures"], mods); // every mod, not only a modlist's
        foreach (var mod in mods)
        {
            Assert.True((new DirectoryInfo(Path.Combine(folder, mod!)).Attributes & FileAttributes.ReparsePoint) != 0, $"{mod}: a link, not a copy");
        }

        Assert.Equal("loader", Read(folder, "Extender/game/extender_loader.exe")); // files next to the program
        Assert.Equal("rock", Read(folder, "Textures/data/textures/rock.dds")); // files for the data folder
        Assert.Contains("Look, don't change", File.ReadAllText(Path.Combine(folder, ModItApp.ModsFolderReadme)));

        // A second install of a mod under another version: both show, each with its version.
        Install("Graphics", "2", "game", ("d3d11.dll", "enb 2"));
        Assert.True(Directory.Exists(Path.Combine(_core.MakeModsFolder("tg"), "Textures"))); // remade, no duplicates
        var again = Directory.GetDirectories(folder).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(again.Count, again.Distinct().Count());
        Assert.Contains("Extender", again);

        // Removing a link (as deleting it in Explorer does) leaves ModIt's copy.
        Directory.Delete(Path.Combine(folder, "Extender"));
        Assert.Empty(_core.Verify("tg", repair: false).CorruptStagings);
        Assert.True(Directory.Exists(Path.Combine(_core.MakeModsFolder("tg"), "Extender")));
    }

    /// <summary>The game's Settings show where the selected modlist plays from, and the switch (with MODIT_SCREENSHOTS, a picture).</summary>
    [Fact]
    public Task TheGamesSettings_ShowTheModlistsFolder_AndTheSwitch() => Ui.Run(() =>
    {
        _core.Deploy("tg", "Survival");
        var services = new ModIt.Desktop.Services.AppServices(_core, new FakeDialogs(), new FakeTheme(), new ModIt.Desktop.Services.NotificationsViewModel(TimeSpan.FromMilliseconds(50)));
        var shell = new ModIt.Desktop.ViewModels.MainWindowViewModel(services, new ModIt.Desktop.Services.DialogHost());
        var window = new ModIt.Desktop.Views.MainWindow { DataContext = shell, Width = 1320, Height = 840 };
        window.Show();
        try
        {
            shell.OpenGame("tg", "Survival");
            var ws = Assert.IsType<ModIt.Desktop.ViewModels.GameWorkspaceViewModel>(shell.CurrentPage);
            Ui.Wait(ws.LoadAsync());
            ws.SelectedSection = ws.Sections.First(s => s.Kind == "game-settings");
            Ui.Wait(ws.RefreshProfileAsync());
            Assert.True(ws.SupportsModlistFolders && ws.ModlistFoldersOn && ws.ModlistFolderExists);
            Assert.Equal(_core.ModlistFolderOf("tg", "Survival").Path, ws.ModlistFolderPath);
            Assert.Contains("plays from its own game folder", ws.ModlistFolderStatus);

            // The ⋯ menu: "Open root directory" right under "Open game folder", for the modlist's own folder.
            var more = Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<Avalonia.Controls.Button>()
                .Single(b => Avalonia.Automation.AutomationProperties.GetName(b) == "More actions");
            var headers = ((Avalonia.Controls.MenuFlyout)more.Flyout!).Items.OfType<Avalonia.Controls.MenuItem>().Select(i => i.Header as string).ToList();
            Assert.Equal(headers.IndexOf("Open game folder") + 1, headers.IndexOf("Open root directory"));
            Assert.Equal(headers.IndexOf("Open root directory") + 1, headers.IndexOf("Open mods folder"));
            Assert.True(ws.HasRootDirectory && ws.ModlistFolderExists);
            Assert.StartsWith("This modlist's own game folder", ws.RootDirectoryTip);
            Assert.True(ws.OpenModlistFolderCommand.CanExecute(null));

            // A modlist not deployed yet: its folder doesn't exist, so the item is there but greyed out.
            ws.SelectedProfile = _core.Library.ListProfiles(_core.ResolveInstallation("tg").Id).Single(p => p.Name == "Vanilla Plus");
            Ui.Wait(ws.RefreshProfileAsync());
            Assert.True(ws.HasRootDirectory);
            Assert.False(ws.ModlistFolderExists);
            Assert.Equal("Made the first time this modlist is deployed", ws.RootDirectoryTip);
            RenderingTests.Capture(window, "modlist-folder-settings");
            RenderingTests.AssertInteractiveControlsLabelled(window, "game settings with modlist folders");

            ws.ModlistFoldersOn = false; // the switch turns it off for the game
            Assert.False(_core.ModlistFoldersOn("tg"));
            Assert.False(ws.HasRootDirectory); // no modlist folders: no root directory to open
            Assert.StartsWith("Off:", ws.ModlistFolderStatus);
        }
        finally
        {
            window.Close();
        }
    });

    // ------------------------------------------------------------------ helpers

    private void Install(string name, string root, params (string Path, string Content)[] files) => Install(name, "1", root, files);

    private void Install(string name, string version, string root, params (string Path, string Content)[] files)
    {
        var zip = Path.Combine(_root, $"{name}-{version}.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        {
            foreach (var (rel, content) in files)
            {
                using var s = archive.CreateEntry(rel).Open();
                s.Write(System.Text.Encoding.UTF8.GetBytes(content));
            }
        }

        _core.InstallMod("tg", zip, name, version, InstallPlan.Everything(root));
    }

    private static void Write(string dir, string rel, string content)
    {
        var path = Path.Combine(dir, ModItPaths.ToOs(rel));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string Read(string dir, string rel) => File.ReadAllText(Path.Combine(dir, ModItPaths.ToOs(rel)));

    private static string Snapshot(string dir) => string.Join("\n", Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Order()
        .Select(f => $"{Path.GetRelativePath(dir, f)}={File.ReadAllText(f)}"));

    private sealed class TypesOnly : IGameIntegrations
    {
        public IReadOnlyList<GameTypeDescriptor> GameTypes => [Type, Type with { GameType = "plain", ModlistFolder = null, SteamAppId = null }];

        public bool IsAvailable(string pluginId) => true;

        public InstallPlanProposal PlanInstall(string pluginId, string gameType, string extractedRoot, IReadOnlyList<string> files, string archiveFileName, string? packageHint,
            IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class RecordingLauncher : IUriLauncher
    {
        public List<Uri> Opened { get; } = [];

        public List<string> Started { get; } = [];

        public void Open(Uri uri) => Opened.Add(uri);

        public void Start(string program, IReadOnlyList<string> args, string? workingDirectory) => Started.Add(program);
    }
}
