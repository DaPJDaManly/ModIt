using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using ModIt.Desktop.Services;
using ModIt.Desktop.ViewModels;
using ModIt.Desktop.Views;
using ModIt.UI.Skins;

namespace ModIt.Desktop.Tests;

/// <summary>
/// The skin system: every skin's tokens are real ones, text stays readable on every surface, skins switch at runtime
/// (the whole window re-reads them, nothing moves) and are remembered, and the picker in Settings selects them.
/// </summary>
public sealed class SkinTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "modit-tests", "skins-" + Guid.NewGuid().ToString("N")[..10]);

    public void Dispose()
    {
        if (Directory.Exists(_home))
        {
            Directory.Delete(_home, recursive: true);
        }
    }

    public static TheoryData<string> SkinIds()
    {
        var data = new TheoryData<string>();
        foreach (var skin in SkinCatalog.All)
        {
            data.Add(skin.Id);
        }

        return data;
    }

    [Fact]
    public void TheCatalog_HasTheSevenSkins_AndUnknownIdsFallBackToModItsOwn()
    {
        Assert.Equal(["default", "aero", "synthwave", "cyberhacker", "very-dark", "light", "kawaii"], SkinCatalog.All.Select(s => s.Id));
        Assert.All(SkinCatalog.All, s => Assert.False(string.IsNullOrWhiteSpace(s.Name) || string.IsNullOrWhiteSpace(s.Description)));
        Assert.Equal(SkinCatalog.DefaultId, SkinCatalog.Find("no-such-skin").Id); // e.g. from a removed skin pack
        Assert.Equal("aero", SkinCatalog.Find("AERO").Id);
    }

    [Theory]
    [MemberData(nameof(SkinIds))]
    public Task EveryTokenASkinSets_IsOneModItOrFluentDefines(string id) => Ui.Run(() =>
    {
        var app = Application.Current!;
        var skin = SkinCatalog.Find(id);
        var tokens = (ResourceDictionary)SkinCatalog.TokensOf(skin);
        foreach (var key in tokens.Keys)
        {
            Assert.True(app.TryGetResource(key, skin.Base, out var inherited), $"{id}: '{key}' isn't a token ModIt or Fluent has, so it would do nothing");
            var own = tokens[key]!;
            Assert.True(inherited is IBrush ? own is IBrush : inherited!.GetType().IsInstanceOfType(own),
                $"{id}: '{key}' is a {own.GetType().Name}, but ModIt or Fluent expects a {inherited!.GetType().Name}");
        }
    });

    [Theory]
    [MemberData(nameof(SkinIds))]
    public Task TextStaysReadable_OnEverySurface(string id) => Ui.Run(() =>
    {
        var app = Application.Current!;
        var skin = SkinCatalog.Find(id);
        Color Backdrop() => skin.FollowsThemeSetting ? Solid(Token(app, skin, "WindowBackgroundBrush")).First() : skin.Backdrop;
        var backdrop = Backdrop();

        foreach (var surface in new[] { "SurfaceRaisedBrush", "SurfaceRailBrush", "SurfaceOverlayBrush", "SurfaceSunkenBrush" })
        {
            foreach (var surfaceColor in Solid(Token(app, skin, surface)).Select(c => Over(c, backdrop)))
            {
                Check("TextPrimaryBrush", surface, surfaceColor, 7.0);
                Check("TextSecondaryBrush", surface, surfaceColor, 4.5);
                Check("TextTertiaryBrush", surface, surfaceColor, 3.0);
                Check("AccentBrush", surface, surfaceColor, 3.0);
            }
        }

        // Page titles and captions sit on the background, through any veil the skin lays behind the pages (its top).
        var behindPages = Solid(Token(app, skin, "ContentDecorBrush")) is [var veil, ..] ? Over(veil, backdrop) : backdrop;
        Check("TextPrimaryBrush", "the background", behindPages, 4.5);
        Check("TextSecondaryBrush", "the background", behindPages, 3.0);

        // The primary button's label, on every stop of its fill.
        foreach (var fill in Solid(Token(app, skin, "PrimaryButtonBrush")).Select(c => Over(c, backdrop)))
        {
            Check("OnAccentBrush", "PrimaryButtonBrush", fill, 3.8);
        }

        void Check(string text, string on, Color under, double min)
        {
            var color = Over(Solid(Token(app, skin, text)).First(), under);
            var ratio = Contrast(color, under);
            Assert.True(ratio >= min, $"{id}: {text} on {on} is {ratio:0.00}:1 (needs {min}:1)");
        }
    });

    /// <summary>Synthwave's sun is far brighter than its average backdrop: panels hide it, and page captions stay readable across it.</summary>
    [Fact]
    public Task Synthwave_KeepsItsBrightSun_FromShowingThrough() => Ui.Run(() =>
    {
        var app = Application.Current!;
        var skin = SkinCatalog.Find("synthwave");
        foreach (var key in new[] { "SurfaceRaisedBrush", "SurfaceRailBrush", "SurfaceOverlayBrush", "SurfaceSunkenBrush", "ButtonBrush" })
        {
            Assert.All(Solid(Token(app, skin, key)), c => Assert.True(c.A >= 0xFA, $"{key} is see-through ({c})"));
        }

        var sun = Over(Solid(Token(app, skin, "ContentDecorBrush")).First(), Color.Parse("#FFD060"));
        foreach (var text in new[] { "TextPrimaryBrush", "TextSecondaryBrush" })
        {
            var ratio = Contrast(Solid(Token(app, skin, text)).First(), sun);
            Assert.True(ratio >= 4.5, $"{text} across the sun is {ratio:0.00}:1");
        }
    });

    [Fact]
    public Task Skins_SwitchAtRuntime_ForTheWholeWindow_AndAreRemembered() => Ui.Run(() =>
    {
        var app = Application.Current!;
        using var env = new DesktopTestEnv();
        var theme = new SkinThemeService(app, _home);
        var shell = new MainWindowViewModel(env.Services, new DialogHost());
        var window = new MainWindow { DataContext = shell, Width = 1320, Height = 840 };
        window.Show();
        try
        {
            theme.Restore();
            Assert.Equal(ThemeVariant.Dark, app.RequestedThemeVariant); // nothing saved: ModIt's own skin, dark
            var before = window.Bounds;

            theme.ApplySkin("cyberhacker");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            object? Resolved(string key) => window.TryFindResource(key, window.ActualThemeVariant, out var value) ? value : null;
            Assert.Equal("skin:cyberhacker", window.ActualThemeVariant.Key); // the window follows at once
            Assert.Equal("skin:cyberhacker", app.ActualThemeVariant.Key);
            Assert.Equal(Color.Parse("#C2FFD3"), Assert.IsType<SolidColorBrush>(Resolved("TextPrimaryBrush")).Color);
            Assert.IsType<ImageBrush>(Resolved("SkinOverlayBrush")); // scanlines
            Assert.IsType<ImageBrush>(window.Background); // the window's background is the skin's art, already

            // A token the skin doesn't set comes from its base (Dark).
            Assert.Equal(Color.Parse("#1B2E25"), Assert.IsType<SolidColorBrush>(Resolved("SuccessSubtleBrush")).Color);

            theme.ApplySkin("kawaii");
            Assert.Equal("skin:kawaii", app.ActualThemeVariant.Key);
            Assert.Equal(ThemeVariant.Light, ((ThemeVariant)app.ActualThemeVariant).InheritVariant); // Fluent's controls go light too
            Assert.Equal(before, window.Bounds); // nothing moved or resized

            // Remembered: a new run puts it back, with the Theme too.
            theme.Apply(ThemeChoice.Light);
            var next = new SkinThemeService(app, _home);
            Assert.Equal(("kawaii", ThemeChoice.Light), (next.Skin, next.Current));
            next.ApplySkin(SkinCatalog.DefaultId);
            Assert.Equal(ThemeVariant.Light, app.RequestedThemeVariant); // ModIt's own skin follows the Theme
            Assert.Equal(new AppearancePreferences("default", ThemeChoice.Light), SkinThemeService.Load(_home));
        }
        finally
        {
            app.RequestedThemeVariant = ThemeVariant.Dark; // other tests share the application
            window.Close();
        }
    });

    /// <summary>
    /// Frutiger Aero draws the window frame itself: Windows' title bar goes (its border stays, for resizing and
    /// snapping), and the drawn title bar's buttons really minimize, maximize, restore and close. Other skins keep
    /// Windows' frame, and the drawn one takes no space.
    /// </summary>
    [Fact]
    public Task TheXpSkin_DrawsAWorkingWindowFrame_AndOthersKeepWindows() => Ui.Run(() =>
    {
        var app = Application.Current!;
        using var env = new DesktopTestEnv();
        var shell = new MainWindowViewModel(env.Services, new DialogHost());
        var window = new MainWindow { DataContext = shell, Width = 1320, Height = 840 };
        window.Show();
        var closed = false;
        window.Closed += (_, _) => closed = true;
        try
        {
            Assert.False(window.DrawsOwnFrame);
            Assert.Equal(WindowDecorations.Full, window.WindowDecorations);
            Assert.False(window.TitleBar.IsVisible);
            Assert.Equal(new Thickness(0), window.WindowFrame.BorderThickness);

            SkinCatalog.Apply(app, SkinCatalog.Find("aero"), ThemeVariant.Dark);
            Ui.Pump(TimeSpan.FromMilliseconds(50));
            Assert.True(window.DrawsOwnFrame);
            Assert.Equal(WindowDecorations.BorderOnly, window.WindowDecorations);
            Assert.True(window.TitleBar.IsVisible);
            Assert.Equal(30, window.TitleBar.Bounds.Height);
            Assert.Equal(new Thickness(4, 0, 4, 4), window.WindowFrame.BorderThickness);
            Assert.Equal("ModIt", window.TitleBar.FindControl<TextBlock>("TitleText")!.Text);

            var minimize = window.TitleBar.FindControl<Button>("MinimizeButton")!;
            var maximize = window.TitleBar.FindControl<Button>("MaximizeButton")!;
            var close = window.TitleBar.FindControl<Button>("CloseButton")!;
            Assert.Equal(["Minimize", "Maximize", "Close"], new[] { minimize, maximize, close }.Select(b => Avalonia.Automation.AutomationProperties.GetName(b)));

            maximize.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(WindowState.Maximized, window.WindowState);
            Assert.Equal("Restore", Avalonia.Automation.AutomationProperties.GetName(maximize)); // the button becomes Restore
            Assert.Equal(new Thickness(0), window.WindowFrame.BorderThickness); // maximized, the frame's edges go, as XP's did
            maximize.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(WindowState.Normal, window.WindowState);
            Assert.Equal(new Thickness(4, 0, 4, 4), window.WindowFrame.BorderThickness);
            minimize.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(WindowState.Minimized, window.WindowState);
            window.WindowState = WindowState.Normal;

            // Switching back gives Windows its frame again.
            SkinCatalog.Apply(app, SkinCatalog.Find("kawaii"), ThemeVariant.Dark);
            Ui.Pump(TimeSpan.FromMilliseconds(50));
            Assert.Equal(WindowDecorations.Full, window.WindowDecorations);
            Assert.False(window.TitleBar.IsVisible);

            SkinCatalog.Apply(app, SkinCatalog.Find("aero"), ThemeVariant.Dark);
            Ui.Pump(TimeSpan.FromMilliseconds(50));
            close.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.True(closed);
        }
        finally
        {
            app.RequestedThemeVariant = ThemeVariant.Dark;
            window.Close();
        }
    });

    [Theory]
    [InlineData(1, 300, Avalonia.Controls.WindowEdge.West)]
    [InlineData(1000, 300, Avalonia.Controls.WindowEdge.East)]
    [InlineData(500, 798, Avalonia.Controls.WindowEdge.South)]
    [InlineData(500, 0.5, Avalonia.Controls.WindowEdge.North)]
    [InlineData(2, 797, Avalonia.Controls.WindowEdge.SouthWest)]
    [InlineData(998, 797, Avalonia.Controls.WindowEdge.SouthEast)]
    [InlineData(10, 798, Avalonia.Controls.WindowEdge.SouthWest)] // the corners take 16 px along each side
    public void TheDrawnFramesEdges_ResizeTheWindow(double x, double y, Avalonia.Controls.WindowEdge edge) =>
        Assert.Equal(edge, MainWindow.FrameEdge(new Point(x, y), new Size(1001, 800), new Thickness(4, 0, 4, 4)));

    [Fact]
    public void InsideTheFrame_IsNoEdge() =>
        Assert.Null(MainWindow.FrameEdge(new Point(500, 400), new Size(1001, 800), new Thickness(4, 0, 4, 4)));

    /// <summary>The decorations are paint only: under the content, never hit-tested or focusable, so they block nothing.</summary>
    [Theory]
    [InlineData("cyberhacker")]
    [InlineData("kawaii")]
    public Task Decorations_AreUnderTheContent_AndNeverInTheWay(string id) => Ui.Run(() =>
    {
        var app = Application.Current!;
        using var env = new DesktopTestEnv();
        var window = new MainWindow { DataContext = new MainWindowViewModel(env.Services, new DialogHost()), Width = 1320, Height = 840 };
        window.Show();
        try
        {
            SkinCatalog.Apply(app, SkinCatalog.Find(id), ThemeVariant.Dark);
            Ui.Pump(TimeSpan.FromMilliseconds(50));
            var layers = new[] { window.RailDecor, window.ContentDecor };
            Assert.All(layers, l => Assert.IsType<ImageBrush>(l.Background)); // the sidebar's and the page corner's art
            Assert.All(layers, l => Assert.False(l.IsHitTestVisible || l.Focusable));
            var content = window.GetVisualDescendants().OfType<TransitioningContentControl>().Single();
            var corner = window.ContentDecor;
            var parent = (Panel)corner.GetVisualParent()!;
            Assert.True(parent.Children.IndexOf(corner) < parent.Children.IndexOf(content)); // drawn before (under) the pages
        }
        finally
        {
            app.RequestedThemeVariant = ThemeVariant.Dark;
            window.Close();
        }
    });

    /// <summary>Toggles, checkboxes and the like take the skin's accent too, not the accent Fluent started with.</summary>
    [Theory]
    [MemberData(nameof(SkinIds))]
    public Task FluentsAccentControls_FollowTheSkin(string id) => Ui.Run(() =>
    {
        var skin = SkinCatalog.Find(id);
        if (skin.FollowsThemeSetting)
        {
            return;
        }

        var tokens = SkinCatalog.TokensOf(skin);
        var accent = (Color)tokens["SystemAccentColor"]!;
        foreach (var key in new[] { "ToggleSwitchFillOn", "CheckBoxCheckBackgroundFillChecked", "RadioButtonOuterEllipseCheckedFill", "SliderTrackValueFill", "SystemControlHighlightAccentBrush" })
        {
            Assert.True(tokens.TryGetValue(key, out var brush), $"{id}: no {key}");
            Assert.Equal(accent, Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color);
        }

        Assert.Equal(tokens.ContainsKey("ButtonShadow"), tokens.ContainsKey("ButtonHoverShadow")); // derived from the skin's own ButtonShadow
    });

    [Fact]
    public void ASavedFileThatIsDamaged_MeansTheDefaults()
    {
        Directory.CreateDirectory(_home);
        File.WriteAllText(Path.Combine(_home, "appearance.json"), "{ not json");
        Assert.Equal(new AppearancePreferences(), SkinThemeService.Load(_home));
    }

    [Fact]
    public Task ThePicker_ShowsEverySkin_WithItsOwnPreview_AndSelectsOne() => Ui.Run(() =>
    {
        using var env = new DesktopTestEnv();
        var settings = new SettingsViewModel(env.Services);
        Assert.Equal(SkinCatalog.All.Select(s => s.Name), settings.Skins.Select(s => s.Name));
        Assert.Equal(["default"], settings.Skins.Where(s => s.IsSelected).Select(s => s.Id));
        Assert.True(settings.IsDefaultSkin);

        var aero = settings.Skins.Single(s => s.Id == "aero");
        Assert.IsType<ImageBrush>(aero.Background); // the preview uses the skin's own art and tokens
        Assert.IsType<LinearGradientBrush>(aero.Primary);
        Assert.Equal(new CornerRadius(6), aero.ButtonRadius);

        settings.SelectSkinCommand.Execute(aero);
        Assert.Equal("aero", env.Services.Theme.Skin);
        Assert.Equal(["aero"], settings.Skins.Where(s => s.IsSelected).Select(s => s.Id));
        Assert.False(settings.IsDefaultSkin); // the Theme setting is for ModIt's own skin
        Assert.Equal("Frutiger Aero", settings.SkinName);
    });

    // ------------------------------------------------------------------ colour maths (WCAG 2.x)

    private static object Token(Application app, SkinDefinition skin, string key) =>
        SkinCatalog.Token(app, skin, key, ThemeVariant.Dark) ?? throw new Xunit.Sdk.XunitException($"{skin.Id}: no '{key}'");

    /// <summary>A brush's colours: a solid's one, or every stop of a gradient (images are judged by the skin's backdrop).</summary>
    private static IReadOnlyList<Color> Solid(object brush) => brush switch
    {
        ISolidColorBrush s => [Color.FromArgb((byte)(s.Color.A * s.Opacity), s.Color.R, s.Color.G, s.Color.B)],
        IGradientBrush g => g.GradientStops.Select(x => x.Color).ToList(),
        _ => [],
    };

    private static Color Over(Color top, Color under)
    {
        var a = top.A / 255.0;
        byte Mix(byte t, byte u) => (byte)Math.Round(t * a + u * (1 - a));
        return Color.FromRgb(Mix(top.R, under.R), Mix(top.G, under.G), Mix(top.B, under.B));
    }

    private static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    private static double Contrast(Color a, Color b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }
}
