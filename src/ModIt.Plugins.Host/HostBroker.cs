using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModIt.Plugins.Protocol;

namespace ModIt.Plugins.Host;

/// <summary>
/// Short-lived capabilities handed to a plugin for one request (e.g. "read this extracted archive").
/// Tokens are unguessable and revoked when the request ends.
/// </summary>
public sealed class HandleRegistry
{
    private readonly ConcurrentDictionary<string, (string PluginId, string Root, MergedView? View)> _handles = new();

    public string Register(string pluginId, string root, string kind = "archive")
    {
        var token = NewToken(kind);
        _handles[token] = (pluginId, Path.GetFullPath(root), null);
        return token;
    }

    /// <summary>A read-only "what it will look like after deployment" view of a deploy root.</summary>
    public string RegisterView(string pluginId, MergedView view)
    {
        var token = NewToken("view");
        _handles[token] = (pluginId, Path.GetFullPath(view.DiskRoot), view);
        return token;
    }

    private static string NewToken(string kind) => $"{kind}:{Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16))}";

    public void Revoke(string token) => _handles.TryRemove(token, out _);

    /// <summary>Handles are bound to the plugin they were issued to.</summary>
    public bool TryResolve(string pluginId, string token, out string root) => TryResolve(pluginId, token, out root, out _);

    public bool TryResolve(string pluginId, string token, out string root, out MergedView? view)
    {
        if (_handles.TryGetValue(token, out var h) && h.PluginId == pluginId)
        {
            root = h.Root;
            view = h.View;
            return true;
        }

        root = "";
        view = null;
        return false;
    }
}

/// <summary>
/// Disk folder overlaid with staged files (keys: case-folded relative paths with '/'), minus hidden paths
/// (deployed files that are about to be removed).
/// </summary>
public sealed record MergedView(string DiskRoot, IReadOnlyDictionary<string, string> Overlay, IReadOnlySet<string> Hidden);

/// <summary>
/// Executes plugin → host requests after checking the plugin's granted permissions (SECURITY_MODEL.md §2.2).
/// Plugins have no file system or network access of their own; everything goes through here.
/// </summary>
internal sealed class HostBroker
{
    private const int MaxReadBytes = 4 * 1024 * 1024;
    private const int MaxListEntries = 10_000;
    private const int MaxKvValueBytes = 64 * 1024;
    private const int MaxKvTotalBytes = 1024 * 1024;
    private const int MaxRequestsPerSecond = 200;

    private readonly string _pluginId;
    private readonly Func<IReadOnlySet<string>> _granted;
    private readonly HandleRegistry _handles;
    private readonly string _kvPath;
    private readonly PluginAuditLog _audit;
    private readonly object _kvGate = new();
    private long _windowStart = Environment.TickCount64;
    private int _windowCount;

    private readonly string _dataDir;
    private readonly IReadOnlyList<string> _netScope;
    private readonly ScopedHttp _http;

    public HostBroker(string pluginId, Func<IReadOnlySet<string>> granted, HandleRegistry handles, string dataDir, PluginAuditLog audit,
        PluginManifest manifest, ScopedHttp http)
    {
        _pluginId = pluginId;
        _granted = granted;
        _handles = handles;
        _dataDir = dataDir;
        _kvPath = Path.Combine(dataDir, "kv.json");
        _audit = audit;
        _http = http;
        _netScope = manifest.Permissions.Where(p => p.Name == Permissions.NetHttp).SelectMany(p => p.Scope ?? []).ToList();
    }

    public async Task<JsonNode?> HandleAsync(string method, JsonNode? parameters, CancellationToken cancellationToken)
    {
        RateLimit(method);
        if (method == Methods.HostNetFetch)
        {
            return await NetFetchAsync(Parse<NetFetchParams>(parameters), cancellationToken).ConfigureAwait(false);
        }

        return method switch
        {
            Methods.HostFsReadText => ReadText(Parse<FsReadTextParams>(parameters)),
            Methods.HostFsReadBytes => ReadBytes(Parse<FsReadBytesParams>(parameters)),
            Methods.HostFsReadBytesMany => ReadBytesMany(Parse<FsReadBytesManyParams>(parameters)),
            Methods.HostFsList => List(Parse<FsListParams>(parameters)),
            Methods.HostKvGet => KvGet(Parse<KvGetParams>(parameters)),
            Methods.HostKvSet => KvSet(Parse<KvSetParams>(parameters)),
            Methods.HostKvDelete => KvDelete(Parse<KvGetParams>(parameters)),
            _ => Deny(method, "unknown host method", RpcErrorCodes.MethodNotFound, ErrorCodes.NotSupported),
        };
    }

    private const long MaxSaveBytes = 256L * 1024 * 1024;
    private const int MaxTextBytes = 4 * 1024 * 1024;

    private async Task<JsonNode?> NetFetchAsync(NetFetchParams p, CancellationToken cancellationToken)
    {
        Require(Permissions.NetHttp, Methods.HostNetFetch);
        if (!Uri.TryCreate(p.Url, UriKind.Absolute, out var uri) || !ManifestValidator.HostInScope(uri, _netScope))
        {
            Deny(Methods.HostNetFetch, $"'{Truncate(p.Url)}' is not an https URL on an allowed host", RpcErrorCodes.ApplicationError, ErrorCodes.PermissionDenied);
        }

        await _netGate.WaitAsync(cancellationToken).ConfigureAwait(false); // be polite: ≤ 4 concurrent requests per plugin
        try
        {
            if (p.SaveTo is not null)
            {
                var rel = p.SaveTo.Replace('\\', '/');
                if (rel.Length == 0 || Path.IsPathRooted(rel) || rel.Split('/').Any(s => s is "" or "." or "..") || rel.Contains(':', StringComparison.Ordinal))
                {
                    Deny(Methods.HostNetFetch, "saveTo must be a plain relative path in the plugin's data folder", RpcErrorCodes.InvalidParams, ErrorCodes.InvalidHandle);
                }

                var target = Path.GetFullPath(Path.Combine(_dataDir, rel));
                var (bytes, sha) = await _http.DownloadAsync(p.Url, _netScope, target, Math.Clamp(p.MaxBytes, 1, MaxSaveBytes), null, cancellationToken).ConfigureAwait(false);
                _audit.Record(_pluginId, Methods.HostNetFetch, "allowed", $"{uri!.Host} → {rel} ({bytes:N0} bytes)");
                return JsonSerializer.SerializeToNode(new NetFetchResult(200, null, bytes, sha), JsonRpcConnection.JsonOptions);
            }

            var (status, text) = await _http.GetTextAsync(p.Url, _netScope, (int)Math.Clamp(p.MaxBytes, 1, MaxTextBytes), cancellationToken).ConfigureAwait(false);
            _audit.Record(_pluginId, Methods.HostNetFetch, "allowed", $"{uri!.Host} ({status})");
            return JsonSerializer.SerializeToNode(new NetFetchResult(status, text, null, null), JsonRpcConnection.JsonOptions);
        }
        catch (NetworkDeniedException ex)
        {
            return Deny(Methods.HostNetFetch, ex.Message, RpcErrorCodes.ApplicationError, ErrorCodes.PermissionDenied);
        }
        catch (HttpRequestException ex)
        {
            throw new RpcErrorException(RpcErrorCodes.ApplicationError, "Network error: " + ex.Message, "MIT-NET-ERROR");
        }
        finally
        {
            _netGate.Release();
        }
    }

    private readonly SemaphoreSlim _netGate = new(4, 4);

    private static string Truncate(string s) => s.Length <= 120 ? s : s[..120] + "…";

    private void RateLimit(string method)
    {
        lock (_kvGate)
        {
            var now = Environment.TickCount64;
            if (now - _windowStart >= 1000)
            {
                _windowStart = now;
                _windowCount = 0;
            }

            if (++_windowCount > MaxRequestsPerSecond)
            {
                Deny(method, "rate limit exceeded", RpcErrorCodes.ApplicationError, ErrorCodes.LimitExceeded);
            }
        }
    }

    private void Require(string permission, string method)
    {
        if (!_granted().Contains(permission))
        {
            Deny(method, $"permission '{permission}' not granted", RpcErrorCodes.ApplicationError, ErrorCodes.PermissionDenied);
        }
    }

    private JsonNode? Deny(string method, string reason, int code, string moditCode)
    {
        _audit.Record(_pluginId, method, "denied", reason);
        throw new RpcErrorException(code, $"Denied: {reason}.", moditCode);
    }

    private string ResolvePath(string method, string handle, string relative)
    {
        if (!_handles.TryResolve(_pluginId, handle, out var root))
        {
            Deny(method, "invalid or expired handle", RpcErrorCodes.InvalidParams, ErrorCodes.InvalidHandle);
        }

        var rel = relative.Replace('\\', '/');
        if (Path.IsPathRooted(rel) || rel.Split('/').Any(s => s is ".." or ".") || rel.Contains(':', StringComparison.Ordinal))
        {
            Deny(method, $"path '{relative}' is not a plain relative path", RpcErrorCodes.InvalidParams, ErrorCodes.InvalidHandle);
        }

        var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
        if (full != root && !full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
        {
            Deny(method, $"path '{relative}' escapes the handle", RpcErrorCodes.InvalidParams, ErrorCodes.InvalidHandle);
        }

        // Reparse points (symlinks/junctions) could point outside; extracted archives never contain them.
        var info = new FileInfo(full);
        if (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            Deny(method, "links are not followed", RpcErrorCodes.InvalidParams, ErrorCodes.InvalidHandle);
        }

        return full;
    }

    /// <summary>Archive/import handles need fs.archive.read; deploy-root views need fs.game.read.</summary>
    private void RequireFor(string handle, string method) =>
        Require(handle.StartsWith("view:", StringComparison.Ordinal) ? Permissions.GameRead : Permissions.ArchiveRead, method);

    /// <summary>Resolves a file for reading: through a merged view (overlay first, hidden paths excluded) or a plain folder handle.</summary>
    private string ResolveFile(string method, string handle, string relative)
    {
        var disk = ResolvePath(method, handle, relative); // validates handle and path for both kinds
        _handles.TryResolve(_pluginId, handle, out _, out var view);
        if (view is not null)
        {
            var key = relative.Replace('\\', '/').Trim('/').ToLowerInvariant();
            if (view.Overlay.TryGetValue(key, out var staged))
            {
                return staged;
            }

            if (view.Hidden.Contains(key))
            {
                throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"No file '{relative}'.", ErrorCodes.InvalidHandle);
            }
        }

        if (!File.Exists(disk))
        {
            throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"No file '{relative}'.", ErrorCodes.InvalidHandle);
        }

        return disk;
    }

    private JsonNode? ReadText(FsReadTextParams p)
    {
        RequireFor(p.Handle, Methods.HostFsReadText);
        var full = ResolveFile(Methods.HostFsReadText, p.Handle, p.Path);
        var max = Math.Clamp(p.MaxBytes, 1, MaxReadBytes);
        using var stream = File.OpenRead(full);
        var buffer = new byte[Math.Min(max, stream.Length)];
        stream.ReadExactly(buffer);
        _audit.Record(_pluginId, Methods.HostFsReadText, "allowed", p.Path);
        return JsonSerializer.SerializeToNode(new FsReadTextResult(Encoding.UTF8.GetString(buffer), stream.Length > max), JsonRpcConnection.JsonOptions);
    }

    private const int MaxReadBytesChunk = 1024 * 1024;

    private JsonNode? ReadBytes(FsReadBytesParams p)
    {
        RequireFor(p.Handle, Methods.HostFsReadBytes);
        var full = ResolveFile(Methods.HostFsReadBytes, p.Handle, p.Path);
        using var stream = File.OpenRead(full);
        var offset = Math.Clamp(p.Offset, 0, stream.Length);
        var length = (int)Math.Min(Math.Clamp(p.Length, 0, MaxReadBytesChunk), stream.Length - offset);
        var buffer = new byte[length];
        stream.Seek(offset, SeekOrigin.Begin);
        stream.ReadExactly(buffer);
        return JsonSerializer.SerializeToNode(new FsReadBytesResult(buffer, stream.Length), JsonRpcConnection.JsonOptions);
    }

    private JsonNode? ReadBytesMany(FsReadBytesManyParams p)
    {
        RequireFor(p.Handle, Methods.HostFsReadBytesMany);
        if (p.Paths.Count > 500)
        {
            Deny(Methods.HostFsReadBytesMany, "too many paths in one call", RpcErrorCodes.InvalidParams, ErrorCodes.LimitExceeded);
        }

        // ≤ 64 KiB per file and ≤ 8 MiB per response (base64 must fit the 16 MiB message limit).
        var length = Math.Clamp(p.Length, 0, Math.Min(64 * 1024, 8 * 1024 * 1024 / Math.Max(1, p.Paths.Count)));
        var results = new List<FsReadBytesResult?>(p.Paths.Count);
        foreach (var path in p.Paths)
        {
            try
            {
                var full = ResolveFile(Methods.HostFsReadBytesMany, p.Handle, path);
                using var stream = File.OpenRead(full);
                var offset = Math.Clamp(p.Offset, 0, stream.Length);
                var buffer = new byte[(int)Math.Min(length, stream.Length - offset)];
                stream.Seek(offset, SeekOrigin.Begin);
                stream.ReadExactly(buffer);
                results.Add(new FsReadBytesResult(buffer, stream.Length));
            }
            catch (RpcErrorException ex) when (ex.ModItCode == ErrorCodes.InvalidHandle && !ex.Message.StartsWith("Denied", StringComparison.Ordinal))
            {
                results.Add(null); // missing file: reported per entry, not as a failure of the batch
            }
        }

        return JsonSerializer.SerializeToNode(new FsReadBytesManyResult(results), JsonRpcConnection.JsonOptions);
    }

    private JsonNode? List(FsListParams p)
    {
        RequireFor(p.Handle, Methods.HostFsList);
        var full = ResolvePath(Methods.HostFsList, p.Handle, p.Path);
        _handles.TryResolve(_pluginId, p.Handle, out _, out var view);
        var entries = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(full))
        {
            var prefix = p.Path.Replace('\\', '/').Trim('/');
            foreach (var e in Directory.EnumerateFileSystemEntries(full).Take(MaxListEntries))
            {
                var name = Path.GetFileName(e);
                var key = (prefix.Length == 0 ? name : prefix + "/" + name).ToLowerInvariant();
                if (view is null || !view.Hidden.Contains(key))
                {
                    entries.Add(name);
                }
            }
        }

        if (view is not null)
        {
            // Immediate children of the folder that come from staged (to-be-deployed) files.
            var folder = p.Path.Replace('\\', '/').Trim('/').ToLowerInvariant();
            var folderPrefix = folder.Length == 0 ? "" : folder + "/";
            foreach (var key in view.Overlay.Keys.Where(k => k.StartsWith(folderPrefix, StringComparison.Ordinal)).Take(MaxListEntries))
            {
                var rest = key[folderPrefix.Length..];
                var slash = rest.IndexOf('/', StringComparison.Ordinal);
                entries.Add(slash < 0 ? Path.GetFileName(view.Overlay[key]) : rest[..slash]);
            }
        }
        else if (!Directory.Exists(full))
        {
            throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"No folder '{p.Path}'.", ErrorCodes.InvalidHandle);
        }

        return JsonSerializer.SerializeToNode(new FsListResult(entries.Take(MaxListEntries).ToList()), JsonRpcConnection.JsonOptions);
    }

    private Dictionary<string, string> LoadKv() =>
        File.Exists(_kvPath) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(_kvPath)) ?? [] : [];

    private JsonNode? KvGet(KvGetParams p)
    {
        Require(Permissions.Storage, Methods.HostKvGet);
        lock (_kvGate)
        {
            return LoadKv().TryGetValue(p.Key, out var v) ? JsonValue.Create(v) : null;
        }
    }

    private JsonNode? KvSet(KvSetParams p)
    {
        Require(Permissions.Storage, Methods.HostKvSet);
        if (p.Key.Length is 0 or > 128 || Encoding.UTF8.GetByteCount(p.Value) > MaxKvValueBytes)
        {
            Deny(Methods.HostKvSet, "key or value too large", RpcErrorCodes.InvalidParams, ErrorCodes.LimitExceeded);
        }

        lock (_kvGate)
        {
            var kv = LoadKv();
            kv[p.Key] = p.Value;
            var json = JsonSerializer.Serialize(kv);
            if (Encoding.UTF8.GetByteCount(json) > MaxKvTotalBytes)
            {
                Deny(Methods.HostKvSet, "storage quota exceeded", RpcErrorCodes.ApplicationError, ErrorCodes.LimitExceeded);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_kvPath)!);
            File.WriteAllText(_kvPath, json);
        }

        return null;
    }

    private JsonNode? KvDelete(KvGetParams p)
    {
        Require(Permissions.Storage, Methods.HostKvDelete);
        lock (_kvGate)
        {
            var kv = LoadKv();
            if (kv.Remove(p.Key))
            {
                File.WriteAllText(_kvPath, JsonSerializer.Serialize(kv));
            }
        }

        return null;
    }

    /// <summary>Strictly reads a plugin request: malformed or null-laden parameters are an invalid request, not a host crash.</summary>
    private static T Parse<T>(JsonNode? node) where T : class
    {
        try
        {
            return ProtocolJson.Read<T>(node);
        }
        catch (JsonException ex)
        {
            throw new RpcErrorException(RpcErrorCodes.InvalidParams, "Invalid parameters: " + ex.Message);
        }
    }
}
