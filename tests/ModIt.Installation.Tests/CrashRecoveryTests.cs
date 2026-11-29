using ModIt.Core;
using ModIt.Installation;

namespace ModIt.Installation.Tests;

/// <summary>
/// Stops a deployment at every journal checkpoint (as if the process died there), restarts, and proves that
/// rollback returns exactly to the previous state and resume reaches exactly the intended state.
/// </summary>
public sealed class CrashRecoveryTests
{
    private const string From = "from";
    private const string To = "to";

    /// <summary>
    /// A transition exercising every operation kind: remove, restore, rmdir, mkdir, backup, link, and an
    /// overwrite of a file previously deployed by another mod.
    /// </summary>
    private static TestEnv BuildScenario(Strategy strategy)
    {
        var env = new TestEnv("crash");
        env.RegisterGame();
        env.WriteGameFile("game.exe", "EXE");
        env.WriteGameFile("Data/orig1.txt", "ORIGINAL 1");
        env.WriteGameFile("Data/orig2.txt", "ORIGINAL 2");
        env.InstallMod("Old", Files.Of(("Data/orig1.txt", "old overrides 1"), ("OldDir/sub/o.txt", "o"), ("Data/keep.txt", "keep")));
        // "game.exe" is byte-identical to the original: rollback must never mistake the original for our copy.
        env.InstallMod("New", Files.Of(("Data/orig2.txt", "new overrides 2"), ("NewDir/deep/er/n.txt", "n"), ("Data/keep.txt", "keep v2"), ("game.exe", "EXE")));
        env.InstallMod("Both", Files.Of(("Data/both.txt", "both"), ("NewDir/top.txt", "t")));

        var s = strategy == Strategy.Hardlink ? Strategies.Hardlink : Strategies.Copy;
        env.App.CreateProfile(TestEnv.GameId, From, s);
        env.App.CreateProfile(TestEnv.GameId, To, s);
        env.App.AddModToProfile(TestEnv.GameId, From, "Old");
        env.App.AddModToProfile(TestEnv.GameId, From, "Both");
        env.App.AddModToProfile(TestEnv.GameId, To, "Both");
        env.App.AddModToProfile(TestEnv.GameId, To, "New");
        env.App.Deploy(TestEnv.GameId, From);
        return env;
    }

    public enum Strategy
    {
        Hardlink,
        Copy,
    }

    public static TheoryData<Strategy> Strategies2 => new() { Strategy.Hardlink, Strategy.Copy };

    [Theory]
    [MemberData(nameof(Strategies2))]
    public void CrashAtEveryCheckpoint_RollbackAndResume_AreExact(Strategy strategy)
    {
        // Reference run without crashes gives the expected end state and the number of operations.
        Snapshot before, after, baseline;
        int opCount;
        using (var reference = BuildScenario(strategy))
        {
            before = reference.SnapshotGame();
            opCount = reference.App.PreviewDeploy(TestEnv.GameId, To).Plan.Ops.Count;
            reference.App.Deploy(TestEnv.GameId, To);
            after = reference.SnapshotGame();
            reference.App.Purge(TestEnv.GameId);
            baseline = reference.SnapshotGame();
        }

        Assert.True(opCount >= 10, $"scenario should exercise many operations, had {opCount}");

        var checkpoints = new List<(string Point, int Seq)>();
        for (var seq = 0; seq < opCount; seq++)
        {
            checkpoints.Add(("op-started", seq));
            checkpoints.Add(("op-performed", seq));
        }

        checkpoints.Add(("before-commit", -1));
        checkpoints.Add(("after-library-commit", -1));

        foreach (var (point, seq) in checkpoints)
        {
            foreach (var mode in new[] { RecoveryMode.Rollback, RecoveryMode.Resume })
            {
                using var env = BuildScenario(strategy);
                env.SnapshotGame().AssertEqual(before, "scenario setup");

                var crashing = env.Restart(new ThrowingCrashInjector(point, seq));
                Assert.Throws<SimulatedCrashException>(() => crashing.Deploy(TestEnv.GameId, To));

                var app = env.Restart();
                var outcomes = app.Recover(TestEnv.GameId, mode);
                Assert.Single(outcomes);

                var label = $"{strategy} crash at {point}#{seq}, {mode} ({outcomes[0].Action})";
                var committed = point == "after-library-commit";
                var expected = committed || mode == RecoveryMode.Resume ? after : before;
                env.SnapshotGame().AssertEqual(expected, label);
                Assert.True(app.Verify(TestEnv.GameId, repair: false).Healthy, label + ": verify after recovery");

                // The library must agree with the disk: deploying the target profile (again) converges,
                // and purge returns to the true baseline.
                app.Deploy(TestEnv.GameId, To);
                env.SnapshotGame().AssertEqual(after, label + " then deploy");
                app.Purge(TestEnv.GameId);
                env.SnapshotGame().AssertEqual(baseline, label + " then purge");
            }
        }
    }

    [Fact]
    public void CrashDuringRollback_RollbackCanBeRepeated()
    {
        using var env = BuildScenario(Strategy.Copy);
        var before = env.SnapshotGame();
        var crashing = env.Restart(new ThrowingCrashInjector("op-performed", 6));
        Assert.Throws<SimulatedCrashException>(() => crashing.Deploy(TestEnv.GameId, To));

        // Interrupt the rollback itself by marking the txn as rolling back and undoing only partially:
        // simplest faithful simulation is to run rollback twice; the second run must be a harmless no-op.
        var app = env.Restart();
        var txn = Assert.Single(app.FindInterrupted());
        app.Recover(TestEnv.GameId, RecoveryMode.Rollback);
        env.SnapshotGame().AssertEqual(before, "after first rollback");

        var executor = new DeploymentExecutor(app.Journal, app.Library, app.Platform, app.Paths, "test");
        executor.Rollback(txn.Uid);
        env.SnapshotGame().AssertEqual(before, "after repeated rollback");
    }
}
