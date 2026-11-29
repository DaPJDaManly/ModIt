using System.Text.Json.Nodes;
using ModIt.Platform;
using ModIt.Plugins.Protocol;

namespace ModIt.Plugins.Host;

public enum PluginRunState
{
    Stopped,
    Starting,
    Running,
    Faulted,
    Disabled,
}

public sealed class PluginUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>An installed plugin package on disk.</summary>
public sealed record PluginPackage(PluginManifest Manifest, string Directory, bool Bundled)
{
    public string Id => Manifest.Id;

    /// <summary>Key id of the publisher that signed the installed package (null: bundled, unsigned or a developer folder).</summary>
    public string? PublisherKeyId { get; init; }

    /// <summary>Installed from a .mitplugin package (has package.json, checked on every load).</summary>
    public bool Packaged { get; init; }
}

/// <summary>
/// One plugin's process: started on demand inside the sandbox, handshaken, supervised. A crash marks it faulted;
/// it is restarted on the next request, and after <see cref="MaxCrashes"/> crashes it is disabled for the session.
/// </summary>
internal sealed class PluginInstance : IAsyncDisposable
{
    public const int MaxCrashes = 3;

    private readonly PluginPackage _package;
    private readonly PluginHostOptions _options;
    private readonly Func<IReadOnlySet<string>> _granted;
    private readonly HostBroker _broker;
    private readonly PluginAuditLog _audit;
    private readonly Func<IReadOnlyDictionary<string, string>> _settings;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private ISandboxedProcess? _process;
    private JsonRpcConnection? _connection;
    private bool _stopping;

    public PluginInstance(PluginPackage package, PluginHostOptions options, Func<IReadOnlySet<string>> granted, HandleRegistry handles, PluginAuditLog audit, ScopedHttp http,
        Func<IReadOnlyDictionary<string, string>>? settings = null, Func<string, string?>? secret = null)
    {
        _package = package;
        _options = options;
        _granted = granted;
        _audit = audit;
        _settings = settings ?? (() => new Dictionary<string, string>());
        _broker = new HostBroker(package.Id, granted, handles, DataDir, audit, package.Manifest, http, secret);
    }

    public PluginRunState State { get; private set; } = PluginRunState.Stopped;

    public string? LastError { get; private set; }

    public int CrashCount { get; private set; }

    public IsolationLevel? Isolation { get; private set; }

    private string DataDir => Path.Combine(_options.DataRoot, _package.Id);

    private string LogPath => Path.Combine(_options.LogsRoot, _package.Id + ".log");

    public async Task<JsonNode?> RequestAsync(string method, object? parameters, TimeSpan? timeout, CancellationToken cancellationToken)
    {
        var connection = await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await connection.RequestAsync(method, parameters, timeout ?? _options.RequestTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (ConnectionLostException ex)
        {
            throw new PluginUnavailableException($"Plugin '{_package.Manifest.Name}' stopped unexpectedly ({LastError ?? ex.Message}).", ex);
        }
        catch (TimeoutException ex)
        {
            // An unresponsive plugin is treated like a crash: kill it so it can't keep holding resources.
            Fault($"did not answer '{method}' in time");
            throw new PluginUnavailableException($"Plugin '{_package.Manifest.Name}' did not respond to '{method}' in time and was stopped.", ex);
        }
    }

    private async Task<JsonRpcConnection> EnsureStartedAsync(CancellationToken cancellationToken)
    {
        await _startGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (State == PluginRunState.Running && _connection is { IsClosed: false })
            {
                return _connection;
            }

            if (State == PluginRunState.Disabled)
            {
                throw new PluginUnavailableException($"Plugin '{_package.Manifest.Name}' was disabled after repeated failures ({LastError}).");
            }

            await CleanupAsync().ConfigureAwait(false);
            State = PluginRunState.Starting;
            try
            {
                return await StartAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Fault(ex.Message);
                await CleanupAsync().ConfigureAwait(false);
                throw new PluginUnavailableException($"Plugin '{_package.Manifest.Name}' could not start: {ex.Message}", ex);
            }
        }
        finally
        {
            _startGate.Release();
        }
    }

    /// <summary>
    /// The portable build ships its own .NET runtime inside ModIt's folder. Sandboxed plugins may only read folders that
    /// grant them access, and unzipped folders don't, so the plugin is also given read access to that runtime. A
    /// system-wide .NET install (Program Files) is already readable by sandboxed processes and is left alone.
    /// </summary>
    private static string? PrivateRuntimeRoot()
    {
        var root = Path.GetDirectoryName(DotnetHost.Path)!;
        var app = Path.GetFullPath(AppContext.BaseDirectory);
        return Path.GetFullPath(root).StartsWith(app, StringComparison.OrdinalIgnoreCase) ? root : null;
    }

    private async Task<JsonRpcConnection> StartAsync(CancellationToken cancellationToken)
    {
        var entry = Path.GetFullPath(Path.Combine(_package.Directory, _package.Manifest.Entry.Path));
        if (!entry.StartsWith(Path.GetFullPath(_package.Directory), StringComparison.OrdinalIgnoreCase) || !File.Exists(entry))
        {
            throw new InvalidOperationException($"Entry point '{_package.Manifest.Entry.Path}' not found in the plugin folder.");
        }

        var dotnet = _package.Manifest.Entry.Runtime == "dotnet";
        var spec = new SandboxSpec
        {
            Executable = dotnet ? DotnetHost.Path : entry,
            Arguments = dotnet ? [entry, .. _package.Manifest.Entry.Arguments] : [.. _package.Manifest.Entry.Arguments],
            WorkingDirectory = _package.Directory,
            ProfileName = _package.Id,
            ReadOnlyPaths = dotnet && PrivateRuntimeRoot() is { } runtime ? [_package.Directory, runtime] : [_package.Directory],
            ReadWritePaths = [DataDir],
            MemoryLimitBytes = _options.MemoryLimitBytes,
            // Windows rewrites TEMP/TMP for AppContainer processes, so the data folder is passed explicitly too.
            Environment = new Dictionary<string, string>
            {
                ["TEMP"] = DataDir,
                ["TMP"] = DataDir,
                ["MODIT_PLUGIN_ID"] = _package.Id,
                ["MODIT_PLUGIN_DATA"] = DataDir,
            },
        };

        var launcher = _options.Sandbox is { IsAvailable: true } sandbox
            ? sandbox
            : _options.AllowUnsandboxed ? new UnsandboxedLauncher() : throw new InvalidOperationException("No process sandbox is available on this system, and developer mode is off.");

        _stopping = false;
        _process = launcher.Start(spec);
        Isolation = _process.Isolation;
        PumpStderr(_process);

        var connection = new JsonRpcConnection(_process.StandardOutput, _process.StandardInput, _broker.HandleAsync, maxConcurrentIncoming: 32);
        connection.Closed += reason =>
        {
            if (!_stopping)
            {
                Fault(reason);
            }
        };
        connection.Notification += OnNotification;
        connection.Start();
        _connection = connection;

        var granted = _granted().ToList();
        var init = await connection.RequestAsync<InitializeResult>(Methods.Initialize,
            new InitializeParams(_options.HostVersion, ApiVersion.Current, _package.Id, granted, "windows-x64") { Settings = _settings() },
            _options.HandshakeTimeout, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Empty initialize response.");

        if (!ManifestValidator.IsApiCompatible(init.ApiVersion))
        {
            throw new InvalidOperationException($"Plugin speaks API {init.ApiVersion}, host provides {ApiVersion.Current}.");
        }

        await connection.NotifyAsync(Methods.Initialized, null, cancellationToken).ConfigureAwait(false);
        State = PluginRunState.Running;
        _audit.Record(_package.Id, "start", "ok", $"pid {_process.ProcessId}, {Isolation}");
        return connection;
    }

    private void OnNotification(string method, JsonNode? parameters)
    {
        if (method == Methods.HostLog)
        {
            var level = parameters?["level"]?.GetValue<string>() ?? "info";
            var message = parameters?["message"]?.GetValue<string>() ?? "";
            AppendLog($"[{level}] {Truncate(message, 2000)}");
        }
    }

    private void PumpStderr(ISandboxedProcess process) =>
        _ = Task.Run(async () =>
        {
            try
            {
                using var reader = new StreamReader(process.StandardError);
                string? line;
                var lines = 0;
                while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) is not null)
                {
                    if (++lines <= 10_000)
                    {
                        AppendLog("[stderr] " + Truncate(line, 2000));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
            }
        });

    private readonly object _logGate = new();

    private void AppendLog(string line)
    {
        lock (_logGate)
        {
            Directory.CreateDirectory(_options.LogsRoot);
            var info = new FileInfo(LogPath);
            if (info.Exists && info.Length > 4 * 1024 * 1024)
            {
                File.Move(LogPath, LogPath + ".old", overwrite: true);
            }

            File.AppendAllText(LogPath, $"{DateTimeOffset.Now:O} {line}{Environment.NewLine}");
        }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    private void Fault(string reason)
    {
        if (State is PluginRunState.Disabled)
        {
            return;
        }

        CrashCount++;
        LastError = reason;
        State = CrashCount >= MaxCrashes ? PluginRunState.Disabled : PluginRunState.Faulted;
        _audit.Record(_package.Id, "fault", State.ToString(), reason);
        _process?.Kill();
    }

    public async Task StopAsync()
    {
        await _startGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_connection is { IsClosed: false } c && State == PluginRunState.Running)
            {
                _stopping = true;
                try
                {
                    await c.RequestAsync(Methods.Shutdown, null, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    await c.NotifyAsync(Methods.Exit, null).ConfigureAwait(false);
                    if (_process is not null)
                    {
                        await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is TimeoutException or ConnectionLostException or RemoteRpcException or OperationCanceledException)
                {
                }
            }

            await CleanupAsync().ConfigureAwait(false);
            if (State != PluginRunState.Disabled)
            {
                State = PluginRunState.Stopped;
            }
        }
        finally
        {
            _startGate.Release();
        }
    }

    /// <summary>Clears a "disabled after failures" state (e.g. the user re-enables the plugin).</summary>
    public void ResetFailures()
    {
        CrashCount = 0;
        LastError = null;
        if (State == PluginRunState.Disabled)
        {
            State = PluginRunState.Stopped;
        }
    }

    private async Task CleanupAsync()
    {
        _stopping = true;
        if (_connection is not null)
        {
            var connection = _connection;
            _connection = null;
            _process?.Kill(); // unblocks the pipe reader so the connection can close
            await connection.DisposeAsync().ConfigureAwait(false);
        }

        _process?.Dispose();
        _process = null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _startGate.Dispose();
    }
}
