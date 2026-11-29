using System.Security.Cryptography;
using System.Text.Json;
using ModIt.Core;
using ModIt.Plugins.Protocol;

namespace ModIt.Plugins.Host;

/// <summary>Where the registry lives and which root keys may sign its index. Without both, the registry is off.</summary>
public sealed record RegistryOptions(string? IndexUrl, IReadOnlyList<string> RootKeys)
{
    public static RegistryOptions None { get; } = new(null, []);

    public bool Configured => IndexUrl is not null && RootKeys.Count > 0;
}

public sealed record RegistryEntry(RegistryPlugin Plugin, string PublisherName, string? InstalledVersion)
{
    public bool UpdateAvailable => InstalledVersion is not null && LooseVersion.Compare(Plugin.Version, InstalledVersion) > 0;
}

internal static class RegistryFiles
{
    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
}

/// <summary>
/// Plugin registry v0 client (SECURITY_MODEL.md §6.2). The index must carry a valid signature by a pinned root key,
/// must not be expired, and must not be older than the last accepted one. Package downloads are checked against the
/// SHA-256 in the signed index and must be signed by the listed publisher. Revocations apply to every installed plugin
/// and stay in force while offline.
/// </summary>
public sealed class PluginRegistry(PluginManager manager, RegistryOptions options)
{
    private const long MaxIndexBytes = 4 * 1024 * 1024;

    public RegistryOptions Options { get; } = options;

    public RegistryIndex? Current { get; private set; }

    public string? LastError { get; private set; }

    private string CacheDir => Path.Combine(manager.Options.PluginsRoot, "registry");

    /// <summary>Uses the last accepted index from disk (verified again) so revocations and trust survive restarts.</summary>
    public async Task LoadCachedAsync()
    {
        if (!Options.Configured)
        {
            return;
        }

        var index = Path.Combine(CacheDir, "index.json");
        var sig = Path.Combine(CacheDir, "index.json.sig");
        if (File.Exists(index) && File.Exists(sig) && Accept(File.ReadAllBytes(index), File.ReadAllText(sig), previous: null, allowExpired: true) is { } cached)
        {
            Current = cached;
            await manager.ApplyRegistryAsync(cached.Revoked, TrustedPublishers(cached)).ConfigureAwait(false);
        }
    }

    /// <summary>Downloads and verifies the index. On any failure the previous index stays in use and LastError says why.</summary>
    public async Task<bool> RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (!Options.Configured)
        {
            LastError = "No plugin registry is configured in this build.";
            return false;
        }

        var url = Options.IndexUrl!;
        var scope = new[] { new Uri(url).Host };
        try
        {
            // The signature covers the exact bytes, so the index is downloaded as bytes, not text.
            Directory.CreateDirectory(CacheDir);
            var download = Path.Combine(CacheDir, $"download-{Guid.NewGuid():N}.json");
            byte[] bytes;
            try
            {
                await manager.Http.DownloadAsync(url, scope, download, MaxIndexBytes, null, cancellationToken).ConfigureAwait(false);
                bytes = await File.ReadAllBytesAsync(download, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                File.Delete(download);
            }

            var (sigStatus, sigText) = await manager.Http.GetTextAsync(url + ".sig", scope, 4096, cancellationToken).ConfigureAwait(false);
            if (sigStatus != 200 || sigText is null)
            {
                LastError = $"The registry signature request answered {sigStatus}.";
                return false;
            }

            var index = Accept(bytes, sigText, Current, allowExpired: false);
            if (index is null)
            {
                return false;
            }

            Directory.CreateDirectory(CacheDir);
            File.WriteAllBytes(Path.Combine(CacheDir, "index.json"), bytes);
            File.WriteAllText(Path.Combine(CacheDir, "index.json.sig"), sigText);
            Current = index;
            LastError = null;
            await manager.ApplyRegistryAsync(index.Revoked, TrustedPublishers(index)).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or NetworkDeniedException or TaskCanceledException)
        {
            LastError = "Couldn't reach the plugin registry: " + ex.Message;
            return false;
        }
    }

    private RegistryIndex? Accept(byte[] bytes, string signatureBase64, RegistryIndex? previous, bool allowExpired)
    {
        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(signatureBase64.Trim());
        }
        catch (FormatException)
        {
            LastError = "The registry index signature is malformed.";
            return null;
        }

        if (!Options.RootKeys.Any(k => Packaging.VerifySignature(k, bytes, signature)))
        {
            LastError = "The registry index isn't signed by a trusted key; it was ignored.";
            return null;
        }

        RegistryIndex index;
        try
        {
            index = RegistryIndex.Parse(bytes);
        }
        catch (JsonException)
        {
            LastError = "The registry index is malformed.";
            return null;
        }

        if (index.FormatVersion != 1)
        {
            LastError = $"The registry index uses an unsupported format ({index.FormatVersion}).";
            return null;
        }

        if (!allowExpired && index.Expires < DateTimeOffset.UtcNow)
        {
            LastError = "The registry index has expired; the last accepted one stays in use.";
            return null;
        }

        if (previous is not null && index.GeneratedAt < previous.GeneratedAt)
        {
            LastError = "The registry served an older index than the one already accepted (possible rollback); it was ignored.";
            return null;
        }

        return index;
    }

    private static Dictionary<string, string> TrustedPublishers(RegistryIndex index)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in index.Publishers)
        {
            foreach (var key in p.Keys)
            {
                try
                {
                    var id = Packaging.KeyId(key);
                    if (!index.Revoked.PublisherKeys.Contains(id, StringComparer.OrdinalIgnoreCase))
                    {
                        result[id] = p.Name;
                    }
                }
                catch (FormatException)
                {
                }
            }
        }

        return result;
    }

    /// <summary>Installable plugins, newest version of each, with what's installed now.</summary>
    public IReadOnlyList<RegistryEntry> Available()
    {
        if (Current is not { } index)
        {
            return [];
        }

        var installed = manager.List().ToDictionary(p => p.Id, p => p.Version);
        return index.Plugins
            .Where(p => !index.Revoked.Plugins.Any(r => r.Id == p.Id && (r.Versions.Contains("*") || r.Versions.Contains(p.Version))))
            .GroupBy(p => p.Id)
            .Select(g => g.OrderByDescending(p => p.Version, Comparer<string>.Create(LooseVersion.Compare)).First())
            .Select(p => new RegistryEntry(p, index.Publishers.FirstOrDefault(x => x.Id == p.PublisherId)?.Name ?? p.PublisherId, installed.GetValueOrDefault(p.Id)))
            .OrderBy(e => e.Plugin.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Downloads a listed plugin, checks it against the signed index, and installs it (disabled if new).</summary>
    public async Task<PackageInspection> InstallAsync(string pluginId, CancellationToken cancellationToken = default)
    {
        var entry = Available().FirstOrDefault(e => e.Plugin.Id == pluginId) ?? throw new ModItException($"'{pluginId}' isn't in the plugin registry.");
        var publisher = Current!.Publishers.FirstOrDefault(p => p.Id == entry.Plugin.PublisherId)
                        ?? throw new ModItException($"The registry lists no publisher '{entry.Plugin.PublisherId}'.");
        if (!Uri.TryCreate(entry.Plugin.Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
        {
            throw new ModItException("The registry lists no valid download for this plugin.");
        }

        var temp = Path.Combine(manager.Options.PluginsRoot, ".incoming", Guid.NewGuid().ToString("N") + Packaging.Extension);
        Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
        try
        {
            await manager.Http.DownloadAsync(url.AbsoluteUri, [url.Host], temp, Math.Min(entry.Plugin.Size + 1, Packaging.MaxTotalBytes), null, cancellationToken).ConfigureAwait(false);
            await using (var stream = File.OpenRead(temp))
            {
                var sha = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
                if (!string.Equals(sha, entry.Plugin.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ModItException("The downloaded plugin doesn't match the registry's SHA-256; it was discarded.");
                }
            }

            var keys = publisher.Keys.Select(k => Packaging.KeyId(k)).ToList();
            return manager.InstallPackage(temp, keys);
        }
        catch (NetworkDeniedException ex)
        {
            throw new ModItException("Download blocked: " + ex.Message);
        }
        catch (HttpRequestException ex)
        {
            throw new ModItException("Couldn't download the plugin: " + ex.Message);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
