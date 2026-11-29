using System.Diagnostics;
using System.Globalization;
using ModIt.Installation;

namespace ModIt.Installation.Tests;

/// <summary>
/// Opt-in (MODIT_PERF=1): Milestone 1 performance targets — 500 mods / 200k files deployed with hard links
/// in under 60 s, and a ~10% profile switch in under 10 s. Sizes overridable with MODIT_PERF_MODS / MODIT_PERF_FILES.
/// </summary>
public sealed class PerformanceTests(ITestOutputHelper output)
{
    [Fact]
    public void LargeDeployment_MeetsMilestoneTargets()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("MODIT_PERF") == "1", "Set MODIT_PERF=1 to run performance tests.");
        var modCount = Env("MODIT_PERF_MODS", 500);
        var filesPerMod = Env("MODIT_PERF_FILES", 400);

        using var env = new TestEnv("perf");
        env.RegisterGame();
        var sw = Stopwatch.StartNew();
        for (var m = 0; m < modCount; m++)
        {
            var files = new Dictionary<string, string>(filesPerMod);
            for (var f = 0; f < filesPerMod; f++)
            {
                // ~5% of paths are shared between neighbouring mods to create conflicts.
                var path = f % 20 == 0 ? $"Data/shared/{m / 2}/{f}.txt" : $"Data/mod{m}/{f / 50}/{f}.txt";
                files[path] = $"{m}:{f}";
            }

            env.InstallMod($"Mod{m:D3}", files);
        }

        output.WriteLine($"install+stage {modCount * filesPerMod:N0} files: {sw.Elapsed}");

        env.App.CreateProfile(TestEnv.GameId, "big", Strategies.Hardlink);
        env.App.CreateProfile(TestEnv.GameId, "big2", Strategies.Hardlink);
        for (var m = 0; m < modCount; m++)
        {
            env.App.AddModToProfile(TestEnv.GameId, "big", $"Mod{m:D3}");
            if (m % 10 != 0)
            {
                env.App.AddModToProfile(TestEnv.GameId, "big2", $"Mod{m:D3}"); // ~10% different
            }
        }

        sw.Restart();
        var report = env.App.Deploy(TestEnv.GameId, "big");
        var deploy = sw.Elapsed;
        output.WriteLine($"full deploy: {deploy} (linked {report.Linked:N0}, dirs {report.DirsCreated:N0}) " +
                         string.Join(", ", report.Timings.Select(t => $"{t.Key} {t.Value.TotalSeconds:F2}s")));

        sw.Restart();
        var sw2 = env.App.Deploy(TestEnv.GameId, "big2");
        var switchTime = sw.Elapsed;
        output.WriteLine($"profile switch: {switchTime} (removed {sw2.Removed:N0}, linked {sw2.Linked:N0}, unchanged {sw2.Unchanged:N0})");

        sw.Restart();
        env.App.Purge(TestEnv.GameId);
        output.WriteLine($"purge: {sw.Elapsed}");

        Assert.True(deploy < TimeSpan.FromSeconds(60), $"full deploy took {deploy}");
        Assert.True(switchTime < TimeSpan.FromSeconds(10), $"profile switch took {switchTime}");
    }

    private static int Env(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), CultureInfo.InvariantCulture, out var v) ? v : fallback;
}
