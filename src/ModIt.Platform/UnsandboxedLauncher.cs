using System.Diagnostics;

namespace ModIt.Platform;

/// <summary>
/// Plain child process with private stdio pipes and NO isolation. Used only in developer mode or on platforms
/// whose sandbox isn't implemented yet; the UI marks such plugins as "not sandboxed".
/// </summary>
public sealed class UnsandboxedLauncher : IProcessSandbox
{
    public bool IsAvailable => true;

    public ISandboxedProcess Start(SandboxSpec spec)
    {
        var psi = new ProcessStartInfo(spec.Executable)
        {
            WorkingDirectory = spec.WorkingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in spec.Arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        foreach (var (k, v) in spec.Environment)
        {
            psi.Environment[k] = v;
        }

        foreach (var path in spec.ReadWritePaths)
        {
            Directory.CreateDirectory(path);
        }

        return new Child(Process.Start(psi) ?? throw new InvalidOperationException($"Could not start '{spec.Executable}'."));
    }

    private sealed class Child(Process process) : ISandboxedProcess
    {
        public int ProcessId => process.Id;

        public IsolationLevel Isolation => IsolationLevel.Unsandboxed;

        public Stream StandardInput => process.StandardInput.BaseStream;

        public Stream StandardOutput => process.StandardOutput.BaseStream;

        public Stream StandardError => process.StandardError.BaseStream;

        public bool HasExited => process.HasExited;

        public async Task<int> WaitForExitAsync(CancellationToken cancellationToken = default)
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return process.ExitCode;
        }

        public void Kill()
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }
        }

        public void Dispose()
        {
            Kill();
            process.Dispose();
        }
    }
}
