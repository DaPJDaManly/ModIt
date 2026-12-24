using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using ModIt.Desktop.Services;
using ModIt.Desktop.ViewModels;
using ModIt.Desktop.Views;
using ModIt.UI.Skins;

namespace ModIt.Desktop.Tests;

/// <summary>The Neon Awakening startup identity: its choreography on the sound's beats, the hand-over, and its safety nets.</summary>
public sealed class StartupSplashTests
{
    private static readonly double[] Moments = [0.0, 0.42, 0.62, 0.95, 1.30, 1.62, 1.80, 1.95, 2.15, 2.35, 2.62, 3.0, 3.55];

    /// <summary>With MODIT_SCREENSHOTS, the beats under every skin (and calm, reduced-motion ones) as pictures.</summary>
    [Fact]
    public Task TheIdentity_DrawsEveryBeat_InEverySkin() => Ui.Run(() =>
    {
        var app = Application.Current!;
        using var env = new DesktopTestEnv();
        var window = new MainWindow { DataContext = new MainWindowViewModel(env.Services, new DialogHost()), Width = 1320, Height = 840 };
        window.Show();
        try
        {
            foreach (var skin in SkinCatalog.All)
            {
                SkinCatalog.Apply(app, skin, ThemeVariant.Dark);
                Ui.Pump(TimeSpan.FromMilliseconds(30));
                window.Splash.Preview();
                foreach (var t in Moments)
                {
                    window.Splash.Render(t, fadeFrom: t > 3.4 ? 3.4 : null);
                    RenderingTests.Capture(window, $"startup-{skin.Id}-{t:0.00}");
                }
            }
        }
        finally
        {
            app.RequestedThemeVariant = ThemeVariant.Dark;
            window.Close();
        }
    });

    /// <summary>
    /// With MODIT_STARTUP_DEMO=&lt;folder&gt;: the whole sequence at 30 frames a second in every skin (with the hand-over
    /// into Home), for a demonstration played against the sound. Does nothing otherwise.
    /// </summary>
    [Fact]
    public Task DemoFrames_WhenAskedFor() => Ui.Run(() =>
    {
        if (Environment.GetEnvironmentVariable("MODIT_STARTUP_DEMO") is not { Length: > 0 } folder)
        {
            return;
        }

        var app = Application.Current!;
        using var env = new DesktopTestEnv();
        var shell = new MainWindowViewModel(env.Services, new DialogHost());
        var window = new MainWindow { DataContext = shell, Width = 1320, Height = 840 };
        window.Show();
        try
        {
            Ui.Wait(shell.CurrentPage!.LoadAsync());
            foreach (var skin in SkinCatalog.All)
            {
                SkinCatalog.Apply(app, skin, ThemeVariant.Dark);
                Ui.Pump(TimeSpan.FromMilliseconds(30));
                window.Splash.Preview();
                var dir = Directory.CreateDirectory(Path.Combine(folder, skin.Id)).FullName;
                for (var frame = 0; frame <= (int)(StartupChoreography.SoundLength * 30); frame++)
                {
                    window.Splash.Render(frame / 30.0, fadeFrom: StartupChoreography.HoldEnd);
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
#pragma warning disable CS0618 // PNG is the default encoding
                    window.CaptureRenderedFrame()?.Save(Path.Combine(dir, $"f{frame:000}.png"));
#pragma warning restore CS0618
                }
            }
        }
        finally
        {
            app.RequestedThemeVariant = ThemeVariant.Dark;
            window.Close();
        }
    });

    // ------------------------------------------------------------------ the choreography, on the sound's beats

    private static StartupChoreography.Frame At(double t, bool calm = false, double? fade = null) => StartupChoreography.At(t, calm, fade);

    /// <summary>The beats are the sound's own: read from the startup sound ModIt ships, not assumed.</summary>
    [Fact]
    public void TheBeats_AreTheStartupSoundsOwnEvents()
    {
        var (rate, samples) = ReadWav(StartupSound.Bytes());
        Assert.InRange(samples.Length / (double)rate, StartupChoreography.SoundLength - 0.05, StartupChoreography.SoundLength + 0.05);

        // The bell is the strongest attack in the sound (the rise in its high band), and the name starts on it.
        var hop = rate / 100;
        var high = HighBandDb(samples, hop);
        var strongest = Enumerable.Range(1, high.Length - 1).MaxBy(i => high[i] - high[i - 1]);
        Assert.InRange(strongest / 100.0, StartupChoreography.Bell - 0.03, StartupChoreography.Bell + 0.03);

        // Before the first pluck it's a swell (quiet, rising), not an attack: the screen is still empty then.
        var loud = LoudnessDb(samples, hop);
        Assert.True(loud[5] < loud[30] && loud[30] < loud[50]);
        // The first pluck is the first attack after the swell.
        Assert.Contains(Enumerable.Range(50, 12), i => high[i] - high[i - 1] > 3);
        // The sound has faded into silence by the time the identity has handed over.
        Assert.True(loud[(int)((StartupChoreography.HoldEnd + StartupChoreography.FadeLength) * 100)] < -45);
        // And it's still sounding (the last chord) at the final glow.
        Assert.True(loud[(int)(StartupChoreography.Final * 100)] > -20);
    }

    [Fact]
    public void TheScreen_StartsEmpty_AndTheIconPowersOn_OnTheFirstPluck()
    {
        var start = At(0);
        Assert.Equal(0, start.IconOpacity);
        Assert.All(start.Letter, l => Assert.Equal(0, l.Opacity));
        Assert.True(At(0.45).SparkOpacity > 0.5); // a point of light ignites first
        Assert.Equal(0, At(0.45).IconOpacity);
        Assert.True(At(StartupChoreography.Plucks[0] + 0.02).PowerLine > 0.5); // a bright line...
        Assert.True(At(StartupChoreography.Plucks[0] + 0.02).IconOpen < 0.3); // ...that opens into the icon
        Assert.Equal(1, At(StartupChoreography.Plucks[0] + 0.35).IconOpen, 3);
    }

    [Fact]
    public void TheIcon_GrowsAStepOnEachPluck_Overshoots_AndSettlesOnTheBell()
    {
        var plucks = StartupChoreography.Plucks;
        var sizes = plucks.Select(p => At(p + 0.27).IconScale).ToList();
        Assert.Equal(sizes.OrderBy(s => s), sizes); // larger at each step
        for (var i = 0; i < plucks.Length; i++)
        {
            Assert.True(At(plucks[i] - 0.01).Rings[i].Opacity == 0 && At(plucks[i] + 0.1).Rings[i].Opacity > 0.2, $"pluck {i}: a ring of light");
            Assert.True(At(plucks[i] + 0.03).IconGlow > At(plucks[i] - 0.01).IconGlow, $"pluck {i}: it brightens");
        }

        var curve = Enumerable.Range(0, 120).Select(k => (T: 1.5 + k * 0.01, S: At(1.5 + k * 0.01).IconScale)).ToList();
        var peak = curve.MaxBy(c => c.S);
        Assert.InRange(peak.S, 1.03, 1.08); // a slight overshoot, not a bounce
        Assert.True(peak.T < StartupChoreography.Bell);
        Assert.InRange(At(2.4).IconScale, 0.99, 1.01); // settled
        Assert.True(curve.Count(c => c.S < 0.995) <= 30); // at most one small dip below, then still
        Assert.True(At(StartupChoreography.Bell + 0.05).IconGlow > At(StartupChoreography.Bell - 0.02).IconGlow + 0.5); // the bell's flash
        Assert.InRange(At(StartupChoreography.Bell + 0.2).Sweep, -1, 2); // and the gloss sweep
    }

    [Fact]
    public void TheName_AssemblesFromTheBell_AndIsCompleteOnTheFinalTone()
    {
        Assert.All(At(StartupChoreography.Bell - 0.01).Letter, l => Assert.Equal(0, l.Opacity));
        Assert.True(At(StartupChoreography.Bell + 0.12).Letter[0].Opacity > 0);
        var midway = At(2.15);
        Assert.True(midway.Letter[4].Spread > 0.1 && midway.Letter[4].Blur > 0.5); // the last letters still wide and soft
        Assert.True(midway.ScanOpacity > 0.5 && midway.Scan is > 0 and < 1); // the scan is passing over them
        Assert.True(midway.Letter[0].Spread < midway.Letter[4].Spread); // left to right

        var done = At(StartupChoreography.Final);
        Assert.All(done.Letter, l => Assert.True(l.Opacity > 0.99 && l.Spread < 0.02 && l.Blur < 0.3, "sharp, in place"));
        Assert.True(At(StartupChoreography.Final + 0.05).NameGlow > At(StartupChoreography.Final - 0.1).NameGlow + 0.5); // the confirming glow
        Assert.True(At(3.2).NameGlow < 0.3); // and it rests
    }

    [Fact]
    public void TheHandOver_FadesOut_FromWhenModItIsReady()
    {
        Assert.Equal(1, At(5.0).Opacity); // nothing fades until it's told to
        var from = StartupChoreography.HoldEnd;
        Assert.Equal(1, At(from, fade: from).Opacity);
        Assert.InRange(At(from + StartupChoreography.FadeLength / 2, fade: from).Opacity, 0.3, 0.7);
        var end = At(from + StartupChoreography.FadeLength, fade: from);
        Assert.True(end.Opacity == 0 && end.Done);
    }

    [Fact]
    public void ReducedMotion_KeepsTheBeats_WithoutMovement()
    {
        foreach (var t in Enumerable.Range(0, 40).Select(k => k * 0.1))
        {
            var f = At(t, calm: true);
            Assert.Equal(1, f.IconScale);
            Assert.Equal(1, f.IconOpen);
            Assert.All(f.Rings, r => Assert.Equal(0, r.Opacity));
            Assert.All(f.Letter, l => Assert.True(l.Spread == 0 && l.Blur == 0));
            Assert.True(f.Sweep <= -1 && f.ScanOpacity == 0);
        }

        Assert.Equal(0, At(0.5, calm: true).IconOpacity);
        Assert.True(At(1.2, calm: true).IconOpacity > 0.99);
        Assert.Equal(0, At(StartupChoreography.Bell - 0.01, calm: true).Letter[0].Opacity);
        Assert.True(At(2.4, calm: true).Letter[0].Opacity > 0.99);
    }

    // ------------------------------------------------------------------ the splash in the window

    /// <summary>
    /// A real start: the sound once, with the first frame; ModIt ready early, so the identity plays out, holds and
    /// hands over by the end of the sound; then it's gone from the window, and starting again does nothing.
    /// </summary>
    [Fact]
    public Task AStart_PlaysTheSoundOnce_HandsOverWhenDone_AndNeverAgain() => Ui.Run(() =>
    {
        using var env = new DesktopTestEnv();
        var window = new MainWindow { DataContext = new MainWindowViewModel(env.Services, new DialogHost()), Width = 1320, Height = 840 };
        window.Show();
        try
        {
            var sounds = 0;
            window.Splash.Start(() => sounds++, reducedMotion: false);
            window.Splash.MarkReady();
            Ui.Pump(TimeSpan.FromMilliseconds(400));
            Assert.Equal(1, sounds);
            Assert.True(window.Splash.IsRunning && window.Splash.IsVisible);
            Assert.InRange(window.Splash.Elapsed, 0.2, 0.6); // its clock is the sound's

            // A change of skin while it plays doesn't restart it.
            SkinCatalog.Apply(Application.Current!, SkinCatalog.Find("synthwave"), ThemeVariant.Dark);
            Ui.Pump(TimeSpan.FromMilliseconds(200));
            Assert.True(window.Splash.Elapsed > 0.5);

            var deadline = DateTime.UtcNow.AddSeconds(8);
            while (!window.Splash.Finished.IsCompleted && DateTime.UtcNow < deadline)
            {
                Ui.Pump(TimeSpan.FromMilliseconds(50));
            }

            Assert.True(window.Splash.Finished.IsCompleted);
            Assert.InRange(window.Splash.FadeFrom!.Value, StartupChoreography.HoldEnd, StartupChoreography.HoldEnd + 0.2); // not before it was shown
            Assert.DoesNotContain(window.Splash, window.ContentRoot.Children); // gone from the window
            window.Splash.Start(() => sounds++, reducedMotion: false);
            Ui.Pump(TimeSpan.FromMilliseconds(100));
            Assert.Equal(1, sounds);
            Assert.False(window.Splash.IsVisible);
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            window.Close();
        }
    });

    /// <summary>A key skips it; while ModIt still loads, it holds the finished identity rather than starting over.</summary>
    [Fact]
    public Task AKey_SkipsIt_AndASlowStart_HoldsTheIdentity() => Ui.Run(() =>
    {
        using var env = new DesktopTestEnv();
        var window = new MainWindow { DataContext = new MainWindowViewModel(env.Services, new DialogHost()), Width = 1320, Height = 840 };
        window.Show();
        try
        {
            window.Splash.Start(null, reducedMotion: false);
            Ui.Pump(TimeSpan.FromMilliseconds(300));
            window.KeyPress(Avalonia.Input.Key.Escape, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Escape, null);
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (!window.Splash.Finished.IsCompleted && DateTime.UtcNow < deadline)
            {
                Ui.Pump(TimeSpan.FromMilliseconds(30));
            }

            Assert.True(window.Splash.Finished.IsCompleted); // skipped (ModIt was never marked ready)
            Assert.True(window.Splash.FadeFrom < 1.0);
        }
        finally
        {
            window.Close();
        }

        var slow = new MainWindow { DataContext = new MainWindowViewModel(env.Services, new DialogHost()), Width = 1320, Height = 840 };
        slow.Show();
        try
        {
            slow.Splash.Start(null, reducedMotion: false);
            var until = DateTime.UtcNow.AddSeconds(4.4);
            while (DateTime.UtcNow < until)
            {
                Ui.Pump(TimeSpan.FromMilliseconds(50));
            }

            Assert.True(slow.Splash.IsRunning && slow.Splash.FadeFrom is null); // still holding: ModIt isn't ready
            slow.Splash.MarkReady();
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (!slow.Splash.Finished.IsCompleted && DateTime.UtcNow < deadline)
            {
                Ui.Pump(TimeSpan.FromMilliseconds(30));
            }

            Assert.True(slow.Splash.Finished.IsCompleted); // and hands over as soon as it is
        }
        finally
        {
            slow.Close();
        }
    });

    /// <summary>While ModIt moves folders (once, after an update): the identity stays with a note, and a key can't skip it.</summary>
    [Fact]
    public Task AHold_KeepsTheIdentity_WithItsNote_UntilReleased() => Ui.Run(() =>
    {
        using var env = new DesktopTestEnv();
        var window = new MainWindow { DataContext = new MainWindowViewModel(env.Services, new DialogHost()), Width = 1320, Height = 840 };
        window.Show();
        try
        {
            window.Splash.Start(null, reducedMotion: false);
            window.Splash.Hold("Moving your games and modlists into ModIt's Games folder…");
            window.Splash.MarkReady();
            var until = DateTime.UtcNow.AddSeconds(StartupChoreography.HoldEnd + 0.6);
            while (DateTime.UtcNow < until)
            {
                Ui.Pump(TimeSpan.FromMilliseconds(50));
            }

            window.KeyPress(Avalonia.Input.Key.Escape, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Escape, null);
            Ui.Pump(TimeSpan.FromMilliseconds(300));
            Assert.True(window.Splash.IsRunning && window.Splash.FadeFrom is null); // ready, past its time and a key: still held
            var status = window.Splash.FindControl<TextBlock>("Status")!;
            Assert.True(status.IsVisible);
            Assert.Contains("Games folder", status.Text);
            RenderingTests.Capture(window, "startup-held-moving-folders");

            window.Splash.Hold(null);
            Assert.False(status.IsVisible);
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (!window.Splash.Finished.IsCompleted && DateTime.UtcNow < deadline)
            {
                Ui.Pump(TimeSpan.FromMilliseconds(30));
            }

            Assert.True(window.Splash.Finished.IsCompleted); // released: hands over at once
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task WithoutStart_TheWindowShowsNoIdentity() => Ui.Run(() =>
    {
        using var env = new DesktopTestEnv();
        var window = new MainWindow { DataContext = new MainWindowViewModel(env.Services, new DialogHost()), Width = 1320, Height = 840 };
        window.Show();
        Assert.False(window.Splash.IsVisible); // e.g. every other window test, and a window opened by the tests
        window.Close();
    });

    // ------------------------------------------------------------------ reading the WAV

    private static (int Rate, double[] Mono) ReadWav(byte[] bytes)
    {
        int pos = 12, rate = 0, channels = 0, dataAt = 0, dataLen = 0;
        while (pos < bytes.Length - 8)
        {
            var id = System.Text.Encoding.ASCII.GetString(bytes, pos, 4);
            var len = BitConverter.ToInt32(bytes, pos + 4);
            if (id == "fmt ")
            {
                channels = BitConverter.ToInt16(bytes, pos + 10);
                rate = BitConverter.ToInt32(bytes, pos + 12);
            }
            else if (id == "data")
            {
                dataAt = pos + 8;
                dataLen = len;
                break;
            }

            pos += 8 + len;
        }

        var frames = dataLen / (channels * 2);
        var mono = new double[frames];
        for (var i = 0; i < frames; i++)
        {
            double s = 0;
            for (var c = 0; c < channels; c++)
            {
                s += BitConverter.ToInt16(bytes, dataAt + (i * channels + c) * 2) / 32768.0;
            }

            mono[i] = s / channels;
        }

        return (rate, mono);
    }

    private static double[] LoudnessDb(double[] x, int hop) =>
        Enumerable.Range(0, x.Length / hop).Select(f => 10 * Math.Log10(x.Skip(f * hop).Take(hop).Average(v => v * v) + 1e-12)).ToArray();

    private static double[] HighBandDb(double[] x, int hop)
    {
        var result = new double[x.Length / hop];
        double hp = 0, last = 0;
        for (var f = 0; f < result.Length; f++)
        {
            double sum = 0;
            for (var k = 0; k < hop; k++)
            {
                var v = x[f * hop + k];
                hp = 0.85 * (hp + v - last);
                last = v;
                sum += hp * hp;
            }

            result[f] = 10 * Math.Log10(sum / hop + 1e-12);
        }

        return result;
    }
}
