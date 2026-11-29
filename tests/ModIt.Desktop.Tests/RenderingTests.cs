using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using ModIt.Desktop.Services;
using ModIt.Desktop.ViewModels;
using ModIt.Desktop.Views;

namespace ModIt.Desktop.Tests;

/// <summary>
/// Renders the real window with Skia in the headless platform. Verifies every page builds without errors,
/// interactive controls are labelled for screen readers, and (with MODIT_SCREENSHOTS=dir) saves PNGs for review.
/// </summary>
public sealed class RenderingTests : IDisposable
{
    private readonly DesktopTestEnv _env = new(withPlugins: true);

    public void Dispose() => _env.Dispose();

    private string Seed()
    {
        File.WriteAllText(Path.Combine(_env.GameDir, "settings.ini"), "original");
        var core = _env.Core;
        core.RegisterGame("sample-game", "Sample Game", GamesViewModel.FolderGamePluginId, new ModIt.Core.GameDefinition
        {
            Roots = new() { ["game"] = "" },
            DefaultInstallPlan = ModIt.Installation.InstallPlan.Everything("game"),
        });
        core.AddInstallation("sample-game", _env.GameDir);
        core.CreateProfile("sample-game", "Main");
        core.CreateProfile("sample-game", "Testing");
        foreach (var (name, files) in new[]
                 {
                     ("Better Textures", new[] { ("textures/rock.dds", "r1"), ("textures/tree.dds", "t1"), ("settings.ini", "bt") }),
                     ("Interface Overhaul", new[] { ("ui/menu.swf", "m"), ("settings.ini", "io") }),
                     ("Weather Plus", new[] { ("weather/storm.cfg", "s") }),
                     ("Unused Mod", new[] { ("unused.txt", "u") }),
                 })
        {
            core.InstallMod("sample-game", _env.MakeZip(name.Replace(" ", ""), files), name, "1.0");
            if (name != "Unused Mod")
            {
                core.AddModToProfile("sample-game", "Main", name);
            }
        }

        core.Deploy("sample-game", "Main");
        core.SetModEnabled("sample-game", "Main", "Weather Plus", false);
        return "sample-game";
    }

    [Fact]
    public Task AllPages_Render_WithLabelledControls() => Ui.Run(() =>
    {
        var gameId = Seed();
        var shell = new MainWindowViewModel(_env.Services, new DialogHost());
        var window = new MainWindow { DataContext = shell, Width = 1320, Height = 840 };
        window.Show();

        foreach (var item in shell.NavItems)
        {
            shell.SelectedNav = item;
            Ui.Wait(shell.CurrentPage!.LoadAsync());
            Capture(window, $"page-{item.Key}");
            AssertInteractiveControlsLabelled(window, item.Key);
        }

        shell.OpenGame(gameId);
        var ws = Assert.IsType<GameWorkspaceViewModel>(shell.CurrentPage);
        Ui.Wait(ws.LoadAsync());
        foreach (var section in ws.Sections)
        {
            ws.SelectedSection = section;
            Capture(window, $"workspace-{section.Id}");
            AssertInteractiveControlsLabelled(window, section.Id);
        }

        Assert.Equal(3, ws.Mods.Count);
        Assert.True(ws.HasPendingChanges);

        // Dialog overlay and toast rendering.
        _env.Services.Notifications.Show(NotificationLevel.Warning, "Some files were copied", "3 file(s) couldn't be hard-linked and were copied instead.");
        var pending = shell.DialogHost.ShowAsync(new DialogViewModel
        {
            Title = "Remove all deployed mods?",
            Message = "Every file ModIt deployed will be removed and originals restored.",
            ConfirmText = "Remove deployed files",
            Destructive = true,
        });
        Capture(window, "dialog");
        AssertInteractiveControlsLabelled(window, "dialog");
        shell.DialogHost.Current!.CancelCommand.Execute(null);
        Assert.Null(Ui.Wait(pending));
        window.Close();
    });

    /// <summary>Empty library: Home, My Games, Modlists and Downloads show their empty states.</summary>
    [Fact]
    public Task EmptyStates_Render() => Ui.Run(() =>
    {
        var shell = new MainWindowViewModel(_env.Services, new DialogHost());
        var window = new MainWindow { DataContext = shell, Width = 1360, Height = 860 };
        window.Show();
        foreach (var key in new[] { "home", "games", "modlists", "downloads" })
        {
            shell.SelectedNav = shell.NavItems.Single(n => n.Key == key);
            Ui.Wait(shell.CurrentPage!.LoadAsync());
            Capture(window, $"empty-{key}");
            AssertInteractiveControlsLabelled(window, $"empty {key}");
        }

        window.Close();
    });

    /// <summary>Every page at a small and a large window, plus the collapsed sidebar; the shell collapses itself when narrow.</summary>
    [Fact]
    public Task Pages_RenderAtSeveralSizes() => Ui.Run(() =>
    {
        var gameId = Seed();

        // Content for Downloads (one done, one failed) and Modlists (a saved revision).
        Ui.Wait(_env.Services.Jobs.Run("Install Weather Plus", (_, _, _) => { }, source: "Local file"));
        Ui.Wait(_env.Services.Jobs.Run("Install Broken Mod", (_, _, _) => throw new ModIt.Core.ModItException("The archive is damaged (CRC error in data/a.esp)."), source: "Thunderstore"));
        var modlist = Path.Combine(_env.Root, "main.mwlist");
        _env.Core.Modlists.Export(gameId, "Main", modlist);
        _env.Services.Notifications.Toasts.Clear(); // keep the screenshots unobstructed

        var shell = new MainWindowViewModel(_env.Services, new DialogHost());
        foreach (var (w, h) in new[] { (1024, 700), (1600, 1000) })
        {
            var window = new MainWindow { DataContext = shell, Width = w, Height = h };
            window.Show();
            Ui.Pump(TimeSpan.FromMilliseconds(100));
            Assert.Equal(w < 1120, shell.SidebarCollapsed);
            foreach (var item in shell.NavItems)
            {
                shell.SelectedNav = item;
                Ui.Wait(shell.CurrentPage!.LoadAsync());
                Capture(window, $"{w}x{h}-page-{item.Key}");
            }

            shell.OpenGame(gameId);
            var ws = (GameWorkspaceViewModel)shell.CurrentPage!;
            Ui.Wait(ws.LoadAsync());
            ws.SelectedSection = ws.Sections.First(s => s.Kind == "mods");
            Capture(window, $"{w}x{h}-workspace-mods");
            window.Close();
        }

        // Downloads tabs with real history.
        var big = new MainWindow { DataContext = shell, Width = 1360, Height = 860 };
        big.Show();
        shell.SelectedNav = shell.NavItems.Single(n => n.Key == "downloads");
        var downloads = (DownloadsViewModel)shell.CurrentPage!;
        Ui.Wait(downloads.LoadAsync());
        downloads.SelectedTab = "Completed";
        Capture(big, "downloads-completed");
        downloads.SelectedTab = "Failed";
        Capture(big, "downloads-failed");
        AssertInteractiveControlsLabelled(big, "downloads failed");
        Assert.Single(_env.Services.Jobs.Problems);
        Assert.True(_env.Services.Jobs.Problems[0].CanRetry);

        // Modlists with a library entry and a comparison.
        shell.SelectedNav = shell.NavItems.Single(n => n.Key == "modlists");
        var modlists = (ModlistsViewModel)shell.CurrentPage!;
        Ui.Wait(modlists.LoadAsync());
        Assert.True(modlists.HasLibrary);
        Capture(big, "modlists-library");

        // Collapsed sidebar at a wide size.
        shell.UserCollapsed = true;
        shell.SelectedNav = shell.NavItems.Single(n => n.Key == "home");
        Ui.Wait(shell.CurrentPage!.LoadAsync());
        Capture(big, "collapsed-home");
        AssertInteractiveControlsLabelled(big, "collapsed sidebar");
        big.Close();
    });

    /// <summary>
    /// A game whose plugin manages several setups shows as one tile in My Games; it opens a page of setup tiles, each
    /// opening its workspace (whose Back returns there). Also the list of mods an import can't download, as text.
    /// </summary>
    [Fact]
    public Task GroupedGame_AndUnavailableList_Render() => Ui.Run(() =>
    {
        var blocks = new GroupedGameTypes();
        using var env = new DesktopTestEnv(gameTypes: blocks);
        var type = blocks.GameTypes[0];
        foreach (var (id, name, loader) in new[] { ("fab", "Speedy Fabric", "fabric"), ("neo", "Create Pack", "neoforge"), ("van", "Plain", "fabric") })
        {
            var folder = Path.Combine(env.Root, "instances", id);
            Directory.CreateDirectory(folder);
            env.Core.AddGame(type, name, folder, id, new Dictionary<string, string> { ["loader"] = loader, ["gameVersion"] = "1.21.1" });
            env.Core.CreateProfile(id, "Main");
        }

        env.Core.RegisterGame("other", "Other Game", GamesViewModel.FolderGamePluginId, new ModIt.Core.GameDefinition
        {
            Roots = new() { ["game"] = "" },
            DefaultInstallPlan = ModIt.Installation.InstallPlan.Everything("game"),
        });
        env.Core.AddInstallation("other", env.GameDir);

        var shell = new MainWindowViewModel(env.Services, new DialogHost());
        var window = new MainWindow { DataContext = shell, Width = 1360, Height = 860 };
        window.Show();
        shell.SelectedNav = shell.NavItems.Single(n => n.Key == "games");
        var games = (GamesViewModel)shell.CurrentPage!;
        Ui.Wait(games.LoadAsync());
        Assert.Equal(["Block Game: Java Edition", "Other Game"], games.Games.Select(g => g.Name).Order(StringComparer.Ordinal));
        var tile = games.Games.Single(g => g.IsGroup);
        Assert.Equal("3 modlists", tile.TypeName);
        Capture(window, "grouped-games");

        games.OpenGameCommand.Execute(tile);
        var group = Assert.IsType<GameGroupViewModel>(shell.CurrentPage);
        Ui.Wait(group.LoadAsync());
        Assert.Equal(["Create Pack", "Plain", "Speedy Fabric"], group.Instances.Select(i => i.Name).Order(StringComparer.Ordinal));
        Assert.Equal("Create new modlist", group.CreateText);
        Capture(window, "group-page");
        AssertInteractiveControlsLabelled(window, "group page");

        group.OpenInstanceCommand.Execute(group.Instances.Single(i => i.Name == "Speedy Fabric"));
        var ws = Assert.IsType<GameWorkspaceViewModel>(shell.CurrentPage);
        Ui.Wait(ws.LoadAsync());
        Assert.Equal("Block Game: Java Edition", ws.BackText);
        ws.BackCommand.Execute(null);
        Assert.IsType<GameGroupViewModel>(shell.CurrentPage);

        // Clicking the already-selected sidebar item goes back to that section's main page.
        var gamesItem = shell.NavItems.Single(n => n.Key == "games");
        shell.SidebarClicked(gamesItem);
        Assert.Same(games, shell.CurrentPage);
        shell.SidebarClicked(gamesItem); // already there: stays
        Assert.Same(games, shell.CurrentPage);

        shell.SelectedNav = shell.NavItems.Single(n => n.Key == "modlists");
        var modlists = (ModlistsViewModel)shell.CurrentPage!;
        Ui.Wait(modlists.LoadAsync());
        modlists.ShowUnavailable(
        [
            new ModIt.Core.UnavailableMod("Just Enough Items (JEI)", "Not on Modrinth; download it from CurseForge", "https://www.curseforge.com/minecraft/mc-mods/jei"),
            new ModIt.Core.UnavailableMod("Neo Only", "On Modrinth, but not for fabric 1.21.1", "https://www.curseforge.com/minecraft/mc-mods/neo-only"),
            new ModIt.Core.UnavailableMod("Faithful 32x", "Resource packs, shaders and other extras aren't imported", null),
        ]);
        Assert.Equal(
            "Just Enough Items (JEI) — Not on Modrinth; download it from CurseForge — https://www.curseforge.com/minecraft/mc-mods/jei" + Environment.NewLine +
            "Neo Only — On Modrinth, but not for fabric 1.21.1 — https://www.curseforge.com/minecraft/mc-mods/neo-only" + Environment.NewLine +
            "Faithful 32x — Resource packs, shaders and other extras aren't imported",
            modlists.UnavailableText);
        Capture(window, "modlists-unavailable");
        AssertInteractiveControlsLabelled(window, "unavailable list");
        Ui.Wait(modlists.CopyUnavailableCommand.ExecuteAsync(null));
        Assert.Equal(modlists.UnavailableText, env.Dialogs.CopiedText);
        window.Close();
    });

    /// <summary>A game type whose setups are grouped, like one per mod loader and version.</summary>
    private sealed class GroupedGameTypes : ModIt.Core.IGameIntegrations
    {
        public IReadOnlyList<ModIt.Core.GameTypeDescriptor> GameTypes { get; } =
        [
            new("test.blocks", "instance", "Block Game: Java Edition", "Setups with their own mods.", new Dictionary<string, string> { ["instance"] = "" }, "folder")
            {
                ManagedFolder = "BlockGame",
                InstanceTerm = "Modlist",
                Settings =
                [
                    new ModIt.Core.GameSetting("loader", "Mod loader", ["fabric", "neoforge"], "fabric", null),
                    new ModIt.Core.GameSetting("gameVersion", "Version", [], "1.21.1", null),
                ],
            },
        ];

        public bool IsAvailable(string pluginId) => true;

        public ModIt.Core.InstallPlanProposal PlanInstall(string pluginId, string gameType, string extractedRoot, IReadOnlyList<string> files, string archiveFileName,
            string? packageHint, IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken) =>
            new(ModIt.Installation.InstallPlan.Everything("instance"), null, null, []);
    }

    [Fact]
    public Task LightTheme_Renders() => Ui.Run(() =>
    {
        Seed();
        Avalonia.Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        try
        {
            var shell = new MainWindowViewModel(_env.Services, new DialogHost());
            var window = new MainWindow { DataContext = shell, Width = 1320, Height = 840 };
            window.Show();
            shell.OpenGame("sample-game");
            var ws = (GameWorkspaceViewModel)shell.CurrentPage!;
            Ui.Wait(ws.LoadAsync());
            ws.SelectedSection = ws.Sections[1];
            Capture(window, "light-workspace-mods");
            window.Close();
        }
        finally
        {
            Avalonia.Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        }
    });

    /// <summary>The Upload Mods page with two repositories and a filled-in form (MODIT_SCREENSHOTS=dir saves page-upload-filled.png).</summary>
    [Fact]
    public Task UploadPage_RendersRepositoriesAndForm() => Ui.Run(() =>
    {
        using var env = new DesktopTestEnv(withPlugins: true, withUploadSource: true);
        env.Plugins!.SetSettingsAsync("modit.source.github", new Dictionary<string, string> { ["repositories"] = "alex/our-mods\nsam/sam-mods" }).GetAwaiter().GetResult();
        env.Core.AddGame(env.Core.Integrations.GameTypes.Single(t => t.PluginId == "modit.game.generic"), "R.E.P.O. (test)", env.GameDir, "test-game");

        var vm = new UploadViewModel(env.Services);
        Ui.Wait(vm.LoadAsync());
        Assert.True(vm.Available);
        Assert.Equal(["alex/our-mods", "sam/sam-mods"], vm.Repositories.Select(r => r.Name));
        Assert.Equal("alex/our-mods", vm.SelectedRepository?.Name);
        Assert.NotNull(vm.SelectedGame); // the only game is preselected
        vm.FilePath = env.MakeZip("Patpack-1.3.3", ("manifest.json", "{}"));
        vm.ModName = "Patpack";
        vm.Version = "1.3.3";
        vm.RequiresText = "Friends who install it also get: BepInEx-BepInExPack-5.4.2305, Zehs-REPOLib-4.5.1";

        var window = new Window { Content = new UploadView { DataContext = vm }, Width = 1100, Height = 1000 };
        window.Show();
        Capture(window, "page-upload-filled");
        AssertInteractiveControlsLabelled(window, "upload page");
        window.Close();
    });

    private static void Capture(Window window, string name)
    {
        Ui.Pump(TimeSpan.FromMilliseconds(300)); // page cross-fade + layout
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var dir = Environment.GetEnvironmentVariable("MODIT_SCREENSHOTS");
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
#pragma warning disable CS0618 // PNG is the default encoding; the options overload adds nothing here
            frame!.Save(Path.Combine(dir, name + ".png"));
#pragma warning restore CS0618
        }
    }

    /// <summary>Every visible button, checkbox, combo box and text box must expose a name to assistive technology.</summary>
    private static void AssertInteractiveControlsLabelled(Window window, string where)
    {
        var unlabelled = window.GetVisualDescendants()
            .OfType<Control>()
            .Where(c => c is Button or CheckBox or ComboBox or TextBox && c.IsEffectivelyVisible)
            .Where(c => string.IsNullOrWhiteSpace(AutomationProperties.GetName(c)) && !HasTextContent(c))
            .Select(c => $"{c.GetType().Name}({c.Name})")
            .ToList();
        Assert.True(unlabelled.Count == 0, $"Unlabelled controls on '{where}': {string.Join(", ", unlabelled)}");
    }

    private static bool HasTextContent(Control c) =>
        c is ContentControl { Content: string s } && !string.IsNullOrWhiteSpace(s) ||
        c.GetLogicalDescendants().OfType<TextBlock>().Any(t => !string.IsNullOrWhiteSpace(t.Text));
}
