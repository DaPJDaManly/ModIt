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
