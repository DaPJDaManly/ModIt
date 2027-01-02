using System.Globalization;
using ModIt.Installation;

namespace ModIt.Installation.Tests;

/// <summary>
/// Randomized sequences of profile edits, deploys and profile switches, checked against a simple model of
/// what the game folder must contain. Every sequence ends with a purge that must restore the original folder
/// byte-for-byte. Runs: MODIT_PROPERTY_RUNS (default 60). Seeds are printed on failure for replay.
/// </summary>
public sealed class PropertyTests
{
    private static readonly string[] PathPool =
    [
        "game.exe", "Data/orig1.txt", "Data/orig2.txt", "Data/a.txt", "Data/b.txt", "Data/sub/c.txt",
        "Data/sub/deeper/d.txt", "Mods/m1.dll", "Mods/m2.dll", "Mods/cfg/x.ini", "readme.txt",
    ];

    [Fact]
    public void RandomSequences_MatchModel_AndPurgeRestoresBaseline()
    {
        var runs = int.TryParse(Environment.GetEnvironmentVariable("MODIT_PROPERTY_RUNS"), CultureInfo.InvariantCulture, out var r) ? r : 60;
        var masterSeed = int.TryParse(Environment.GetEnvironmentVariable("MODIT_PROPERTY_SEED"), CultureInfo.InvariantCulture, out var s) ? s : 20261128;
        var master = new Random(masterSeed);
        for (var i = 0; i < runs; i++)
        {
            var seed = master.Next();
            try
            {
                RunSequence(seed);
            }
            catch (Exception ex)
            {
                throw new Xunit.Sdk.XunitException($"Sequence failed (replay with MODIT_PROPERTY_SEED and one run, seed {seed}): {ex.Message}");
            }
        }
    }

    private static void RunSequence(int seed)
    {
        var rng = new Random(seed);
        using var env = new TestEnv("prop");
        env.RegisterGame();

        // Original game files.
        var originals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["game.exe"] = "EXE",
            ["Data/orig1.txt"] = "O1",
            ["Data/orig2.txt"] = "O2",
        };
        foreach (var (p, c) in originals)
        {
            env.WriteGameFile(p, c);
        }

        var baseline = env.SnapshotGame();

        // Random mods drawing from a shared path pool so conflicts and overrides of originals are common.
        var mods = new Dictionary<string, Dictionary<string, string>>();
        var modCount = rng.Next(2, 6);
        for (var m = 0; m < modCount; m++)
        {
            var files = PathPool.OrderBy(_ => rng.Next()).Take(rng.Next(1, 5))
                .ToDictionary(p => p, p => rng.Next(4) == 0 && originals.TryGetValue(p, out var same) ? same : $"mod{m}:{p}:{rng.Next(3)}");
            mods[$"M{m}"] = files;
            env.InstallMod($"M{m}", files);
        }

        // Two profiles with different strategies; model = ordered (mod, enabled) list per profile.
        var profiles = new Dictionary<string, List<(string Mod, bool Enabled)>>
        {
            ["P1"] = [],
            ["P2"] = [],
        };
        env.App.CreateProfile(TestEnv.GameId, "P1", Strategies.Hardlink);
        env.App.CreateProfile(TestEnv.GameId, "P2", Strategies.Copy);

        // Files the game writes next to the mods' own; the folders they're in stay until they're gone.
        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void ForgetWritten()
        {
            foreach (var w in written)
            {
                File.Delete(Path.Combine(env.GameDir, w));
            }

            written.Clear();
        }

        var steps = rng.Next(5, 15);
        for (var step = 0; step < steps; step++)
        {
            var profile = rng.Next(2) == 0 ? "P1" : "P2";
            var list = profiles[profile];
            switch (rng.Next(6))
            {
                case 0: // add a mod not yet in the profile
                    var candidates = mods.Keys.Except(list.Select(x => x.Mod)).ToList();
                    if (candidates.Count > 0)
                    {
                        var mod = candidates[rng.Next(candidates.Count)];
                        env.App.AddModToProfile(TestEnv.GameId, profile, mod);
                        list.Add((mod, true));
                    }

                    break;
                case 1: // toggle
                    if (list.Count > 0)
                    {
                        var i = rng.Next(list.Count);
                        list[i] = (list[i].Mod, !list[i].Enabled);
                        env.App.SetModEnabled(TestEnv.GameId, profile, list[i].Mod, list[i].Enabled);
                    }

                    break;
                case 2: // move
                    if (list.Count > 1)
                    {
                        var from = rng.Next(list.Count);
                        var to = rng.Next(list.Count);
                        var item = list[from];
                        list.RemoveAt(from);
                        list.Insert(to, item);
                        env.App.MoveMod(TestEnv.GameId, profile, item.Mod, to);
                    }

                    break;
                case 3: // remove from profile
                    if (list.Count > 0)
                    {
                        var i = rng.Next(list.Count);
                        env.App.RemoveModFromProfile(TestEnv.GameId, profile, list[i].Mod);
                        list.RemoveAt(i);
                    }

                    break;
                case 4: // purge
                    ForgetWritten();
                    env.App.Purge(TestEnv.GameId);
                    env.SnapshotGame().AssertEqual(baseline, $"seed {seed} step {step}: purge");
                    continue;
            }

            // Deploy this profile and compare files against the model.
            env.App.Deploy(TestEnv.GameId, profile);
            var left = env.App.PreviewDeploy(TestEnv.GameId, profile).Plan.Ops;
            Assert.True(left.Count == 0, $"seed {seed} step {step}: still to deploy right after deploying: {string.Join(", ", left.Select(o => $"{o.Kind} {o.RelPath}"))}");
            var expected = new Dictionary<string, string>(originals, StringComparer.OrdinalIgnoreCase);
            foreach (var (mod, enabled) in list.Where(x => x.Enabled))
            {
                foreach (var (p, c) in mods[mod])
                {
                    expected[p] = c;
                }
            }

            foreach (var w in written)
            {
                expected[w] = "written in game";
            }

            var actualFiles = env.SnapshotGame().Files.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert.True(actualFiles.SetEquals(expected.Keys), $"seed {seed} step {step}: files {string.Join(",", actualFiles.Order())} vs model {string.Join(",", expected.Keys.Order())}");
            foreach (var (p, c) in expected)
            {
                Assert.Equal(c, env.ReadGameFile(p));
            }

            var folder = new[] { "Mods", "Mods/cfg", "Data/sub", "Data/sub/deeper" }[rng.Next(4)];
            if (rng.Next(3) == 0 && Directory.Exists(Path.Combine(env.GameDir, folder)))
            {
                env.WriteGameFile($"{folder}/written.json", "written in game");
                written.Add($"{folder}/written.json");
            }
        }

        ForgetWritten();
        env.App.Purge(TestEnv.GameId);
        env.SnapshotGame().AssertEqual(baseline, $"seed {seed}: final purge");
        Assert.True(env.App.Verify(TestEnv.GameId, repair: false).Healthy);
    }
}
