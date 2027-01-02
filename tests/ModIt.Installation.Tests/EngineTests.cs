using ModIt.Core;
using ModIt.Installation;
using ModIt.Platform.Windows;
using ModIt.Storage;

namespace ModIt.Installation.Tests;

public sealed class EngineTests : IDisposable
{
    private readonly TestEnv _env = new("engine");

    public EngineTests()
    {
        _env.RegisterGame();
        _env.WriteGameFile("game.exe", "EXE");
        _env.WriteGameFile("Data/base.dat", "BASE");
        _env.WriteGameFile("Data/shared.txt", "ORIGINAL SHARED");
        Directory.CreateDirectory(Path.Combine(_env.GameDir, "EmptyOriginalFolder"));
    }

    public void Dispose() => _env.Dispose();

    private ModItApp App => _env.App;

    /// <summary>A deploy says what it's doing and counts its files as they're placed, always forwards, up to the last one.</summary>
    [Fact]
    public void Deploy_AndPurge_ReportHowFarTheyAre()
    {
        _env.InstallMod("Many", Enumerable.Range(0, 600).ToDictionary(i => $"Data/many/{i}.txt", i => $"{i}"));
        App.CreateProfile(TestEnv.GameId, "p");
        App.AddModToProfile(TestEnv.GameId, "p", "Many");

        var told = new Told();
        App.Deploy(TestEnv.GameId, "p", told);
        Assert.Equal(["prepare", "deploy", "finish"], told.Steps.Select(s => s.Stage).Distinct());
        AssertCounts(told.Steps.Where(s => s.Stage == "deploy").ToList());

        told = new Told();
        App.Purge(TestEnv.GameId, told);
        AssertCounts(told.Steps.Where(s => s.Stage == "purge").ToList());

        static void AssertCounts(List<JobProgress> steps)
        {
            Assert.InRange(steps.Count, 50, 400); // often enough to see it move, without flooding the page
            Assert.Equal(0, steps[0].Current);
            Assert.Equal(steps[^1].Total, steps[^1].Current);
            Assert.True(steps[0].Total >= 600);
            Assert.Equal(steps.Select(s => s.Current).Order(), steps.Select(s => s.Current));
        }
    }

    private sealed class Told : IProgress<JobProgress>
    {
        public List<JobProgress> Steps { get; } = [];

        public void Report(JobProgress value) => Steps.Add(value);
    }

    [Fact]
    public void DeployThenPurge_RestoresByteIdenticalBaseline()
    {
        var baseline = _env.SnapshotGame();
        _env.InstallMod("A", Files.Of(("Data/shared.txt", "A shared"), ("Data/new/a.txt", "a"), ("Data/new/deep/x.txt", "x")));
        App.CreateProfile(TestEnv.GameId, "p");
        App.AddModToProfile(TestEnv.GameId, "p", "A");

        var report = App.Deploy(TestEnv.GameId, "p");

        Assert.Equal("A shared", _env.ReadGameFile("Data/shared.txt"));
        Assert.Equal(1, report.BackedUp);
        Assert.Equal(3, report.Linked);

        App.Purge(TestEnv.GameId);

        _env.SnapshotGame().AssertEqual(baseline, "after purge");
        Assert.Empty(App.Library.GetBaselines(App.ResolveInstallation(TestEnv.GameId).Id));
    }

    /// <summary>
    /// Modlists of a game with one folder are profiles: deleting one keeps its mods installed, and deleting the deployed
    /// one puts the game folder back as it was first.
    /// </summary>
    [Fact]
    public void DeletingAModlist_KeepsItsMods_AndRestoresTheFolderWhenItWasDeployed()
    {
        var baseline = _env.SnapshotGame();
        _env.InstallMod("A", Files.Of(("Data/shared.txt", "A shared"), ("Data/new/a.txt", "a")));
        App.CreateProfile(TestEnv.GameId, "deployed");
        App.CreateProfile(TestEnv.GameId, "other");
        App.AddModToProfile(TestEnv.GameId, "deployed", "A");
        App.AddModToProfile(TestEnv.GameId, "other", "A");
        App.Deploy(TestEnv.GameId, "deployed");

        App.DeleteProfile(TestEnv.GameId, "other"); // not deployed: the game folder is left alone
        Assert.Equal("A shared", _env.ReadGameFile("Data/shared.txt"));
        App.DeleteProfile(TestEnv.GameId, "deployed");
        _env.SnapshotGame().AssertEqual(baseline, "after deleting the deployed modlist");

        var installation = App.ResolveInstallation(TestEnv.GameId);
        Assert.Empty(App.Library.ListProfiles(installation.Id));
        Assert.NotNull(App.Library.FindMod(App.ResolveGame(TestEnv.GameId).Id, "A")); // still installed
        Assert.Throws<ModItException>(() => App.ResolveProfile(TestEnv.GameId, "deployed"));
    }

    /// <summary>A cancelled import's downloads are removed: only files added after the mark that nothing uses any more.</summary>
    [Fact]
    public void ForgettingUnusedArchives_RemovesOnlyNewOnesNothingUses()
    {
        _env.InstallMod("Old", Files.Of(("Data/old.txt", "old")));
        var mark = App.Library.LatestArchiveId();
        _env.InstallMod("New", Files.Of(("Data/new.txt", "new")));
        Assert.Equal(0, App.ForgetUnusedArchivesAfter(mark)); // still used by its mod

        var game = App.ResolveGame(TestEnv.GameId);
        var newArchive = App.Library.ListMods(game.Id).Single(m => m.Name == "New");
        App.RemoveGame(TestEnv.GameId, deleteFolder: false); // nothing uses either archive now
        Assert.Equal(1, App.ForgetUnusedArchivesAfter(mark));
        Assert.Equal(0, App.ForgetUnusedArchivesAfter(mark));
        Assert.Equal(1, App.ForgetUnusedArchivesAfter(0)); // the older one was left alone until asked
        Assert.NotNull(newArchive);
    }

    [Fact]
    public void HigherPriorityWins_AndReorderingSwapsWinner()
    {
        _env.InstallMod("Low", Files.Of(("Data/c.txt", "low")));
        _env.InstallMod("High", Files.Of(("Data/c.txt", "high")));
        App.CreateProfile(TestEnv.GameId, "p");
        App.AddModToProfile(TestEnv.GameId, "p", "Low");
        App.AddModToProfile(TestEnv.GameId, "p", "High"); // added later = higher priority

        App.Deploy(TestEnv.GameId, "p");
        Assert.Equal("high", _env.ReadGameFile("Data/c.txt"));

        App.MoveMod(TestEnv.GameId, "p", "High", 0);
        var report = App.Deploy(TestEnv.GameId, "p");
        Assert.Equal("low", _env.ReadGameFile("Data/c.txt"));
        Assert.Equal(1, report.Removed);
        Assert.Equal(1, report.Linked);

        var preview = App.PreviewDeploy(TestEnv.GameId, "p");
        Assert.Single(preview.Conflicts);
        Assert.Empty(preview.Plan.Ops);
    }

    [Fact]
    public void HardlinkStrategy_CreatesLinks_CopyStrategy_DoesNot()
    {
        _env.InstallMod("A", Files.Of(("Data/a.txt", "a")));
        App.CreateProfile(TestEnv.GameId, "links", Strategies.Hardlink);
        App.CreateProfile(TestEnv.GameId, "copies", Strategies.Copy);
        App.AddModToProfile(TestEnv.GameId, "links", "A");
        App.AddModToProfile(TestEnv.GameId, "copies", "A");
        var platform = PlatformFactory.CreateForCurrentOs();
        var target = Path.Combine(_env.GameDir, "Data", "a.txt");

        App.Deploy(TestEnv.GameId, "links");
        // The stored copy, the deployed file, and each modlist's mods folder (Games\<Game>\<Modlist>\mods\A): one file on disk.
        Assert.Equal(4, platform.GetHardLinkCount(target));

        var report = App.Deploy(TestEnv.GameId, "copies");
        Assert.Equal(1, platform.GetHardLinkCount(target));
        Assert.Equal(1, report.Copied);
        Assert.Equal("a", _env.ReadGameFile("Data/a.txt"));
    }

    [Fact]
    public void ProfileSwitch_ChangesOnlyDifferences()
    {
        _env.InstallMod("Common", Files.Of(("Data/common1.txt", "c1"), ("Data/common2.txt", "c2")));
        _env.InstallMod("OnlyA", Files.Of(("Data/a.txt", "a")));
        _env.InstallMod("OnlyB", Files.Of(("Data/b.txt", "b"), ("Data/shared.txt", "B shared")));
        App.CreateProfile(TestEnv.GameId, "A");
        App.CreateProfile(TestEnv.GameId, "B");
        App.AddModToProfile(TestEnv.GameId, "A", "Common");
        App.AddModToProfile(TestEnv.GameId, "A", "OnlyA");
        App.AddModToProfile(TestEnv.GameId, "B", "Common");
        App.AddModToProfile(TestEnv.GameId, "B", "OnlyB");

        App.Deploy(TestEnv.GameId, "A");
        var report = App.Deploy(TestEnv.GameId, "B");

        Assert.Equal(2, report.Unchanged);
        Assert.Equal(1, report.Removed);
        Assert.Equal(2, report.Linked);
        Assert.Equal(1, report.BackedUp);
        Assert.False(File.Exists(Path.Combine(_env.GameDir, "Data", "a.txt")));
        Assert.Equal("B shared", _env.ReadGameFile("Data/shared.txt"));

        App.Deploy(TestEnv.GameId, "A");
        Assert.Equal("ORIGINAL SHARED", _env.ReadGameFile("Data/shared.txt"));
    }

    [Fact]
    public void DisablingMod_RestoresOriginal()
    {
        _env.InstallMod("A", Files.Of(("game.exe", "PATCHED EXE")));
        App.CreateProfile(TestEnv.GameId, "p");
        App.AddModToProfile(TestEnv.GameId, "p", "A");
        App.Deploy(TestEnv.GameId, "p");
        Assert.Equal("PATCHED EXE", _env.ReadGameFile("game.exe"));

        App.SetModEnabled(TestEnv.GameId, "p", "A", false);
        var report = App.Deploy(TestEnv.GameId, "p");

        Assert.Equal("EXE", _env.ReadGameFile("game.exe"));
        Assert.Equal(1, report.Restored);
    }

    [Fact]
    public void ModifiedDeployedFile_IsKeptInOverwriteFolder_NotDeleted()
    {
        _env.InstallMod("A", Files.Of(("Data/config.ini", "default")));
        App.CreateProfile(TestEnv.GameId, "p", Strategies.Copy);
        App.AddModToProfile(TestEnv.GameId, "p", "A");
        App.Deploy(TestEnv.GameId, "p");
        _env.WriteGameFile("Data/config.ini", "user edited");

        var report = App.Purge(TestEnv.GameId);

        Assert.Single(report.Quarantined);
        Assert.False(File.Exists(Path.Combine(_env.GameDir, "Data", "config.ini")));
        var kept = Directory.GetFiles(Path.Combine(App.ModlistDirectoryOf(TestEnv.GameId, "p"), "overwrite"), "config.ini", SearchOption.AllDirectories); // that modlist's overwrite folder
        Assert.Equal("user edited", File.ReadAllText(Assert.Single(kept)));
    }

    [Fact]
    public void UserFilesInModItCreatedFolder_FolderIsKeptOnPurge()
    {
        _env.InstallMod("A", Files.Of(("Plugins/mod.dll", "dll")));
        App.CreateProfile(TestEnv.GameId, "p");
        App.AddModToProfile(TestEnv.GameId, "p", "A");
        App.Deploy(TestEnv.GameId, "p");
        _env.WriteGameFile("Plugins/user-notes.txt", "mine");

        var report = App.Purge(TestEnv.GameId);

        Assert.Equal("mine", _env.ReadGameFile("Plugins/user-notes.txt"));
        Assert.False(File.Exists(Path.Combine(_env.GameDir, "Plugins", "mod.dll")));
        Assert.Single(report.DirsKeptNotEmpty);

        // Once the user's file is gone, a later purge removes the folder ModIt created.
        File.Delete(Path.Combine(_env.GameDir, "Plugins", "user-notes.txt"));
        App.Purge(TestEnv.GameId);
        Assert.False(Directory.Exists(Path.Combine(_env.GameDir, "Plugins")));
    }

    /// <summary>A folder kept for a file a mod wrote while playing isn't a change that's left to deploy for ever.</summary>
    [Fact]
    public void FolderKeptForAnUntrackedFile_IsNotAPendingChange()
    {
        _env.InstallMod("A", Files.Of(("Data/plugins/physics/deep/a.txt", "a"), ("Data/plugins/a.dll", "dll")));
        App.CreateProfile(TestEnv.GameId, "p");
        App.AddModToProfile(TestEnv.GameId, "p", "A");
        App.Deploy(TestEnv.GameId, "p");
        _env.WriteGameFile("Data/plugins/physics/settings.json", "written in game");
        int Pending() => App.PreviewDeploy(TestEnv.GameId, "p").Plan.Ops.Count;

        App.SetModEnabled(TestEnv.GameId, "p", "A", false);
        Assert.Equal(3, Pending()); // both files and the folder "deep", which empties
        App.Deploy(TestEnv.GameId, "p");
        Assert.Equal(0, Pending());
        App.Deploy(TestEnv.GameId, "p");
        Assert.Equal(0, Pending());
        Assert.Equal("written in game", _env.ReadGameFile("Data/plugins/physics/settings.json"));

        // Once the file is gone, the next deploy tidies the folders away.
        File.Delete(Path.Combine(_env.GameDir, "Data", "plugins", "physics", "settings.json"));
        Assert.Equal(2, Pending());
        App.Deploy(TestEnv.GameId, "p");
        Assert.False(Directory.Exists(Path.Combine(_env.GameDir, "Data", "plugins")));
        Assert.Equal(0, Pending());
    }

    [Fact]
    public void FailureDuringDeploy_IsRolledBackAutomatically()
    {
        var baseline = _env.SnapshotGame();
        var a = _env.InstallMod("A", Files.Of(("Data/shared.txt", "A"), ("Data/z-last.txt", "z")));
        App.CreateProfile(TestEnv.GameId, "p");
        App.AddModToProfile(TestEnv.GameId, "p", "A");

        // Sabotage: the last staged file disappears once the deploy has begun, so the final link fails after earlier ops succeeded.
        var staged = App.Paths.StagingFile(a.Staging.Uid, "game", "Data/z-last.txt");
        _env.Restart(new RemoveWhenDeploying(staged));

        Assert.Throws<DeploymentFailedException>(() => App.Deploy(TestEnv.GameId, "p"));

        _env.SnapshotGame().AssertEqual(baseline, "after automatic rollback");
        Assert.Empty(App.FindInterrupted());
        _env.Restart();

        // Already gone before a deploy: noticed before anything changes. Verify repairs it from the archive.
        Assert.Contains("missing from A", Assert.Throws<ModItException>(() => App.Deploy(TestEnv.GameId, "p")).Message, StringComparison.Ordinal);
        _env.SnapshotGame().AssertEqual(baseline, "after a refused deploy");
        var verify = App.Verify(TestEnv.GameId, repair: true);
        Assert.Contains(verify.RepairActions, s => s.Contains("rebuilt staging", StringComparison.Ordinal));
        App.Deploy(TestEnv.GameId, "p");
        Assert.Equal("z", _env.ReadGameFile("Data/z-last.txt"));
    }

    private sealed class RemoveWhenDeploying(string file) : ICrashInjector
    {
        public void Checkpoint(string point, int seq)
        {
            lock (this)
            {
                if (File.Exists(file))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                    File.Delete(file);
                }
            }
        }
    }

    [Fact]
    public void Verify_DetectsAndRepairsDrift_IncludingSharedHardlinkContent()
    {
        _env.InstallMod("A", Files.Of(("Data/a.txt", "pristine")));
        App.CreateProfile(TestEnv.GameId, "p", Strategies.Hardlink);
        App.AddModToProfile(TestEnv.GameId, "p", "A");
        App.Deploy(TestEnv.GameId, "p");

        // A deployed hard link shares the stored copy's read-only flag: editing it in place is refused...
        var deployed = Path.Combine(_env.GameDir, "Data", "a.txt");
        Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(deployed, "edited in place"));
        Assert.True(App.Verify(TestEnv.GameId, repair: false).Healthy);

        // ...but a program that forces it (clearing the flag) changes the stored copy too (same file on disk): Verify finds it.
        File.SetAttributes(deployed, FileAttributes.Normal);
        File.WriteAllText(deployed, "edited in place");

        var report = App.Verify(TestEnv.GameId, repair: false);
        Assert.False(report.Healthy);
        Assert.Single(report.ModifiedDeployedFiles);
        Assert.Single(report.CorruptStagings);
        Assert.Throws<ModItException>(() => App.Deploy(TestEnv.GameId, "p")); // corrupt staging blocks deploys

        var repaired = App.Verify(TestEnv.GameId, repair: true);
        Assert.NotEmpty(repaired.RepairActions);
        Assert.Equal("pristine", _env.ReadGameFile("Data/a.txt"));
        Assert.True(File.GetAttributes(deployed).HasFlag(FileAttributes.ReadOnly)); // the repaired copy is immutable again
        Assert.True(App.Verify(TestEnv.GameId, repair: false).Healthy);
        Assert.Single(Directory.GetFiles(Path.Combine(App.ModlistDirectoryOf(TestEnv.GameId, "p"), "overwrite"), "a.txt", SearchOption.AllDirectories)); // edit preserved
    }

    [Fact]
    public void ReinstallingSameArchive_ReusesStaging()
    {
        var zip = _env.MakeZip("A", Files.Of(("Data/a.txt", "a")));
        var first = App.InstallMod(TestEnv.GameId, zip, "A", "1");
        var second = App.InstallMod(TestEnv.GameId, zip, "A", "1");
        Assert.False(first.ReusedExistingStaging);
        Assert.True(second.ReusedExistingStaging);
        Assert.Equal(first.Staging.Uid, second.Staging.Uid);
    }

    [Fact]
    public void SingleTopFolder_IsStripped_WhenPlanAsksForIt()
    {
        var zip = _env.MakeZip("Wrapped", Files.Of(("WrappedMod/Data/w.txt", "w"), ("WrappedMod/readme.txt", "r")));
        var result = App.InstallMod(TestEnv.GameId, zip, "Wrapped", "1", InstallPlan.Everything("game"));
        var files = App.Library.GetStagingFiles(result.Staging.Id).Select(f => f.RelPath).Order().ToList();
        Assert.Equal(["Data/w.txt", "readme.txt"], files);
    }

    [Fact]
    public void DeployIsRefused_WhileAnInterruptedOperationExists()
    {
        _env.InstallMod("A", Files.Of(("Data/a.txt", "a")));
        App.CreateProfile(TestEnv.GameId, "p");
        App.AddModToProfile(TestEnv.GameId, "p", "A");
        var crashing = _env.Restart(new ThrowingCrashInjector("op-performed", 0));
        Assert.Throws<SimulatedCrashException>(() => crashing.Deploy(TestEnv.GameId, "p"));

        var app = _env.Restart();
        Assert.Throws<RecoveryRequiredException>(() => app.Deploy(TestEnv.GameId, "p"));
        Assert.Single(app.Recover(TestEnv.GameId, RecoveryMode.Rollback));
        app.Deploy(TestEnv.GameId, "p");
    }

    [Fact]
    public void InstallationLock_IsExclusive()
    {
        var uid = App.ResolveInstallation(TestEnv.GameId).Uid;
        using var held = InstallationLock.Acquire(App.Paths, uid, TimeSpan.FromSeconds(1));
        Assert.Throws<InvalidOperationException>(() => InstallationLock.Acquire(App.Paths, uid, TimeSpan.FromMilliseconds(300)));
    }
}
