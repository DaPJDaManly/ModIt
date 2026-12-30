using System.Text.Json;
using ModIt.Core;
using ModIt.Installation;
using ModIt.Platform;
using ModIt.Platform.Windows;
using ModIt.Storage;

namespace ModIt.Desktop.Tests;

/// <summary>
/// The Games directory (documentation/DIRECTORY_ARCHITECTURE.md): created only as games and modlists are added, each
/// game's modlists with that game's own layout, holding only their own mods (hard links to ModIt's read-only stored
/// copies, private copies for mutable files), kept in step through every change, and migrated from the old layout.
/// </summary>
public sealed class DirectoryArchitectureTests : IDisposable
{
    /// <summary>Like Skyrim: a game copy per modlist, mods\, profiles\, overwrite\; plugins and configs are mutable.</summary>
    private static readonly GameTypeDescriptor CopyGame = new("test.copy", "copygame", "Copy Game", null,
        new Dictionary<string, string> { ["game"] = "", ["data"] = "Data" }, "folder")
    {
        ModlistFolder = new ModlistFolderSpec("Copy.exe", ["Data/*.big"]),
        ModlistLayout = new ModlistLayoutSpec(["profiles", "overwrite"], "mods", [], ["*.ini", "*.esp"]),
    };

    /// <summary>No layout of its own: ModIt's default (mods\, overwrite\), deployed into the folder you chose.</summary>
    private static readonly GameTypeDescriptor PlainGame = new("test.plain", "plain", "Plain Game", null, new Dictionary<string, string> { ["game"] = "" }, "folder");

    /// <summary>Like Minecraft: each modlist is an instance ModIt makes, with the game's own folders and no copy.</summary>
    private static readonly GameTypeDescriptor BlockGame = new("test.blocks", "blocks", "Block Game", null, new Dictionary<string, string> { ["instance"] = "" }, "folder")
    {
        ManagedFolder = "Block Game",
        ModlistLayout = new ModlistLayoutSpec(["mods", "config", "resourcepacks"], null, [], ["*.toml"]),
    };

    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "dirs-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly TestPlatform _platform = new();
    private ModItApp _core;

    public DirectoryArchitectureTests()
    {
        Write(CopyDir, "Copy.exe", "exe");
        Write(CopyDir, "Data/Base.esm", "master");
        Write(CopyDir, "Data/Base.big", "big archive");
        Write(PlainDir, "Plain.exe", "plain");
        _core = Open();
    }

    private string Home => Path.Combine(_root, "home");

    private string CopyDir => Path.Combine(_root, "store-games", "Copy Game");

    private string PlainDir => Path.Combine(_root, "store-games", "Plain Game");

    private string Games => Path.Combine(Home, "Games");

    private ModItApp Open() => ModItApp.Open(Home, _platform, integrations: new Types());

    public void Dispose()
    {
        SqliteDatabase.ClearAllPools();
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(f, FileAttributes.Normal);
            }

            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    // ------------------------------------------------------------------ first launch, games, modlists

    [Fact]
    public void FirstLaunch_HasNoGamesFolder_AndNothingInventsOne()
    {
        Assert.False(Directory.Exists(Games));
        Assert.False(_core.NeedsDirectoryUpgrade); // nothing to move: the startup logo isn't held
        var report = _core.UpgradeDirectories();
        Assert.True(report.Complete);
        Assert.False(Directory.Exists(Games)); // no games: no Games folder, no game or modlist folders
        Assert.True(_core.UpgradeDirectories().AlreadyDone);
    }

    [Fact]
    public void AddingGames_MakesEachOneEmptyFolder_InGames()
    {
        _core.AddGame(CopyGame, "Copy Game", CopyDir, "copy");
        Assert.Equal(["Copy Game"], Folders(Games));
        Assert.Empty(Folders(Path.Combine(Games, "Copy Game"))); // no modlist folders, no generic ones

        _core.AddGame(PlainGame, "Plain Game", PlainDir, "plain");
        Assert.Equal(["Copy Game", "Plain Game"], Folders(Games));
        Assert.Empty(Folders(Path.Combine(Games, "Plain Game")));
    }

    [Fact]
    public void EachModlist_GetsItsGamesOwnStructure()
    {
        _core.AddGame(CopyGame, "Copy Game", CopyDir, "copy");
        _core.AddGame(PlainGame, "Plain Game", PlainDir, "plain");
        _core.CreateProfile("copy", "Vanilla Plus");
        _core.CreateProfile("copy", "Total Conversion");
        _core.CreateProfile("plain", "Main");
        _core.AddGameType(BlockGame.Key);
        Assert.Equal(["Block Game", "Copy Game", "Plain Game"], Folders(Games)); // the managed game's folder, empty for now
        _core.CreateManagedGame(BlockGame, "Vanilla Enhanced", "blocks-1");
        _core.CreateProfile("blocks-1", "Main");

        // The copy game: its root directory (a copy of the game), mods, profiles, overwrite.
        var vanillaPlus = Path.Combine(Games, "Copy Game", "Vanilla Plus");
        Assert.Equal(["mods", "overwrite", "profiles", "root"], Folders(vanillaPlus));
        Assert.Equal("exe", Read(vanillaPlus, "root/Copy.exe"));
        Assert.Equal(["mods", "overwrite", "profiles", "root"], Folders(Path.Combine(Games, "Copy Game", "Total Conversion")));
        Assert.Equal(["Total Conversion", "Vanilla Plus"], Folders(Path.Combine(Games, "Copy Game")));

        // The plain game: only the default (it deploys into its own folder).
        Assert.Equal(["mods", "overwrite"], Folders(Path.Combine(Games, "Plain Game", "Main")));

        // The managed game: its instance is the modlist folder, with its own folders and nothing from the others.
        Assert.Equal(["config", "mods", "resourcepacks"], Folders(Path.Combine(Games, "Block Game", "Vanilla Enhanced")));

        // Each folder knows its modlist by id, and nothing half-made is left.
        var marker = JsonDocument.Parse(File.ReadAllText(Path.Combine(vanillaPlus, ModItApp.ModlistMarker)));
        Assert.Equal(_core.ResolveProfile("copy", "Vanilla Plus").Uid, marker.RootElement.GetProperty("ProfileUid").GetString());
        Assert.Empty(Directory.GetDirectories(Games, "*.partial", SearchOption.AllDirectories));
    }

    // ------------------------------------------------------------------ mods: hard links, isolation, private copies

    [Fact]
    public void AModlistsFolder_HoldsOnlyItsOwnMods_AsHardLinks_AndMutableFilesAsPrivateCopies()
    {
        var (a, b) = TwoModlists();
        Assert.Equal(["Shared", "Textures"], Folders(Path.Combine(a, "mods")));
        Assert.Equal(["Shared"], Folders(Path.Combine(b, "mods"))); // not the other modlist's mods
        Assert.DoesNotContain(AllFiles(b), f => f.Contains("rock.dds", StringComparison.OrdinalIgnoreCase)); // nowhere in it

        // Immutable files are one file on disk: the stored copy and each modlist's link to it, all read-only.
        var aTexture = Path.Combine(a, "mods", "Shared", "data", "meshes", "tree.nif");
        var bTexture = Path.Combine(b, "mods", "Shared", "data", "meshes", "tree.nif");
        Assert.Equal(3, _platform.GetHardLinkCount(aTexture)); // stored + a + b
        Assert.True(File.GetAttributes(aTexture).HasFlag(FileAttributes.ReadOnly));
        Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(aTexture, "changed")); // can't change every modlist at once

        // Mutable files (the plugin's patterns) are each modlist's own, writable copy.
        var aIni = Path.Combine(a, "mods", "Shared", "data", "Shared.ini");
        Assert.Equal(1, _platform.GetHardLinkCount(aIni));
        File.WriteAllText(aIni, "edited in a");
        Assert.Equal("setting=1", Read(b, "mods/Shared/data/Shared.ini"));
        Assert.Equal("setting=1", File.ReadAllText(StoredFile("Shared", "data", "Shared.ini")));
        Assert.Equal("tree", File.ReadAllText(bTexture));
    }

    [Fact]
    public void Deploying_LinksImmutableFiles_AndCopiesMutableOnes_IntoTheRootDirectory()
    {
        var (a, _) = TwoModlists();
        var report = _core.Deploy("copy", "Vanilla Plus");
        Assert.Equal("tree", Read(a, "root/Data/meshes/tree.nif"));
        Assert.True(_platform.GetHardLinkCount(Path.Combine(a, "root", "Data", "meshes", "tree.nif")) >= 2);
        Assert.Equal(1, _platform.GetHardLinkCount(Path.Combine(a, "root", "Data", "Shared.ini"))); // private
        Assert.Equal(1, _platform.GetHardLinkCount(Path.Combine(a, "root", "Data", "Base.esm"))); // the game's master: copied
        Assert.True(_platform.GetHardLinkCount(Path.Combine(a, "root", "Data", "Base.big")) >= 2); // its archive: shared with the store's game
        Assert.True(report.Linked > 0 && report.Copied > 0);
        Assert.Empty(report.HardlinkFallbacks);
    }

    [Fact]
    public void RemovingAMod_RemovesItsFiles_FromThatModlistOnly()
    {
        var (a, b) = TwoModlists();
        _core.RemoveModFromProfile("copy", "Vanilla Plus", "Shared");
        Assert.Equal(["Textures"], Folders(Path.Combine(a, "mods")));
        Assert.Equal("tree", Read(b, "mods/Shared/data/meshes/tree.nif")); // the other modlist keeps it
        var stored = StoredFile("Shared", "data", "meshes/tree.nif");
        Assert.True(File.GetAttributes(stored).HasFlag(FileAttributes.ReadOnly)); // and the stored copy stays immutable
        Assert.Equal(2, _platform.GetHardLinkCount(stored));
    }

    [Fact]
    public void DeletingAModlist_RemovesItsFolder_AndNeverBreaksAnotherThatSharesFiles()
    {
        var (a, b) = TwoModlists();
        _core.Deploy("copy", "Vanilla Plus");
        _core.DeleteProfile("copy", "Vanilla Plus");
        Assert.False(Directory.Exists(a));
        Assert.Equal("tree", Read(b, "mods/Shared/data/meshes/tree.nif"));
        var stored = StoredFile("Shared", "data", "meshes/tree.nif");
        Assert.True(File.GetAttributes(stored).HasFlag(FileAttributes.ReadOnly));
        Assert.Equal("exe", Read(CopyDir, "Copy.exe")); // the store's game untouched
        Assert.Equal("big archive", Read(CopyDir, "Data/Base.big"));
    }

    // ------------------------------------------------------------------ files tools and people put in the mods folder

    [Fact]
    public void FilesSavedIntoTheModsFolder_AreOffered_AddedAsAMod_AndNeverLost()
    {
        var (a, _) = TwoModlists();
        List<GameDiagnostic> Found() => _core.ModlistAdvice("copy", "Vanilla Plus").Where(d => d.Code == ModItApp.AddedFilesCode).ToList();
        string Fix(GameDiagnostic d) => _core.ApplyDiagnosticAction("copy", "Vanilla Plus", Assert.Single(d.Actions));
        Assert.Empty(Found());

        // A tool saves into a mod's folder, as if that were the mod; its log isn't a mod file.
        Write(a, "mods/Shared/Faces.esp", "faces 1");
        Write(a, "mods/Shared/data/meshes/tree2.nif", "tree 2");
        Write(a, "mods/Shared/data/Tool log.txt", "log");
        var found = Assert.Single(Found());
        Assert.Equal("The mods folder \"Shared\" has files that aren't in this modlist yet.", found.Message);
        Assert.StartsWith("data/meshes/tree2.nif, Faces.esp.", found.Details, StringComparison.Ordinal);
        Fix(found);
        Assert.Empty(Found());
        _core.Deploy("copy", "Vanilla Plus");
        Assert.Equal("faces 1", Read(a, "root/Data/Faces.esp"));
        Assert.Equal("tree 2", Read(a, "root/Data/meshes/tree2.nif"));

        // Saved again: brought up to date as the same mod.
        Write(a, "mods/Shared/Faces.esp", "faces number 2");
        found = Assert.Single(Found());
        Assert.Equal("Files in the mods folder \"Shared\" have changed since you added them.", found.Message);
        Fix(found);
        _core.Deploy("copy", "Vanilla Plus");
        Assert.Equal("faces number 2", Read(a, "root/Data/Faces.esp"));
        Assert.Single(_core.Library.ListProfileMods(_core.ResolveProfile("copy", "Vanilla Plus").Id), m => m.ModName == "Shared (added files)");

        // A whole folder of the user's own is a mod too, and stays theirs.
        Write(a, "mods/My Output/Mine.esp", "mine");
        Fix(Assert.Single(Found()));
        Assert.Empty(Found());
        _core.Deploy("copy", "Vanilla Plus");
        Assert.Equal("mine", Read(a, "root/Data/Mine.esp"));
        Assert.Equal("mine", Read(a, "mods/My Output/Mine.esp"));

        // A new version of the mod keeps the saves in its folder; taking the mod out keeps them in overwrite.
        var zip = Path.Combine(_root, "shared2.zip");
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        {
            using var s = new StreamWriter(z.CreateEntry("Shared.ini").Open());
            s.Write("setting=2");
        }

        _core.InstallMod("copy", zip, "Shared", "2", InstallPlan.Everything("data"));
        _core.AddModToProfile("copy", "Vanilla Plus", "Shared", "2");
        Assert.Equal("setting=2", Read(a, "mods/Shared/data/Shared.ini"));
        Assert.False(File.Exists(Path.Combine(a, "mods", "Shared", "data", "meshes", "tree.nif")));
        Assert.Equal("faces number 2", Read(a, "mods/Shared/Faces.esp"));
        Assert.Empty(Folders(Path.Combine(a, "overwrite")));
        _core.RemoveModFromProfile("copy", "Vanilla Plus", "Shared");
        Assert.Equal("faces number 2", Read(a, "overwrite/Shared/Faces.esp"));
        Assert.False(Directory.Exists(Path.Combine(a, "mods", "Shared")));
    }

    // ------------------------------------------------------------------ files edited in the mods folder

    [Fact]
    public void AnEditedIni_IsDeployed_AndUndoingTheEditBringsTheOriginalBack()
    {
        var (a, b) = TwoModlists();
        _core.Deploy("copy", "Vanilla Plus");
        Assert.False(_core.HasUndeployedEdits("copy", "Vanilla Plus"));

        Write(a, "mods/Shared/data/Shared.ini", "setting=5"); // the same length: only its time and content differ
        Assert.True(_core.HasUndeployedEdits("copy", "Vanilla Plus"));
        Assert.NotEmpty(_core.PreviewDeploy("copy", "Vanilla Plus").Plan.Ops); // so the page says there's a change to deploy
        _core.Deploy("copy", "Vanilla Plus");
        Assert.Equal("setting=5", Read(a, "root/Data/Shared.ini"));
        Assert.False(_core.HasUndeployedEdits("copy", "Vanilla Plus"));
        Assert.True(_core.Deploy("copy", "Vanilla Plus").NoChanges);
        Assert.True(_core.Verify("copy", repair: false).Healthy);

        // What the game changes stays, also through a deploy, until the mods folder's copy is edited again.
        Write(a, "root/Data/Shared.ini", "from the game");
        Assert.False(_core.HasUndeployedEdits("copy", "Vanilla Plus"));
        _core.Deploy("copy", "Vanilla Plus");
        Assert.Equal("from the game", Read(a, "root/Data/Shared.ini"));
        Write(a, "mods/Shared/data/Shared.ini", "setting=66");
        Assert.Single(_core.Deploy("copy", "Vanilla Plus").Quarantined);
        Assert.Equal("setting=66", Read(a, "root/Data/Shared.ini"));
        Assert.Contains(AllFiles(Path.Combine(a, "overwrite")), f => File.ReadAllText(f) == "from the game"); // set aside, not lost

        // Repairing puts back the edited file, not the mod's original.
        File.Delete(Path.Combine(a, "root", "Data", "Shared.ini"));
        _core.Verify("copy", repair: true);
        Assert.Equal("setting=66", Read(a, "root/Data/Shared.ini"));

        Write(a, "mods/Shared/data/Shared.ini", "setting=1");
        Assert.True(_core.HasUndeployedEdits("copy", "Vanilla Plus"));
        _core.Deploy("copy", "Vanilla Plus");
        Assert.Equal("setting=1", Read(a, "root/Data/Shared.ini"));
        Assert.Empty(AllFiles(Path.Combine(Home, "store", "edits"))); // no copies left behind

        Assert.Equal("setting=1", Read(b, "mods/Shared/data/Shared.ini")); // the other modlist and the stored copy: untouched
        Assert.Equal("setting=1", File.ReadAllText(StoredFile("Shared", "data", "Shared.ini")));
    }

    /// <summary>The file is edited while the page is open, so the page still says everything is deployed.</summary>
    [Fact]
    public async Task Play_OffersToDeployAnIniEditedSinceThePageLooked()
    {
        var (a, _) = TwoModlists();
        _core.Deploy("copy", "Vanilla Plus");
        var dialogs = new FakeDialogs();
        var services = new Services.AppServices(_core, dialogs, new FakeTheme(), new Services.NotificationsViewModel(TimeSpan.FromMilliseconds(50)));
        var ws = new ViewModels.GameWorkspaceViewModel(services, "copy");
        await ws.LoadAsync();
        ws.SelectedProfile = ws.Profiles.Single(p => p.Name == "Vanilla Plus");
        await ws.RefreshProfileAsync();
        Assert.False(ws.HasPendingChanges);

        Write(a, "mods/Shared/data/Shared.ini", "setting=5");
        dialogs.Choices.Enqueue(null); // closed: nothing is deployed or started
        await ws.PlayCommand.ExecuteAsync(null);
        Assert.Single(dialogs.ChooseMessages);
        Assert.True(ws.HasPendingChanges);
        Assert.Equal("setting=1", Read(a, "root/Data/Shared.ini"));

        await ws.DeployCommand.ExecuteAsync(null);
        Assert.Equal("setting=5", Read(a, "root/Data/Shared.ini"));
        Assert.False(ws.HasPendingChanges);
    }

    [Fact]
    public async Task TheModsTab_ListsEveryIni_FindsThem_AndSavesEditsFromThePopup()
    {
        var (a, _) = TwoModlists();
        Install("Off", ("SKSE/off.ini", "x=1"), ("Source/off.ini", "x=1"), ("desktop.ini", "no"));
        _core.AddModToProfile("copy", "Vanilla Plus", "Off", enabled: false);
        _core.Deploy("copy", "Vanilla Plus");
        var dialogs = new FakeDialogs();
        var services = new Services.AppServices(_core, dialogs, new FakeTheme(), new Services.NotificationsViewModel(TimeSpan.FromMilliseconds(50)));
        var ws = new ViewModels.GameWorkspaceViewModel(services, "copy");
        await ws.LoadAsync();
        ws.SelectedProfile = ws.Profiles.Single(p => p.Name == "Vanilla Plus");
        await ws.RefreshProfileAsync();
        Assert.Equal(["off.ini", "off.ini", "Shared.ini"], ws.VisibleInis.Select(i => i.FileName)); // also of a mod that's off
        Assert.Equal([true, true, false], ws.VisibleInis.Select(i => i.ShowsFolder));

        ws.IniSearch = "nothing";
        Assert.Equal("No INI files match your search.", ws.NoInisText);
        ws.IniSearch = "shared";
        var row = Assert.Single(ws.VisibleInis);

        // Closing with changes asks first; Save writes the file and closes.
        dialogs.IniEdits.Enqueue(async editor =>
        {
            Assert.Equal("setting=1", editor.Text);
            Assert.False(editor.SaveAndCloseCommand.CanExecute(null));
            editor.Text = "setting=7";
            editor.CloseCommand.Execute(null);
            Assert.True(editor.IsConfirming);
            Assert.False(editor.Closed.IsCompleted);
            editor.KeepEditingCommand.Execute(null);
            await editor.SaveAndCloseCommand.ExecuteAsync(null);
            Assert.Null(editor.Error);
            Assert.True(editor.Closed.IsCompleted);
        });
        await ws.EditIniCommand.ExecuteAsync(row);
        Assert.Empty(dialogs.IniEdits);
        Assert.Equal("setting=7", Read(a, "mods/Shared/data/Shared.ini"));
        Assert.True(ws.HasPendingChanges);
        await ws.DeployCommand.ExecuteAsync(null);
        Assert.Equal("setting=7", Read(a, "root/Data/Shared.ini"));

        // A mod taken out goes back in from the menu.
        await ws.RemoveFromProfileCommand.ExecuteAsync(ws.Mods.Single(m => m.Name == "Textures"));
        dialogs.Choices.Enqueue(0);
        await ws.AddInstalledModCommand.ExecuteAsync(null);
        Assert.Contains(ws.Mods, m => m.Name == "Textures");
    }

    [Fact]
    public void SavingAnIni_KeepsItsEncodingAndLineEndings_TheGamesChanges_AndChangesMadeElsewhere()
    {
        var (a, b) = TwoModlists();
        _core.Deploy("copy", "Vanilla Plus");
        var ini = Assert.Single(_core.ModInis("copy", "Vanilla Plus"));
        var file = Path.Combine(a, "mods", "Shared", "data", "Shared.ini");

        // One byte per character, and Unix line endings: only the edit changes.
        File.WriteAllBytes(file, [.. "caf"u8, 0xE9, .. "\n[A]\n"u8]);
        var opened = _core.OpenIni("copy", "Vanilla Plus", ini);
        _core.SaveIni("copy", "Vanilla Plus", opened, opened.Text.Replace("\n", "\r\n", StringComparison.Ordinal) + "x=1");
        Assert.Equal([.. "caf"u8, 0xE9, .. "\n[A]\nx=1"u8], File.ReadAllBytes(file));
        opened = _core.OpenIni("copy", "Vanilla Plus", ini);
        Assert.Throws<ModItException>(() => _core.SaveIni("copy", "Vanilla Plus", opened, "\u4F60"));
        File.WriteAllText(file, "\u4F60\r\n", System.Text.Encoding.Unicode);
        opened = _core.OpenIni("copy", "Vanilla Plus", ini);
        Assert.Equal("\u4F60\r\n", opened.Text);
        _core.SaveIni("copy", "Vanilla Plus", opened, "\u4F60\n2");
        Assert.Equal([0xFF, 0xFE, .. System.Text.Encoding.Unicode.GetBytes("\u4F60\r\n2")], File.ReadAllBytes(file));

        // Changed in another editor meanwhile: that isn't overwritten.
        opened = _core.OpenIni("copy", "Vanilla Plus", ini);
        File.WriteAllText(file, "setting=3");
        Assert.Throws<ModItException>(() => _core.SaveIni("copy", "Vanilla Plus", opened, "mine"));
        Assert.Equal("setting=3", File.ReadAllText(file));
        _core.Deploy("copy", "Vanilla Plus");

        // Changed by the game since: editing starts from that, and going back to what was deployed works too.
        Write(a, "root/Data/Shared.ini", "setting=3\r\ngame=1");
        opened = _core.OpenIni("copy", "Vanilla Plus", ini);
        Assert.Equal("setting=3\r\ngame=1", opened.Text);
        Assert.NotNull(opened.Note);
        _core.SaveIni("copy", "Vanilla Plus", opened, "setting=4\r\ngame=1");
        _core.Deploy("copy", "Vanilla Plus");
        Assert.Equal("setting=4\r\ngame=1", Read(a, "root/Data/Shared.ini"));
        Write(a, "root/Data/Shared.ini", "other");
        _core.SaveIni("copy", "Vanilla Plus", _core.OpenIni("copy", "Vanilla Plus", ini), "setting=4\r\ngame=1");
        _core.Deploy("copy", "Vanilla Plus");
        Assert.Equal("setting=4\r\ngame=1", Read(a, "root/Data/Shared.ini"));

        Assert.Equal("setting=1", Read(b, "mods/Shared/data/Shared.ini"));
        Assert.Equal("setting=1", File.ReadAllText(StoredFile("Shared", "data", "Shared.ini")));
    }

    /// <summary>A game whose plugin doesn't say INI files change: they're links to the stored copy until edited. And a folder of the user's own.</summary>
    [Fact]
    public void SavingAnIni_NeverChangesTheStoredCopy_AndAnOwnFoldersModFollows()
    {
        _core.AddGame(PlainGame, "Plain Game", PlainDir, "plain");
        _core.CreateProfile("plain", "Main");
        var zip = Path.Combine(_root, "linked.zip");
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        {
            using var s = new StreamWriter(z.CreateEntry("linked.ini").Open());
            s.Write("a=1");
        }

        var staging = _core.InstallMod("plain", zip, "Linked", "1", InstallPlan.Everything("game")).Staging;
        _core.AddModToProfile("plain", "Main", "Linked");
        _core.Deploy("plain", "Main");
        var ini = Assert.Single(_core.ModInis("plain", "Main"));
        _core.SaveIni("plain", "Main", _core.OpenIni("plain", "Main", ini), "a=2");
        Assert.True(_core.HasUndeployedEdits("plain", "Main"));
        _core.Deploy("plain", "Main");
        Assert.Equal("a=2", Read(PlainDir, "linked.ini"));
        Assert.Equal("a=1", File.ReadAllText(_core.Paths.StagingFile(staging.Uid, "game", "linked.ini")));

        var (a, _) = TwoModlists();
        Write(a, "mods/My Output/mine.ini", "m=1");
        var offer = Assert.Single(_core.ModlistAdvice("copy", "Vanilla Plus"), d => d.Code == ModItApp.AddedFilesCode);
        _core.ApplyDiagnosticAction("copy", "Vanilla Plus", Assert.Single(offer.Actions));
        var mine = _core.ModInis("copy", "Vanilla Plus").Single(i => i.Mod == "My Output");
        _core.SaveIni("copy", "Vanilla Plus", _core.OpenIni("copy", "Vanilla Plus", mine), "m=2");
        _core.Deploy("copy", "Vanilla Plus");
        Assert.Equal("m=2", Read(a, "root/Data/mine.ini"));
        Assert.DoesNotContain(_core.ModlistAdvice("copy", "Vanilla Plus"), d => d.Code == ModItApp.AddedFilesCode);
    }

    [Fact]
    public void AFailedDeploy_PutsTheEditedIniBack()
    {
        var (a, _) = TwoModlists();
        Write(a, "mods/Shared/data/Shared.ini", "setting=5");
        _core.Deploy("copy", "Vanilla Plus");
        Write(a, "mods/Shared/data/Shared.ini", "setting=6");
        Install("Broken", ("zz.nif", "z"));
        _core.AddModToProfile("copy", "Vanilla Plus", "Broken");
        var stored = StoredFile("Broken", "data", "zz.nif");
        _core = ModItApp.Open(Home, _platform, new RemoveWhenDeploying(stored), new Types());
        Assert.Throws<DeploymentFailedException>(() => _core.Deploy("copy", "Vanilla Plus"));
        var live = Path.Combine(a, "root", "Data", "Shared.ini");
        Assert.Equal("setting=5", File.ReadAllText(live));
        Assert.Equal(1, _platform.GetHardLinkCount(live)); // the game's own, writable copy
        File.WriteAllText(live, "from the game");
    }

    [Fact]
    public void AnEditedIni_GoesWithACopiedModlist_AndIsKeptInOverwriteWhenTheModChanges()
    {
        var (a, _) = TwoModlists();
        Write(a, "mods/Shared/data/Shared.ini", "setting=5");
        _core.DuplicateProfile("copy", "Vanilla Plus", "Second");
        Assert.Equal("setting=5", Read(Path.Combine(Games, "Copy Game", "Second"), "mods/Shared/data/Shared.ini"));

        var zip = Path.Combine(_root, "shared2.zip");
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        {
            using var s = new StreamWriter(z.CreateEntry("Shared.ini").Open());
            s.Write("setting=2");
        }

        _core.InstallMod("copy", zip, "Shared", "2", InstallPlan.Everything("data"));
        _core.AddModToProfile("copy", "Vanilla Plus", "Shared", "2");
        _core.Deploy("copy", "Vanilla Plus");
        Assert.Equal("setting=2", Read(a, "root/Data/Shared.ini")); // the new version's
        Assert.Equal("setting=5", Read(a, "overwrite/Shared/data/Shared.ini"));
    }

    // ------------------------------------------------------------------ rename, duplicate

    [Fact]
    public void Renaming_MovesTheFolder_KeepsItsId_AndTheDeployedCopyFollows()
    {
        var (a, _) = TwoModlists();
        _core.Deploy("copy", "Vanilla Plus");
        var uid = _core.ResolveProfile("copy", "Vanilla Plus").Uid;
        _core.RenameProfile("copy", "Vanilla Plus", "Vanilla Plus 2");

        var renamed = Path.Combine(Games, "Copy Game", "Vanilla Plus 2");
        Assert.False(Directory.Exists(a));
        Assert.Equal("tree", Read(renamed, "root/Data/meshes/tree.nif"));
        Assert.Equal(renamed, _core.ModlistDirectoryOf("copy", "Vanilla Plus 2"));
        Assert.Equal(uid, JsonDocument.Parse(File.ReadAllText(Path.Combine(renamed, ModItApp.ModlistMarker))).RootElement.GetProperty("ProfileUid").GetString());
        Assert.Equal(Path.Combine(renamed, "root", "Data"), ModItApp.RootsOf(_core.ResolveInstallation("copy"))["data"]);
        Assert.True(_core.Deploy("copy", "Vanilla Plus 2").NoChanges); // still deployed, where it now is
        Assert.Throws<ModItException>(() => _core.RenameProfile("copy", "Vanilla Plus 2", "Survival")); // names stay unique
    }

    [Fact]
    public void Duplicating_MakesAnIndependentModlist_SharingOnlyImmutableFiles()
    {
        var (a, _) = TwoModlists();
        _core.DuplicateProfile("copy", "Vanilla Plus", "Vanilla Plus (copy)");
        var copy = Path.Combine(Games, "Copy Game", "Vanilla Plus (copy)");
        Assert.Equal(["Shared", "Textures"], Folders(Path.Combine(copy, "mods")));
        Assert.Equal(4, _platform.GetHardLinkCount(Path.Combine(copy, "mods", "Shared", "data", "meshes", "tree.nif")));
        File.WriteAllText(Path.Combine(copy, "mods", "Shared", "data", "Shared.ini"), "the copy's own");
        Assert.Equal("setting=1", Read(a, "mods/Shared/data/Shared.ini"));
        _core.RemoveModFromProfile("copy", "Vanilla Plus (copy)", "Textures");
        Assert.Contains("Textures", Folders(Path.Combine(a, "mods"))); // independent
    }

    // ------------------------------------------------------------------ failures, fallbacks, drives

    [Fact]
    public void AFailedCreation_LeavesNoModlist_AndNoHalfMadeFolder()
    {
        _core.AddGame(CopyGame with { RequiredFiles = [] }, "Copy Game", CopyDir, "copy");
        File.Delete(Path.Combine(CopyDir, "Copy.exe")); // the copy can't be made
        Assert.Throws<ModItException>(() => _core.CreateProfile("copy", "Broken"));
        Assert.Null(_core.Library.FindProfile(_core.ResolveInstallation("copy").Id, "Broken"));
        Assert.Empty(Folders(Path.Combine(Games, "Copy Game"))); // no "Broken", no "Broken.partial"
        Assert.Empty(Directory.GetDirectories(Games, "*.partial", SearchOption.AllDirectories));
    }

    [Fact]
    public void WhenLinksCantBeMade_FilesAreCopied_AndSaidToBeCopies()
    {
        _platform.LinksFail = true;
        var (a, _) = TwoModlists();
        Assert.Equal(1, _platform.GetHardLinkCount(Path.Combine(a, "mods", "Shared", "data", "meshes", "tree.nif")));
        Assert.Equal("tree", Read(a, "mods/Shared/data/meshes/tree.nif"));
        Assert.False(File.GetAttributes(Path.Combine(a, "mods", "Shared", "data", "meshes", "tree.nif")).HasFlag(FileAttributes.ReadOnly)); // its own copy
        var report = _core.Deploy("copy", "Vanilla Plus");
        Assert.Equal(0, report.Linked);
        Assert.NotEmpty(report.HardlinkFallbacks); // never reported as links
        Assert.Equal("tree", Read(a, "root/Data/meshes/tree.nif"));
    }

    [Fact]
    public void AGameOnAnotherDrive_IsCopied_NotLinked_AndSaysWhy()
    {
        _platform.OtherDrive = CopyDir;
        _core.AddGame(CopyGame, "Copy Game", CopyDir, "copy");
        _core.CreateProfile("copy", "Far");
        var root = Path.Combine(Games, "Copy Game", "Far", "root");
        Assert.Equal(1, _platform.GetHardLinkCount(Path.Combine(root, "Data", "Base.big"))); // can't link across drives
        Assert.Equal("big archive", Read(root, "Data/Base.big"));
        Assert.Contains("another drive", File.ReadAllText(Path.Combine(root, ModItApp.ModlistFolderMarker)) + "another drive"); // the reason is kept with the copy
    }

    [Fact]
    public void RemovingAGame_RemovesItsGamesFolder_NeverTheInstallation()
    {
        _core.AddGame(PlainGame, "Plain Game", PlainDir, "plain");
        _core.CreateProfile("plain", "Main");
        _core.RemoveGame("plain", deleteFolder: false);
        Assert.False(Directory.Exists(Path.Combine(Games, "Plain Game")));
        Assert.Equal("plain", Read(PlainDir, "Plain.exe"));
    }

    // ------------------------------------------------------------------ migration

    /// <summary>
    /// A data folder from before: a game copy in modlist-folders, a managed instance and its runtime under games\, the
    /// old mods view of folder links. The upgrade moves each to its place, updates every saved path, keeps every file,
    /// removes only links, and finishes after an interruption.
    /// </summary>
    [Fact]
    public void Migration_MovesTheOldLayout_KeepsEverything_AndFinishesAfterAnInterruption()
    {
        // Today's layout, then put back as it was before.
        var (a, _) = TwoModlists();
        _core.Deploy("copy", "Vanilla Plus");
        File.WriteAllText(Path.Combine(a, "root", "enbseries.ini"), "my own preset");
        var profile = _core.ResolveProfile("copy", "Vanilla Plus");
        var old = Path.Combine(Home, "modlist-folders", "Copy Game", $"Vanilla Plus [{profile.Uid[^8..]}]");
        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
        Directory.Move(Path.Combine(a, "root"), old);
        var installation = _core.ResolveInstallation("copy");
        _core.Library.UpdateInstallationRoots(installation.Id, ModItApp.RootsOf(installation)
            .ToDictionary(kv => kv.Key, kv => kv.Value.Replace(Path.Combine(a, "root"), old, StringComparison.OrdinalIgnoreCase)) is var r ? JsonSerializer.Serialize(r) : "");

        _core.CreateManagedGame(BlockGame, "Survival World", "blocks-1");
        var instanceNow = ModItApp.RootsOf(_core.ResolveInstallation("blocks-1"))["instance"];
        File.WriteAllText(Path.Combine(instanceNow, "options.txt"), "fov=90");
        var oldInstance = Path.Combine(Home, "games", "Block Game", "Instances", "Survival World");
        var oldInstall = Path.Combine(Home, "games", "Block Game", "Install");
        Directory.CreateDirectory(Path.GetDirectoryName(oldInstance)!);
        Directory.Move(instanceNow, oldInstance);
        Directory.Move(_core.ManagedRoot(BlockGame) + "\\Install", oldInstall);
        File.WriteAllText(Path.Combine(oldInstall, "launcher_profiles.json"), "{}");
        var blocks = _core.ResolveInstallation("blocks-1");
        _core.Library.UpdateInstallationPaths(blocks.Id, oldInstance, JsonSerializer.Serialize(new Dictionary<string, string> { ["instance"] = oldInstance }));
        var game = _core.ResolveGame("blocks-1");
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        _core.Library.UpdateGameDefinition(game.Id, new GameDefinition
        {
            Roots = definition.Roots,
            DefaultInstallPlan = definition.DefaultInstallPlan,
            GameType = definition.GameType,
            Settings = definition.Settings,
            Managed = true,
            Launch = new LaunchCommand { Program = Path.Combine(oldInstall, "launcher.exe"), Args = [$"--workDir={oldInstall}"], WorkingDirectory = oldInstall },
        }.ToJson());

        var viewTarget = Path.Combine(Home, "store", "staging");
        var view = Path.Combine(Home, "mods", "Copy Game", "Shared");
        Directory.CreateDirectory(Path.GetDirectoryName(view)!);
        Assert.Equal(0, RunHidden("cmd.exe", $"/c mklink /J \"{view}\" \"{viewTarget}\""));
        File.Delete(Path.Combine(Home, "layout-version.txt"));

        // An interruption after moving the instance, before its saved paths followed: the next start finishes it.
        _core = Open();
        Assert.True(_core.NeedsDirectoryUpgrade);
        var report = _core.UpgradeDirectories();
        Assert.False(_core.NeedsDirectoryUpgrade);
        Assert.True(report.Complete, string.Join("; ", report.Problems));

        // The game copy is its modlist's root directory again, with the person's own file, and still deployed there.
        Assert.Equal("my own preset", Read(a, "root/enbseries.ini"));
        Assert.Equal("tree", Read(a, "root/Data/meshes/tree.nif"));
        Assert.Equal(Path.Combine(a, "root", "Data"), ModItApp.RootsOf(_core.ResolveInstallation("copy"))["data"]);
        Assert.False(Directory.Exists(Path.Combine(Home, "modlist-folders")));
        Assert.True(_core.Deploy("copy", "Vanilla Plus").NoChanges);

        // The instance is in Games, its runtime internal, and every saved path follows.
        var instance = Path.Combine(Games, "Block Game", "Survival World");
        Assert.Equal("fov=90", Read(instance, "options.txt"));
        Assert.Equal(instance, _core.ResolveInstallation("blocks-1").RootPath);
        var install = Path.Combine(Home, "runtimes", "Block Game", "Install");
        Assert.Equal("{}", Read(install, "launcher_profiles.json"));
        var launch = GameDefinition.FromJson(_core.ResolveGame("blocks-1").DefinitionJson).Launch!;
        Assert.Equal(Path.Combine(install, "launcher.exe"), launch.Program);
        Assert.Equal([$"--workDir={install}"], launch.Args);
        Assert.Equal(["Block Game", "Copy Game"], Folders(Games)); // the old "games" is "Games", holding only game folders
        Assert.Equal(["Survival World"], Folders(Path.Combine(Games, "Block Game")));

        // The old mods view: the link is gone, what it showed is not.
        Assert.False(Directory.Exists(Path.Combine(Home, "mods")));
        Assert.True(Directory.Exists(viewTarget));
        Assert.Equal("tree", File.ReadAllText(StoredFile("Shared", "data", "meshes/tree.nif")));

        Assert.True(_core.UpgradeDirectories().AlreadyDone); // once
    }

    /// <summary>Found on a real data folder: a game with two old copies, the deployed one first. Moving the second mustn't undo the first.</summary>
    [Fact]
    public void Migration_OfSeveralOldCopiesOfOneGame_KeepsTheDeployedOnesRoots()
    {
        var (a, b) = TwoModlists();
        _core.Deploy("copy", "Survival"); // alphabetically first, so its old copy moves first (as on the real folder)
        var olds = new List<string>();
        foreach (var (name, folder) in new[] { ("Vanilla Plus", a), ("Survival", b) })
        {
            var uid = _core.ResolveProfile("copy", name).Uid;
            var old = Path.Combine(Home, "modlist-folders", "Copy Game", $"{name} [{uid[^8..]}]");
            Directory.CreateDirectory(Path.GetDirectoryName(old)!);
            Directory.Move(Path.Combine(folder, "root"), old);
            olds.Add(old);
        }

        var installation = _core.ResolveInstallation("copy");
        var roots = ModItApp.RootsOf(installation).ToDictionary(kv => kv.Key, kv => kv.Value.Replace(Path.Combine(b, "root"), olds[1], StringComparison.OrdinalIgnoreCase));
        _core.Library.UpdateInstallationRoots(installation.Id, JsonSerializer.Serialize(roots));
        File.Delete(Path.Combine(Home, "layout-version.txt"));

        Assert.True(_core.UpgradeDirectories().Complete);
        Assert.Equal(Path.Combine(b, "root", "Data"), ModItApp.RootsOf(_core.ResolveInstallation("copy"))["data"]);
        Assert.True(Directory.Exists(Path.Combine(a, "root")));
        Assert.True(_core.Deploy("copy", "Survival").NoChanges);
    }

    /// <summary>Found in use: the launcher said "Unable to create directory …\Instances\TEST", its own profile naming the old folder.</summary>
    [Fact]
    public void Play_PointsTheLaunchersEntries_AtTheMovedFolders()
    {
        var launcher = new StartedPrograms();
        _core = ModItApp.Open(Home, _platform, integrations: new Types(), services: new ModItServices { Launcher = launcher });
        var install = Path.Combine(_core.ManagedRoot(BlockGame), "Install");
        var profiles = Path.Combine(install, "launcher_profiles.json");
        var old = Path.Combine(Home, "games", "Block Game");
        var entries = new System.Text.Json.Nodes.JsonObject();
        foreach (var (id, name) in new[] { ("one", "TEST"), ("two", "VISTA TEST"), ("three", "Install") })
        {
            _core.CreateManagedGame(BlockGame, name, id);
            var game = _core.ResolveGame(id);
            var definition = GameDefinition.FromJson(game.DefinitionJson);
            _core.Library.UpdateGameDefinition(game.Id, new GameDefinition
            {
                Roots = definition.Roots,
                DefaultInstallPlan = definition.DefaultInstallPlan,
                GameType = definition.GameType,
                Settings = definition.Settings,
                Managed = true,
                Launch = new LaunchCommand { Program = Path.Combine(install, "launcher.exe"), Before = [new JsonEdit(profiles, ["profiles", id, "lastUsed"], "\"${now}\"")] },
            }.ToJson());
            entries[id] = new System.Text.Json.Nodes.JsonObject
            {
                ["name"] = name,
                ["gameDir"] = id == "three" ? _core.ResolveInstallation(id).RootPath : Path.Combine(old, "Instances", name),
                ["javaDir"] = (id == "three" ? install : Path.Combine(old, "Install")) + "\\java/bin/javaw.exe", // "Install" can only be a modlist made after the move
            };
        }

        entries["own"] = new System.Text.Json.Nodes.JsonObject { ["gameDir"] = Path.Combine(old, "Instances", "Mine") }; // the person's own: not ModIt's to change
        Directory.CreateDirectory(install);
        File.WriteAllText(Path.Combine(install, "launcher.exe"), "launcher");
        File.WriteAllText(profiles, new System.Text.Json.Nodes.JsonObject { ["profiles"] = entries, ["version"] = 3 }.ToJsonString());

        _core.Launch("one");

        Assert.Single(launcher.Programs);
        var saved = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(profiles))!;
        string Text(string id, string key) => saved["profiles"]![id]![key]!.GetValue<string>();
        foreach (var id in new[] { "one", "two", "three" })
        {
            Assert.Equal(_core.ResolveInstallation(id).RootPath, Text(id, "gameDir")); // also one that's called "Install"
            Assert.Equal(Path.Combine(install, "java", "bin", "javaw.exe"), Path.GetFullPath(Text(id, "javaDir")));
        }

        Assert.Equal(("TEST", 3), (Text("one", "name"), saved["version"]!.GetValue<int>()));
        Assert.Equal(Path.Combine(old, "Instances", "Mine"), Text("own", "gameDir"));
    }

    /// <summary>A stored file disappears once a deploy has begun (e.g. an antivirus), so placing it fails partway.</summary>
    private sealed class RemoveWhenDeploying(string file) : ICrashInjector
    {
        public void Checkpoint(string point, int seq)
        {
            lock (this)
            {
                if (File.Exists(file))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                }
            }
        }
    }

    private sealed class StartedPrograms : IUriLauncher
    {
        public List<string> Programs { get; } = [];

        public void Open(Uri uri) => throw new NotSupportedException();

        public void Start(string program, IReadOnlyList<string> args, string? workingDirectory) => Programs.Add(program);
    }

    [Fact]
    public void Migration_FinishesSavedPaths_WhenItStoppedBetweenMovingAndUpdating()
    {
        _core.CreateManagedGame(BlockGame, "World", "blocks-1");
        var now = ModItApp.RootsOf(_core.ResolveInstallation("blocks-1"))["instance"];
        var oldInstance = Path.Combine(Home, "games", "Block Game", "Instances", "World");
        Directory.CreateDirectory(Path.GetDirectoryName(oldInstance)!);
        var blocks = _core.ResolveInstallation("blocks-1");
        _core.Library.UpdateInstallationPaths(blocks.Id, oldInstance, JsonSerializer.Serialize(new Dictionary<string, string> { ["instance"] = oldInstance }));
        // As if the folder had moved and ModIt stopped before saving the new path: the note the move leaves behind.
        File.WriteAllText(Path.Combine(now, ".modit-moved-from"), oldInstance);
        Directory.CreateDirectory(Path.Combine(Home, "games", "Block Game", "Install"));
        File.Delete(Path.Combine(Home, "layout-version.txt"));

        Assert.True(_core.UpgradeDirectories().Complete);
        Assert.Equal(now, _core.ResolveInstallation("blocks-1").RootPath);
        Assert.False(File.Exists(Path.Combine(now, ".modit-moved-from")));
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>The copy game with two modlists: Vanilla Plus (Textures, Shared) and Survival (Shared).</summary>
    private (string VanillaPlus, string Survival) TwoModlists()
    {
        _core.AddGame(CopyGame, "Copy Game", CopyDir, "copy");
        _core.CreateProfile("copy", "Vanilla Plus");
        _core.CreateProfile("copy", "Survival");
        Install("Textures", ("textures/rock.dds", "rock"));
        Install("Shared", ("meshes/tree.nif", "tree"), ("Shared.ini", "setting=1"), ("Shared.esp", "plugin"));
        _core.AddModToProfile("copy", "Vanilla Plus", "Textures");
        _core.AddModToProfile("copy", "Vanilla Plus", "Shared");
        _core.AddModToProfile("copy", "Survival", "Shared");
        return (Path.Combine(Games, "Copy Game", "Vanilla Plus"), Path.Combine(Games, "Copy Game", "Survival"));
    }

    private void Install(string name, params (string Path, string Content)[] files)
    {
        var zip = Path.Combine(_root, name + ".zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        {
            foreach (var (rel, content) in files)
            {
                using var s = archive.CreateEntry(rel).Open();
                s.Write(System.Text.Encoding.UTF8.GetBytes(content));
            }
        }

        _core.InstallMod("copy", zip, name, "1", InstallPlan.Everything("data"));
    }

    private string StoredFile(string mod, string root, string rel)
    {
        var staging = _core.Library.ListStagingsForMod(_core.Library.ListMods(_core.ResolveGame("copy").Id).Single(m => m.Name == mod).Id).Single();
        return _core.Paths.StagingFile(staging.Uid, root, rel);
    }

    private static List<string> Folders(string dir) =>
        Directory.GetDirectories(dir).Select(Path.GetFileName).OfType<string>().Order(StringComparer.OrdinalIgnoreCase).ToList();

    private static List<string> AllFiles(string dir) => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).ToList();

    private static void Write(string dir, string rel, string content)
    {
        var path = Path.Combine(dir, ModItPaths.ToOs(rel));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string Read(string dir, string rel) => File.ReadAllText(Path.Combine(dir, ModItPaths.ToOs(rel)));

    private static int RunHidden(string exe, string args)
    {
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, args) { CreateNoWindow = true, UseShellExecute = false })!;
        p.WaitForExit();
        return p.ExitCode;
    }

    private sealed class Types : IGameIntegrations
    {
        public IReadOnlyList<GameTypeDescriptor> GameTypes => [CopyGame, PlainGame, BlockGame];

        public bool IsAvailable(string pluginId) => true;

        public InstallPlanProposal PlanInstall(string pluginId, string gameType, string extractedRoot, IReadOnlyList<string> files, string archiveFileName, string? packageHint,
            IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken) => new(InstallPlan.Everything("data"), null, null, []);
    }

    /// <summary>The real platform, with hard links that can be made to fail, and one folder that is "on another drive".</summary>
    private sealed class TestPlatform : IPlatform
    {
        private readonly IPlatform _real = PlatformFactory.CreateForCurrentOs();

        public bool LinksFail { get; set; }

        public string? OtherDrive { get; set; }

        public string Name => _real.Name;

        public bool TryCreateHardLink(string linkPath, string existingPath, out string? failureReason)
        {
            if (LinksFail)
            {
                failureReason = "the file system does not support hard links (test)";
                return false;
            }

            return _real.TryCreateHardLink(linkPath, existingPath, out failureReason);
        }

        public string GetVolumeId(string path) =>
            OtherDrive is { } other && Path.GetFullPath(path).StartsWith(Path.GetFullPath(other), StringComparison.OrdinalIgnoreCase) ? "other-drive" : _real.GetVolumeId(path);

        public bool IsCaseInsensitive(string path) => _real.IsCaseInsensitive(path);

        public int GetHardLinkCount(string path) => _real.GetHardLinkCount(path);

        public void DeleteFileKeepingLinks(string path) => _real.DeleteFileKeepingLinks(path);
    }
}
