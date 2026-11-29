namespace ModIt.Installation;

/// <summary>Structured progress for long-running jobs.</summary>
public sealed record JobProgress(string Stage, long Current, long Total, string? Message = null);

/// <summary>
/// Test hook: lets tests stop the engine at precise points to prove crash recovery.
/// Checkpoints: "op-started", "op-performed" (with op seq), "before-commit", "after-library-commit" (seq -1).
/// </summary>
public interface ICrashInjector
{
    void Checkpoint(string point, int seq);
}

public sealed class NoCrashInjector : ICrashInjector
{
    public static NoCrashInjector Instance { get; } = new();

    public void Checkpoint(string point, int seq)
    {
    }
}

/// <summary>Thrown by <see cref="ThrowingCrashInjector"/>; the engine never catches it, so no cleanup runs (like a crash).</summary>
public sealed class SimulatedCrashException(string point, int seq) : Exception($"Simulated crash at {point}#{seq}")
{
    public string Point { get; } = point;

    public int Seq { get; } = seq;
}

public sealed class ThrowingCrashInjector(string point, int seq) : ICrashInjector
{
    public void Checkpoint(string point1, int seq1)
    {
        if (point1 == point && seq1 == seq)
        {
            throw new SimulatedCrashException(point1, seq1);
        }
    }
}

/// <summary>
/// Kills the process (Environment.FailFast) at the checkpoint named by MODIT_TEST_CRASH="point:seq".
/// Used by out-of-process crash tests; inert when the variable is not set.
/// </summary>
public sealed class EnvironmentCrashInjector : ICrashInjector
{
    private readonly string? _point;
    private readonly int _seq;

    public EnvironmentCrashInjector()
    {
        var spec = Environment.GetEnvironmentVariable("MODIT_TEST_CRASH");
        if (string.IsNullOrWhiteSpace(spec))
        {
            return;
        }

        var parts = spec.Split(':');
        _point = parts[0];
        _seq = parts.Length > 1 ? int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) : -1;
    }

    public void Checkpoint(string point, int seq)
    {
        if (_point is not null && point == _point && seq == _seq)
        {
            Environment.FailFast($"MODIT_TEST_CRASH triggered at {point}:{seq}");
        }
    }
}

/// <summary>Cross-process exclusive lock per game installation: two deployments can never touch the same game at once.</summary>
public sealed class InstallationLock : IDisposable
{
    private readonly FileStream _stream;

    private InstallationLock(FileStream stream) => _stream = stream;

    public static InstallationLock Acquire(ModItPaths paths, string installationUid, TimeSpan timeout)
    {
        Directory.CreateDirectory(paths.LocksDir);
        var path = Path.Combine(paths.LocksDir, installationUid + ".lock");
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            try
            {
                return new InstallationLock(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose));
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(100);
            }
            catch (IOException ex)
            {
                throw new InvalidOperationException("Another ModIt operation is already modifying this game installation.", ex);
            }
        }
    }

    public void Dispose() => _stream.Dispose();
}

public sealed class DeploymentReport
{
    public string TxnUid { get; init; } = "";

    public int Unchanged { get; set; }

    public int Linked { get; set; }

    public int Copied { get; set; }

    public int Removed { get; set; }

    public int BackedUp { get; set; }

    public int Restored { get; set; }

    public int DirsCreated { get; set; }

    public int DirsRemoved { get; set; }

    public List<string> HardlinkFallbacks { get; } = [];

    public List<string> Quarantined { get; } = [];

    public List<string> DirsKeptNotEmpty { get; } = [];

    /// <summary>Warnings from the game integration (e.g. missing masters), shown with the result.</summary>
    public List<string> Warnings { get; } = [];

    /// <summary>Wall-clock time per phase (plan, journal, operations, commit), for diagnostics.</summary>
    public Dictionary<string, TimeSpan> Timings { get; } = [];

    public bool NoChanges => Linked + Copied + Removed + BackedUp + Restored + DirsCreated + DirsRemoved + Quarantined.Count == 0;
}

public sealed class DeploymentFailedException(string message, Exception inner) : Exception(message, inner);
