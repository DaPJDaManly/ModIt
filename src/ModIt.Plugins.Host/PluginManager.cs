using System.Security.Cryptography;
using System.Text.Json.Nodes;
using ModIt.Platform;
using ModIt.Plugins.Protocol;

namespace ModIt.Plugins.Host;

public sealed record PluginHostOptions
{
    /// <summary>Installed plugin packages: &lt;PluginsRoot&gt;/&lt;id&gt;/&lt;version&gt;/plugin.json.</summary>
    public required string PluginsRoot { get; init; }

    /// <summary>Each plugin's private writable folder: &lt;DataRoot&gt;/&lt;id&gt;/.</summary>
    public required string DataRoot { get; init; }

    public required string LogsRoot { get; init; }

    /// <summary>Folders containing plugins shipped with ModIt (each subfolder has a plugin.json).</summary>
    public IReadOnlyList<string> BundledDirectories { get; init; } = [];

    public IProcessSandbox? Sandbox { get; init; }

    /// <summary>Developer mode: run plugins without a sandbox when none is available. Off by default.</summary>
    public bool AllowUnsandboxed { get; init; }

    public string HostVersion { get; init; } = "0.3.0-dev";

    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public long MemoryLimitBytes { get; init; } = 1024L * 1024 * 1024;

    /// <summary>Publisher ids whose bundled plugins are enabled with their declared permissions on first run.</summary>
    public IReadOnlySet<string> FirstPartyPublishers { get; init; } = new HashSet<string> { "modit" };

    /// <summary>Test hook: replaces the network (all plugin traffic goes through here).</summary>
    public HttpMessageHandler? HttpHandler { get; init; }

    /// <summary>Identifies ModIt to mod sites (no user data).</summary>
    public string UserAgent { get; init; } = "ModIt/0.4.0-dev (open-source mod manager; development build)";

    /// <summary>Largest mod archive the host will download.</summary>
    public long MaxDownloadBytes { get; init; } = 2L * 1024 * 1024 * 1024;
}

public sealed record PermissionInfo(string Name, string Description, string? Reason, bool Granted, IReadOnlyList<string> Scope);

public sealed record PluginInfo(
    string Id,
    string Name,
    string Version,
    string Kind,
    string Publisher,
    string? Description,
    bool Bundled,
    bool Enabled,
    PluginRunState State,
    IsolationLevel? Isolation,
    string? LastError,
    IReadOnlyList<PermissionInfo> Permissions,
    IReadOnlyList<string> Problems);

/// <summary>
/// Discovers, installs, runs and supervises plugins. All plugin processes are children of this manager and are
/// killed when it is disposed (and by the Job Object if ModIt itself dies).
/// </summary>
public sealed class PluginManager : IAsyncDisposable
{
    private readonly PluginHostOptions _options;
    private readonly PluginStateStore _state;
    private readonly Dictionary<string, PluginInstance> _instances = [];
    private readonly Dictionary<string, (PluginPackage? Package, IReadOnlyList<string> Problems, string Dir)> _packages = [];
    private readonly HashSet<string> _bundledIds = [];
    private readonly object _gate = new();

    public PluginManager(PluginHostOptions options)
    {
        _options = options;
        Directory.CreateDirectory(options.PluginsRoot);
        _state = new PluginStateStore(Path.Combine(options.PluginsRoot, "state.json"));
        Audit = new PluginAuditLog(options.LogsRoot);
        Http = new ScopedHttp(options.HttpHandler, options.UserAgent);
    }

    public HandleRegistry Handles { get; } = new();

    public ScopedHttp Http { get; }

    public PluginHostOptions Options => _options;

    /// <summary>The hosts a plugin may reach (from its manifest), if it currently holds the net.http grant.</summary>
    public IReadOnlyList<string> NetScope(string pluginId)
    {
        lock (_gate)
        {
            if (!_packages.TryGetValue(pluginId, out var p) || p.Package is null || !GrantedFor(p.Package).Contains(Permissions.NetHttp))
            {
                return [];
            }

            return p.Package.Manifest.Permissions.Where(x => x.Name == Permissions.NetHttp).SelectMany(x => x.Scope ?? []).ToList();
        }
    }

    public PluginAuditLog Audit { get; }

    /// <summary>Copies bundled plugins into the plugins folder (new or changed versions) and rescans.</summary>
    public void InstallBundledAndDiscover()
    {
        foreach (var bundledRoot in _options.BundledDirectories.Where(Directory.Exists))
        {
            foreach (var dir in Directory.GetDirectories(bundledRoot))
            {
                var manifestPath = Path.Combine(dir, "plugin.json");
                if (!File.Exists(manifestPath))
                {
                    continue;
                }

                PluginManifest manifest;
                try
                {
                    manifest = PluginManifest.Parse(File.ReadAllText(manifestPath));
                }
                catch (ManifestException)
                {
                    continue; // reported during discovery of the installed copy, if any
                }

                if (ManifestValidator.Validate(manifest).Count > 0)
                {
                    continue;
                }

                _bundledIds.Add(manifest.Id);
                var target = Path.Combine(_options.PluginsRoot, manifest.Id, manifest.Version);
                if (!Directory.Exists(target) || FolderHash(target) != FolderHash(dir))
                {
                    CopyPackage(dir, target);
                }

                if (!_state.Has(manifest.Id) && manifest.Publisher is { } pub && _options.FirstPartyPublishers.Contains(pub.Id))
                {
                    _state.Set(manifest.Id, new PluginUserState
                    {
                        Enabled = true,
                        Granted = manifest.Permissions.Select(p => p.Name).ToList(),
                        DecidedForVersion = manifest.Version,
                    });
                }
            }
        }

        Discover();
    }

    /// <summary>Scans the plugins folder; the newest valid version of each plugin wins.</summary>
    public void Discover()
    {
        lock (_gate)
        {
            _packages.Clear();
            foreach (var idDir in Directory.GetDirectories(_options.PluginsRoot))
            {
                foreach (var versionDir in Directory.GetDirectories(idDir).OrderByDescending(d => Version.TryParse(Path.GetFileName(d).Split('-')[0], out var v) ? v : new Version(0, 0)))
                {
                    var manifestPath = Path.Combine(versionDir, "plugin.json");
                    if (!File.Exists(manifestPath))
                    {
                        continue;
                    }

                    var id = Path.GetFileName(idDir);
                    try
                    {
                        var manifest = PluginManifest.Parse(File.ReadAllText(manifestPath));
                        var problems = ManifestValidator.Validate(manifest).ToList();
                        if (manifest.Id != id)
                        {
                            problems.Add($"plugin.json id '{manifest.Id}' does not match its folder '{id}'.");
                        }

                        var bundled = _bundledIds.Contains(id);
                        _packages[id] = (problems.Count == 0 ? new PluginPackage(manifest, versionDir, bundled) : null, problems, versionDir);
                        if (problems.Count == 0)
                        {
                            break;
                        }
                    }
                    catch (ManifestException ex)
                    {
                        _packages[id] = (null, [ex.Message], versionDir);
                    }
                }
            }
        }
    }

    public IReadOnlyList<PluginInfo> List()
    {
        lock (_gate)
        {
            return _packages.OrderBy(p => p.Key, StringComparer.Ordinal).Select(kv => Describe(kv.Key, kv.Value.Package, kv.Value.Problems)).ToList();
        }
    }

    public PluginInfo? Get(string pluginId)
    {
        lock (_gate)
        {
            return _packages.TryGetValue(pluginId, out var p) ? Describe(pluginId, p.Package, p.Problems) : null;
        }
    }

    private PluginInfo Describe(string id, PluginPackage? package, IReadOnlyList<string> problems)
    {
        var user = _state.Get(id);
        _instances.TryGetValue(id, out var instance);
        var m = package?.Manifest;
        return new PluginInfo(
            id,
            m?.Name ?? id,
            m?.Version ?? "?",
            m?.Kind ?? "?",
            m?.Publisher?.Name ?? "Unknown publisher",
            m?.Description,
            package?.Bundled ?? false,
            user.Enabled && package is not null,
            instance?.State ?? PluginRunState.Stopped,
            instance?.Isolation,
            instance?.LastError,
            m?.Permissions.Select(p => new PermissionInfo(p.Name, Permissions.Known.GetValueOrDefault(p.Name, p.Name), p.Reason, user.Granted.Contains(p.Name), p.Scope ?? [])).ToList() ?? [],
            problems);
    }

    public bool IsUsable(string pluginId)
    {
        lock (_gate)
        {
            return _packages.TryGetValue(pluginId, out var p) && p.Package is not null && _state.Get(pluginId).Enabled &&
                   !(_instances.TryGetValue(pluginId, out var i) && i.State == PluginRunState.Disabled);
        }
    }

    public async Task<JsonNode?> RequestAsync(string pluginId, string method, object? parameters, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        PluginInstance instance;
        lock (_gate)
        {
            if (!_packages.TryGetValue(pluginId, out var p) || p.Package is null)
            {
                throw new PluginUnavailableException($"Plugin '{pluginId}' is not installed or is invalid.");
            }

            if (!_state.Get(pluginId).Enabled)
            {
                throw new PluginUnavailableException($"Plugin '{p.Package.Manifest.Name}' is disabled.");
            }

            if (!_instances.TryGetValue(pluginId, out instance!))
            {
                var package = p.Package;
                instance = new PluginInstance(package, _options, () => GrantedFor(package), Handles, Audit, Http);
                _instances[pluginId] = instance;
            }
        }

        return await instance.RequestAsync(method, parameters, timeout, cancellationToken).ConfigureAwait(false);
    }

    private IReadOnlySet<string> GrantedFor(PluginPackage package)
    {
        // Effective grants: what the user granted AND the manifest declares AND the catalog knows.
        var declared = package.Manifest.Permissions.Select(p => p.Name).ToHashSet();
        return _state.Get(package.Id).Granted.Where(g => declared.Contains(g) && Permissions.Known.ContainsKey(g)).ToHashSet();
    }

    public async Task SetEnabledAsync(string pluginId, bool enabled)
    {
        var current = _state.Get(pluginId);
        _state.Set(pluginId, current with { Enabled = enabled });
        if (TryGetInstance(pluginId, out var instance))
        {
            await instance.StopAsync().ConfigureAwait(false);
            if (enabled)
            {
                instance.ResetFailures();
            }
        }
    }

    /// <summary>Grants or revokes one permission. The plugin is restarted so it sees its new grants.</summary>
    public async Task SetPermissionAsync(string pluginId, string permission, bool granted)
    {
        var current = _state.Get(pluginId);
        var set = current.Granted.ToHashSet();
        if (granted)
        {
            set.Add(permission);
        }
        else
        {
            set.Remove(permission);
        }

        _state.Set(pluginId, current with { Granted = set.Order(StringComparer.Ordinal).ToList() });
        if (TryGetInstance(pluginId, out var instance))
        {
            await instance.StopAsync().ConfigureAwait(false);
        }
    }

    private bool TryGetInstance(string pluginId, out PluginInstance instance)
    {
        lock (_gate)
        {
            return _instances.TryGetValue(pluginId, out instance!);
        }
    }

    public async ValueTask DisposeAsync()
    {
        List<PluginInstance> all;
        lock (_gate)
        {
            all = [.. _instances.Values];
            _instances.Clear();
        }

        await Task.WhenAll(all.Select(i => i.DisposeAsync().AsTask())).ConfigureAwait(false);
    }

    private static void CopyPackage(string source, string target)
    {
        var temp = target + ".installing";
        if (Directory.Exists(temp))
        {
            Directory.Delete(temp, recursive: true);
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(temp, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest);
        }

        if (Directory.Exists(target))
        {
            Directory.Delete(target, recursive: true);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        Directory.Move(temp, target);
    }

    private static string FolderHash(string dir)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
        {
            sha.AppendData(System.Text.Encoding.UTF8.GetBytes(Path.GetRelativePath(dir, file).ToLowerInvariant()));
            sha.AppendData(File.ReadAllBytes(file));
        }

        return Convert.ToHexString(sha.GetHashAndReset());
    }
}
