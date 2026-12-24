using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace ModIt.Desktop.Views;

/// <summary>
/// Plays the startup identity once (see StartupChoreography): it starts the startup sound on its first frame and
/// times every frame from that moment, so they stay together. When ModIt is ready (MarkReady) and the identity has
/// been shown, it hands over with a fade; while ModIt still loads it holds the finished identity, gently, without
/// starting again; and it never keeps anyone: a click or a key skips it, a slow start shows ModIt anyway after
/// <see cref="StartupChoreography.MaxWait"/>, and an error or a missing render loop ends it at once.
/// </summary>
public partial class StartupSplash : UserControl
{
    private readonly Stopwatch _clock = new();
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TextBlock[] _letters;
    private readonly Ellipse[] _rings;
    private readonly BlurEffect[] _blurs;
    private readonly DropShadowEffect _nameGlow = new() { OffsetX = 0, OffsetY = 0 };
    private Action? _onFirstFrame;
    private DispatcherTimer? _guard;
    private bool _reduced, _ready, _started;
    private double? _fadeFrom;
    private Color _glow = Color.Parse("#7C83FF"), _glow2 = Color.Parse("#7C83FF"), _text = Colors.White;

    public StartupSplash()
    {
        InitializeComponent();
        _letters = [L0, L1, L2, L3, L4];
        _rings = [Ring0, Ring1, Ring2, Ring3];
        _blurs = _letters.Select(_ => new BlurEffect()).ToArray();
        foreach (var letter in _letters)
        {
            letter.FontSize = 46;
            letter.FontWeight = FontWeight.SemiBold;
            letter.Margin = new Thickness(-0.4, 0);
        }

        PointerPressed += (_, e) =>
        {
            Skip();
            e.Handled = true;
        };
    }

    /// <summary>Done: the identity has handed over (or was skipped, or ended early) and is gone.</summary>
    public Task Finished => _finished.Task;

    public bool IsRunning => _started && !_finished.Task.IsCompleted;

    /// <summary>The seconds since it started (and the sound with it).</summary>
    public double Elapsed => _clock.Elapsed.TotalSeconds;

    /// <summary>When the hand-over began, once it has.</summary>
    public double? FadeFrom => _fadeFrom;

    /// <summary>Starts it, once: <paramref name="onFirstFrame"/> (the startup sound) runs as the first frame is drawn.</summary>
    public void Start(Action? onFirstFrame, bool reducedMotion)
    {
        if (_started)
        {
            return; // once per run of ModIt: never again on navigation or a change of skin
        }

        _started = true;
        _reduced = reducedMotion;
        _onFirstFrame = onFirstFrame;
        try
        {
            ApplySkin();
            Render(0);
            IsVisible = true;
            Focus();
            _guard = new DispatcherTimer { Interval = TimeSpan.FromSeconds(StartupChoreography.MaxWait + 3) };
            _guard.Tick += (_, _) =>
            {
                if (!_held)
                {
                    Finish(); // in case frames never come (not while ModIt holds it on purpose)
                }
            };
            _guard.Start();
            if (TopLevel.GetTopLevel(this) is { } top)
            {
                top.RequestAnimationFrame(OnFrame);
            }
            else
            {
                Finish();
            }
        }
        catch (Exception)
        {
            Finish();
        }
    }

    /// <summary>Shows it without its clock or sound, to draw chosen moments with <see cref="Render"/> (tests, the demo).</summary>
    public void Preview(bool reducedMotion = false)
    {
        _reduced = reducedMotion;
        ApplySkin();
        IsVisible = true;
    }

    /// <summary>ModIt has loaded: hand over once the identity has been shown (at once if it already has).</summary>
    public void MarkReady() => _ready = true;

    /// <summary>
    /// While ModIt does something the app mustn't be used during (e.g. moving folders to a new layout, once): the identity
    /// stays, with <paramref name="message"/> beneath it, and neither the time limit nor a key hands over. Null: done.
    /// </summary>
    public void Hold(string? message)
    {
        _held = message is not null;
        Status.Text = message ?? "";
        Status.IsVisible = message is not null;
    }

    private bool _held;

    /// <summary>A click or a key: hand over now (not while held).</summary>
    public void Skip()
    {
        if (IsRunning && _fadeFrom is null && !_held)
        {
            _fadeFrom = Math.Max(Elapsed, 0);
        }
    }

    private void OnFrame(TimeSpan _)
    {
        if (!IsRunning)
        {
            return;
        }

        try
        {
            if (!_clock.IsRunning)
            {
                _onFirstFrame?.Invoke(); // the sound and t = 0, together
                _onFirstFrame = null;
                _clock.Start();
            }

            var t = Elapsed;
            if (_fadeFrom is null && !_held && ((_ready && t >= StartupChoreography.HoldEnd) || t >= StartupChoreography.MaxWait))
            {
                _fadeFrom = t;
            }

            if (Render(t))
            {
                Finish();
                return;
            }

            TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnFrame);
        }
        catch (Exception)
        {
            Finish(); // never stuck on the identity
        }
    }

    /// <summary>Draws the moment <paramref name="t"/> seconds in; true once the hand-over is complete.</summary>
    public bool Render(double t, double? fadeFrom = null)
    {
        var f = StartupChoreography.At(t, _reduced, fadeFrom ?? _fadeFrom);
        if (_fadeFrom is null && fadeFrom is null && t > StartupChoreography.HoldEnd)
        {
            // Still loading: the finished identity breathes, gently, rather than starting over.
            var breath = 0.5 - 0.5 * Math.Cos(2 * Math.PI * (t - StartupChoreography.HoldEnd) / 2.6);
            f.IconGlow += 0.18 * breath;
            f.NameGlow += 0.1 * breath;
        }

        Opacity = f.Opacity;
        Root.RenderTransform = new ScaleTransform(f.Zoom, f.Zoom);
        Veil.Opacity = f.Veil;
        Halo.Opacity = Math.Clamp(f.Halo, 0, 1);

        Spark.Opacity = f.SparkOpacity;
        Spark.RenderTransform = new ScaleTransform(f.SparkSize / 4, f.SparkSize / 4);
        PowerLine.Opacity = f.PowerLine;
        PowerLine.RenderTransform = new ScaleTransform(Math.Max(0.05, f.IconScale), 1);

        IconHost.Opacity = f.IconOpacity;
        IconHost.RenderTransform = new ScaleTransform(f.IconScale, f.IconScale * Math.Max(0.015, f.IconOpen));
        var glow = Math.Clamp(f.IconGlow, 0, 1.4);
        Icon.BoxShadow = new BoxShadows(new BoxShadow { Blur = 8 + 46 * glow, Spread = 2 * glow, Color = WithAlpha(_glow, 0.9 * Math.Min(1, glow)) });
        Sweep.Opacity = f.Sweep is > -1 and < 2 ? 1 : 0;
        Sweep.RenderTransform = new TransformGroup
        {
            Children = { new RotateTransform(22), new TranslateTransform(-110 + 110 * f.Sweep, 0) },
        };

        for (var i = 0; i < _rings.Length; i++)
        {
            var ring = f.Rings[i];
            _rings[i].Opacity = ring.Opacity;
            _rings[i].RenderTransform = new ScaleTransform(ring.Scale * f.IconScale, ring.Scale * f.IconScale);
            _rings[i].Stroke = new SolidColorBrush(ring.Secondary ? _glow2 : _glow);
        }

        var width = NameText.Bounds.Width > 0 ? NameText.Bounds.Width : 150;
        for (var i = 0; i < _letters.Length; i++)
        {
            var l = f.Letter[i];
            var letter = _letters[i];
            letter.Opacity = l.Opacity;
            letter.RenderTransform = new TranslateTransform((i - (StartupChoreography.Letters - 1) / 2.0) * 34 * l.Spread, 0);
            letter.Foreground = new SolidColorBrush(Mix(_text, Mix(_glow, Colors.White, 0.35), Math.Clamp(l.Edge, 0, 1)));
            _blurs[i].Radius = l.Blur;
            letter.Effect = l.Blur > 0.25 ? _blurs[i] : null;
        }

        var nameGlow = Math.Clamp(f.NameGlow, 0, 1);
        _nameGlow.Color = _glow;
        _nameGlow.BlurRadius = 6 + 26 * nameGlow;
        _nameGlow.Opacity = nameGlow;
        NameText.Effect = nameGlow > 0.02 ? _nameGlow : null;

        Scan.Opacity = f.Scan is > -0.05 and < 1.05 ? f.ScanOpacity : 0;
        Scan.RenderTransform = new TranslateTransform((f.Scan - 0.5) * width * 1.12, 0);
        Sparkles.Opacity = f.Sparkle;
        Sparkles.RenderTransform = new ScaleTransform(0.9 + 0.15 * f.Sparkle, 0.9 + 0.15 * f.Sparkle);
        return f.Done;
    }

    /// <summary>The skin's colours for the surrounding light; the icon and the name stay the same in every skin.</summary>
    private void ApplySkin()
    {
        _glow = ColorOf("SplashGlowBrush") ?? ColorOf("AccentBrush") ?? _glow;
        _glow2 = ColorOf("SplashSecondaryGlowBrush") ?? _glow;
        _text = ColorOf("TextPrimaryBrush") ?? _text;
        var surface = ColorOf("SurfaceBaseBrush") ?? Colors.Black;
        Veil.Fill = Radial(WithAlpha(surface, 0.82), WithAlpha(surface, 0));
        Halo.Fill = Radial(WithAlpha(_glow, 0.42), WithAlpha(_glow2, 0));
        Spark.Fill = new SolidColorBrush(Mix(_glow, Colors.White, 0.7));
        PowerLine.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
            GradientStops = { new GradientStop(WithAlpha(_glow, 0), 0), new GradientStop(Colors.White, 0.5), new GradientStop(WithAlpha(_glow, 0), 1) },
        };
        Scan.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(WithAlpha(_glow, 0), 0), new GradientStop(Mix(_glow, Colors.White, 0.5), 0.5), new GradientStop(WithAlpha(_glow, 0), 1) },
        };
        Scan.BoxShadow = new BoxShadows(new BoxShadow { Blur = 12, Color = WithAlpha(_glow, 0.8) });
        Sparkles.IsVisible = this.TryFindResource("SplashSparkles", ActualThemeVariant, out var sparkles) && sparkles is true;
        foreach (var star in Sparkles.Children.OfType<PathIcon>())
        {
            star.Foreground = new SolidColorBrush(_glow2);
        }
    }

    private Color? ColorOf(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) ? value switch
        {
            ISolidColorBrush s => s.Color,
            IGradientBrush { GradientStops.Count: > 0 } g => g.GradientStops[0].Color,
            Color c => c,
            _ => null,
        } : null;

    private static RadialGradientBrush Radial(Color centre, Color edge) => new()
    {
        GradientStops = { new GradientStop(centre, 0), new GradientStop(Mix(centre, edge, 0.6), 0.55), new GradientStop(edge, 1) },
    };

    private static Color WithAlpha(Color c, double a) => Color.FromArgb((byte)Math.Clamp(a * 255, 0, 255), c.R, c.G, c.B);

    private static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    private void Finish()
    {
        _guard?.Stop();
        _clock.Stop();
        IsVisible = false;
        if (Parent is Panel panel)
        {
            panel.Children.Remove(this); // gone for good: nothing of it stays in the window
        }

        _finished.TrySetResult();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (IsRunning)
        {
            Skip();
            e.Handled = true;
        }
    }
}
