using System.Diagnostics;
using ModIt.Installation;

namespace ModIt.Installation.Tests;

/// <summary>
/// Real crashes: the CLI process is killed (Environment.FailFast via MODIT_TEST_CRASH) in the middle of a
/// deployment, then a new process recovers.
/// </summary>
public sealed class ProcessKillTests
{
    [Theory]
    [InlineData("op-performed:3", "recover")]
    [InlineData("op-started:5", "recover --resume")]
    [InlineData("after-library-commit:-1", "recover")]
    public void KilledCliProcess_IsRecoverable(string crashAt, string recoverCommand)
    {
        using var env = new TestEnv("kill");
        env.RegisterGame();
        env.WriteGameFile("Data/orig.txt", "ORIGINAL");
        env.InstallMod("A", Files.Of(("Data/orig.txt", "A"), ("Data/a1.txt", "1"), ("Data/x/a2.txt", "2"), ("Data/x/y/a3.txt", "3"), ("a4.txt", "4"), ("a5.txt", "5")));
        env.App.CreateProfile(TestEnv.GameId, "p", Strategies.Copy);
        env.App.AddModToProfile(TestEnv.GameId, "p", "A");
        var before = env.SnapshotGame();
        Installation.Tests.Snapshot after;

        var killed = RunCli(env, $"deploy {TestEnv.GameId} p", crashAt);
        Assert.NotEqual(0, killed.ExitCode);

        var status = RunCli(env, "status", null);
        var committed = crashAt.StartsWith("after-library-commit", StringComparison.Ordinal);
        Assert.Contains("interrupted operation", status.Output, StringComparison.Ordinal);

        var refused = RunCli(env, $"deploy {TestEnv.GameId} p", null);
        Assert.Equal(3, refused.ExitCode); // recovery required

        var recovered = RunCli(env, recoverCommand, null);
        Assert.Equal(0, recovered.ExitCode);

        env.Restart();
        if (recoverCommand.Contains("--resume", StringComparison.Ordinal) || committed)
        {
            Assert.Equal("A", env.ReadGameFile("Data/orig.txt"));
            after = env.SnapshotGame();
            Assert.True(after.Files.ContainsKey("Data/x/y/a3.txt"));
        }
        else
        {
            env.SnapshotGame().AssertEqual(before, "after rollback in a new process");
        }

        Assert.Equal(0, RunCli(env, $"purge {TestEnv.GameId}", null).ExitCode);
        env.SnapshotGame().AssertEqual(before, "after purge");
    }

    private static (int ExitCode, string Output) RunCli(TestEnv env, string arguments, string? crashAt)
    {
        Infrastructure.SqliteReset();
        var cli = Path.Combine(AppContext.BaseDirectory, "modit.dll");
        Assert.True(File.Exists(cli), $"CLI not found at {cli}");
        var psi = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add(cli);
        psi.ArgumentList.Add("--home");
        psi.ArgumentList.Add(env.Home);
        foreach (var a in arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            psi.ArgumentList.Add(a);
        }

        psi.Environment["MODIT_TEST_CRASH"] = crashAt ?? "";
        psi.Environment["DOTNET_DbgEnableMiniDump"] = "0";
        using var process = Process.Start(psi)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(TimeSpan.FromSeconds(60)), "CLI timed out");
        return (process.ExitCode, stdout.Result + stderr.Result);
    }
}

internal static class Infrastructure
{
    public static void SqliteReset() => ModIt.Storage.SqliteDatabase.ClearAllPools();
}
