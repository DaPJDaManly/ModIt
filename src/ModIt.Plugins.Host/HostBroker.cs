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
    private readonly ConcurrentDictionary<string, (string PluginId, string Root)> _handles = new();

    public string Register(string pluginId, string root, string kind = "archive")
    {
        var token = $"{kind}:{Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16))}";
        _handles[token] = (pluginId, Path.GetFullPath(root));
        return token;
    }

    public void Revoke(string token) => _handles.TryRemove(token, out _);

    /// <summary>Handles are bound to the plugin they were issued to.</summary>
    public bool TryResolve(string pluginId, string token, out string root)
    {
        if (_handles.TryGetValue(token, out var h) && h.PluginId == pluginId)
        {
            root = h.Root;
            return true;
        }

        root = "";
        return false;
    }
}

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

    public HostBroker(string pluginId, Func<IReadOnlySet<string>> granted, HandleRegistry handles, string dataDir, PluginAuditLog audit)
    {
        _pluginId = pluginId;
        _granted = granted;
        _handles = handles;
        _kvPath = Path.Combine(dataDir, "kv.json");
        _audit = audit;
    }

    public Task<JsonNode?> HandleAsync(string method, JsonNode? parameters, CancellationToken cancellationToken)
    {
        RateLimit(method);
        return Task.FromResult(method switch
        {
            Methods.HostFsReadText => ReadText(Parse<FsReadTextParams>(parameters)),
            Methods.HostFsList => List(Parse<FsListParams>(parameters)),
            Methods.HostKvGet => KvGet(Parse<KvGetParams>(parameters)),
            Methods.HostKvSet => KvSet(Parse<KvSetParams>(parameters)),
            Methods.HostKvDelete => KvDelete(Parse<KvGetParams>(parameters)),
            _ => Deny(method, "unknown host method", RpcErrorCodes.MethodNotFound, ErrorCodes.NotSupported),
        });
    }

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

    private JsonNode? ReadText(FsReadTextParams p)
    {
        Require(Permissions.ArchiveRead, Methods.HostFsReadText);
        var full = ResolvePath(Methods.HostFsReadText, p.Handle, p.Path);
        if (!File.Exists(full))
        {
            throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"No file '{p.Path}'.", ErrorCodes.InvalidHandle);
        }

        var max = Math.Clamp(p.MaxBytes, 1, MaxReadBytes);
        using var stream = File.OpenRead(full);
        var buffer = new byte[Math.Min(max, stream.Length)];
        stream.ReadExactly(buffer);
        _audit.Record(_pluginId, Methods.HostFsReadText, "allowed", p.Path);
        return JsonSerializer.SerializeToNode(new FsReadTextResult(Encoding.UTF8.GetString(buffer), stream.Length > max), JsonRpcConnection.JsonOptions);
    }

    private JsonNode? List(FsListParams p)
    {
        Require(Permissions.ArchiveRead, Methods.HostFsList);
        var full = ResolvePath(Methods.HostFsList, p.Handle, p.Path);
        if (!Directory.Exists(full))
        {
            throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"No folder '{p.Path}'.", ErrorCodes.InvalidHandle);
        }

        var entries = Directory.EnumerateFileSystemEntries(full).Take(MaxListEntries)
            .Select(e => Path.GetRelativePath(full, e).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();
        return JsonSerializer.SerializeToNode(new FsListResult(entries), JsonRpcConnection.JsonOptions);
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

    private static T Parse<T>(JsonNode? node) =>
        node.Deserialize<T>(JsonRpcConnection.JsonOptions) ?? throw new RpcErrorException(RpcErrorCodes.InvalidParams, "Missing parameters.");
}
