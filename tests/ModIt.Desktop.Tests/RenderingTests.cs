using Avalonia;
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

    /// <summary>A running deploy's progress shows on the modlist's page, also when the page is opened again meanwhile, and goes at the end.</summary>
    [Fact]
    public Task Deploy_ShowsItsProgress_OnTheModlistPage() => Ui.Run(() =>
    {
        var gameId = Seed();
        var shell = new MainWindowViewModel(_env.Services, new DialogHost());
        var window = new MainWindow { DataContext = shell, Width = 1320, Height = 840 };
        window.Show();
        shell.OpenGame(gameId);
        var ws = (GameWorkspaceViewModel)shell.CurrentPage!;
        Ui.Wait(ws.LoadAsync());
        DeployProgress? Shown() => window.GetVisualDescendants().OfType<DeployProgress>().SingleOrDefault(p => p.IsEffectivelyVisible);
        Assert.Null(Shown());
        Ui.Wait(ws.DeployCommand.ExecuteAsync(null));
        Assert.Equal(("Deploy Main", JobState.Succeeded, gameId), (ws.Deploying!.Title, ws.Deploying.State, ws.Deploying.DeploysGame));
        Ui.Pump(TimeSpan.FromMilliseconds(50));
        Assert.Null(Shown());

        // One that's partway, started before the page was opened.
        using var go = new ManualResetEventSlim();
        var running = _env.Services.Jobs.Run("Deploy Main", (_, progress, _) =>
        {
            progress.Report(new ModIt.Installation.JobProgress("prepare", 0, 0));
            go.Wait();
        }, started: job => job.DeploysGame = gameId);
        shell.OpenGame(gameId);
        ws = (GameWorkspaceViewModel)shell.CurrentPage!;
        Ui.Wait(ws.LoadAsync());
        WaitUntil(() => ws.Deploying is { Stage: "prepare" });
        Assert.True(ws.Deploying!.IsIndeterminate);
        Assert.False(ws.DeployCommand.CanExecute(null));
        Assert.NotNull(Shown());
        ws.Deploying.Report(new ModIt.Installation.JobProgress("deploy", 1234, 5000));
        Capture(window, "deploy-progress");
        AssertInteractiveControlsLabelled(window, "deploy progress");
        Assert.Equal(("Deploying files", "1234 of 5000"), (ws.Deploying.StageText, ws.Deploying.CountText!.Replace(",", "", StringComparison.Ordinal)));
        Assert.Equal(24.68, Shown()!.GetVisualDescendants().OfType<ProgressBar>().Single().Value, 2);
        ws.SelectedSection = ws.Sections.First(s => s.Kind == "mods");
        window.Width = 1024;
        window.Height = 700;
        Capture(window, "deploy-progress-mods-small");
        Assert.NotNull(Shown());

        go.Set();
        Ui.Wait(running);
        WaitUntil(() => Shown() is null && ws.DeployCommand.CanExecute(null));
        window.Close();
    });

    /// <summary>The Mods tab's INI files and the popup that edits one: ready to type, asks before losing changes, Ctrl+S saves.</summary>
    [Fact]
    public Task IniFiles_Render_AndEditInAPopup() => Ui.Run(() =>
    {
        _env.Core.AddGame(new ModIt.Core.GameTypeDescriptor("test.inis", "inis", "INI Game", null, new Dictionary<string, string> { ["game"] = "" }, "folder"), "INI Game", _env.GameDir, "inis");
        _env.Core.CreateProfile("inis", "Main");
        var text = string.Join("\r\n", Enumerable.Range(1, 60).Select(i => $"; Setting {i} of this mod\r\nbSetting{i}=0"));
        foreach (var (mod, files) in new[]
        {
            ("Live Leg Loss", new[] { ("SKSE/Plugins/LiveLegLoss.ini", text), ("Source/plugin/LiveLegLoss.ini", text) }),
            ("Display Tweaks", [("SKSE/Plugins/DisplayTweaks.ini", text)]),
            ("Skeleton Extended", [("SKSE/Plugins/A rather long settings file name.ini", text)]),
        })
        {
            _env.Core.InstallMod("inis", _env.MakeZip(mod, files), mod, "1.0", ModIt.Installation.InstallPlan.Everything("game"));
            _env.Core.AddModToProfile("inis", "Main", mod);
        }

        var host = new DialogHost();
        var shell = new MainWindowViewModel(_env.Services, host);
        var window = new MainWindow { DataContext = shell, Width = 1320, Height = 840 };
        window.Show();
        shell.OpenGame("inis");
        var ws = (GameWorkspaceViewModel)shell.CurrentPage!;
        Ui.Wait(ws.LoadAsync());
        ws.SelectedSection = ws.Sections.Single(s => s.Title == "Mods");
        WaitUntil(() => ws.VisibleInis.Count == 4);
        Capture(window, "ini-files");
        AssertInteractiveControlsLabelled(window, "INI files");
        window.Width = 1024;
        window.Height = 700;
        ws.IniSearch = "leg";
        Assert.Equal(2, ws.VisibleInis.Count);
        Capture(window, "ini-files-search-small");

        var row = ws.VisibleInis[0];
        var opened = _env.Core.OpenIni("inis", "Main", row.Ini);
        var editor = new IniEditorViewModel(row.FileName, row.Mod.Title, opened with { Note = "This mod is turned off, so the game doesn't use this file." },
            (from, t) => Task.FromResult(_env.Core.SaveIni("inis", "Main", from, t)));
        var pending = host.EditIniAsync(editor);
        Capture(window, "ini-editor-small");
        window.Width = 1320;
        window.Height = 840;
        window.KeyTextInput("x");
        Assert.True(editor.HasChanges);
        Assert.StartsWith("x; Setting 1", editor.Text, StringComparison.Ordinal); // typed at the top, without a click first
        Capture(window, "ini-editor");
        AssertInteractiveControlsLabelled(window, "INI editor");
        window.KeyPressQwerty(Avalonia.Input.PhysicalKey.Escape, Avalonia.Input.RawInputModifiers.None);
        Assert.True(editor.IsConfirming);
        Capture(window, "ini-editor-unsaved");
        editor.KeepEditingCommand.Execute(null);
        window.KeyPressQwerty(Avalonia.Input.PhysicalKey.S, Avalonia.Input.RawInputModifiers.Control);
        Assert.False(editor.HasChanges);
        Assert.StartsWith("x; Setting 1", File.ReadAllText(opened.Path), StringComparison.Ordinal);
        Assert.False(pending.IsCompleted); // still open
        editor.CloseCommand.Execute(null);
        Ui.Wait(pending);
        Assert.Null(host.Ini);
        window.Close();
    });

    /// <summary>A mod's FOMOD installer: the wizard renders, keeps each group's rule, steps forward and back, and finishes with the choices.</summary>
    [Fact]
    public Task FomodWizard_Renders_AndFinishesWithTheChoices() => Ui.Run(() =>
    {
        const string config = """
            <config><moduleName>Better Things</moduleName>
              <installSteps order="Explicit">
                <installStep name="Textures"><optionalFileGroups order="Explicit"><group name="Style" type="SelectExactlyOne"><plugins order="Explicit">
                  <plugin name="Bright"><description>Brighter colours, for daytime screenshots.</description><files><folder source="a" destination="" /></files><typeDescriptor><type name="Optional" /></typeDescriptor></plugin>
                  <plugin name="Dark"><description>Darker, closer to the original.</description><files><folder source="b" destination="" /></files><typeDescriptor><type name="Recommended" /></typeDescriptor></plugin>
                </plugins></group>
                <group name="Extras" type="SelectAny"><plugins order="Explicit">
                  <plugin name="Fishing patch"><description>Needs the fishing add-on.</description><typeDescriptor><type name="NotUsable" /></typeDescriptor></plugin>
                  <plugin name="Readme"><description>The author's notes.</description><typeDescriptor><type name="Optional" /></typeDescriptor></plugin>
                </plugins></group></optionalFileGroups></installStep>
                <installStep name="Finishing touches"><optionalFileGroups><group name="Sounds" type="SelectAtMostOne"><plugins order="Explicit">
                  <plugin name="Quiet"><description /><typeDescriptor><type name="Optional" /></typeDescriptor></plugin>
                </plugins></group></optionalFileGroups></installStep>
              </installSteps></config>
            """;
        var session = new ModIt.Installation.Fomod.FomodSession(ModIt.Installation.Fomod.FomodReader.Read(System.Text.Encoding.UTF8.GetBytes(config)));
        var shell = new MainWindowViewModel(_env.Services, new DialogHost());
        var window = new MainWindow { DataContext = shell, Width = 1320, Height = 840 };
        window.Show();

        var wizard = new FomodWizardViewModel(session, _ => null);
        var pending = shell.DialogHost.ShowFomodAsync(wizard);
        Assert.Equal("Textures", wizard.StepTitle);
        Assert.Equal("Step 1 of 2", wizard.StepCaption);
        var style = wizard.Groups[0].Options;
        Assert.True(style[1].IsChosen); // recommended
        Assert.Equal("Recommended", style[1].Label);
        Assert.False(wizard.Groups[1].Options[0].CanChange); // not usable
        style[0].IsChosen = true;
        Assert.False(style[1].IsChosen); // one of a pick-one group
        Assert.Equal("Bright", wizard.Highlight!.Name);
        Capture(window, "fomod-wizard");
        AssertInteractiveControlsLabelled(window, "fomod-wizard");

        wizard.NextCommand.Execute(null);
        Assert.Equal("Finishing touches", wizard.StepTitle);
        Assert.Equal("Install", wizard.NextText);
        wizard.BackCommand.Execute(null);
        Assert.True(wizard.Groups[0].Options[0].IsChosen); // kept
        wizard.NextCommand.Execute(null);
        wizard.NextCommand.Execute(null);
        Assert.True(Ui.Wait(pending));
        Assert.Null(shell.DialogHost.Fomod);
        Assert.Equal(["Bright"], session.Choices().Steps[0].Groups[0].Options);
        window.Close();
    });

    /// <summary>Empty library: Home, My Games and Downloads show their empty states.</summary>
    [Fact]
    public Task EmptyStates_Render() => Ui.Run(() =>
    {
        var shell = new MainWindowViewModel(_env.Services, new DialogHost());
        var window = new MainWindow { DataContext = shell, Width = 1360, Height = 860 };
        window.Show();
        foreach (var key in new[] { "home", "games", "downloads" })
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
        Directory.CreateDirectory(Path.Combine(env.Root, "home", "runtimes", "BlockGame", "Install"));
        blocks.Official = new ModIt.Core.GameArtworkFiles(Path.Combine(AppContext.BaseDirectory, "art", "game.png"), RenderLogo(Path.Combine(env.Root, "logo.png")), null);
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
        Assert.All(games.Games, g => Assert.True(g.IsGroup)); // every game opens its page of modlists
        var tile = games.Games.Single(g => g.Name == "Block Game: Java Edition");
        Assert.Equal("3 modlists", tile.TypeName);
        Assert.Equal("0 modlists", games.Games.Single(g => g.Name == "Other Game").TypeName);

        // Upload Files lists games (not each modlist), then the chosen game's modlists.
        var uploadGames = UploadViewModel.UploadGames(env.Core);
        Assert.Equal(["Block Game: Java Edition", "Other Game"], uploadGames.Select(g => g.Name));
        Assert.Equal(["Create Pack", "Plain", "Speedy Fabric"], uploadGames[0].Modlists.Select(m => m.Name));
        Assert.All(uploadGames[0].Modlists, m => Assert.Equal("Main", m.Profile));
        Assert.Empty(uploadGames[1].Modlists);
        Capture(window, "grouped-games");

        games.OpenGameCommand.Execute(tile);
        var group = Assert.IsType<GameGroupViewModel>(shell.CurrentPage);
        Ui.Wait(group.LoadAsync());
        Assert.Equal(["Create Pack", "Plain", "Speedy Fabric"], group.Instances.Select(i => i.Name).Order(StringComparer.Ordinal));
        Assert.Equal("New modlist", group.CreateText);
        Capture(window, "group-page");
        AssertInteractiveControlsLabelled(window, "group page");

        group.OpenInstanceCommand.Execute(group.Instances.Single(i => i.Name == "Speedy Fabric"));
        var ws = Assert.IsType<GameWorkspaceViewModel>(shell.CurrentPage);
        Ui.Wait(ws.LoadAsync());
        Assert.Equal("Block Game: Java Edition", ws.BackText);
        Assert.Equal("Speedy Fabric", ws.HeroTitle);
        ws.BackCommand.Execute(null);
        Assert.IsType<GameGroupViewModel>(shell.CurrentPage);

        // A game with one folder has modlists too: its profiles, made, opened and deleted the same way.
        shell.SidebarClicked(shell.NavItems.Single(n => n.Key == "games"));
        Assert.Same(games, shell.CurrentPage);
        Ui.Wait(games.LoadAsync());
        games.OpenGameCommand.Execute(games.Games.Single(g => g.Name == "Other Game"));
        var other = Assert.IsType<GameGroupViewModel>(shell.CurrentPage);
        Ui.Wait(other.LoadAsync());
        Assert.True(other is { IsSingleGame: true, IsEmpty: true });
        Assert.Equal(("Other Game", "New modlist"), (other.Title, other.CreateText));
        env.Dialogs.Prompts.Enqueue("Vanilla plus");
        Ui.Wait(other.CreateCommand.ExecuteAsync(null));
        var single = Assert.IsType<GameWorkspaceViewModel>(shell.CurrentPage); // the new modlist opens
        Ui.Wait(single.LoadAsync());
        Assert.Equal(("Vanilla plus", "Other Game"), (single.HeroTitle, single.BackText));
        env.Core.CreateProfile("other", "Hardcore");
        single.BackCommand.Execute(null);
        other = Assert.IsType<GameGroupViewModel>(shell.CurrentPage);
        Ui.Wait(other.LoadAsync());
        Assert.Equal(["Hardcore", "Vanilla plus"], other.Instances.Select(i => i.Name));
        Capture(window, "single-game-modlists");
        AssertInteractiveControlsLabelled(window, "single game modlists");

        // Share mode (the button highlighted, each modlist offering to be shared) and the group's shared modlists.
        other.ToggleSharingCommand.Execute(null);
        Capture(window, "share-mode");
        AssertInteractiveControlsLabelled(window, "share mode");
        other.ToggleSharingCommand.Execute(null);
        Ui.Wait(other.ToggleSharedCommand.ExecuteAsync(null));
        Assert.Contains("Repositories page", other.SharedStatus, StringComparison.Ordinal); // no repository added in this test
        Capture(window, "shared-modlists");
        Ui.Wait(other.ToggleSharedCommand.ExecuteAsync(null));
        other.OpenInstanceCommand.Execute(other.Instances[0]);
        single = Assert.IsType<GameWorkspaceViewModel>(shell.CurrentPage);
        Ui.Wait(single.LoadAsync());
        Assert.Equal("Hardcore", single.SelectedProfile?.Name); // the one clicked, not the first
        Capture(window, "single-game-workspace");
        AssertInteractiveControlsLabelled(window, "single game workspace");
        env.Dialogs.Confirms.Enqueue(true);
        Ui.Wait(single.DeleteModlistCommand.ExecuteAsync(null));
        other = Assert.IsType<GameGroupViewModel>(shell.CurrentPage);
        Ui.Wait(other.LoadAsync());
        Assert.Equal(["Vanilla plus"], other.Instances.Select(i => i.Name));

        // Clicking the already-selected sidebar item goes back to that section's main page.
        var gamesItem = shell.NavItems.Single(n => n.Key == "games");
        shell.SidebarClicked(gamesItem);
        Assert.Same(games, shell.CurrentPage);
        shell.SidebarClicked(gamesItem); // already there: stays
        Assert.Same(games, shell.CurrentPage);

        // The list of mods a pack can't download, as copied for pasting anywhere.
        IReadOnlyList<ModIt.Core.UnavailableMod> unavailable =
        [
            new ModIt.Core.UnavailableMod("Just Enough Items (JEI)", "Not on Modrinth; download it from CurseForge", "https://www.curseforge.com/minecraft/mc-mods/jei"),
            new ModIt.Core.UnavailableMod("Neo Only", "On Modrinth, but not for fabric 1.21.1", "https://www.curseforge.com/minecraft/mc-mods/neo-only"),
            new ModIt.Core.UnavailableMod("Faithful 32x", "Resource packs, shaders and other extras aren't imported", null),
        ];
        Assert.Equal(
            "Just Enough Items (JEI) — Not on Modrinth; download it from CurseForge — https://www.curseforge.com/minecraft/mc-mods/jei" + Environment.NewLine +
            "Neo Only — On Modrinth, but not for fabric 1.21.1 — https://www.curseforge.com/minecraft/mc-mods/neo-only" + Environment.NewLine +
            "Faithful 32x — Resource packs, shaders and other extras aren't imported",
            UnavailableList.Format(unavailable.Select(u => (u.Name, u.Reason, u.Url))));
        window.Close();
    });

    /// <summary>
    /// Every skin over the real window: pages and a dialog render with labelled controls, and nothing moves: the sidebar
    /// items, cards and tiles are exactly where ModIt's own skin puts them (with MODIT_SCREENSHOTS, a picture of each).
    /// </summary>
    [Fact]
    public Task EverySkin_Renders_WithoutMovingAnything() => Ui.Run(() =>
    {
        var app = Avalonia.Application.Current!;
        var gameId = Seed();
        var shell = new MainWindowViewModel(_env.Services, new DialogHost());
        var window = new MainWindow { DataContext = shell, Width = 1320, Height = 840 };
        window.Show();
        try
        {
            var content = window.FindControl<Grid>("ContentRoot")!;
            List<Avalonia.Rect> Layout() => content.GetVisualDescendants().OfType<Control>()
                .Where(c => c is ListBoxItem || (c is Border b && (b.Classes.Contains("card") || b.Classes.Contains("surface"))) || (c is Button t && t.Classes.Contains("tile")))
                .Select(c => Avalonia.VisualExtensions.TranslatePoint(c, default, content) is { } p ? new Avalonia.Rect(p, c.Bounds.Size) : default).ToList();

            Dictionary<string, List<Avalonia.Rect>>? reference = null;
            foreach (var skin in ModIt.UI.Skins.SkinCatalog.All)
            {
                ModIt.UI.Skins.SkinCatalog.Apply(app, skin, Avalonia.Styling.ThemeVariant.Dark);
                // A skin that draws its own frame takes the frame from the window, as Windows' own does: the window is
                // that much bigger, so the content has the same room, and must then lay out exactly the same.
                Ui.Pump(TimeSpan.FromMilliseconds(50));
                var frame = window.WindowFrame.BorderThickness;
                var titleBar = window.TitleBar.IsVisible ? window.TitleBar.Height : 0;
                window.Width = 1320 + frame.Left + frame.Right;
                window.Height = 840 + frame.Top + frame.Bottom + titleBar;
                Assert.Equal(window.DrawsOwnFrame, skin.Id == "aero");
                Assert.Equal(window.DrawsOwnFrame, window.TitleBar.IsVisible);
                var layouts = new Dictionary<string, List<Avalonia.Rect>>();

                shell.SelectedNav = shell.NavItems.Single(n => n.Key == "home");
                Ui.Wait(shell.CurrentPage!.LoadAsync());
                Capture(window, $"skin-{skin.Id}-home");
                layouts["home"] = Layout();

                shell.OpenGame(gameId);
                var ws = Assert.IsType<GameWorkspaceViewModel>(shell.CurrentPage);
                Ui.Wait(ws.LoadAsync());
                ws.SelectedSection = ws.Sections.First(s => s.Id == "mods");
                Capture(window, $"skin-{skin.Id}-mods");
                AssertInteractiveControlsLabelled(window, $"{skin.Id} mods");
                layouts["mods"] = Layout();

                shell.SelectedNav = shell.NavItems.Single(n => n.Key == "settings");
                Ui.Wait(shell.CurrentPage!.LoadAsync());
                Capture(window, $"skin-{skin.Id}-settings");
                layouts["settings"] = Layout();

                var pending = shell.DialogHost.ShowAsync(new DialogViewModel { Title = "Remove all deployed mods?", Message = "Originals are restored.", ConfirmText = "Remove" });
                Capture(window, $"skin-{skin.Id}-dialog");
                shell.DialogHost.Current!.CancelCommand.Execute(null);
                Ui.Wait(pending);

                if (reference is null)
                {
                    reference = layouts;
                }
                else
                {
                    foreach (var (page, rects) in layouts)
                    {
                        Assert.True(reference[page].SequenceEqual(rects), $"{skin.Id}: something moved or resized on {page}");
                    }
                }
            }
        }
        finally
        {
            app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
            window.Close();
        }
    });

    /// <summary>Opening a game on My Games, then one of its modlists, sounds like a side tab: the same click.</summary>
    [Fact]
    public Task OpeningAGameOrModlist_PlaysTheTabClick() => Ui.Run(() =>
    {
        var gameId = Seed();
        var shell = new MainWindowViewModel(_env.Services, new DialogHost());
        shell.SelectedNav = shell.NavItems.Single(n => n.Key == "games");
        var games = Assert.IsType<GamesViewModel>(shell.CurrentPage);
        Ui.Wait(games.LoadAsync());
        _env.SoundsPlayed.Played.Clear();

        games.OpenGameCommand.Execute(Assert.Single(games.Games));
        Assert.Equal([UiSound.TabClick], _env.SoundsPlayed.Played);

        var page = Assert.IsType<GameGroupViewModel>(shell.CurrentPage);
        Ui.Wait(page.LoadAsync());
        Ui.Wait(page.OpenInstanceCommand.ExecuteAsync(page.Instances.First(i => i.Name == "Main")));
        Assert.Equal([UiSound.TabClick, UiSound.TabClick], _env.SoundsPlayed.Played);
        Assert.IsType<GameWorkspaceViewModel>(shell.CurrentPage);
        Assert.Equal(gameId, ((GameWorkspaceViewModel)shell.CurrentPage!).GameId);
    });

    /// <summary>
    /// A game whose modlists each have a folder (instances) is added like any other game: no modlist is made or asked
    /// for. My Games shows its tile ("No modlists yet"), its page offers New and Import, and removing it takes it off.
    /// </summary>
    [Fact]
    public Task AGameOfInstances_IsAddedLikeAnyOther_WithoutAModlist() => Ui.Run(() =>
    {
        var blocks = new GroupedGameTypes();
        using var env = new DesktopTestEnv(gameTypes: blocks);
        var key = blocks.GameTypes[0].Key;
        var shell = new MainWindowViewModel(env.Services, new DialogHost());
        var window = new MainWindow { DataContext = shell, Width = 1360, Height = 860 };
        window.Show();
        shell.SelectedNav = shell.NavItems.Single(n => n.Key == "games");
        var games = Assert.IsType<GamesViewModel>(shell.CurrentPage);
        Ui.Wait(games.LoadAsync());
        games.OpenSupportedGamesCommand.Execute(null);
        var supported = Assert.IsType<SupportedGamesViewModel>(shell.CurrentPage);
        Ui.Wait(supported.LoadAsync());

        Ui.Wait(supported.AddCommand.ExecuteAsync(supported.Games.Single(g => g.Name == "Block Game: Java Edition")));
        Assert.Empty(env.Dialogs.ChooseCalls); // nothing asked: no modlist to create or import
        Assert.Empty(env.Core.Library.ListGames());
        Assert.Contains(key, env.Core.AddedGameTypes());

        games = Assert.IsType<GamesViewModel>(shell.CurrentPage);
        Ui.Wait(games.LoadAsync());
        var tile = Assert.Single(games.Games);
        Assert.Equal(("Block Game: Java Edition", "No modlists yet", key), (tile.Name, tile.TypeName, tile.GroupKey));
        Capture(window, "games-added-without-modlists");

        supported = new SupportedGamesViewModel(env.Services);
        Ui.Wait(supported.LoadAsync());
        Assert.True(supported.Games.Single(g => g.Name == "Block Game: Java Edition").IsAdded);

        var page = new GameGroupViewModel(env.Services, key);
        Ui.Wait(page.LoadAsync());
        Assert.False(page.HasInstances);

        env.Dialogs.Confirms.Enqueue(true);
        Ui.Wait(games.RemoveGameCommand.ExecuteAsync(tile));
        Assert.DoesNotContain(key, env.Core.AddedGameTypes());
        Assert.Empty(games.Games);
        window.Close();
    });

    /// <summary>
    /// Add a game opens Supported Games, a page inside My Games with a tile per game (added ones greyed out); leaving it
    /// by the sidebar returns to My Games. Each game in My Games has Browse local files and Remove game on right-click.
    /// </summary>
    [Fact]
    public Task SupportedGames_Page_AndGameRightClickMenu() => Ui.Run(() =>
    {
        var blocks = new GroupedGameTypes();
        // A store game (not installed here), and a kind of game that is any folder, which Supported Games doesn't list.
        ModIt.Core.GameTypeDescriptor storeGame = new("test.store", "store", "Store Game", "A store game.", new Dictionary<string, string> { ["game"] = "" }, "folder") { SteamAppId = "999999991" };
        ModIt.Core.GameTypeDescriptor anyFolder = new("test.folders", "folder", "Any Folder", "Any folder.", new Dictionary<string, string> { ["game"] = "" }, "folder");
        blocks = new GroupedGameTypes { GameTypes = [blocks.GameTypes[0], storeGame, anyFolder] };
        using var env = new DesktopTestEnv(gameTypes: blocks);
        Directory.CreateDirectory(Path.Combine(env.Root, "home", "runtimes", "BlockGame", "Install"));
        blocks.Official = new ModIt.Core.GameArtworkFiles(Path.Combine(AppContext.BaseDirectory, "art", "game.png"), RenderLogo(Path.Combine(env.Root, "logo.png")), null);
        var blockType = blocks.GameTypes[0];
        var instance = Path.Combine(env.Root, "instances", "fab");
        Directory.CreateDirectory(instance);
        env.Core.AddGame(blockType, "Speedy Fabric", instance, "fab", new Dictionary<string, string> { ["loader"] = "fabric", ["gameVersion"] = "1.21.1" });

        var shell = new MainWindowViewModel(env.Services, new DialogHost());
        var window = new MainWindow { DataContext = shell, Width = 1360, Height = 860 };
        window.Show();
        var gamesItem = shell.NavItems.Single(n => n.Key == "games");
        shell.SelectedNav = gamesItem;
        var games = Assert.IsType<GamesViewModel>(shell.CurrentPage);
        Ui.Wait(games.LoadAsync());

        // Add a game: its own page, one tile per supported game; the one already added is greyed out.
        games.OpenSupportedGamesCommand.Execute(null);
        var supported = Assert.IsType<SupportedGamesViewModel>(shell.CurrentPage);
        Assert.Same(gamesItem, shell.SelectedNav); // still inside My Games
        Ui.Wait(supported.LoadAsync());
        Assert.Equal(["Store Game", "Block Game: Java Edition"], supported.Games.Select(g => g.Name)); // no "any folder" tile
        var added = supported.Games[1];
        Assert.True(added.IsAdded);
        Assert.Equal(("Already Added", "Already added"), (added.HoverText, added.Detail));
        Assert.True(added is { HasTitleLogo: true, ShowsName: false }); // the game's logo is its title: not written twice
        var addable = supported.Games[0];
        Assert.False(addable.IsAdded);
        Assert.Equal(("Add game", "Choose its install folder"), (addable.HoverText, addable.Detail));
        Assert.True(addable.ShowsName); // no picture: the name is written
        Capture(window, "supported-games");
        AssertInteractiveControlsLabelled(window, "supported games");
        Ui.Wait(supported.AddCommand.ExecuteAsync(added)); // already added: nothing to do
        Assert.Empty(env.Dialogs.ConfirmTitles);
        Assert.Same(supported, shell.CurrentPage);

        // Clicking My Games in the sidebar goes back; so does leaving for another page and coming back.
        shell.SidebarClicked(gamesItem);
        Assert.Equal([UiSound.TabClick], env.SoundsPlayed.Played); // a side tab: its click sound
        Assert.Same(games, shell.CurrentPage);
        games.OpenSupportedGamesCommand.Execute(null);
        Assert.IsType<SupportedGamesViewModel>(shell.CurrentPage);
        shell.SelectedNav = shell.NavItems.Single(n => n.Key == "downloads");
        shell.SelectedNav = gamesItem;
        Assert.Same(games, shell.CurrentPage);
        shell.Navigate("games/add"); // Home's Add a game
        supported = Assert.IsType<SupportedGamesViewModel>(shell.CurrentPage);
        Ui.Wait(supported.LoadAsync());

        // Adding a game: its folder, its name, then back to My Games with it there.
        var folder = Path.Combine(env.Root, "anyfolder");
        Directory.CreateDirectory(folder);
        env.Dialogs.Folders.Enqueue(folder);
        env.Dialogs.Prompts.Enqueue("My Folder Game");
        Ui.Wait(supported.AddCommand.ExecuteAsync(supported.Games.Single(g => g.Name == "Store Game")));
        Assert.Same(games, shell.CurrentPage);
        Ui.Wait(games.LoadAsync());
        Assert.Equal(["Block Game: Java Edition", "My Folder Game"], games.Games.Select(g => g.Name).Order(StringComparer.Ordinal));
        Assert.Equal([false, true], games.Games.OrderBy(g => g.Name, StringComparer.Ordinal).Select(g => g.ShowsName)); // the logo already names the first
        Assert.False(new GameSummary("x", "Store Game", "", "", 0, 0) { ArtworkHeader = "header.jpg", HeaderHasTitle = true }.ShowsName);
        // A store game's tile (e.g. its Steam header): the header already shows the title, so neither the logo nor the name is added.
        var storeTile = new GameSummary("x", "Store Game", "", "", 0, 0) { IsGroup = true, ArtworkHeader = "header.jpg", ArtworkLogo = "logo.png", HeaderHasTitle = true };
        Assert.False(storeTile.HasTitleLogo || storeTile.ShowsName);

        // Right-click: Browse local files opens the game's folder (for a game of setups, the folder that holds them).
        var folderTile = games.Games.Single(g => g.Name == "My Folder Game");
        var blockTile = games.Games.Single(g => g.Name == "Block Game: Java Edition");
        games.BrowseLocalFilesCommand.Execute(folderTile);
        games.BrowseLocalFilesCommand.Execute(blockTile);
        Assert.Equal([folder, env.Core.ManagedInstances(blockType)], env.Dialogs.OpenedFolders.Select(Path.GetFullPath)); // Games\<type>: its modlists

        // Remove game: a game of setups removes all of them (here keeping their folders); a game with one folder asks first.
        env.Dialogs.Choices.Enqueue(1);
        Ui.Wait(games.RemoveGameCommand.ExecuteAsync(blockTile));
        Assert.Equal(["My Folder Game"], games.Games.Select(g => g.Name));
        Assert.True(Directory.Exists(instance));
        env.Dialogs.Confirms.Enqueue(false);
        Ui.Wait(games.RemoveGameCommand.ExecuteAsync(folderTile));
        Assert.Single(games.Games);
        env.Dialogs.Confirms.Enqueue(true);
        Ui.Wait(games.RemoveGameCommand.ExecuteAsync(folderTile));
        Assert.Empty(games.Games);
        Assert.True(Directory.Exists(folder));
        window.Close();
    });

    /// <summary>Problems on the Overview each show their fixes as buttons; a fix runs and the problem goes away.</summary>
    [Fact]
    public Task Overview_ProblemsWithFixButtons_Render() => Ui.Run(() =>
    {
        var types = new GroupedGameTypes();
        using var env = new DesktopTestEnv(gameTypes: types);
        var type = env.Core.Integrations.GameTypes[0];
        var folder = Path.Combine(env.Root, "instances", "fab");
        Directory.CreateDirectory(folder);
        env.Core.AddGame(type, "Speedy Fabric", folder, "fab", new Dictionary<string, string> { ["loader"] = "fabric", ["gameVersion"] = "1.21.1" });
        env.Core.CreateProfile("fab", "Main");
        foreach (var name in new[] { "helper-old", "helper", "tweaks", "sodium" })
        {
            env.Core.InstallMod("fab", env.MakeZip(name, ("mods/" + name + ".jar", name)), name);
            env.Core.AddModToProfile("fab", "Main", name);
        }

        ModIt.Core.GameDiagnosticAction Remove(string label, params string[] mods) => new("remove", label, mods, null, null);
        types.Problems =
        [
            new("error", "duplicate-mod", "Helper is in the profile 2 times; keep only one.")
            {
                Details = "The game can only load one copy of Helper. These files are all in the profile: 1.1 (helper.jar); 1.0 (helper-old.jar). Keeping the newest is usually right.",
                Actions = [Remove("Keep 1.0", "helper"), Remove("Keep 1.1", "helper-old")],
            },
            new("error", "incompatible", "Sodium doesn't work with Veil older than 4.3.3, and Sable includes Veil 4.3.2.")
            {
                Details = "Sodium (sodium-neoforge-0.8.14-beta.3+mc1.21.1.jar) declares Veil older than 4.3.3 incompatible ((,4.3.3)). The profile has Veil 4.3.2 (bundled inside Sable, sable-neoforge-1.21.1-2.0.6.jar). " +
                          "Sodium says: “This version of Veil is incompatible with this version of Sodium. Please update Veil and/or the mod that includes it, such as Sable or Create Aeronautics.” " +
                          "Fixes: a Sable version that includes a newer Veil, a Sodium version without this rule, or removing one of them.",
                Actions = [new("change-version", "Change Sodium version", ["sodium"], "sodium", "works with veil 4.3.2"), Remove("Remove Nostalgic Tweaks", "tweaks"), Remove("Remove Sodium", "sodium")],
            },
            new("error", "missing-mod", "reeses_sodium_options is missing; Sodium Options API needs it.", "reeses_sodium_options")
            {
                Details = "The mod with the id \"reeses_sodium_options\" isn't in this profile, and these mods require it: Sodium Options API (sodiumoptionsapi.jar). Download it from the mod site, or remove the mods that need it.",
                Actions = [new("install", "Download reeses_sodium_options", [], "reeses_sodium_options", null)],
            },
        ];

        var shell = new MainWindowViewModel(env.Services, new DialogHost());
        var window = new MainWindow { DataContext = shell, Width = 1024, Height = 700 };
        window.Show();
        shell.OpenGame("fab");
        var ws = (GameWorkspaceViewModel)shell.CurrentPage!;
        Ui.Wait(ws.LoadAsync());
        WaitUntil(() => ws.Diagnostics.Count == 3);

        // Fixes ModIt can't do here are left out: no mod source, so no version change or download.
        Assert.Equal(["Keep 1.0", "Keep 1.1"], ws.Diagnostics[0].Actions.Select(a => a.Label));
        Assert.True(ws.Diagnostics[0].Actions[0].IsSuggested);
        Assert.Equal(["Remove Nostalgic Tweaks", "Remove Sodium"], ws.Diagnostics[1].Actions.Select(a => a.Label));
        Assert.False(ws.Diagnostics[2].HasActions);
        Capture(window, "workspace-overview-fixes");
        AssertInteractiveControlsLabelled(window, "overview with fixes");

        // The game's editable files are on the Settings tab (with its settings and where it's installed): the server list, open.
        WaitUntil(() => ws.Documents.Count == 2 && ws.Documents[0].Rows.Count == 2);
        ws.SelectedSection = ws.Sections.Single(s => s.Kind == "game-settings");
        ws.Documents[0].IsOpen = true;
        window.Width = 1360;
        window.Height = 1200;
        Capture(window, "workspace-settings-servers");
        AssertInteractiveControlsLabelled(window, "settings with servers");
        ws.Documents[0].IsOpen = false;
        ws.SelectedSection = ws.Sections[0];

        // Details: the longer explanation with file names and the mod's own words, opened on request.
        Assert.All(ws.Diagnostics, d => Assert.True(d.HasDetails));
        Assert.False(ws.Diagnostics[1].ShowDetails);
        ws.Diagnostics[1].ToggleDetailsCommand.Execute(null);
        Assert.Equal("Hide details", ws.Diagnostics[1].DetailsButtonText);
        window.Width = 1360;
        window.Height = 860;
        Capture(window, "workspace-overview-details");
        AssertInteractiveControlsLabelled(window, "overview with details");

        // The Settings tab: every setting at once; the loader and version shown but locked; memory as a list.
        ws.SelectedSection = ws.Sections.Single(s => s.Kind == "game-settings");
        Assert.True(ws.SettingsFields.Single(f => f.Key == "loader").IsLocked);
        Assert.True(ws.SettingsFields.Single(f => f.Key == "memory").IsChoice);
        Capture(window, "workspace-settings");
        AssertInteractiveControlsLabelled(window, "settings tab");

        // The Mods tab: cards like Get mods (mods added from a file show their initial and say so), with Version buttons.
        window.Width = 1024;
        window.Height = 700;
        ws.SelectedSection = ws.Sections.Single(s => s.Title == "Mods");
        WaitUntil(() => ws.VisibleMods.Count == 4);
        Assert.All(ws.VisibleMods, m => Assert.Equal("Added from a file.", m.Summary));
        Assert.All(ws.VisibleMods, m => Assert.False(m.IsExpanded)); // just names until opened
        Capture(window, "workspace-mods-collapsed");
        AssertInteractiveControlsLabelled(window, "mods collapsed");

        // Only a row's arrow shows its details, and hides them again; a click elsewhere on it just picks it.
        void ClickRow(string name, Func<ListBoxItem, Avalonia.Point> at)
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var row = window.GetVisualDescendants().OfType<ListBoxItem>().First(i => i.DataContext is ModRowViewModel m && m.Name == name);
            var point = at(row);
            window.MouseDown(point, Avalonia.Input.MouseButton.Left);
            window.MouseUp(point, Avalonia.Input.MouseButton.Left);
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        }

        Avalonia.Point Middle(ListBoxItem row) => row.TranslatePoint(new Avalonia.Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;
        Avalonia.Point Switch(ListBoxItem row)
        {
            var toggle = row.GetVisualDescendants().OfType<ToggleSwitch>().First();
            return toggle.TranslatePoint(new Avalonia.Point(toggle.Bounds.Width / 2, toggle.Bounds.Height / 2), window)!.Value;
        }

        Avalonia.Point Arrow(ListBoxItem row) => MiddleOf(window, ArrowOf(row));

        bool Open(string name) => ws.VisibleMods.Single(m => m.Name == name).IsExpanded;
        var (first, second) = (ws.VisibleMods[0].Name, ws.VisibleMods[1].Name);
        ClickRow(first, Middle);
        ClickRow(first, Middle); // nor a double-click
        Assert.False(Open(first));
        Assert.Equal(first, ws.SelectedMod?.Name);
        ClickRow(first, Arrow);
        Assert.True(Open(first));
        Assert.False(Open(second));
        ClickRow(first, Middle);
        Assert.True(Open(first));
        Capture(window, "workspace-mods-cards");
        AssertInteractiveControlsLabelled(window, "mods cards");
        ClickRow(second, Switch);
        Assert.False(Open(second));
        ClickRow(second, Switch);

        // Two quick clicks open and close it (the second counts, though it arrives as a double-click).
        ClickRow(second, Arrow);
        Assert.True(Open(second));
        ClickRow(second, Arrow);
        Assert.False(Open(second));

        // It stays open when the list is redrawn after a change, and closes on another click.
        Ui.Wait(ws.RefreshProfileAsync());
        Assert.True(Open(first));
        ClickRow(first, Arrow);
        Assert.False(Open(first));

        // Leaving the tab, checking for updates or loading the page again collapses every row.
        void Expand() => ws.VisibleMods.Single(m => m.Name == first).ToggleDetailsCommand.Execute(null);
        Expand();
        ws.SelectedSection = ws.Sections[0];
        ws.SelectedSection = ws.Sections.Single(s => s.Title == "Mods");
        Assert.False(Open(first));
        Expand();
        Ui.Wait(ws.CheckForUpdatesCommand.ExecuteAsync(null));
        Assert.False(Open(first));
        Expand();
        Ui.Wait(ws.LoadAsync());
        Assert.False(Open(first));
        ws.SelectedSection = ws.Sections[0];

        // "Keep 1.1": the other copy leaves the profile, and the overview is checked again.
        types.Problems = types.Problems.Skip(1).ToList();
        Ui.Wait(ws.ApplyFixCommand.ExecuteAsync(ws.Diagnostics[0].Actions[1]));
        Assert.DoesNotContain(env.Core.Library.ListProfileMods(env.Core.ResolveProfile("fab", "Main").Id), m => m.ModName == "helper-old");
        WaitUntil(() => ws.Diagnostics.Count == 2);

        // Dismiss: the problem goes, and stays gone when the page is opened again (it would come back only if it changed).
        var dismissed = ws.Diagnostics[0].Message;
        Ui.Wait(ws.DismissProblemCommand.ExecuteAsync(ws.Diagnostics[0]));
        Assert.DoesNotContain(ws.Diagnostics, d => d.Message == dismissed);
        var again = new GameWorkspaceViewModel(env.Services, "fab");
        Ui.Wait(again.LoadAsync());
        WaitUntil(() => again.Diagnostics.Count == 1);
        Assert.DoesNotContain(again.Diagnostics, d => d.Message == dismissed);
        window.Close();
    });

    /// <summary>The arrow that shows a row's details.</summary>
    internal static Button ArrowOf(Control row) => row.GetVisualDescendants().OfType<Button>()
        .First(b => Avalonia.Automation.AutomationProperties.GetName(b)?.Contains(" details of ", StringComparison.Ordinal) == true);

    private static Point MiddleOf(Window window, Control control) => control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    internal static void ClickMiddle(Window window, Control control)
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var point = MiddleOf(window, control);
        window.MouseDown(point, Avalonia.Input.MouseButton.Left);
        window.MouseUp(point, Avalonia.Input.MouseButton.Left);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Get shader packs: the tab asks the source for shader packs, shows icons, and opens a picture viewer.</summary>
    [Fact]
    public Task BrowsePacks_WithPictures_Render() => Ui.Run(() =>
    {
        var pictures = Path.Combine(Path.GetTempPath(), "modit-tests", "pics-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(pictures);
        var source = new PictureSource(pictures);
        using var env = new DesktopTestEnv(gameTypes: new GroupedGameTypes(), sources: source);
        var type = env.Core.Integrations.GameTypes[0];
        var folder = Path.Combine(env.Root, "instances", "fab");
        Directory.CreateDirectory(folder);
        env.Core.AddGame(type, "Speedy Fabric", folder, "fab", new Dictionary<string, string> { ["loader"] = "fabric", ["gameVersion"] = "1.21.1" });
        env.Core.CreateProfile("fab", "Main");

        var shell = new MainWindowViewModel(env.Services, new DialogHost());
        var window = new MainWindow { DataContext = shell, Width = 1360, Height = 860 };
        window.Show();
        shell.OpenGame("fab");
        var ws = (GameWorkspaceViewModel)shell.CurrentPage!;
        Ui.Wait(ws.LoadAsync());
        Assert.Equal(["Overview", "Mods", "Get mods", "Get resource packs", "Get shader packs", "Settings"], ws.Sections.Select(s => s.Title));
        ws.SelectedSection = ws.Sections.Single(s => s.Id == "get-shaderpacks");
        WaitUntil(() => ws.BrowseResults.Count == 3 && ws.BrowseResults.All(r => r.HasIcon));
        Assert.Equal("shader", source.LastContentType);
        Assert.Equal("Search shader packs", ws.SearchPlaceholder);
        // Results start collapsed: name and Install. A click on one shows its description and other buttons.
        Assert.All(ws.BrowseResults, r => Assert.False(r.IsExpanded));
        Capture(window, "browse-collapsed");
        AssertInteractiveControlsLabelled(window, "shader pack browse, collapsed");
        List<string> Buttons() => window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => AutomationProperties.GetName(b) ?? "").ToList();
        Assert.Contains("Install Glow Shaders", Buttons());
        Assert.DoesNotContain("Dependencies of Glow Shaders", Buttons());
        var result = window.GetVisualDescendants().OfType<ListBoxItem>().First(i => i.DataContext == ws.BrowseResults[0]);
        ClickMiddle(window, result);
        Assert.All(ws.BrowseResults, r => Assert.False(r.IsExpanded)); // only its arrow opens it
        ClickMiddle(window, ArrowOf(result));
        Assert.Equal([true, false, false], ws.BrowseResults.Select(r => r.IsExpanded));
        Assert.Contains("Dependencies of Glow Shaders", Buttons());
        Capture(window, "browse-shaderpacks");
        AssertInteractiveControlsLabelled(window, "shader pack browse");
        ClickMiddle(window, ArrowOf(result));
        Assert.False(ws.BrowseResults[0].IsExpanded);

        // A refresh collapses everything.
        ws.BrowseResults[0].ToggleDetailsCommand.Execute(null);
        Ui.Wait(ws.RefreshBrowseCommand.ExecuteAsync(null));
        Assert.All(ws.BrowseResults, r => Assert.False(r.IsExpanded));

        ws.ShowPicturesCommand.Execute(ws.BrowseResults[0]);
        WaitUntil(() => ws.HasPicture);
        Assert.Equal("Glow Shaders · 1 of 3", ws.PictureCaption);
        Capture(window, "picture-viewer");
        AssertInteractiveControlsLabelled(window, "picture viewer");
        ws.NextPictureCommand.Execute(null);
        WaitUntil(() => ws.HasPicture && ws.PictureIndex == 1);
        ws.ClosePicturesCommand.Execute(null);
        Assert.False(ws.IsViewingPictures);

        ws.SelectedSection = ws.Sections.Single(s => s.Id == "get-mods");
        WaitUntil(() => source.LastContentType is null && ws.BrowseResults.Count == 3);

        // Files: everything on the mod's page, by kind.
        Ui.Wait(ws.ShowFilesCommand.ExecuteAsync(ws.BrowseResults[0]));
        ws.FilesPanel!.Mark([("glow-shaders", "2.1")]);
        Capture(window, "mod-files");
        AssertInteractiveControlsLabelled(window, "mod files");
        ws.CloseOverlayCommand.Execute(null);
        Assert.False(ws.IsViewingFiles);
        Capture(window, "browse-with-files");

        // The Mods tab of a game with a mod site offers Check dependencies; it must fit beside search and Install at the smallest size.
        ws.SelectedSection = ws.Sections.Single(s => s.Title == "Mods");
        Assert.True(ws.CanCheckDependencies);
        window.Width = 1024;
        window.Height = 700;
        Capture(window, "workspace-mods-with-source");
        AssertInteractiveControlsLabelled(window, "mods with a source");
        window.Close();
        Directory.Delete(pictures, recursive: true);
    });

    /// <summary>
    /// A browse-only mod site (as Nexus Mods is for now): its cards offer View page and never Install or Versions, its
    /// categories and sort orders narrow the list, and the header says why nothing installs.
    /// </summary>
    [Fact]
    public Task BrowseOnlySource_OffersViewPage_Categories_AndSorts() => Ui.Run(() =>
    {
        var source = new BrowseOnlySource();
        using var env = new DesktopTestEnv(sources: source);
        File.WriteAllText(Path.Combine(env.GameDir, "Game.exe"), "exe");
        env.Core.AddGame(BrowseOnlySource.Type, "Test Game", env.GameDir, "tg");

        var shell = new MainWindowViewModel(env.Services, new DialogHost());
        var window = new MainWindow { DataContext = shell, Width = 1360, Height = 860 };
        window.Show();
        shell.OpenGame("tg");
        var ws = (GameWorkspaceViewModel)shell.CurrentPage!;
        Ui.Wait(ws.LoadAsync());
        ws.SelectedSection = ws.Sections.Single(s => s.Kind == "browse");
        WaitUntil(() => ws.BrowseResults.Count == 3 && ws.HasBrowseCategories);

        Assert.True(ws.IsBrowseOnly);
        Assert.StartsWith("Browse only: open a mod's page to download it from Mod Site.", ws.BrowseDescription, StringComparison.Ordinal);
        Assert.Equal(["Most endorsed", "Most downloaded", "Recently updated"], ws.BrowseSorts.Select(s => s.Label));
        Assert.Equal("endorsements", ws.SelectedBrowseSort?.Id);
        Assert.Equal(["All categories", "Armour", "Gameplay"], ws.BrowseCategories.Select(c => c.Label));
        Assert.Equal("Showing the first 3 of 4,326 mods. Search or pick a category to narrow them down.", ws.BrowseStatus);
        var first = ws.BrowseResults[0];
        Assert.True(first.BrowseOnly);
        Assert.False(first.ShowInstall);
        Assert.False(first.CanInstall);
        Assert.Equal("98.8k endorsements", first.EndorsementsText);
        Assert.Equal("Armour", first.Category);
        Assert.Equal("endorsements", source.Contexts[^1].GetValueOrDefault("sort"));
        Assert.False(source.Contexts[^1].ContainsKey("category"));
        Capture(window, "browse-only-source");
        AssertInteractiveControlsLabelled(window, "browse-only source");
        Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible),
            b => b.Content is "Install" or "Versions");

        ws.SelectedBrowseCategory = ws.BrowseCategories.Single(c => c.Id == "Armour");
        WaitUntil(() => source.Contexts.Count >= 2 && !ws.IsSearching);
        Assert.Equal("Armour", source.Contexts[^1]["category"]);
        Assert.Equal("Armour", ws.SelectedBrowseCategory?.Id); // still chosen after the results came back

        ws.SelectedBrowseSort = ws.BrowseSorts.Single(s => s.Id == "downloads");
        WaitUntil(() => source.Contexts.Count >= 3 && !ws.IsSearching);
        Assert.Equal("downloads", source.Contexts[^1]["sort"]);
        Assert.Equal("Armour", source.Contexts[^1]["category"]);
        window.Close();
    });

    /// <summary>Mod sites (Modrinth) publish pictures as WebP; the app must decode them, and shrug off broken files.</summary>
    [Fact]
    public Task WebpAndBrokenPictures_AreHandled() => Ui.Run(() =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "modit-tests", "webp-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            using var source = new SkiaSharp.SKBitmap(120, 80);
            source.Erase(new SkiaSharp.SKColor(0x5B, 0x8D, 0xEF));
            using var image = SkiaSharp.SKImage.FromBitmap(source);
            using var webp = image.Encode(SkiaSharp.SKEncodedImageFormat.Webp, 80);
            var path = Path.Combine(dir, "shot.webp");
            File.WriteAllBytes(path, webp.ToArray());
            var bitmap = Assert.IsAssignableFrom<Avalonia.Media.Imaging.Bitmap>(
                PathToBitmapConverter.Instance.Convert(path, typeof(object), "60", System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(60, bitmap.PixelSize.Width);

            var broken = Path.Combine(dir, "broken.png");
            File.WriteAllBytes(broken, [0x89, 0x50, 0x4E, 0x47, 1, 2, 3]);
            Assert.Null(PathToBitmapConverter.Instance.Convert(broken, typeof(object), "60", System.Globalization.CultureInfo.InvariantCulture));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    });

    /// <summary>A stand-in title logo: big white letters with a shadow, rendered to a PNG.</summary>
    private static string RenderLogo(string path)
    {
        var text = new TextBlock { Text = "BLOCK GAME", FontSize = 56, FontWeight = Avalonia.Media.FontWeight.Black, Foreground = Avalonia.Media.Brushes.White,
            Effect = new Avalonia.Media.DropShadowEffect { BlurRadius = 0, OffsetX = 4, OffsetY = 4, Color = Avalonia.Media.Color.FromRgb(40, 40, 40) } };
        var host = new Border { Width = 460, Height = 90, Child = text };
        text.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        text.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        host.Measure(new Avalonia.Size(460, 90));
        host.Arrange(new Avalonia.Rect(0, 0, 460, 90));
        using var bitmap = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(460, 90));
        bitmap.Render(host);
#pragma warning disable CS0618 // PNG is the default encoding
        bitmap.Save(path);
#pragma warning restore CS0618
        return path;
    }

    private static void WaitUntil(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "Timed out waiting for the page.");
            Ui.Pump(TimeSpan.FromMilliseconds(50));
        }
    }

    /// <summary>A browse-only mod site with sort orders and categories; installing from it fails.</summary>
    private sealed class BrowseOnlySource : ModIt.Core.IModSources
    {
        public static readonly ModIt.Core.GameTypeDescriptor Type = new("test.game", "tg", "Test Game", null, new Dictionary<string, string> { ["game"] = "" }, "detect")
        {
            RequiredFiles = ["Game.exe"],
        };

        public List<IReadOnlyDictionary<string, string>> Contexts { get; } = [];

        public IReadOnlyList<ModIt.Core.ModSourceInfo> SourcesFor(string gameKey) =>
        [
            new("test.modsite", "Mod Site", gameKey)
            {
                BrowseOnly = true,
                BrowseOptions = new Dictionary<string, ModIt.Core.BrowseOptions>
                {
                    ["mod"] = new([new("endorsements", "Most endorsed"), new("downloads", "Most downloaded"), new("updated", "Recently updated")], []),
                },
            },
        ];

        public IReadOnlyList<ModIt.Core.SourcePackage> Search(string sourcePluginId, string gameKey, string query, int limit, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) =>
            SearchPage(sourcePluginId, gameKey, query, limit, cancellationToken, context).Packages;

        public ModIt.Core.SourceSearchPage SearchPage(string sourcePluginId, string gameKey, string query, int limit, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null)
        {
            lock (Contexts)
            {
                Contexts.Add(new Dictionary<string, string>(context ?? new Dictionary<string, string>()));
            }

            ModIt.Core.SourcePackage Mod(string id, string name, string author, string summary, long endorsements, long downloads, string category) =>
                new(id, name, author, summary, "1.0", downloads, [category], false, false, $"https://mods.example.test/tg/mods/{id}")
                {
                    Endorsements = endorsements,
                    Updated = new DateTimeOffset(2024, 5, 1, 12, 0, 0, TimeSpan.Zero),
                };

            return new([
                Mod("3479", "Immersive Armors", "hothtrooper44", "Adds 55 new armor sets to the game, integrated into the world.", 98_765, 4_500_000, "Armour"),
                Mod("5000", "Wind Ruler Armor", "Wind Ruler", "A light armor set for adventurers.", 2_000, 300_000, "Armour"),
                Mod("6000", "Better Combat", "Someone", "Reworks melee combat.", 15_000, 900_000, "Gameplay"),
            ], [new("Armour", "Armour"), new("Gameplay", "Gameplay")], 4326);
        }

        public ModIt.Core.PackageRelease Resolve(string sourcePluginId, string gameKey, string packageId, string? version, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) =>
            throw new ModIt.Core.ModItException("browse-only");

        public string Download(string sourcePluginId, string gameKey, ModIt.Core.PackageRelease release, string targetDirectory, IProgress<ModIt.Installation.JobProgress>? progress, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) =>
            throw new ModIt.Core.ModItException("browse-only");

        public ModIt.Core.ForeignProfile ReadForeignProfile(string sourcePluginId, string gameKey, string folder, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    /// <summary>A mod source that browses mods, shader packs and resource packs, with generated pictures.</summary>
    private sealed class PictureSource : ModIt.Core.IModSources
    {
        private readonly Dictionary<string, string> _files = [];

        public PictureSource(string folder)
        {
            var colors = new[] { (0x5B, 0x8D, 0xEF), (0xE0, 0x7A, 0x5F), (0x3D, 0xA3, 0x7E), (0xB0, 0x6A, 0xD8), (0xE8, 0xB9, 0x4A) };
            var n = 0;
            foreach (var name in new[] { "Glow Shaders", "Soft Shadows", "Clear Water" })
            {
                var slug = name.Replace(" ", "-").ToLowerInvariant();
                _files[$"https://pictures.test/{slug}/icon.png"] = Picture(folder, $"{slug}-icon", 64, 64, colors[n % 5]);
                for (var i = 0; i < 3; i++)
                {
                    _files[$"https://pictures.test/{slug}/{i}.png"] = Picture(folder, $"{slug}-{i}", 640, 360, colors[(n + i + 1) % 5]);
                }

                n++;
            }
        }

        public string? LastContentType { get; private set; }

        private static string Picture(string folder, string name, int width, int height, (int R, int G, int B) color)
        {
            using var bitmap = new Avalonia.Media.Imaging.WriteableBitmap(new Avalonia.PixelSize(width, height), new Avalonia.Vector(96, 96),
                Avalonia.Platform.PixelFormat.Bgra8888, Avalonia.Platform.AlphaFormat.Premul);
            var pixels = new int[width * height];
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var shade = 0.55 + 0.45 * (x + y) / (width + height);
                    pixels[y * width + x] = unchecked((int)(0xFF000000u | ((uint)(color.R * shade) << 16) | ((uint)(color.G * shade) << 8) | (uint)(color.B * shade)));
                }
            }

            using (var buffer = bitmap.Lock())
            {
                System.Runtime.InteropServices.Marshal.Copy(pixels, 0, buffer.Address, pixels.Length);
            }

            var path = Path.Combine(folder, name + ".png");
#pragma warning disable CS0618 // PNG is the default encoding
            bitmap.Save(path);
#pragma warning restore CS0618
            return path;
        }

        public IReadOnlyList<ModIt.Core.ModSourceInfo> SourcesFor(string gameKey) =>
            [new("test.pictures", "Block Repo", gameKey) { ContentTypes = ["mod", "shader", "resourcepack"], ListsFiles = true }];

        public IReadOnlyList<ModIt.Core.SiteFile> Files(string sourcePluginId, string gameKey, string packageId, CancellationToken cancellationToken)
        {
            ModIt.Core.SiteFile F(string version, string name, string kind, long size, string? about = null) => new(packageId, version, name, kind)
            {
                DisplayVersion = version, Size = size, Uploaded = new DateTimeOffset(2026, 11, 3, 12, 0, 0, TimeSpan.Zero), Description = about, PageUrl = "https://pictures.test/file",
            };
            return
            [
                F("2.1", "Glow Shaders", "Main files", 25_400_000, "The full pack. Start here."),
                F("2.1-lite", "Glow Shaders Lite", "Main files", 8_100_000, "Smaller textures for slower computers. Use this one or the full pack, not both; everything else works with either of them, including the optional files below."),
                F("1.0", "Warm Lamps", "Optional files", 640_000, "Warmer light from lamps."),
                F("0.4", "Source textures", "Miscellaneous files", 310_000_000),
                F("2.0", "Glow Shaders", "Old versions", 25_000_000),
            ];
        }

        public IReadOnlyList<ModIt.Core.SourcePackage> Search(string sourcePluginId, string gameKey, string query, int limit, CancellationToken cancellationToken,
            IReadOnlyDictionary<string, string>? context = null)
        {
            LastContentType = context?.GetValueOrDefault("contentType");
            return new[] { "Glow Shaders", "Soft Shadows", "Clear Water" }.Select(name =>
            {
                var slug = name.Replace(" ", "-").ToLowerInvariant();
                return new ModIt.Core.SourcePackage(slug, name, "someone", $"{name}, for tests.", "1.0", 12_345, [], false, false, null)
                {
                    IconUrl = $"https://pictures.test/{slug}/icon.png",
                    Images = Enumerable.Range(0, 3).Select(i => $"https://pictures.test/{slug}/{i}.png").ToList(),
                };
            }).ToList();
        }

        public string? Image(string sourcePluginId, string url, CancellationToken cancellationToken) => _files.GetValueOrDefault(url);

        public ModIt.Core.PackageRelease Resolve(string sourcePluginId, string gameKey, string packageId, string? version, CancellationToken cancellationToken,
            IReadOnlyDictionary<string, string>? context = null) => throw new NotSupportedException();

        public string Download(string sourcePluginId, string gameKey, ModIt.Core.PackageRelease release, string targetDirectory, IProgress<ModIt.Installation.JobProgress>? progress,
            CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) => throw new NotSupportedException();

        public ModIt.Core.ForeignProfile ReadForeignProfile(string sourcePluginId, string gameKey, string folder, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    /// <summary>A game type whose setups are grouped, like one per mod loader and version.</summary>
    private sealed class GroupedGameTypes : ModIt.Core.IGameIntegrations
    {
        public IReadOnlyList<ModIt.Core.GameTypeDescriptor> GameTypes { get; init; } =
        [
            new("test.blocks", "instance", "Block Game: Java Edition", "Setups with their own mods.", new Dictionary<string, string> { ["instance"] = "" }, "folder")
            {
                ManagedFolder = "BlockGame",
                InstanceTerm = "Modlist",
                ArtworkHeader = Path.Combine(AppContext.BaseDirectory, "art", "game.png"),
                InstanceArtwork = Path.Combine(AppContext.BaseDirectory, "art", "instance.png"),
                ArtworkFromGameFiles = true,
                GeneratesFiles = true, // problems on the Overview when Problems is set
                Documents =
                [
                    new ModIt.Core.GameDocument("servers", "Servers", "Name", "Address", ["servers.dat"], "The servers in the game's Multiplayer list."),
                    new ModIt.Core.GameDocument("options", "Game options (options.txt)", "Option", "Value", ["options.txt"], "The game's own settings file."),
                ],
                Views =
                [
                    new ModIt.Core.GameView("overview", "Overview", "overview", null, null),
                    new ModIt.Core.GameView("mods", "Mods", "mods", null, null),
                    new ModIt.Core.GameView("get-mods", "Get mods", "browse", null, null),
                    new ModIt.Core.GameView("get-resourcepacks", "Get resource packs", "browse", null, null, "resourcepack"),
                    new ModIt.Core.GameView("get-shaderpacks", "Get shader packs", "browse", null, null, "shader"),
                ],
                Settings =
                [
                    new ModIt.Core.GameSetting("loader", "Mod loader", ["fabric", "neoforge"], "fabric", "The loader this modlist runs. Chosen when the modlist is made.") { Locked = true },
                    new ModIt.Core.GameSetting("gameVersion", "Version", [], "1.21.1", "Chosen when the modlist is made.") { Locked = true },
                    new ModIt.Core.GameSetting("memory", "Memory (GB)", ["2", "3", "4", "6", "8"], "4", "How much memory the game may use. Most mod packs want 6 to 8 GB.") { Kind = "memory" },
                ],
            },
        ];

        public bool IsAvailable(string pluginId) => true;

        /// <summary>Stand-in "official" art once set (a picture and a rendered logo), as found in a game's own files.</summary>
        public ModIt.Core.GameArtworkFiles? Official { get; set; }

        public ModIt.Core.GameArtworkFiles? GameArtwork(string pluginId, string gameType, string installRoot, CancellationToken cancellationToken) => Official;

        /// <summary>Problems (with fixes) the fake plugin reports before deploying, when set.</summary>
        public IReadOnlyList<ModIt.Core.GameDiagnostic>? Problems { get; set; }

        public ModIt.Core.GeneratedFiles? GenerateFiles(string pluginId, string gameType, ModIt.Core.GenerationContext context, CancellationToken cancellationToken) =>
            Problems is null ? null : new([], Problems, []);

        public IReadOnlyList<ModIt.Core.DocumentRow> ReadDocument(string pluginId, string gameType, string documentId, string gameFolder, CancellationToken cancellationToken) =>
            documentId == "servers"
                ? [new("Friends", "tj-habits.tun.ply.gg"), new("Our realm", "203.0.113.5:25565")]
                : [new("fov", "0.0"), new("lang", "en_us"), new("renderDistance", "12")];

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

    /// <summary>The Upload Files page with two repositories and a filled-in form (MODIT_SCREENSHOTS=dir saves page-upload-filled.png).</summary>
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
        Assert.Equal(["Mods"], vm.FileTypes.Select(t => t.Label)); // a game naming no kinds of file: just mods
        vm.FilePath = env.MakeZip("Patpack-1.3.3", ("manifest.json", "{}"));
        vm.ModName = "Patpack";
        vm.Version = "1.3.3";
        vm.RequiresText = "Friends who install it also get: BepInEx-BepInExPack-5.4.2305, Zehs-REPOLib-4.5.1";

        var window = new Window { Content = new UploadView { DataContext = vm }, Width = 1100, Height = 1000 };
        window.Show();
        Capture(window, "page-upload-filled");
        AssertInteractiveControlsLabelled(window, "upload page");
        window.Close();

        // Repositories and the token have their own page, a section per storage provider.
        var repos = new RepositoriesViewModel(env.Services);
        Ui.Wait(repos.LoadAsync());
        var provider = Assert.Single(repos.Providers);
        Assert.Equal(["alex/our-mods", "sam/sam-mods"], provider.Repositories.Select(r => r.Name));
        var reposWindow = new Window { Content = new RepositoriesView { DataContext = repos }, Width = 900, Height = 900 };
        reposWindow.Show();
        Capture(reposWindow, "page-repositories-filled");
        AssertInteractiveControlsLabelled(reposWindow, "repositories page");
        reposWindow.Close();
    });

    /// <summary>The version box of Upload Files: the one after the last uploaded with that name, unless the user or the file says another.</summary>
    [Fact]
    public Task UploadPage_RecommendsTheNextVersion() => Ui.Run(() =>
    {
        var uploads = new Uploads();
        using var env = new DesktopTestEnv(withPlugins: true, withUploadSource: true, sources: uploads);
        env.Plugins!.SetSettingsAsync("modit.source.github", new Dictionary<string, string> { ["repositories"] = "alex/our-mods" }).GetAwaiter().GetResult();
        env.Core.AddGame(env.Core.Integrations.GameTypes.Single(t => t.PluginId == "modit.game.generic"), "Test game", env.GameDir, "test-game");
        var vm = new UploadViewModel(env.Services);
        Ui.Wait(vm.LoadAsync());

        vm.HasGeneralToken = true;

        // Filled in from the last upload; it follows the name.
        vm.ModName = "Patpack";
        WaitUntil(() => vm.LastUploaded == "1.3.3");
        Assert.Equal(("1.3.4", "Last uploaded: 1.3.3", false), (vm.Version, vm.VersionAdvice, vm.CanUseRecommended));
        vm.ModName = "Other";
        WaitUntil(() => vm.LastUploaded == "0.9");
        Assert.Equal("0.10", vm.Version);
        vm.ModName = "Brand new";
        WaitUntil(() => vm.Version.Length == 0);
        Assert.False(vm.HasVersionAdvice);

        // The file's own version stays, with a note and a button when it isn't higher.
        env.Dialogs.Archives.Enqueue(env.MakeZip("Patpack", ("manifest.json", """{"name":"Patpack","version_number":"1.3.0"}""")));
        Ui.Wait(vm.ChooseFileCommand.ExecuteAsync(null));
        WaitUntil(() => vm.LastUploaded == "1.3.3");
        Assert.Equal(("1.3.0", true, "Use 1.3.4"), (vm.Version, vm.CanUseRecommended, vm.UseRecommendedText));
        var window = new Window { Content = new UploadView { DataContext = vm }, Width = 1100, Height = 1000 };
        window.Show();
        Capture(window, "page-upload-version");
        AssertInteractiveControlsLabelled(window, "upload page, version");
        window.Close();
        vm.UseRecommendedCommand.Execute(null);
        Assert.Equal(("1.3.4", false), (vm.Version, vm.CanUseRecommended));
        Assert.Equal((true, "Remove earlier versions from alex/our-mods"), (vm.RemoveEarlier, vm.RemoveEarlierText));
        vm.Version = "2.0"; // typed
        Assert.Equal("Last uploaded: 1.3.3", vm.VersionAdvice);

        // Once uploaded, that version is taken: the next is ready.
        Ui.Wait(vm.UploadCommand.ExecuteAsync(null));
        WaitUntil(() => vm.LastUploaded == "2.0");
        Assert.Equal("2.1", vm.Version);
        Assert.Equal("Patpack", uploads.Posted!.Replaces);
        Assert.Contains("Earlier versions removed: 1.3.3.", vm.ResultText, StringComparison.Ordinal);

        // Unticked: they stay.
        vm.RemoveEarlier = false;
        env.Dialogs.Archives.Enqueue(env.MakeZip("Again", ("manifest.json", """{"name":"Patpack","version_number":"2.1"}""")));
        Ui.Wait(vm.ChooseFileCommand.ExecuteAsync(null));
        WaitUntil(() => vm.LastUploaded == "2.0");
        Ui.Wait(vm.UploadCommand.ExecuteAsync(null));
        Assert.Null(uploads.Posted!.Replaces);

        // Offline: nothing recommended, and nothing the user typed is lost.
        uploads.Offline = true;
        vm.Version = "5.0";
        vm.ModName = "Patpack ";
        vm.ModName = "Other";
        Ui.Pump(TimeSpan.FromMilliseconds(700));
        Assert.Equal(("5.0", false), (vm.Version, vm.HasVersionAdvice));
    });

    /// <summary>
    /// Versions of shared modlists: 1.0.0 first, then the next one; only higher ones, under the same name; a friend's newer one
    /// is pointed out; and the version shows on the tile and the modlist's page, with a button to update.
    /// </summary>
    [Fact]
    public Task SharedModlists_HaveVersions_LikeMods() => Ui.Run(() =>
    {
        var lists = new SharedLists();
        using var env = new DesktopTestEnv(withPlugins: true, withUploadSource: true, sources: lists);
        env.Plugins!.SetSettingsAsync("modit.source.github", new Dictionary<string, string> { ["repositories"] = "alex/our-mods" }).GetAwaiter().GetResult();
        env.Plugins.SetSecret("modit.source.github", "token", "test-token");
        env.Core.AddGame(env.Core.Integrations.GameTypes.Single(t => t.PluginId == "modit.game.generic"), "Test game", env.GameDir, "test-game");
        env.Core.CreateProfile("test-game", "Party");
        env.Core.InstallMod("test-game", env.MakeZip("Extra", ("extra.txt", "x")), "Extra", "1.0");

        var page = new GameGroupViewModel(env.Services, GameGroupViewModel.SingleGamePrefix + "test-game");
        void Share(Action<IReadOnlyList<SettingFieldViewModel>>? fill = null)
        {
            Ui.Wait(page.LoadAsync());
            env.Dialogs.SettingsForms.Enqueue(fill ?? (_ => { }));
            Ui.Wait(page.ShareModlistCommand.ExecuteAsync(page.Instances.Single(i => i.Name == "Party")));
        }

        string Shown(string key) => env.Dialogs.ShownForms[^1].Single(f => f.Key == key).Value;
        Share();
        Assert.Equal(("1.0.0", "Party", "1.0.0"), (Shown("version"), Shown("name"), lists.Latest));
        Assert.Equal("Version 1.0.0", page.Instances.Single().VersionText);

        env.Dialogs.Confirms.Enqueue(true);
        Share();
        Assert.Equal(("1.0.1", "1.0.1", "party"), (Shown("version"), lists.Latest, lists.Replaced));

        // Not higher: refused, or friends would never be asked.
        Share(fields => fields.Single(f => f.Key == "version").Text = "1.0.1");
        Assert.Equal(("1.0.1", 2), (lists.Latest, lists.Posts));

        // A friend shared 1.1.0 meanwhile: the next one is after that, and the warning says so.
        lists.Latest = "1.1.0";
        env.Dialogs.Choices.Enqueue(1); // asked to update when the page opens: not now
        env.Dialogs.Confirms.Enqueue(false);
        Share();
        Assert.Equal(("1.1.1", 2), (Shown("version"), lists.Posts));
        WaitUntil(() => env.Dialogs.ChooseMessages.Any(m => m.Contains("Version 1.1.0 of the shared modlist", StringComparison.Ordinal)));

        // Community Modlists says which version you have.
        Ui.Wait(page.LoadSharedAsync());
        Assert.Contains("you have version 1.0.1", Assert.Single(page.SharedModlists).Details, StringComparison.Ordinal);

        // The modlist's page: its version, that it was changed, and the update that's out (also after "Not now").
        env.Core.AddModToProfile("test-game", "Party", "Extra");
        var shell = new MainWindowViewModel(env.Services, new DialogHost());
        var window = new MainWindow { DataContext = shell, Width = 1320, Height = 840 };
        window.Show();
        shell.OpenGame("test-game");
        var ws = (GameWorkspaceViewModel)shell.CurrentPage!;
        Ui.Wait(ws.LoadAsync());
        WaitUntil(() => ws.HasModlistUpdate);
        Assert.Equal(("Version 1.0.1 · changed", "Update to 1.1.0"), (ws.VersionText, ws.ModlistUpdateText));
        Capture(window, "modlist-version");
        AssertInteractiveControlsLabelled(window, "modlist version");
        window.Close();
        var tiles = new Window { Content = new GameGroupView { DataContext = page }, Width = 1100, Height = 800 };
        Ui.Wait(page.LoadAsync());
        tiles.Show();
        Capture(tiles, "modlist-version-tile");
        tiles.Close();

        env.Dialogs.Confirms.Enqueue(true); // its own change goes
        Ui.Wait(ws.UpdateModlistCommand.ExecuteAsync(null));
        WaitUntil(() => !ws.HasModlistUpdate);
        Assert.Equal("Version 1.1.0", ws.VersionText);
        Assert.Empty(ws.Mods);

        // Importing it while it's here asks: replace, copy or cancel (also when it was renamed here).
        env.Dialogs.Choices.Enqueue(null);
        Ui.Wait(page.LoadAsync());
        Ui.Wait(page.LoadSharedAsync());
        Ui.Wait(page.ImportSharedCommand.ExecuteAsync(page.SharedModlists.Single()));
        Assert.Contains("Yours is version 1.1.0; this is version 1.1.0.", env.Dialogs.ChooseMessages[^1], StringComparison.Ordinal);
        Assert.Single(env.Core.Library.ListProfiles(env.Core.ResolveInstallation("test-game").Id));
        var host = new DialogHost();
        var asking = new MainWindow { DataContext = new MainWindowViewModel(env.Services, host), Width = 1100, Height = 760 };
        asking.Show();
        var answer = host.ShowAsync(new DialogViewModel { Title = "Replace your modlist?", Message = env.Dialogs.ChooseMessages[^1], ConfirmText = "Continue", Options = ["Replace \"Party\"", "Make a copy"] });
        Capture(asking, "modlist-replace");
        host.Current!.CancelCommand.Execute(null);
        Assert.Null(Ui.Wait(answer));
        asking.Close();

        // Another modlist can't take the name; one imported from it can be shared as its next version.
        env.Core.CreateProfile("test-game", "Other");
        Ui.Wait(page.LoadAsync());
        env.Dialogs.SettingsForms.Enqueue(fields => fields.Single(f => f.Key == "name").Text = "party");
        Ui.Wait(page.ShareModlistCommand.ExecuteAsync(page.Instances.Single(i => i.Name == "Other")));
        Assert.Equal(2, lists.Posts);
        env.Core.Follow("test-game", "Other", new ModIt.Core.FollowedModlist("modit.source.github", "party", "Party", "1.1.0"));
        env.Dialogs.Choices.Enqueue(0);
        env.Dialogs.Confirms.Enqueue(true);
        Ui.Wait(page.ShareModlistCommand.ExecuteAsync(page.Instances.Single(i => i.Name == "Other")));
        Assert.Equal(("1.1.1", 3, "party"), (lists.Latest, lists.Posts, lists.Replaced));
    });

    /// <summary>A repository with one shared modlist, "Party".</summary>
    private sealed class SharedLists : ModIt.Core.IModSources
    {
        private byte[] _file = [];

        public string? Latest { get; set; }

        public string? Replaced { get; private set; }

        public int Posts { get; private set; }

        public IReadOnlyList<ModIt.Core.ModSourceInfo> SourcesFor(string gameKey) => [];

        public IReadOnlyList<ModIt.Core.SourcePackage> Search(string sourcePluginId, string gameKey, string query, int limit, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) =>
            Latest is null ? [] : [new("party", "Party", "alex", null, Latest, 0, ["alex/our-mods"], false, false, null)];

        public ModIt.Core.PublishedMod Publish(string sourcePluginId, string gameKey, ModIt.Core.ModToPublish mod, IProgress<ModIt.Installation.JobProgress>? progress, CancellationToken cancellationToken)
        {
            (Latest, Replaced, _file) = (mod.Version, mod.Replaces, File.ReadAllBytes(mod.ArchivePath));
            Posts++;
            return new ModIt.Core.PublishedMod("party", mod.Version, null);
        }

        public ModIt.Core.PackageRelease Resolve(string sourcePluginId, string gameKey, string packageId, string? version, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) =>
            new(packageId, version!, [], null);

        public string Download(string sourcePluginId, string gameKey, ModIt.Core.PackageRelease release, string targetDirectory, IProgress<ModIt.Installation.JobProgress>? progress, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null)
        {
            var path = Path.Combine(targetDirectory, "party.mwlist");
            File.WriteAllBytes(path, _file);
            return path;
        }

        public ModIt.Core.ForeignProfile ReadForeignProfile(string sourcePluginId, string gameKey, string folder, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class Uploads : ModIt.Core.IModSources
    {
        private readonly Dictionary<string, string> _latest = new() { ["Patpack"] = "1.3.3", ["Patpack Extra"] = "7.0", ["Other"] = "0.9" };

        public bool Offline { get; set; }

        public ModIt.Core.ModToPublish? Posted { get; private set; }

        public IReadOnlyList<ModIt.Core.ModSourceInfo> SourcesFor(string gameKey) => [];

        public IReadOnlyList<ModIt.Core.SourcePackage> Search(string sourcePluginId, string gameKey, string query, int limit, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) =>
            Offline ? throw new ModIt.Core.ModItException("offline")
            : _latest.Where(p => p.Key.Contains(query, StringComparison.OrdinalIgnoreCase)).Select(p => new ModIt.Core.SourcePackage(p.Key, p.Key, "alex", null, p.Value, 0, [], false, false, null)).ToList();

        public ModIt.Core.PublishedMod Publish(string sourcePluginId, string gameKey, ModIt.Core.ModToPublish mod, IProgress<ModIt.Installation.JobProgress>? progress, CancellationToken cancellationToken)
        {
            Posted = mod;
            var earlier = _latest.GetValueOrDefault(mod.Name);
            _latest[mod.Name] = mod.Version;
            return new ModIt.Core.PublishedMod(mod.Name, mod.Version, null) { Removed = mod.Replaces is not null && earlier is not null ? [earlier] : [] };
        }

        public ModIt.Core.PackageRelease Resolve(string sourcePluginId, string gameKey, string packageId, string? version, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) => throw new NotSupportedException();

        public string Download(string sourcePluginId, string gameKey, ModIt.Core.PackageRelease release, string targetDirectory, IProgress<ModIt.Installation.JobProgress>? progress, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) => throw new NotSupportedException();

        public ModIt.Core.ForeignProfile ReadForeignProfile(string sourcePluginId, string gameKey, string folder, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>
    /// A source plugin's download-link card: one scheme another program opens (offering to open it with ModIt), one ModIt
    /// opens (offering to stop). MODIT_SCREENSHOTS=dir saves page-plugins-links.png.
    /// </summary>
    [Fact]
    public Task PluginsPage_ShowsDownloadLinkSchemes() => Ui.Run(() =>
    {
        var page = new PluginsViewModel(_env.Services);
        Ui.Wait(page.LoadAsync());
        var info = _env.Plugins!.List().First();
        var item = new PluginItemViewModel(page, info, [])
        {
            Links =
            [
                new LinkSchemeItemViewModel(page, "Example Mods", "exm", available: true, registered: false, otherProgram: "Vortex.exe"),
                new LinkSchemeItemViewModel(page, "Example Mods", "exmb", available: true, registered: true, otherProgram: null),
            ],
        };
        page.Plugins.Add(item);
        page.VisiblePlugins.Add(item);
        page.SelectedPlugin = item;
        Assert.True(item.Links[0].CanRegister);
        Assert.Contains("Vortex.exe opens these links now", item.Links[0].Status, StringComparison.Ordinal);
        Assert.True(item.Links[1].CanUnregister);

        var window = new Window { Content = new PluginsView { DataContext = page }, Width = 1200, Height = 1400 };
        window.Show();
        Capture(window, "page-plugins-links");
        AssertInteractiveControlsLabelled(window, "plugins page");
        window.Close();
    });

    internal static void Capture(Window window, string name)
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
    internal static void AssertInteractiveControlsLabelled(Window window, string where)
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
