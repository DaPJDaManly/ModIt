using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModIt.Plugins.Protocol;
using ModIt.Plugins.Sdk;

namespace ModIt.Source.Thunderstore;

/// <summary>
/// Thunderstore via its public API (MOD_SOURCE_INTEGRATION_SPEC.md §5.1). The community package listing is a small
/// gzipped index of content-addressed, gzipped chunks; chunks are cached by hash and only refetched when they change.
/// All network access goes through the host, limited to thunderstore.io.
/// </summary>
public sealed partial class ThunderstoreSource : SourcePlugin
{
    public const string BaseUrl = "https://thunderstore.io";
    private static readonly TimeSpan IndexMaxAge = TimeSpan.FromMinutes(30);

    /// <summary>Which ModIt game types map to which Thunderstore communities.</summary>
    public static readonly IReadOnlyDictionary<string, string> Communities = new Dictionary<string, string>
    {
        ["modit.game.repo:repo"] = "repo",
    };

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private readonly Dictionary<string, (DateTimeOffset LoadedAt, PackageIndex Index)> _indexes = [];
    private readonly SemaphoreSlim _indexGate = new(1, 1);

    /// <summary>Overridable for tests (the real plugin uses its sandbox data folder).</summary>
    public string CacheRoot { get; init; } = Path.Combine(DataDirectory, "thunderstore");

    public override Task<SourceDescribeResult> DescribeAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new SourceDescribeResult(
            "Thunderstore",
            Communities.Select(c => new SourceGameDto(c.Key, c.Value)).ToList(),
            "https://thunderstore.io")
        {
            ProfileImport = new ProfileImportDto("r2modman / Thunderstore Mod Manager profile (mods.yml or exported .r2z)", ["mods.yml", "*.r2z", "*.zip"]),
        });

    public override async Task<SourceSearchResult> SearchAsync(SourceSearchParams request, CancellationToken cancellationToken)
    {
        var index = await GetIndexAsync(request.GameKey, cancellationToken, request.Fresh);
        var terms = request.Query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        IEnumerable<IndexedPackage> matches = index.Packages;
        if (terms.Length > 0)
        {
            matches = matches.Where(p => terms.All(t =>
                p.FullName.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                (p.Latest.Description?.Contains(t, StringComparison.OrdinalIgnoreCase) ?? false)));
        }

        var ranked = matches
            .OrderByDescending(p => terms.Length > 0 && p.Name.Equals(string.Join("", terms), StringComparison.OrdinalIgnoreCase))
            .ThenBy(p => p.Deprecated)
            .ThenByDescending(p => p.TotalDownloads)
            .Take(Math.Clamp(request.Limit, 1, 200))
            .Select(ToDto)
            .ToList();
        return new SourceSearchResult(ranked);
    }

    /// <summary>Installed packages by full name ("Owner-Name"), for the Mods tab's titles, summaries and icons.</summary>
    public override async Task<SourcePackagesResult> PackagesAsync(SourcePackagesParams request, CancellationToken cancellationToken)
    {
        var index = await GetIndexAsync(request.GameKey, cancellationToken, request.Fresh);
        var wanted = request.PackageIds.Where(i => i.Length is > 0 and <= 200).Take(200).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new SourcePackagesResult(index.Packages.Where(p => wanted.Contains(p.FullName)).Select(ToDto).ToList());
    }

    private static SourcePackageDto ToDto(IndexedPackage p) => new()
    {
        PackageId = p.FullName,
        Name = p.Name,
        Owner = p.Owner,
        Summary = p.Latest.Description,
        LatestVersion = p.Latest.VersionNumber,
        Downloads = p.TotalDownloads,
        Categories = p.Categories,
        Deprecated = p.Deprecated,
        Nsfw = p.Nsfw,
        WebsiteUrl = p.PackageUrl,
        IconUrl = p.Latest.Icon,
    };

    /// <summary>
    /// Every version of a package, newest first (as Thunderstore lists them), with its download link: for Version… and
    /// updating a mod in place.
    /// </summary>
    public override async Task<SourceVersionsResult> VersionsAsync(SourceVersionsParams request, CancellationToken cancellationToken)
    {
        var index = await GetIndexAsync(request.GameKey, cancellationToken);
        var package = index.Packages.FirstOrDefault(p => string.Equals(p.FullName, request.PackageId, StringComparison.OrdinalIgnoreCase));
        if (package is null)
        {
            return new SourceVersionsResult([]);
        }

        var versions = package.Versions.Take(100).ToList();
        return new SourceVersionsResult(versions.Select(v => v.VersionNumber).ToList())
        {
            Files = versions.Select(v => Uri.TryCreate(v.DownloadUrl, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps ? u.AbsoluteUri : null).ToList(),
        };
    }

    public override async Task<SourceReleaseDto> ResolveAsync(SourceResolveParams request, CancellationToken cancellationToken)
    {
        var (package, version) = await FindAsync(request.GameKey, request.PackageId, request.Version, cancellationToken);
        var deps = version.Dependencies.Select(ParseDependency).Where(d => d is not null).Select(d => d!).ToList();
        return new SourceReleaseDto(package.FullName, version.VersionNumber, deps, version.FileSize);
    }

    public override async Task<DownloadTicket> DownloadAsync(SourceDownloadParams request, CancellationToken cancellationToken)
    {
        var (package, version) = await FindAsync(request.GameKey, request.PackageId, request.Version, cancellationToken);
        if (!Uri.TryCreate(version.DownloadUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
        {
            throw new RpcErrorException(RpcErrorCodes.ApplicationError, $"Thunderstore listed no valid download for {package.FullName} {version.VersionNumber}.");
        }

        return new DownloadTicket(url.AbsoluteUri, $"{package.FullName}-{version.VersionNumber}.zip", version.FileSize);
    }

    public override async Task<SourceReadProfileResult> ReadProfileAsync(SourceReadProfileParams request, CancellationToken cancellationToken)
    {
        var entries = await Host.ListAsync(request.Handle, "", cancellationToken);
        var file = entries.FirstOrDefault(e => e.Equals("export.r2x", StringComparison.OrdinalIgnoreCase))
                   ?? entries.FirstOrDefault(e => e.Equals("mods.yml", StringComparison.OrdinalIgnoreCase))
                   ?? throw new RpcErrorException(RpcErrorCodes.InvalidParams, "Not an r2modman / Thunderstore Mod Manager profile (no mods.yml or export.r2x).");
        var text = await Host.ReadTextAsync(request.Handle, file, 4 * 1024 * 1024, cancellationToken);
        return ForeignProfiles.Parse(text.Text, file.Equals("export.r2x", StringComparison.OrdinalIgnoreCase) ? "r2modman export" : "r2modman profile");
    }

    /// <summary>"Owner-Name-1.2.3" → (Owner-Name, 1.2.3). Names may contain '-'? Thunderstore names may not; owners may contain '_'.</summary>
    public static DependencyDto? ParseDependency(string dependency)
    {
        var match = DependencyPattern().Match(dependency);
        return match.Success ? new DependencyDto(match.Groups["id"].Value, match.Groups["version"].Value) : null;
    }

    [GeneratedRegex(@"^(?<id>[^-\s]+-[^-\s]+)-(?<version>\d+(\.\d+)*)$")]
    private static partial Regex DependencyPattern();

    private async Task<(IndexedPackage Package, TsVersion Version)> FindAsync(string gameKey, string packageId, string? version, CancellationToken cancellationToken)
    {
        var index = await GetIndexAsync(gameKey, cancellationToken);
        if (!index.ByName.TryGetValue(packageId, out var package))
        {
            throw new RpcErrorException(RpcErrorCodes.ApplicationError, $"'{packageId}' was not found on Thunderstore for this game.", "MIT-SOURCE-NOT-FOUND");
        }

        var v = version is null ? package.Latest : package.Versions.FirstOrDefault(x => x.VersionNumber == version)
            ?? throw new RpcErrorException(RpcErrorCodes.ApplicationError, $"{packageId} has no version {version} on Thunderstore.", "MIT-SOURCE-NOT-FOUND");
        return (package, v);
    }

    /// <summary>The community's package list, kept for a while; fresh (Refresh, Check for updates) reads it again.</summary>
    private async Task<PackageIndex> GetIndexAsync(string gameKey, CancellationToken cancellationToken, bool fresh = false)
    {
        if (!Communities.TryGetValue(gameKey, out var community))
        {
            throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"Thunderstore doesn't serve '{gameKey}'.", ErrorCodes.NotSupported);
        }

        await _indexGate.WaitAsync(cancellationToken);
        try
        {
            if (!fresh && _indexes.TryGetValue(community, out var cached) && DateTimeOffset.UtcNow - cached.LoadedAt < IndexMaxAge)
            {
                return cached.Index;
            }

            var index = await LoadIndexAsync(community, cancellationToken);
            _indexes[community] = (DateTimeOffset.UtcNow, index);
            return index;
        }
        finally
        {
            _indexGate.Release();
        }
    }

    private async Task<PackageIndex> LoadIndexAsync(string community, CancellationToken cancellationToken)
    {
        var dir = Path.Combine(CacheRoot, community);
        Directory.CreateDirectory(Path.Combine(dir, "chunks"));

        var indexRel = $"thunderstore/{community}/listing-index.gz";
        await Host.NetFetchAsync($"{BaseUrl}/c/{community}/api/v1/package-listing-index/", indexRel, 1024 * 1024, cancellationToken);
        var chunkUrls = await ReadGzipJsonAsync<List<string>>(Path.Combine(dir, "listing-index.gz"), cancellationToken) ?? [];

        var packages = new List<IndexedPackage>();
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunkUrl in chunkUrls)
        {
            var hash = ChunkHash(chunkUrl) ?? throw new RpcErrorException(RpcErrorCodes.ApplicationError, "Unexpected Thunderstore index format.");
            var file = Path.Combine(dir, "chunks", hash + ".gz");
            keep.Add(Path.GetFileName(file));
            if (!File.Exists(file))
            {
                var result = await Host.NetFetchAsync(chunkUrl, $"thunderstore/{community}/chunks/{hash}.gz", 64L * 1024 * 1024, cancellationToken);
                if (result.Sha256 is { } got && !string.Equals(got, hash, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(file);
                    throw new RpcErrorException(RpcErrorCodes.ApplicationError, "A Thunderstore index chunk failed its integrity check.");
                }
            }

            foreach (var p in await ReadGzipJsonAsync<List<TsPackage>>(file, cancellationToken) ?? [])
            {
                if (p.Versions is { Count: > 0 } && p.FullName is not null)
                {
                    packages.Add(new IndexedPackage(p));
                }
            }
        }

        foreach (var stale in Directory.GetFiles(Path.Combine(dir, "chunks")).Where(f => !keep.Contains(Path.GetFileName(f))))
        {
            File.Delete(stale);
        }

        await Host.LogAsync("info", $"Thunderstore index for '{community}': {packages.Count:N0} packages from {chunkUrls.Count} chunk(s).", cancellationToken);
        return new PackageIndex(packages);
    }

    /// <summary>Chunk URLs are content-addressed: .../sha256/&lt;64 hex&gt;.….blob</summary>
    public static string? ChunkHash(string url)
    {
        var match = ChunkPattern().Match(url);
        return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
    }

    [GeneratedRegex(@"/sha256/([0-9a-fA-F]{64})[^/]*$")]
    private static partial Regex ChunkPattern();

    private static async Task<T?> ReadGzipJsonAsync<T>(string path, CancellationToken cancellationToken)
    {
        await using var file = File.OpenRead(path);
        await using var gzip = new GZipStream(file, CompressionMode.Decompress);
        return await JsonSerializer.DeserializeAsync<T>(gzip, Json, cancellationToken);
    }
}

internal sealed record PackageIndex(IReadOnlyList<IndexedPackage> Packages)
{
    public Dictionary<string, IndexedPackage> ByName { get; } =
        Packages.GroupBy(p => p.FullName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
}

internal sealed class IndexedPackage(TsPackage p)
{
    public string FullName { get; } = p.FullName!;

    public string Name { get; } = p.Name ?? p.FullName!;

    public string Owner { get; } = p.Owner ?? "";

    public string? PackageUrl { get; } = p.PackageUrl;

    public IReadOnlyList<string> Categories { get; } = p.Categories ?? [];

    public bool Deprecated { get; } = p.IsDeprecated;

    public bool Nsfw { get; } = p.HasNsfwContent;

    /// <summary>Thunderstore lists versions newest first.</summary>
    public IReadOnlyList<TsVersion> Versions { get; } = p.Versions!;

    public TsVersion Latest => Versions[0];

    public long TotalDownloads { get; } = p.Versions!.Sum(v => v.Downloads);
}

internal sealed class TsPackage
{
    public string? Name { get; set; }

    public string? FullName { get; set; }

    public string? Owner { get; set; }

    public string? PackageUrl { get; set; }

    public bool IsDeprecated { get; set; }

    public bool HasNsfwContent { get; set; }

    public List<string>? Categories { get; set; }

    public List<TsVersion>? Versions { get; set; }
}

internal sealed class TsVersion
{
    public string VersionNumber { get; set; } = "0.0.0";

    public string? Description { get; set; }

    public List<string> Dependencies { get; set; } = [];

    public string? DownloadUrl { get; set; }

    public long Downloads { get; set; }

    public long? FileSize { get; set; }

    /// <summary>The package icon (Thunderstore's package list includes it on each version).</summary>
    public string? Icon { get; set; }
}
