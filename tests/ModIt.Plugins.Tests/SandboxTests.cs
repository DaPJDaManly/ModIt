using System.Runtime.InteropServices;
using ModIt.Platform;
using ModIt.Platform.Windows;

namespace ModIt.Plugins.Tests;

/// <summary>
/// Proves the plugin sandbox (SECURITY_MODEL.md Â§2) with a real .NET process that tries to escape.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class SandboxTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "sandbox-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly string _pluginDir;
    private readonly string _dataDir;
    private readonly string _secretFile;

    public SandboxTests()
    {
        _pluginDir = Path.Combine(_root, "plugin");
        _dataDir = Path.Combine(_root, "data");
        Directory.CreateDirectory(_pluginDir);
        foreach (var f in Directory.GetFiles(AppContext.BaseDirectory, "ModIt.TestPlugins.Probe.*"))
        {
            File.Copy(f, Path.Combine(_pluginDir, Path.GetFileName(f)));
        }

        _secretFile = Path.Combine(_root, "user-secret.txt");
        File.WriteAllText(_secretFile, "user data the plugin must not see");
    }

    public void Dispose()
    {
        AppContainerSandbox.DeleteProfile("test.sandbox.probe");
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private ISandboxedProcess StartProbe(long memoryLimit = 512L * 1024 * 1024) =>
        new AppContainerSandbox().Start(new SandboxSpec
        {
            Executable = DotnetHost.Path,
            Arguments = [Path.Combine(_pluginDir, "ModIt.TestPlugins.Probe.dll")],
            WorkingDirectory = _pluginDir,
            ProfileName = "test.sandbox.probe",
            ReadOnlyPaths = [_pluginDir],
            ReadWritePaths = [_dataDir],
            MemoryLimitBytes = memoryLimit,
            Environment = new Dictionary<string, string> { ["TEMP"] = _dataDir, ["TMP"] = _dataDir },
        });

    private static string Ask(ISandboxedProcess p, StreamReader reader, string command)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(command + "\n");
        p.StandardInput.Write(bytes);
        p.StandardInput.Flush();
        var read = reader.ReadLineAsync();
        Assert.True(read.Wait(TimeSpan.FromSeconds(30)), $"no answer to '{command}'");
        return read.Result ?? "<eof>";
    }

    /// <summary>Windows refuses a sandbox profile that's being set up twice at the same moment; starts take turns instead.</summary>
    [Fact]
    public void StartsAtTheSameMoment_AllSucceed()
    {
        var problems = new System.Collections.Concurrent.ConcurrentBag<string>();
        for (var round = 0; round < 5; round++)
        {
            AppContainerSandbox.DeleteProfile("test.sandbox.probe");
            using var go = new Barrier(8);
            var threads = Enumerable.Range(0, 8).Select(_ => new Thread(() =>
            {
                go.SignalAndWait();
                try
                {
                    using var p = StartProbe();
                    p.Kill();
                }
                catch (Exception ex)
                {
                    problems.Add(ex.Message);
                }
            })).ToList();
            threads.ForEach(t => t.Start());
            threads.ForEach(t => t.Join());
        }

        Assert.Empty(problems);
    }

    [Fact]
    public void Probe_InSandbox_CanTalkButCannotEscape()
    {
        Assert.True(RuntimeInformation.IsOSPlatform(OSPlatform.Windows));
        using var p = StartProbe();
        using var reader = new StreamReader(p.StandardOutput);
        Assert.Equal(IsolationLevel.Sandboxed, p.Isolation);

        Assert.Equal("OK hello", Ask(p, reader, "echo hello"));

        // Granted: its own data folder.
        Assert.Equal("OK written", Ask(p, reader, "write " + Path.Combine(_dataDir, "ok.txt")));

        // Denied: user files, user profile, writing next to its own code, other locations.
        Assert.StartsWith("DENIED", Ask(p, reader, "read " + _secretFile));
        Assert.StartsWith("DENIED", Ask(p, reader, "list " + Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Assert.StartsWith("DENIED", Ask(p, reader, "list " + Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)));
        Assert.StartsWith("DENIED", Ask(p, reader, "write " + Path.Combine(_pluginDir, "tamper.txt")));
        Assert.StartsWith("DENIED", Ask(p, reader, "write " + Path.Combine(_root, "escape.txt")));

        // Denied: network (internet and loopback), child processes.
        Assert.StartsWith("DENIED", Ask(p, reader, "tcp 1.1.1.1:443"));
        Assert.StartsWith("DENIED", Ask(p, reader, "tcp 127.0.0.1:445"));
        Assert.StartsWith("DENIED", Ask(p, reader, "spawn " + Path.Combine(Environment.SystemDirectory, "cmd.exe")));

        // Environment is minimal: nothing from the user's session.
        Assert.Equal("OK <unset>", Ask(p, reader, "env USERPROFILE"));
        Assert.Equal("OK <unset>", Ask(p, reader, "env PATH"));

        Assert.False(File.Exists(Path.Combine(_root, "escape.txt")));
    }

    [Fact]
    public void MemoryLimit_StopsRunawayPlugin()
    {
        using var p = StartProbe(memoryLimit: 200L * 1024 * 1024);
        using var reader = new StreamReader(p.StandardOutput);
        var answer = Ask(p, reader, "alloc 400");
        Assert.DoesNotContain("OK allocated", answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Kill_EndsProcess_AndDisposeIsSafe()
    {
        var p = StartProbe();
        using var reader = new StreamReader(p.StandardOutput);
        Assert.Equal("OK hi", Ask(p, reader, "echo hi"));
        p.Kill();
        await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(p.HasExited);
        p.Dispose();
    }

    [Fact]
    public async Task ExitCode_IsReported()
    {
        using var p = StartProbe();
        using var reader = new StreamReader(p.StandardOutput);
        p.StandardInput.Write("exit 7\n"u8);
        p.StandardInput.Flush();
        Assert.Equal(7, await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20)));
    }
}
