using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using ModIt.Desktop.Services;
using ModIt.Desktop.ViewModels;
using ModIt.Desktop.Views;

namespace ModIt.Desktop.Tests;

/// <summary>The click for selecting anything: only for the user's own clicks and key presses, once per gesture.</summary>
public sealed class ClickFeedbackTests : IDisposable
{
    private readonly DesktopTestEnv _env = new();

    public void Dispose() => _env.Dispose();

    [Fact]
    public void OnlyTheUsersOwnSelections_Click_OncePerGesture()
    {
        var now = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc);
        var sounds = new RecordingSounds();
        var clicks = new ClickFeedback(sounds, () => now);

        clicks.Selected(); // ModIt selected something by itself (a page loading): quiet
        Assert.Empty(sounds.Played);

        clicks.Input();
        now = now.AddMilliseconds(30);
        clicks.Selected();
        clicks.Selected(); // the same gesture selected something else too: still one click
        Assert.Equal([UiSound.TabClick], sounds.Played);

        now = now.AddSeconds(2); // long after the click: a list changing on its own
        clicks.Selected();
        Assert.Single(sounds.Played);

        clicks.Input();
        clicks.Selected();
        Assert.Equal(2, sounds.Played.Count);
    }

    [Fact]
    public Task ARealMouseClick_OnAnyChoice_PlaysTheClick_ButChangesByModItDont() => Ui.Run(() =>
    {
        var shell = new MainWindowViewModel(_env.Services, new DialogHost());
        var window = new MainWindow { DataContext = shell, Width = 1320, Height = 840 };
        window.Show();

        // Going to Settings in code (not a click): quiet.
        shell.SelectedNav = shell.NavItems.Single(n => n.Key == "settings");
        Ui.Wait(shell.CurrentPage!.LoadAsync());
        Dispatcher();
        _env.SoundsPlayed.Played.Clear();

        // Clicking a Settings category with the mouse: the click.
        var storage = window.GetVisualDescendants().OfType<ListBoxItem>().First(i => i.DataContext is SettingsCategory { Id: "storage" });
        var centre = storage.TranslatePoint(new Point(storage.Bounds.Width / 2, storage.Bounds.Height / 2), window)!.Value;
        window.MouseDown(centre, MouseButton.Left);
        window.MouseUp(centre, MouseButton.Left);
        Dispatcher();
        Assert.Equal("storage", ((SettingsViewModel)shell.CurrentPage!).SelectedCategory?.Id);
        Assert.Equal([UiSound.TabClick], _env.SoundsPlayed.Played);
        window.Close();
    });

    /// <summary>
    /// A sidebar click held as long as a real one (the press selects the item, the release runs the sidebar's own
    /// handler) plays one click, not one on each; and clicking the item already selected still clicks once.
    /// </summary>
    [Fact]
    public Task ASidebarClick_HeldLikeARealOne_ClicksOnce() => Ui.Run(() =>
    {
        var shell = new MainWindowViewModel(_env.Services, new DialogHost());
        var window = new MainWindow { DataContext = shell, Width = 1320, Height = 840 };
        window.Show();
        Ui.Pump(TimeSpan.FromMilliseconds(100));
        _env.SoundsPlayed.Played.Clear();

        void Click(string key)
        {
            var item = window.GetVisualDescendants().OfType<ListBoxItem>().First(i => i.DataContext is NavItem n && n.Key == key);
            var centre = item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), window)!.Value;
            window.MouseDown(centre, MouseButton.Left);
            Ui.Pump(TimeSpan.FromMilliseconds(150)); // longer than ClickFeedback.Repeat: a person's click
            window.MouseUp(centre, MouseButton.Left);
            Dispatcher();
        }

        Click("downloads");
        Assert.Equal("downloads", shell.SelectedNav?.Key);
        Assert.Equal([UiSound.TabClick], _env.SoundsPlayed.Played);

        Click("settings"); // the bottom list, too
        Assert.Equal("settings", shell.SelectedNav?.Key);
        Assert.Equal([UiSound.TabClick, UiSound.TabClick], _env.SoundsPlayed.Played);

        Ui.Pump(TimeSpan.FromMilliseconds(700)); // past the double-click time (a quick second press is a double-tap)
        Click("settings"); // already selected: no selection change, so the sidebar's handler clicks, once
        Assert.Equal(3, _env.SoundsPlayed.Played.Count);
        window.Close();
    });

    private static void Dispatcher() => Avalonia.Threading.Dispatcher.UIThread.RunJobs();
}
