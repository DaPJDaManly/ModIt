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
    private readonly Func<string, string?> _secret;
    private readonly PluginManifest _manifest;

    public HostBroker(string pluginId, Func<IReadOnlySet<string>> granted, HandleRegistry handles, string dataDir, PluginAuditLog audit,
        PluginManifest manifest, ScopedHttp http, Func<string, string?>? secret = null)
    {
        _pluginId = pluginId;
        _secret = secret ?? (_ => null);
        _manifest = manifest;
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
            Methods.HostFsReadArchiveText => ReadArchiveText(Parse<FsReadArchiveTextParams>(parameters)),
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

        // Credentials: only a declared secret, only with net.auth granted; the plugin names it, the host supplies it.
        HttpCredential? bearer = null;
        if (p.Auth is { } authKey)
        {
            Require(Permissions.NetAuth, Methods.HostNetFetch);
            if (_secret(authKey) is { } value)
            {
                // Sent as a bearer token, or in the header the manifest names for this secret (never one the plugin picks now).
                var settingKey = authKey.Split(':', 2)[0];
                bearer = new HttpCredential(value, _manifest.Settings.FirstOrDefault(s => s.Secret && s.Key == settingKey)?.Header);
            }
            else if (!p.AuthOptional)
            {
                Deny(Methods.HostNetFetch, $"no credential '{authKey}' is saved for this plugin (add it on the Plugins page)", RpcErrorCodes.ApplicationError, ErrorCodes.PermissionDenied);
            }
        }

        var method = p.Method.ToUpperInvariant() switch
        {
            "GET" => HttpMethod.Get,
            "POST" => HttpMethod.Post,
            "PATCH" => HttpMethod.Patch,
            "DELETE" => HttpMethod.Delete,
            _ => null,
        };
        if (method is null)
        {
            return Deny(Methods.HostNetFetch, $"HTTP method '{Truncate(p.Method)}' is not allowed", RpcErrorCodes.InvalidParams, ErrorCodes.NotSupported);
        }

        var headers = CheckHeaders(p.Headers);
        var authNote = bearer is null ? "" : " with saved credential";

        await _netGate.WaitAsync(cancellationToken).ConfigureAwait(false); // be polite: ≤ 4 concurrent requests per plugin
        try
        {
            if (method != HttpMethod.Get || p.Body is not null || p.BodyHandle is not null)
            {
                using var content = OpenBody(p);
                var sent = await _http.SendForTextAsync(method, uri!, _netScope, headers, content, bearer,
                    (int)Math.Clamp(p.MaxBytes, 1, MaxTextBytes), cancellationToken).ConfigureAwait(false);
                _audit.Record(_pluginId, Methods.HostNetFetch, "allowed",
                    $"{method} {uri!.Host}{authNote}{(content?.Headers.ContentLength is long n ? $", sent {n:N0} bytes" : "")} ({sent.Status})");
                return JsonSerializer.SerializeToNode(new NetFetchResult(sent.Status, sent.Text, null, null) { Headers = sent.Limits.Count > 0 ? sent.Limits : null }, JsonRpcConnection.JsonOptions);
            }

            if (p.SaveTo is not null)
            {
                var rel = p.SaveTo.Replace('\\', '/');
                if (rel.Length == 0 || Path.IsPathRooted(rel) || rel.Split('/').Any(s => s is "" or "." or "..") || rel.Contains(':', StringComparison.Ordinal))
                {
                    Deny(Methods.HostNetFetch, "saveTo must be a plain relative path in the plugin's data folder", RpcErrorCodes.InvalidParams, ErrorCodes.InvalidHandle);
                }

                var target = Path.GetFullPath(Path.Combine(_dataDir, rel));
                var (bytes, sha) = await _http.DownloadAsync(p.Url, _netScope, target, Math.Clamp(p.MaxBytes, 1, MaxSaveBytes), null, cancellationToken, bearer).ConfigureAwait(false);
                _audit.Record(_pluginId, Methods.HostNetFetch, "allowed", $"{uri!.Host}{authNote} → {rel} ({bytes:N0} bytes)");
                return JsonSerializer.SerializeToNode(new NetFetchResult(200, null, bytes, sha), JsonRpcConnection.JsonOptions);
            }

            var got = await _http.SendForTextAsync(HttpMethod.Get, uri!, _netScope, headers, null, bearer, (int)Math.Clamp(p.MaxBytes, 1, MaxTextBytes), cancellationToken).ConfigureAwait(false);
            _audit.Record(_pluginId, Methods.HostNetFetch, "allowed", $"{uri!.Host}{authNote} ({got.Status})");
            return JsonSerializer.SerializeToNode(new NetFetchResult(got.Status, got.Text, null, null) { Headers = got.Limits.Count > 0 ? got.Limits : null }, JsonRpcConnection.JsonOptions);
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

    private const int MaxBodyTextBytes = 1024 * 1024;
    private const long MaxUploadBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>Plugins may set Accept, Content-Type and X-* headers. Credentials and cookies only ever come from the host.</summary>
    private Dictionary<string, string>? CheckHeaders(IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null || headers.Count == 0)
        {
            return null;
        }

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in headers.Take(16))
        {
            var allowed = name.Equals("Accept", StringComparison.OrdinalIgnoreCase) || name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) ||
                          (name.StartsWith("X-", StringComparison.OrdinalIgnoreCase) && !name.Contains("auth", StringComparison.OrdinalIgnoreCase) &&
                           !name.Contains("token", StringComparison.OrdinalIgnoreCase) && !name.Contains("key", StringComparison.OrdinalIgnoreCase));
            if (!allowed || name.Length > 64 || value.Length > 256 || value.Any(char.IsControl))
            {
                Deny(Methods.HostNetFetch, $"header '{Truncate(name)}' is not allowed", RpcErrorCodes.InvalidParams, ErrorCodes.PermissionDenied);
            }

            result[name] = value;
        }

        return result;
    }

    /// <summary>A text body, or a file from a host-issued handle (e.g. the mod being published), streamed.</summary>
    private HttpContent? OpenBody(NetFetchParams p)
    {
        if (p.Body is not null && p.BodyHandle is not null)
        {
            Deny(Methods.HostNetFetch, "use either a text body or a file body, not both", RpcErrorCodes.InvalidParams, ErrorCodes.NotSupported);
        }

        if (p.Body is not null)
        {
            var bytes = Encoding.UTF8.GetBytes(p.Body);
            if (bytes.Length > MaxBodyTextBytes)
            {
                Deny(Methods.HostNetFetch, "text body is larger than 1 MiB", RpcErrorCodes.InvalidParams, ErrorCodes.LimitExceeded);
            }

            var text = new ByteArrayContent(bytes);
            text.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
            return text;
        }

        if (p.BodyHandle is null)
        {
            return null;
        }

        RequireFor(p.BodyHandle, Methods.HostNetFetch);
        var full = ResolveFile(Methods.HostNetFetch, p.BodyHandle, p.BodyPath ?? "");
        var stream = File.OpenRead(full);
        if (stream.Length > MaxUploadBytes)
        {
            stream.Dispose();
            Deny(Methods.HostNetFetch, "file is larger than 2 GiB", RpcErrorCodes.InvalidParams, ErrorCodes.LimitExceeded);
        }

        var file = new StreamContent(stream);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        file.Headers.ContentLength = stream.Length;
        return file;
    }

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
                return File.Exists(staged) ? staged
                    : throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"No file '{relative}'.", ErrorCodes.InvalidHandle); // removed outside ModIt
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                results.Add(null); // can't be read now (e.g. an antivirus just blocked it)
            }
        }

        return JsonSerializer.SerializeToNode(new FsReadBytesManyResult(results), JsonRpcConnection.JsonOptions);
    }

    /// <summary>
    /// Reads named small text entries inside many zip archives (e.g. mod metadata inside each .jar) and lists entry names
    /// under a few prefixes. Archives are opened read-only; entries over the size limit are skipped, never decompressed.
    /// </summary>
    private JsonNode? ReadArchiveText(FsReadArchiveTextParams p)
    {
        RequireFor(p.Handle, Methods.HostFsReadArchiveText);
        if (p.Archives.Count > 500 || p.Entries.Count > 8 || p.ListPrefixes.Count > 4 || p.NestedPrefixes.Count > 4)
        {
            Deny(Methods.HostFsReadArchiveText, "too many archives, entries or prefixes in one call", RpcErrorCodes.InvalidParams, ErrorCodes.LimitExceeded);
        }

        var max = Math.Clamp(p.MaxBytes, 1, 256 * 1024);
        var budget = 8L * 1024 * 1024; // whole response, so it fits the message limit
        var results = new List<ArchiveTextDto?>(p.Archives.Count);
        foreach (var archive in p.Archives)
        {
            try
            {
                var full = ResolveFile(Methods.HostFsReadArchiveText, p.Handle, archive);
                using var zip = System.IO.Compression.ZipFile.OpenRead(full);
                var entries = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var name in p.Entries)
                {
                    var entry = zip.GetEntry(name);
                    if (entry is null || entry.Length > max || entry.Length > budget)
                    {
                        continue;
                    }

                    using var stream = entry.Open();
                    var buffer = new byte[entry.Length];
                    stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                    budget -= buffer.Length;
                    entries[name] = Encoding.UTF8.GetString(buffer);
                }

                var listed = p.ListPrefixes.Count == 0
                    ? []
                    : zip.Entries.Select(e => e.FullName).Where(n => p.ListPrefixes.Any(prefix => n.StartsWith(prefix, StringComparison.Ordinal))).Take(200).ToList();
                budget -= listed.Sum(n => (long)n.Length);
                var nested = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
                var nestedListed = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
                if (p.NestedPrefixes.Count > 0)
                {
                    foreach (var inner in zip.Entries.Where(e => p.NestedPrefixes.Any(prefix => e.FullName.StartsWith(prefix, StringComparison.Ordinal))
                                 && (e.FullName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || e.FullName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))).Take(64))
                    {
                        if (budget <= 0 || inner.Length > 32L * 1024 * 1024)
                        {
                            continue;
                        }

                        // A bundled archive is read into memory (zip needs to seek) and only the named entries are taken.
                        using var copy = new MemoryStream();
                        using (var s = inner.Open())
                        {
                            s.CopyTo(copy);
                        }

                        try
                        {
                            copy.Position = 0;
                            using var innerZip = new System.IO.Compression.ZipArchive(copy, System.IO.Compression.ZipArchiveMode.Read);
                            var found = new Dictionary<string, string>(StringComparer.Ordinal);
                            foreach (var name in p.Entries)
                            {
                                if (innerZip.GetEntry(name) is { } entry && entry.Length <= max && entry.Length <= budget)
                                {
                                    using var es = entry.Open();
                                    var buffer = new byte[entry.Length];
                                    es.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                                    budget -= buffer.Length;
                                    found[name] = Encoding.UTF8.GetString(buffer);
                                }
                            }

                            if (found.Count > 0)
                            {
                                nested[inner.FullName] = found;
                            }

                            var deeper = innerZip.Entries.Select(e => e.FullName).Where(n => p.NestedPrefixes.Any(prefix => n.StartsWith(prefix, StringComparison.Ordinal))).Take(200).ToList();
                            if (deeper.Count > 0)
                            {
                                nestedListed[inner.FullName] = deeper;
                                budget -= deeper.Sum(n => (long)n.Length);
                            }
                        }
                        catch (InvalidDataException)
                        {
                            // not a readable zip inside
                        }
                    }
                }

                results.Add(new ArchiveTextDto(entries, listed) { Nested = nested, NestedListed = nestedListed });
            }
            catch (RpcErrorException ex) when (ex.ModItCode == ErrorCodes.InvalidHandle && !ex.Message.StartsWith("Denied", StringComparison.Ordinal))
            {
                results.Add(null); // missing file
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                results.Add(null); // not a readable zip
            }
        }

        _audit.Record(_pluginId, Methods.HostFsReadArchiveText, "allowed", $"{p.Archives.Count} archive(s)");
        return JsonSerializer.SerializeToNode(new FsReadArchiveTextResult(results), JsonRpcConnection.JsonOptions);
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
