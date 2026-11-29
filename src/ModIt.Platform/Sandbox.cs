namespace ModIt.Platform;

/// <summary>What a sandboxed child process may touch. Everything not listed is denied.</summary>
public sealed record SandboxSpec
{
    public required string Executable { get; init; }

    public IReadOnlyList<string> Arguments { get; init; } = [];

    public required string WorkingDirectory { get; init; }

    /// <summary>Stable per-plugin sandbox identity (e.g. derived from the plugin id).</summary>
    public required string ProfileName { get; init; }

    /// <summary>Folders the process may read (recursively), e.g. the plugin's install folder.</summary>
    public IReadOnlyList<string> ReadOnlyPaths { get; init; } = [];

    /// <summary>Folders the process may read and write, e.g. its private data folder.</summary>
    public IReadOnlyList<string> ReadWritePaths { get; init; } = [];

    public long MemoryLimitBytes { get; init; } = 1024L * 1024 * 1024;

    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
}

public enum IsolationLevel
{
    /// <summary>OS sandbox active: no file system access beyond grants, no network, no child processes.</summary>
    Sandboxed,

    /// <summary>Ordinary child process. Only for developer mode / platforms without a sandbox yet.</summary>
    Unsandboxed,
}

/// <summary>A running child process with private stdio pipes.</summary>
public interface ISandboxedProcess : IDisposable
{
    int ProcessId { get; }

    IsolationLevel Isolation { get; }

    Stream StandardInput { get; }

    Stream StandardOutput { get; }

    Stream StandardError { get; }

    bool HasExited { get; }

    Task<int> WaitForExitAsync(CancellationToken cancellationToken = default);

    void Kill();
}

public interface IProcessSandbox
{
    /// <summary>Whether a real OS sandbox is available on this machine.</summary>
    bool IsAvailable { get; }

    ISandboxedProcess Start(SandboxSpec spec);
}
