using System.Text.Json;

namespace ModIt.Plugins.Protocol;

/// <summary>
/// Plugin registry v0: a static index.json plus index.json.sig (signed by a registry root key pinned in the app).
/// It lists verified publishers and their keys, installable plugin packages (with SHA-256), and revocations.
/// </summary>
public sealed record RegistryIndex
{
    public int FormatVersion { get; init; } = 1;

    /// <summary>When the index was generated; the app refuses an index older than the last one it accepted (rollback).</summary>
    public required DateTimeOffset GeneratedAt { get; init; }

    /// <summary>After this the index is stale and refused; the last accepted index stays in use.</summary>
    public required DateTimeOffset Expires { get; init; }

    public IReadOnlyList<RegistryPublisher> Publishers { get; init; } = [];

    public IReadOnlyList<RegistryPlugin> Plugins { get; init; } = [];

    public RegistryRevocations Revoked { get; init; } = new();

    /// <summary>Parses strictly: malformed JSON, missing values and nulls are all reported as JsonException.</summary>
    public static RegistryIndex Parse(byte[] json)
    {
        var index = JsonSerializer.Deserialize<RegistryIndex>(json, RegistryJson.Options) ?? throw new JsonException("The registry index is empty.");
        ProtocolJson.EnsureNoNulls(index);
        return index;
    }

    public byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(this, RegistryJson.Options);
}

public sealed record RegistryPublisher(string Id, string Name, IReadOnlyList<string> Keys);

public sealed record RegistryPlugin(string Id, string Name, string Kind, string Version, string PublisherId, string Url, string Sha256, long Size, string? Description = null);

public sealed record RegistryRevocations
{
    /// <summary>Plugin versions that must not run ("*" = every version).</summary>
    public IReadOnlyList<RevokedPlugin> Plugins { get; init; } = [];

    /// <summary>Publisher key ids (see SigningKey.KeyId) whose packages must not run.</summary>
    public IReadOnlyList<string> PublisherKeys { get; init; } = [];
}

public sealed record RevokedPlugin(string Id, IReadOnlyList<string> Versions, string Reason);

internal static class RegistryJson
{
    public static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
}
