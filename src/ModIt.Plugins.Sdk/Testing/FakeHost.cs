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
