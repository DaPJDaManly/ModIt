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
