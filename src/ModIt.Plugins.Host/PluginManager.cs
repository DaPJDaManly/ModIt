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

    public string HostVersion { get; init; } = ModIt.Core.ModItApp.AppVersion;

    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(15);

    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public long MemoryLimitBytes { get; init; } = 1024L * 1024 * 1024;

    /// <summary>Publisher ids whose bundled plugins are enabled with their declared permissions on first run.</summary>
    public IReadOnlySet<string> FirstPartyPublishers { get; init; } = new HashSet<string> { "modit" };

    /// <summary>Test hook: replaces the network (all plugin traffic goes through here).</summary>
    public HttpMessageHandler? HttpHandler { get; init; }

    /// <summary>Identifies ModIt to mod sites with its version, system information and project page, as sites ask (no user
    /// data).</summary>
    public string UserAgent { get; init; } = DefaultUserAgent;

    /// <summary>Sent as the Application-Name header on every plugin request (never blank, never another app's name).</summary>
    public string ApplicationName { get; init; } = "ModIt";

    /// <summary>For example <c>ModIt/0.8.0-alpha (Windows_NT 10.0.26200; x64) .NET/10.0.4 (+https://…)</c>: the app,
    /// the operating system and architecture, and the runtime, in the form mod sites ask for.</summary>
    public static string DefaultUserAgent
    {
        get
        {
            var os = Environment.OSVersion.Version;
            var system = OperatingSystem.IsWindows() ? "Windows_NT" : System.Runtime.InteropServices.RuntimeInformation.OSDescription.Split(' ')[0];
            var arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
            var runtime = Environment.Version;
            return $"ModIt/{ModIt.Core.ModItApp.AppVersion} ({system} {os.Major}.{os.Minor}.{os.Build}; {arch}) " +
                   $".NET/{runtime.Major}.{runtime.Minor}.{runtime.Build} (+{ModIt.Core.ModItApp.ProjectUrl})";
        }
    }

    /// <summary>Largest mod archive the host will download.</summary>
    public long MaxDownloadBytes { get; init; } = 2L * 1024 * 1024 * 1024;

    /// <summary>Where secret plugin settings (tokens) are kept. Null: plugins can't have secrets in this session.</summary>
    public ISecretStore? Secrets { get; init; }

    /// <summary>
    /// Returns the common name of a file's valid, trusted Authenticode signer, or null. Used to verify downloads a
    /// game setup can only check by signature (e.g. a store launcher). Null: such downloads are refused.
    /// </summary>
    public Func<string, string?>? FileSigner { get; init; }

    /// <summary>Longest a setup step's installer may run.</summary>
    public TimeSpan SetupRunTimeout { get; init; } = TimeSpan.FromMinutes(30);
}

public sealed record PermissionInfo(string Name, string Description, string? Reason, bool Granted, IReadOnlyList<string> Scope);

/// <summary>A plugin setting as shown to the user. For secrets only whether one is saved is known, never the value.</summary>
public sealed record PluginSettingInfo(string Key, string Label, string? Description, bool Secret, string? Value, bool HasSecret)
{
    public bool List { get; init; }

    public bool Keyed { get; init; }

    public bool Hidden { get; init; }
}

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
    IReadOnlyList<string> Problems)
{
    /// <summary>Where the plugin's trust comes from, in words ("Included with ModIt", "Verified publisher: …", "Unverified publisher", "Unsigned").</summary>
    public string Trust { get; init; } = "";

    /// <summary>Set when the registry revoked this plugin (it can't run).</summary>
    public string? Revoked { get; init; }

    public IReadOnlyList<PluginSettingInfo> Settings { get; init; } = [];
}

/// <summary>What a .mitplugin package is, before the user decides to install it.</summary>
public sealed record PackageInspection(string Id, string Name, string Version, string Kind, string PublisherName, string? Description,
    bool Signed, string? PublisherKeyId, string? VerifiedPublisher, IReadOnlyList<PermissionInfo> Permissions, bool IsUpdate, IReadOnlyList<string> Problems)
{
    public bool CanInstall => Problems.Count == 0;
}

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
        Http = new ScopedHttp(options.HttpHandler, options.UserAgent, options.ApplicationName, options.HostVersion);
        LoadRevocations();
    }

    public HandleRegistry Handles { get; } = new();

    public ScopedHttp Http { get; }

    public PluginHostOptions Options => _options;

    /// <summary>
    /// A picture shipped in a plugin's own folder: a plain relative path to an existing PNG of at most 2 MiB, or null.
    /// </summary>
    public string? PluginPicture(string pluginId, string? relativePath)
    {
        if (relativePath is not { Length: > 0 and <= 200 } rel || rel.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(rel) || rel.Contains(':')
            || !rel.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string folder;
        lock (_gate)
        {
            if (!_packages.TryGetValue(pluginId, out var p) || p.Package is null)
            {
                return null;
            }

            folder = Path.GetFullPath(p.Package.Directory);
        }

        var path = Path.GetFullPath(Path.Combine(folder, rel));
        if (!path.StartsWith(folder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(path)
            || new FileInfo(path).Length > 2 * 1024 * 1024)
        {
            return null;
        }

        return PluginModSources.ImageExtension(path) == ".png" ? path : null;
    }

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
                else if (_state.Has(manifest.Id) && manifest.Publisher is { } firstParty && _options.FirstPartyPublishers.Contains(firstParty.Id)
                         && _state.Get(manifest.Id) is { DecidedForVersion: { } decided } state && decided != manifest.Version)
                {
                    // A newer ModIt-made plugin asks for something its earlier version didn't: grant only that, the same way
                    // the first install granted everything. Anything the user turned off for the earlier version stays off.
                    var earlier = Path.Combine(_options.PluginsRoot, manifest.Id, decided, "plugin.json");
                    if (File.Exists(earlier))
                    {
                        try
                        {
                            var before = PluginManifest.Parse(File.ReadAllText(earlier)).Permissions.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
                            var added = manifest.Permissions.Select(p => p.Name).Where(n => !before.Contains(n)).ToList();
                            _state.Set(manifest.Id, state with { Granted = state.Granted.Union(added).Distinct().ToList(), DecidedForVersion = manifest.Version });
                        }
                        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or ModIt.Plugins.Protocol.ManifestException)
                        {
                            // Unreadable earlier manifest: leave decisions as they are (the user can allow new permissions in Plugins).
                        }
                    }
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
            foreach (var idDir in Directory.GetDirectories(_options.PluginsRoot).Where(d => !Path.GetFileName(d).StartsWith('.') && Path.GetFileName(d) != "registry"))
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
                        string? keyId = null;
                        var packaged = !bundled && File.Exists(Path.Combine(versionDir, Packaging.IndexFile));
                        if (packaged)
                        {
                            // Re-checked on every load: files changed after install (tampering, disk damage) stop the plugin.
                            var check = Packaging.Verify(versionDir);
                            problems.AddRange(check.Problems.Select(p => "Integrity check failed: " + p));
                            keyId = check.PublisherKeyId;
                        }

                        _packages[id] = (problems.Count == 0 ? new PluginPackage(manifest, versionDir, bundled) { PublisherKeyId = keyId, Packaged = packaged } : null, problems, versionDir);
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
            problems)
        {
            Trust = package is null ? "" : TrustOf(package),
            Revoked = package is null ? null : RevokedReason(package),
            Settings = m?.Settings.Select(s => new PluginSettingInfo(s.Key, s.Label, s.Description, s.Secret,
                s.Secret ? null : user.Settings.GetValueOrDefault(s.Key) ?? s.Default,
                s.Secret && SafeHasSecret(id, s.Key)) { List = s.List, Keyed = s.Keyed, Hidden = s.Hidden }).ToList() ?? [],
        };
    }

    // ------------------------------------------------------------------ settings and secrets

    /// <summary>Secret keys are namespaced by plugin, so one plugin can never use another's credential.</summary>
    private static string SecretKey(string pluginId, string key) => $"plugins/{pluginId}/{key}";

    private bool SafeHasSecret(string pluginId, string key)
    {
        try
        {
            return !string.IsNullOrEmpty(_options.Secrets?.Get(SecretKey(pluginId, key)));
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    private IReadOnlyDictionary<string, string> SettingsFor(PluginPackage package)
    {
        var stored = _state.Get(package.Id).Settings;
        return package.Manifest.Settings.Where(s => !s.Secret)
            .Select(s => (s.Key, Value: stored.GetValueOrDefault(s.Key) ?? s.Default))
            .Where(s => s.Value is not null)
            .ToDictionary(s => s.Key, s => s.Value!, StringComparer.Ordinal);
    }

    /// <summary>Only declared secret settings, only for plugins holding net.auth.</summary>
    private string? SecretFor(PluginPackage package, string key)
    {
        if (!IsSecretKey(package.Manifest, key) || !GrantedFor(package).Contains(Permissions.NetAuth))
        {
            return null;
        }

        if (_options.Secrets?.Get(SecretKey(package.Id, key)) is { Length: > 0 } value)
        {
            return value;
        }

        // A keyed secret ("token:owner/repo") falls back to the plain one ("token").
        var colon = key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 && _options.Secrets?.Get(SecretKey(package.Id, key[..colon])) is { Length: > 0 } fallback ? fallback : null;
    }

    /// <summary>A declared secret ("token"), or an item of a keyed secret ("token:owner/repo").</summary>
    private static bool IsSecretKey(PluginManifest manifest, string key)
    {
        var colon = key.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
        {
            return manifest.Settings.Any(s => s.Secret && s.Key == key);
        }

        var item = key[(colon + 1)..];
        return item.Length is > 0 and <= 200 && !item.Any(char.IsControl) &&
               manifest.Settings.Any(s => s.Secret && s.Keyed && s.Key == key[..colon]);
    }

    /// <summary>Whether a secret (or a keyed item of one) is saved, without revealing it.</summary>
    public bool HasSecret(string pluginId, string key) => SafeHasSecret(pluginId, key);

    /// <summary>Saves non-secret settings. The plugin is restarted so it starts with the new values.</summary>
    public async Task SetSettingsAsync(string pluginId, IReadOnlyDictionary<string, string> values)
    {
        PluginManifest manifest;
        lock (_gate)
        {
            manifest = _packages.GetValueOrDefault(pluginId).Package?.Manifest ?? throw new PluginUnavailableException($"Plugin '{pluginId}' is not installed.");
        }

        var declared = manifest.Settings.Where(s => !s.Secret).Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
        var unknown = values.Keys.Where(k => !declared.Contains(k)).ToList();
        if (unknown.Count > 0 || values.Values.Any(v => v.Length > 500))
        {
            throw new ArgumentException($"Invalid settings for {pluginId}: {string.Join(", ", unknown)}");
        }

        var current = _state.Get(pluginId);
        var merged = new Dictionary<string, string>(current.Settings, StringComparer.Ordinal);
        foreach (var (k, v) in values)
        {
            if (string.IsNullOrWhiteSpace(v))
            {
                merged.Remove(k);
            }
            else
            {
                merged[k] = v.Trim();
            }
        }

        _state.Set(pluginId, current with { Settings = merged });
        if (TryGetInstance(pluginId, out var instance))
        {
            await instance.StopAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Saves (or with null, removes) a secret setting in the OS credential store. It never reaches the plugin.</summary>
    public void SetSecret(string pluginId, string key, string? value)
    {
        PluginManifest manifest;
        lock (_gate)
        {
            manifest = _packages.GetValueOrDefault(pluginId).Package?.Manifest ?? throw new PluginUnavailableException($"Plugin '{pluginId}' is not installed.");
        }

        if (!IsSecretKey(manifest, key))
        {
            throw new ArgumentException($"'{key}' is not a secret setting of {pluginId}.");
        }

        var store = _options.Secrets ?? throw new InvalidOperationException("Saving credentials isn't available on this system.");
        if (string.IsNullOrWhiteSpace(value))
        {
            store.Delete(SecretKey(pluginId, key));
        }
        else
        {
            store.Set(SecretKey(pluginId, key), value.Trim());
        }

        Audit.Record(pluginId, "secret", string.IsNullOrWhiteSpace(value) ? "removed" : "saved", key);
    }

    private string TrustOf(PluginPackage package) => package switch
    {
        { Bundled: true } => "Included with ModIt",
        { PublisherKeyId: { } k } when TrustedPublishers.TryGetValue(k, out var name) => $"Verified publisher: {name}",
        { PublisherKeyId: not null } => "Signed by an unverified publisher",
        { Packaged: true } => "Unsigned",
        _ => "Developer folder (not installed from a package)",
    };

    // ------------------------------------------------------------------ trust and revocation (fed by the registry)

    private RegistryRevocations _revocations = new();

    /// <summary>Publisher key id → publisher name, from the last verified registry index.</summary>
    public IReadOnlyDictionary<string, string> TrustedPublishers { get; private set; } = new Dictionary<string, string>();

    private string RevocationsPath => Path.Combine(_options.PluginsRoot, "registry", "revocations.json");

    /// <summary>Loads the last revocation list accepted from the registry (it stays in force while offline).</summary>
    private void LoadRevocations()
    {
        try
        {
            if (File.Exists(RevocationsPath))
            {
                _revocations = System.Text.Json.JsonSerializer.Deserialize<RegistryRevocations>(File.ReadAllText(RevocationsPath), RegistryFiles.Json) ?? new();
            }
        }
        catch (System.Text.Json.JsonException)
        {
            // Unreadable: keep what we have; the next registry refresh rewrites it.
        }
    }

    /// <summary>Called with data from a verified registry index only. Revoked plugins are stopped immediately.</summary>
    public async Task ApplyRegistryAsync(RegistryRevocations revocations, IReadOnlyDictionary<string, string> trustedPublishers)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(RevocationsPath)!);
        File.WriteAllText(RevocationsPath, System.Text.Json.JsonSerializer.Serialize(revocations, RegistryFiles.Json));
        List<PluginInstance> stop;
        lock (_gate)
        {
            _revocations = revocations;
            TrustedPublishers = trustedPublishers;
            stop = _packages.Values.Where(p => p.Package is not null && RevokedReason(p.Package) is not null)
                .Select(p => _instances.GetValueOrDefault(p.Package!.Id)).Where(i => i is not null).Select(i => i!).ToList();
        }

        foreach (var instance in stop)
        {
            await instance.StopAsync().ConfigureAwait(false);
        }
    }

    private string? RevokedReason(PluginPackage package)
    {
        var r = _revocations;
        if (package.PublisherKeyId is { } key && r.PublisherKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
        {
            return "Its publisher's signing key was revoked.";
        }

        return r.Plugins.FirstOrDefault(p => p.Id == package.Id && (p.Versions.Contains("*") || p.Versions.Contains(package.Manifest.Version)))?.Reason;
    }

    // ------------------------------------------------------------------ installing packages (.mitplugin)

    /// <summary>Reads and verifies a package without installing it, so the user can decide.</summary>
    public PackageInspection InspectPackage(string packageFile) => WithExtracted(packageFile, (dir, verification, manifest, problems) =>
        Inspection(verification, manifest, problems));

    /// <summary>
    /// Installs a verified package. New plugins arrive disabled with nothing granted; the user enables them and grants
    /// permissions on the Plugins page. An update must come from the same publisher key as the installed version.
    /// <paramref name="requiredPublisherKeys"/> (from the registry) demands a signature by one of those keys.
    /// </summary>
    public PackageInspection InstallPackage(string packageFile, IReadOnlyCollection<string>? requiredPublisherKeys = null) => WithExtracted(packageFile, (dir, verification, manifest, problems) =>
    {
        if (requiredPublisherKeys is not null && (verification.PublisherKeyId is not { } k || !requiredPublisherKeys.Contains(k, StringComparer.OrdinalIgnoreCase)))
        {
            problems.Add("The package isn't signed by the publisher the registry lists for it.");
        }

        var inspection = Inspection(verification, manifest, problems);
        if (!inspection.CanInstall)
        {
            return inspection;
        }

        var target = Path.Combine(_options.PluginsRoot, manifest!.Id, manifest.Version);
        lock (_gate)
        {
            if (_instances.Remove(manifest.Id, out var running))
            {
                running.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }

        CopyPackage(dir, target);
        if (!_state.Has(manifest.Id))
        {
            _state.Set(manifest.Id, new PluginUserState { Enabled = false, Granted = [], DecidedForVersion = null });
        }

        Discover();
        return inspection;
    });

    private PackageInspection Inspection(PackageVerification verification, PluginManifest? manifest, List<string> problems)
    {
        PluginPackage? installed = null;
        if (manifest is not null)
        {
            lock (_gate)
            {
                installed = _packages.GetValueOrDefault(manifest.Id).Package;
            }

            if (_bundledIds.Contains(manifest.Id))
            {
                problems.Add($"'{manifest.Id}' is a plugin included with ModIt; it can't be replaced by a package.");
            }
            else if (installed?.PublisherKeyId is { } installedKey && !string.Equals(installedKey, verification.PublisherKeyId, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add("This package is signed by a different publisher than the installed version, so it was refused.");
            }
        }

        var verified = verification.PublisherKeyId is { } key && TrustedPublishers.TryGetValue(key, out var name) ? name : null;
        return new PackageInspection(
            manifest?.Id ?? "?", manifest?.Name ?? "?", manifest?.Version ?? "?", manifest?.Kind ?? "?", manifest?.Publisher?.Name ?? "Unknown publisher",
            manifest?.Description, verification.Signed, verification.PublisherKeyId, verified,
            manifest?.Permissions.Select(p => new PermissionInfo(p.Name, Permissions.Known.GetValueOrDefault(p.Name, p.Name), p.Reason, false, p.Scope ?? [])).ToList() ?? [],
            installed is not null, problems);
    }

    private T WithExtracted<T>(string packageFile, Func<string, PackageVerification, PluginManifest?, List<string>, T> action)
    {
        var temp = Path.Combine(_options.PluginsRoot, ".incoming", Guid.NewGuid().ToString("N"));
        try
        {
            var problems = new List<string>();
            PackageVerification verification;
            PluginManifest? manifest = null;
            try
            {
                Packaging.ExtractSafely(packageFile, temp);
                verification = Packaging.Verify(temp);
                problems.AddRange(verification.Problems);
                if (verification.Ok)
                {
                    manifest = PluginManifest.Parse(File.ReadAllText(Path.Combine(temp, "plugin.json")));
                    problems.AddRange(ManifestValidator.Validate(manifest));
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ManifestException or UnauthorizedAccessException)
            {
                verification = new PackageVerification(null, false, null, []);
                problems.Add(ex is InvalidDataException ? "Not a valid plugin package: " + ex.Message : ex.Message);
            }

            return action(temp, verification, manifest, problems);
        }
        finally
        {
            try
            {
                if (Directory.Exists(temp))
                {
                    Directory.Delete(temp, recursive: true);
                }
            }
            catch (IOException)
            {
            }
        }
    }

    public bool IsUsable(string pluginId)
    {
        lock (_gate)
        {
            return _packages.TryGetValue(pluginId, out var p) && p.Package is not null && _state.Get(pluginId).Enabled && RevokedReason(p.Package) is null &&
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

            if (RevokedReason(p.Package) is { } reason)
            {
                throw new PluginUnavailableException($"Plugin '{p.Package.Manifest.Name}' was revoked by the plugin registry: {reason}");
            }

            if (!_instances.TryGetValue(pluginId, out instance!))
            {
                var package = p.Package;
                instance = new PluginInstance(package, _options, () => GrantedFor(package), Handles, Audit, Http,
                    () => SettingsFor(package), key => SecretFor(package, key));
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
