using ModIt.Plugins.Protocol;

namespace ModIt.Plugins.Sdk.Testing;

/// <summary>
/// In-memory host for unit-testing plugins without ModIt. Enforces the same rules as the real host for the
/// APIs it implements: handles must be known, paths can't escape, and denied permissions fail.
/// </summary>
public sealed class FakeHost : IHostApi
{
    public Dictionary<string, Dictionary<string, string>> Handles { get; } = [];

    public Dictionary<string, string> Kv { get; } = [];

    public HashSet<string> Granted { get; } = [Permissions.ArchiveRead, Permissions.Storage];

    public List<(string Level, string Message)> Logs { get; } = [];

    public Task LogAsync(string level, string message, CancellationToken cancellationToken = default)
    {
        Logs.Add((level, message));
        return Task.CompletedTask;
    }

    public Task<FsReadTextResult> ReadTextAsync(string handle, string path, int maxBytes = 1024 * 1024, CancellationToken cancellationToken = default)
    {
        Require(Permissions.ArchiveRead);
        var files = Resolve(handle);
        if (!files.TryGetValue(path.Replace('\\', '/'), out var text))
        {
            throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"No file '{path}' in {handle}.", ErrorCodes.InvalidHandle);
        }

        return Task.FromResult(new FsReadTextResult(text.Length > maxBytes ? text[..maxBytes] : text, text.Length > maxBytes));
    }

    public Task<FsReadBytesResult> ReadBytesAsync(string handle, string path, long offset, int length, CancellationToken cancellationToken = default)
    {
        Require(Permissions.ArchiveRead);
        var files = Resolve(handle);
        if (!files.TryGetValue(path.Replace('\\', '/'), out var text))
        {
            throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"No file '{path}' in {handle}.", ErrorCodes.InvalidHandle);
        }

        var bytes = System.Text.Encoding.Latin1.GetBytes(text);
        var start = (int)Math.Clamp(offset, 0, bytes.Length);
        return Task.FromResult(new FsReadBytesResult(bytes[start..Math.Min(bytes.Length, start + length)], bytes.Length));
    }

    public async Task<IReadOnlyList<FsReadBytesResult?>> ReadBytesManyAsync(string handle, IReadOnlyList<string> paths, long offset, int length, CancellationToken cancellationToken = default)
    {
        var results = new List<FsReadBytesResult?>();
        foreach (var path in paths)
        {
            try
            {
                results.Add(await ReadBytesAsync(handle, path, offset, length, cancellationToken));
            }
            catch (RpcErrorException ex) when (ex.ModItCode == ErrorCodes.InvalidHandle)
            {
                results.Add(null);
            }
        }

        return results;
    }

    public Task<IReadOnlyList<string>> ListAsync(string handle, string path = "", CancellationToken cancellationToken = default)
    {
        Require(Permissions.ArchiveRead);
        var prefix = path.Length == 0 ? "" : path.TrimEnd('/') + "/";
        IReadOnlyList<string> entries = Resolve(handle).Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).Order().ToList();
        return Task.FromResult(entries);
    }

    public Task<string?> KvGetAsync(string key, CancellationToken cancellationToken = default)
    {
        Require(Permissions.Storage);
        return Task.FromResult(Kv.TryGetValue(key, out var v) ? v : null);
    }

    public Task KvSetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        Require(Permissions.Storage);
        Kv[key] = value;
        return Task.CompletedTask;
    }

    public Task KvDeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        Require(Permissions.Storage);
        Kv.Remove(key);
        return Task.CompletedTask;
    }

    /// <summary>Canned responses by URL: text bodies, or bytes written to SaveTo under <see cref="DataDirectory"/>.</summary>
    public Dictionary<string, byte[]> Web { get; } = [];

    public HashSet<string> AllowedHosts { get; } = [];

    public string DataDirectory { get; set; } = Path.GetTempPath();

    public async Task<NetFetchResult> NetFetchAsync(string url, string? saveTo = null, long maxBytes = 64L * 1024 * 1024, CancellationToken cancellationToken = default)
    {
        Require(Permissions.NetHttp);
        if (!ManifestValidator.HostInScope(new Uri(url), AllowedHosts))
        {
            throw new RpcErrorException(RpcErrorCodes.ApplicationError, $"Host not allowed: {url}", ErrorCodes.PermissionDenied);
        }

        if (!Web.TryGetValue(url, out var body))
        {
            return new NetFetchResult(404, "", null, null);
        }

        if (saveTo is null)
        {
            return new NetFetchResult(200, System.Text.Encoding.UTF8.GetString(body), null, null);
        }

        var path = Path.Combine(DataDirectory, saveTo);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, body, cancellationToken);
        return new NetFetchResult(200, null, body.Length, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(body)));
    }

    /// <summary>Requests sent through SendAsync (the fake never has credentials; it records which were asked for).</summary>
    public List<NetFetchParams> Sent { get; } = [];

    public async Task<NetFetchResult> SendAsync(NetFetchParams request, CancellationToken cancellationToken = default)
    {
        Sent.Add(request);
        if (request.Auth is not null)
        {
            Require(Permissions.NetAuth);
        }

        return request.Method == "GET" && request.Body is null && request.BodyHandle is null
            ? await NetFetchAsync(request.Url, request.SaveTo, request.MaxBytes, cancellationToken)
            : new NetFetchResult(Web.TryGetValue(request.Method + " " + request.Url, out var body) ? 201 : 404,
                body is null ? "" : System.Text.Encoding.UTF8.GetString(body), null, null);
    }

    private Dictionary<string, string> Resolve(string handle) =>
        Handles.TryGetValue(handle, out var files) ? files : throw new RpcErrorException(RpcErrorCodes.InvalidParams, "Unknown handle.", ErrorCodes.InvalidHandle);

    private void Require(string permission)
    {
        if (!Granted.Contains(permission))
        {
            throw new RpcErrorException(RpcErrorCodes.ApplicationError, $"Permission '{permission}' not granted.", ErrorCodes.PermissionDenied);
        }
    }
}
