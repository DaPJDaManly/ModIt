namespace ModIt.Desktop.Views;

/// <summary>
/// The Neon Awakening startup sequence, composed on the startup sound (Assets/startup.wav, 3.9 s). Every value on
/// screen is a function of the time since the sound started, so picture and sound can't drift apart. The beats are the
/// sound's own events, measured from the file:
/// <list type="bullet">
/// <item>0.00–0.55 s: a sub bass and a dark pad swell in. The screen is empty; a point of light ignites at the centre.</item>
/// <item>0.55, 0.88, 1.20, 1.50 s: four rising plucks (D, F, A, C). The icon powers on like a tube (a bright line opening
/// into the picture) and grows a step on each pluck, each with a pulse of light; the last step overshoots.</item>
/// <item>1.85 s: the bell, the loudest attack (D5 over A4). The icon settles, light sweeps across its gloss, and the
/// name starts assembling beneath it: letters close in from wide tracking and come into focus as a scan line passes.</item>
/// <item>2.60 s: the last sustained chord, before the filter closes. The name is complete; a final glow confirms it.</item>
/// <item>2.80–3.90 s: the sound fades. The identity holds, then hands over to ModIt (from 3.40 s, when ModIt is ready).</item>
/// </list>
/// </summary>
public static class StartupChoreography
{
    public const double Ignite = 0.30;
    public static readonly double[] Plucks = [0.55, 0.88, 1.20, 1.50];
    public const double Bell = 1.85;
    public const double Final = 2.60;
    public const double HoldEnd = 3.40;
    public const double FadeLength = 0.45;
    public const double SoundLength = 3.90;

    /// <summary>The longest ModIt waits for itself behind the identity before showing anyway, so a slow start never strands anyone here.</summary>
    public const double MaxWait = 10.0;

    public const int Letters = 5; // M o d I t

    /// <summary>The icon's size before each pluck, after it, and at the top of the overshoot.</summary>
    private static readonly double[] Steps = [0.46, 0.64, 0.79, 0.92, 1.06];

    public static Frame At(double t, bool reducedMotion = false, double? fadeFrom = null) =>
        reducedMotion ? Calm(t, fadeFrom) : Full(t, fadeFrom);

    private static Frame Full(double t, double? fadeFrom)
    {
        var f = new Frame();

        // A point of light ignites, then becomes the line the icon opens from.
        f.SparkOpacity = Smooth(Ignite, Plucks[0], t) * (1 - Smooth(Plucks[0], Plucks[0] + 0.12, t));
        f.SparkSize = 2 + 10 * Smooth(Ignite, Plucks[0], t);

        // Power-on: a bright line (the icon's full width, no height) opens vertically into the icon.
        f.IconOpen = EaseOut(Clamp01((t - Plucks[0]) / 0.30));
        f.IconOpacity = Smooth(Plucks[0] - 0.02, Plucks[0] + 0.06, t);
        f.PowerLine = Smooth(Plucks[0] - 0.03, Plucks[0] + 0.02, t) * (1 - Smooth(Plucks[0] + 0.08, Plucks[0] + 0.32, t));

        // Growth: a step on each pluck, eased; the last one overshoots, then a damped spring settles it on the bell.
        f.IconScale = Steps[0];
        for (var i = 0; i < Plucks.Length; i++)
        {
            var length = i == Plucks.Length - 1 ? 0.30 : 0.28;
            var p = Clamp01((t - Plucks[i]) / length);
            if (p > 0)
            {
                f.IconScale = Steps[i] + (Steps[i + 1] - Steps[i]) * (i == Plucks.Length - 1 ? EaseInOut(p) : EaseOut(p));
            }
        }

        var peak = Plucks[^1] + 0.30;
        if (t > peak)
        {
            var s = t - peak;
            f.IconScale = 1 + (Steps[^1] - 1) * Math.Exp(-s / 0.12) * Math.Cos(2 * Math.PI * s / 0.55);
        }

        // Energy: a ring and a brightening on each pluck; a flash and a gloss sweep on the bell.
        for (var i = 0; i < Plucks.Length; i++)
        {
            var p = (t - Plucks[i]) / 0.7;
            f.Rings[i] = p is > 0 and < 1 ? new Ring(1 + 0.75 * EaseOut(p), 0.55 * (1 - p) * (1 - p), i % 2 == 1) : default;
            f.IconGlow += 0.35 * Pulse(t, Plucks[i], 0.25);
        }

        f.IconGlow += 0.18 * Smooth(Plucks[0], Bell, t) + 0.9 * Pulse(t, Bell, 0.45) + 0.25 * Smooth(Bell, Bell + 0.3, t) + 0.45 * Pulse(t, Final, 0.5);
        f.Sweep = t < Bell ? -1 : -1 + 3 * EaseInOut(Clamp01((t - Bell) / 0.42));
        f.Halo = 0.35 * Smooth(Ignite, Bell, t) + 0.35 * Pulse(t, Bell, 0.6) + 0.25 * Pulse(t, Final, 0.6);

        // The name: letters close in from wide tracking and resolve as the scan passes over them, left to right.
        const double scanFrom = Bell + 0.10, scanTo = Final - 0.08;
        f.Scan = (t - scanFrom) / (scanTo - scanFrom);
        f.ScanOpacity = Smooth(scanFrom - 0.05, scanFrom + 0.05, t) * (1 - Smooth(scanTo - 0.05, scanTo + 0.06, t));
        for (var i = 0; i < Letters; i++)
        {
            var reach = scanFrom + (scanTo - scanFrom) * (i + 0.5) / Letters; // when the scan is over this letter
            var start = Bell + 0.02 + i * 0.05;
            var p = Clamp01((t - start) / (reach + 0.10 - start));
            var e = EaseOut(p);
            f.Letter[i] = new Letter(
                Opacity: Smooth(0, 0.35, p),
                Spread: 1 - e,
                Blur: 9 * Math.Pow(1 - e, 1.6),
                Edge: 0.9 * Pulse(t, reach, 0.3)); // lit as the scan crosses it
        }

        // Confirmation: the finished name glows once, then rests.
        f.NameGlow = 0.9 * Pulse(t, Final, 0.55) + 0.12 * Smooth(Final, Final + 0.4, t);
        f.Sparkle = Pulse(t, Final + 0.05, 0.7);
        f.Veil = Smooth(0, Plucks[0], t);

        Hand(ref f, t, fadeFrom);
        return f;
    }

    /// <summary>Reduced motion: the same beats and colours, with no scaling, sweeping or blurring: the icon and the name light up.</summary>
    private static Frame Calm(double t, double? fadeFrom)
    {
        var f = new Frame
        {
            IconOpen = 1,
            IconScale = 1,
            IconOpacity = Smooth(Plucks[0], Plucks[0] + 0.45, t),
            Sweep = -1,
            Scan = -1,
            Veil = Smooth(0, Plucks[0], t),
        };
        f.IconGlow = 0.25 * Smooth(Plucks[0], Bell, t) + 0.35 * Pulse(t, Bell, 0.6);
        f.Halo = 0.3 * Smooth(Plucks[0], Bell, t);
        for (var i = 0; i < Letters; i++)
        {
            f.Letter[i] = new Letter(Smooth(Bell, Bell + 0.4, t), 0, 0, 0);
        }

        f.NameGlow = 0.4 * Pulse(t, Final, 0.6);
        Hand(ref f, t, fadeFrom);
        return f;
    }

    /// <summary>The hand-over to ModIt: the identity fades (and drifts a touch closer) from <paramref name="fadeFrom"/>.</summary>
    private static void Hand(ref Frame f, double t, double? fadeFrom)
    {
        if (fadeFrom is { } from && t >= from)
        {
            var p = EaseInOut(Clamp01((t - from) / FadeLength));
            f.Opacity = 1 - p;
            f.Zoom = 1 + 0.035 * p;
            f.Done = p >= 1;
        }
    }

    // ------------------------------------------------------------------ easing

    private static double Clamp01(double x) => Math.Clamp(x, 0, 1);

    private static double Smooth(double from, double to, double t)
    {
        var x = Clamp01((t - from) / (to - from));
        return x * x * (3 - 2 * x);
    }

    private static double EaseOut(double x) => 1 - Math.Pow(1 - x, 3);

    private static double EaseInOut(double x) => x < 0.5 ? 4 * x * x * x : 1 - Math.Pow(-2 * x + 2, 3) / 2;

    /// <summary>A quick rise at <paramref name="at"/> and a smooth decay over <paramref name="decay"/> seconds.</summary>
    private static double Pulse(double t, double at, double decay)
    {
        var s = t - at;
        return s < 0 ? 0 : Math.Min(1, s / 0.04) * Math.Exp(-s / decay * 2.2);
    }

    public record struct Ring(double Scale, double Opacity, bool Secondary);

    public record struct Letter(double Opacity, double Spread, double Blur, double Edge);

    /// <summary>Everything on screen at one moment (sizes relative, 0..1 unless noted).</summary>
    public sealed class Frame
    {
        public double Opacity { get; set; } = 1;
        public double Zoom { get; set; } = 1;
        public bool Done { get; set; }
        public double Veil { get; set; }
        public double SparkOpacity { get; set; }
        public double SparkSize { get; set; }
        public double PowerLine { get; set; }
        public double IconOpacity { get; set; }
        public double IconOpen { get; set; }
        public double IconScale { get; set; }
        public double IconGlow { get; set; }
        public double Halo { get; set; }

        /// <summary>The gloss highlight's position across the icon: -1 (before it) to 2 (past it).</summary>
        public double Sweep { get; set; }

        public Ring[] Rings { get; } = new Ring[4];
        public Letter[] Letter { get; } = new Letter[Letters];

        /// <summary>The scan line's position across the name, 0..1 (outside: not on it).</summary>
        public double Scan { get; set; }

        public double ScanOpacity { get; set; }
        public double NameGlow { get; set; }
        public double Sparkle { get; set; }
    }
}
