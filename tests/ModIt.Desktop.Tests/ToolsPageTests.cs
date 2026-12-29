using System.IO.Compression;
using ModIt.Core;
using ModIt.Desktop.ViewModels;
using ModIt.Installation;

namespace ModIt.Desktop.Tests;

/// <summary>
/// A game's Tools page: tools its plugin lists, downloaded into ModIt's folder, run for the game (asked once, since a
/// tool runs as a normal program), removed; tools only on another site link to their page.
/// </summary>
public sealed class ToolsPageTests
{
    private static readonly GameTypeDescriptor Type = new("test.game", "tg", "Test Game", null, new Dictionary<string, string> { ["game"] = "", ["data"] = "Data" }, "folder")
    {
        Tools =
        [
            new GameTool("sorter", "Plugin Sorter", "Sorts plugins.") { Package = "someone/sorter", Asset = @"^sorter-.*\.zip$", Exe = "Sorter.exe", Arguments = ["--data=${root:data}"] },
            new GameTool("lod", "LOD Builder", "Builds LOD. Published elsewhere.") { PageUrl = "https://example.test/lod" },
        ],
    };

    [Fact]
    public Task ToolsPage_Downloads_RunsOnceAsked_Removes_AndLinksToPages() => Ui.Run(() =>
    {
        var sources = new ToolSource();
        using var env = new DesktopTestEnv(gameTypes: new TypesOnly(), sources: sources);
        Directory.CreateDirectory(Path.Combine(env.GameDir, "Data"));
        env.Core.AddGame(Type, "Test Game", env.GameDir, "tg");
        foreach (var (modlist, file) in new[] { ("Main", "main.txt"), ("Other", "other.txt") })
        {
            env.Core.CreateProfile("tg", modlist);
            env.Core.InstallMod("tg", env.MakeZip(modlist + "Mod", (file, modlist)), modlist + " Mod", "1", ModIt.Installation.InstallPlan.Everything("data"));
            env.Core.AddModToProfile("tg", modlist, modlist + " Mod");
        }

        env.Core.Deploy("tg", "Other");

        var group = new GameGroupViewModel(env.Services, GameGroupViewModel.SingleGamePrefix + "tg");
        Ui.Wait(group.LoadAsync());
        Assert.True(group.CanOpenTools);

        var page = new ToolsViewModel(env.Services, "tg", "Main"); // opened from the modlist "Main"
        Ui.Wait(page.LoadAsync());
        Assert.Equal(["Plugin Sorter", "LOD Builder"], page.Tools.Select(t => t.Name));
        var sorter = page.Tools[0];
        var lod = page.Tools[1];
        Assert.True(sorter is { IsNotInstalled: true, IsInstalled: false, CanDownload: true });
        Assert.True(lod is { IsManual: true, HasPage: true, IsNotInstalled: false });
        Assert.Null(page.Status);

        // Download, then run: asked the first time only, with the game's folders filled in.
        Ui.Wait(page.DownloadCommand.ExecuteAsync(sorter));
        Assert.True(sorter.IsInstalled);
        Assert.Equal("Version 2.0", sorter.StatusText);
        env.Dialogs.Confirms.Enqueue(false);
        Ui.Wait(page.RunCommand.ExecuteAsync(sorter));
        Assert.Empty(env.Dialogs.Started); // declined

        // Opened from "Main" while "Other" is deployed: running deploys "Main" first (asked), so the tool sees only its mods.
        Assert.Equal(("Main", "Other"), (page.SelectedModlist, page.DeployedModlist));
        Assert.Contains("in place of \"Other\"", page.ModlistNote, StringComparison.Ordinal);
        env.Dialogs.Confirms.Enqueue(true); // run it
        env.Dialogs.Confirms.Enqueue(true); // deploy "Main" first
        Ui.Wait(page.RunCommand.ExecuteAsync(sorter));
        Assert.Equal("Main", page.DeployedModlist);
        Assert.True(File.Exists(Path.Combine(env.GameDir, "Data", "main.txt")));
        Assert.False(File.Exists(Path.Combine(env.GameDir, "Data", "other.txt")));
        Ui.Wait(page.RunCommand.ExecuteAsync(sorter)); // already deployed, nothing waiting: runs straight away
        Assert.Equal(["Run Plugin Sorter?", "Run Plugin Sorter?", "Deploy \"Main\" first?"], env.Dialogs.ConfirmTitles);
        Assert.Equal(2, env.Dialogs.Started.Count);
        Assert.Equal([$"--data={Path.Combine(env.GameDir, "Data")}"], env.Dialogs.Started[0].Arguments);
        Assert.EndsWith("Sorter.exe", env.Dialogs.Started[0].ExePath, StringComparison.Ordinal);

        page.OpenPageCommand.Execute(lod);
        Assert.Equal(["https://example.test/lod"], env.Dialogs.OpenedPages);

        // Rendered (MODIT_SCREENSHOTS saves page-tools.png).
        var window = new Avalonia.Controls.Window { Content = new Views.ToolsView { DataContext = page }, Width = 1100, Height = 600 };
        window.Show();
        RenderingTests.Capture(window, "page-tools");
        RenderingTests.AssertInteractiveControlsLabelled(window, "tools page");
        window.Close();

        env.Dialogs.Confirms.Enqueue(true);
        Ui.Wait(page.RemoveCommand.ExecuteAsync(sorter));
        Assert.True(sorter.IsNotInstalled);
        Assert.Null(env.Core.Tools.Installed(Type, sorter.Tool));
    });

    /// <summary>
    /// Add tool from file: the right program from an archive for a listed tool, or a program of the user's own where it is.
    /// Neither is offered updates, each is asked about before its first start, and the user's file is never deleted.
    /// </summary>
    [Fact]
    public Task AddFromFile_UsesTheChosenProgram() => Ui.Run(() =>
    {
        using var env = new DesktopTestEnv(gameTypes: new TypesOnly(), sources: new ToolSource());
        Directory.CreateDirectory(Path.Combine(env.GameDir, "Data"));
        env.Core.AddGame(Type, "Test Game", env.GameDir, "tg");
        env.Core.CreateProfile("tg", "Main");
        env.Core.Deploy("tg", "Main");
        var page = new ToolsViewModel(env.Services, "tg", "Main");
        Ui.Wait(page.LoadAsync());
        string[] Leftovers() => Directory.GetDirectories(Path.Combine(env.Core.Paths.Home, "tools"), "unpacked-*");

        // An archive with several programs: the listed tool's is suggested, the user's choice is used.
        var zip = env.MakeZip("lod", ("LOD/Uninstall.exe", "MZ-no"), ("LOD/x64/Builder.exe", "MZ-yes"), ("LOD/readme.txt", "x"));
        env.Dialogs.Files.Enqueue(zip);
        env.Dialogs.Choices.Enqueue(null); // cancelled: nothing is left behind
        Ui.Wait(page.AddFromFileCommand.ExecuteAsync(null));
        Assert.Empty(Leftovers());
        env.Dialogs.Files.Enqueue(zip);
        env.Dialogs.Choices.Enqueue(1);
        env.Dialogs.Choices.Enqueue(1); // LOD Builder
        Ui.Wait(page.AddFromFileCommand.ExecuteAsync(null));
        Assert.Empty(Leftovers());
        var lod = page.Tools[1];
        Assert.True(lod is { IsInstalled: true, IsManual: false, HasUpdate: false });
        Assert.Contains("Added from a file", lod.StatusText, StringComparison.Ordinal);
        env.Dialogs.Confirms.Enqueue(true);
        Ui.Wait(page.RunCommand.ExecuteAsync(lod));
        Assert.Equal("MZ-yes", File.ReadAllText(env.Dialogs.Started[^1].ExePath));

        // A program of the user's own stays where it is, also when it's removed again.
        var mine = Path.Combine(env.Root, "My Tool.exe");
        File.WriteAllText(mine, "MZ-mine");
        env.Dialogs.Files.Enqueue(mine);
        env.Dialogs.Choices.Enqueue(2); // Another tool
        env.Dialogs.Prompts.Enqueue("My Tool");
        Ui.Wait(page.AddFromFileCommand.ExecuteAsync(null));
        page = new ToolsViewModel(env.Services, "tg", "Main");
        Ui.Wait(page.LoadAsync());
        var own = page.Tools[2];
        Assert.Equal(("My Tool", true), (own.Name, own.IsInstalled));
        var window = new Avalonia.Controls.Window { Content = new Views.ToolsView { DataContext = page }, Width = 1100, Height = 700 };
        window.Show();
        RenderingTests.Capture(window, "page-tools-from-file");
        RenderingTests.AssertInteractiveControlsLabelled(window, "tools from files");
        window.Close();
        env.Dialogs.Confirms.Enqueue(true);
        Ui.Wait(page.RunCommand.ExecuteAsync(own));
        Assert.Equal(mine, env.Dialogs.Started[^1].ExePath);
        env.Dialogs.Confirms.Enqueue(true);
        Ui.Wait(page.RemoveCommand.ExecuteAsync(own));
        Assert.Equal(2, page.Tools.Count);
        Assert.True(File.Exists(mine));

        // A file that isn't a program is refused, and leaves no tool in the list.
        var fake = Path.Combine(env.Root, "Notes.exe");
        File.WriteAllText(fake, "hello");
        env.Dialogs.Files.Enqueue(fake);
        env.Dialogs.Choices.Enqueue(2);
        env.Dialogs.Prompts.Enqueue("Notes");
        Ui.Wait(page.AddFromFileCommand.ExecuteAsync(null));
        Assert.Equal(2, page.Tools.Count);
        Assert.Contains(env.Services.Notifications.History, n => n.Message.Contains("isn't a Windows program", StringComparison.Ordinal));
    });

    /// <summary>A program picked inside one modlist's game folder is run from the folder of the modlist it's used with.</summary>
    [Fact]
    public Task AddFromFile_InAModlistsFolder_FollowsTheModlist() => Ui.Run(() =>
    {
        var type = Type with { RequiredFiles = ["Game.exe"], ModlistFolder = new ModlistFolderSpec("Game.exe", []) };
        using var env = new DesktopTestEnv(gameTypes: new TypesOnly { GameTypes = [type] }, sources: new ToolSource());
        File.WriteAllText(Path.Combine(env.GameDir, "Game.exe"), "MZ");
        Directory.CreateDirectory(Path.Combine(env.GameDir, "Data"));
        File.WriteAllText(Path.Combine(env.GameDir, "Data", "base.dat"), "game");
        env.Core.AddGame(type, "Test Game", env.GameDir, "tg");
        env.Core.SetModlistFolders("tg", true);
        env.Core.InstallMod("tg", env.MakeZip("engine", ("Engine.exe", "MZ"), ("a.txt", "a")), "Engine", "1", ModIt.Installation.InstallPlan.Everything("data"));
        foreach (var modlist in new[] { "Main", "Other" })
        {
            env.Core.CreateProfile("tg", modlist);
            env.Core.AddModToProfile("tg", modlist, "Engine");
        }

        env.Core.Deploy("tg", "Main");

        string In(string modlist) => Path.Combine(env.Core.ModlistDirectoryOf("tg", modlist), "root", "Data", "Engine.exe");
        var tool = env.Core.Tools.AddOwn(type, "Engine");
        env.Core.Tools.AddFromFile(type, tool, In("Main"));
        Assert.Equal(In("Main"), env.Core.Tools.CommandFor("tg", tool).ExePath);

        // Deploying another modlist takes Main's mods out of its folder; the tool stays, and runs from the other one.
        env.Core.Deploy("tg", "Other");
        Assert.False(File.Exists(In("Main")));
        Assert.NotNull(env.Core.Tools.Installed(type, tool));
        Assert.Equal(In("Other"), env.Core.Tools.CommandFor("tg", tool).ExePath);

        // A file that was deleted is named, and the tool can still be removed.
        var gone = Path.Combine(env.Root, "Gone.exe");
        File.WriteAllText(gone, "MZ");
        env.Core.Tools.AddFromFile(type, tool, gone);
        File.Delete(gone);
        Assert.Contains(gone, Assert.Throws<ModItException>(() => env.Core.Tools.CommandFor("tg", tool)).Message, StringComparison.Ordinal);
        env.Core.Tools.Remove(type, tool);
        Assert.Null(env.Core.Tools.Installed(type, tool));
    });

    /// <summary>Removing a tool takes ModIt's copy and the modlist's mod with it; other modlists keep the mod.</summary>
    [Fact]
    public Task Remove_TakesTheModOutOfTheModlistToo() => Ui.Run(() =>
    {
        var type = Type with { Tools = [Type.Tools[0] with { ModExe = ("data", "Sorter.exe") }] };
        using var env = new DesktopTestEnv(gameTypes: new TypesOnly { GameTypes = [type] }, sources: new ToolSource());
        Directory.CreateDirectory(Path.Combine(env.GameDir, "Data"));
        env.Core.AddGame(type, "Test Game", env.GameDir, "tg");
        env.Core.InstallMod("tg", env.MakeZip("sorter-mod", ("Sorter.exe", "exe"), ("readme.txt", "x")), "Sorter Mod", "1", ModIt.Installation.InstallPlan.Everything("data"));
        foreach (var modlist in new[] { "Main", "Other" })
        {
            env.Core.CreateProfile("tg", modlist);
            env.Core.AddModToProfile("tg", modlist, "Sorter Mod");
        }

        var page = new ToolsViewModel(env.Services, "tg", "Main");
        Ui.Wait(page.LoadAsync());
        var row = page.Tools[0];
        env.Core.Tools.Install(type, row.Tool);
        Ui.Wait(page.LoadAsync());
        row = page.Tools[0];
        Assert.True(row is { HasOwnCopy: true, ModCopy: not null });

        env.Dialogs.Confirms.Enqueue(false);
        Ui.Wait(page.RemoveCommand.ExecuteAsync(row));
        Assert.True(row is { HasOwnCopy: true, ModCopy: not null }); // cancelled
        env.Dialogs.Confirms.Enqueue(true);
        Ui.Wait(page.RemoveCommand.ExecuteAsync(row));
        Assert.False(row.IsInstalled);
        List<string> Mods(string modlist) => env.Core.Library.ListProfileMods(env.Core.ResolveProfile("tg", modlist).Id).Select(m => m.ModName).ToList();
        Assert.Empty(Mods("Main"));
        Assert.Equal(["Sorter Mod"], Mods("Other"));
    });

    private sealed class TypesOnly : IGameIntegrations
    {
        public IReadOnlyList<GameTypeDescriptor> GameTypes { get; init; } = [Type];

        public bool IsAvailable(string pluginId) => true;

        public InstallPlanProposal PlanInstall(string pluginId, string gameType, string extractedRoot, IReadOnlyList<string> files, string archiveFileName, string? packageHint,
            IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>A source that downloads tools: version 2.0 of whatever is asked, a zip with the program in a folder.</summary>
    private sealed class ToolSource : IModSources
    {
        public IReadOnlyList<ModSourceInfo> SourcesFor(string gameKey) => [new ModSourceInfo("test.tools", "Tools", "*") { ContentTypes = ["tool"] }];

        public IReadOnlyList<SourcePackage> Search(string sourcePluginId, string gameKey, string query, int limit, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) => [];

        public PackageRelease Resolve(string sourcePluginId, string gameKey, string packageId, string? version, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) =>
            context?.GetValueOrDefault("contentType") == "tool" ? new PackageRelease(packageId, "2.0", [], null) : throw new ModItException("not a tool");

        public string Download(string sourcePluginId, string gameKey, PackageRelease release, string targetDirectory, IProgress<JobProgress>? progress, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null)
        {
            var path = Path.Combine(targetDirectory, "sorter-2.0.zip");
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            using (var s = zip.CreateEntry("Sorter 2.0/Sorter.exe").Open())
            {
                s.Write("exe"u8);
            }

            return path;
        }

        public ForeignProfile ReadForeignProfile(string sourcePluginId, string gameKey, string folder, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
