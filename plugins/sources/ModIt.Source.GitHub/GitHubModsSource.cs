using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModIt.Plugins.Protocol;
using ModIt.Plugins.Sdk;

namespace ModIt.Source.GitHub;

/// <summary>
/// A group's own mods, kept as releases of one GitHub repository (the "repository" setting). Each release is one
/// version of one mod: its asset is the mod file, and a hidden marker in the release notes says which game and mod it
/// is. Browsing and downloading are anonymous; posting uses the token the user saved, which the host attaches to the
/// requests (this plugin never sees it). Works for every game ("*").
/// </summary>
public sealed partial class GitHubModsSource : SourcePlugin
{
    public const string Api = "https://api.github.com";
    private const string Marker = "<!-- modit:";
    private static readonly TimeSpan CacheAge = TimeSpan.FromMinutes(5);
    private static readonly Dictionary<string, string> JsonHeaders = new()
    {
        ["Accept"] = "application/vnd.github+json",
        ["X-GitHub-Api-Version"] = "2022-11-28",
    };

    private readonly Dictionary<string, (DateTimeOffset At, List<ModRelease> Releases)> _cache = new(StringComparer.OrdinalIgnoreCase);

    public override Task<SourceDescribeResult> DescribeAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new SourceDescribeResult("Group mods (GitHub)", [new SourceGameDto("*", null)], "https://docs.github.com/site-policy/github-terms/github-terms-of-service")
        {
            CanPublish = true,
            ContentTypes = ["mod", "resourcepack", "shader", "modlist"], // a file uploaded as one of these kinds shows on that browse tab; modlists on a game's Shared modlists
        });

    public override async Task<SourceSearchResult> SearchAsync(SourceSearchParams request, CancellationToken cancellationToken)
    {
        if (request.Fresh)
        {
            _cache.Clear(); // the user refreshed: read the repositories' releases again
        }

        var releases = await AllReleasesAsync(cancellationToken);
        var terms = request.Query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var content = request.Context?.GetValueOrDefault("contentType") is { Length: > 0 } c ? c : "mod";
        var packages = releases.Where(r => r.Meta.Game == request.GameKey && r.Meta.Content == content)
            .GroupBy(r => r.Meta.Id)
            .Select(g => (Latest: g.OrderByDescending(r => r.Meta.Version, Comparer<string>.Create(CompareVersions)).First(), All: g.ToList()))
            .Where(p => terms.All(t => p.Latest.Meta.Name.Contains(t, StringComparison.OrdinalIgnoreCase) || p.Latest.Meta.Id.Contains(t, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(p => p.Latest.PublishedAt)
            .Take(Math.Clamp(request.Limit, 1, 200))
            .Select(p => PackageOf(p.Latest, p.All))
            .ToList();
        return new SourceSearchResult(packages);
    }

    /// <summary>A mod as ModIt lists it: its newest version's name, notes and author, and the downloads of all its versions.</summary>
    private static SourcePackageDto PackageOf(ModRelease latest, IReadOnlyList<ModRelease> all) => new()
    {
        PackageId = latest.Meta.Id,
        Name = latest.Meta.Name,
        Owner = latest.Author,
        Summary = latest.Notes is { Length: > 0 } n ? FirstLine(n) : null,
        LatestVersion = latest.Meta.Version,
        Downloads = all.Sum(r => r.Asset.DownloadCount),
        WebsiteUrl = latest.HtmlUrl,
        Categories = [latest.Repo],
    };

    /// <summary>
    /// Installed mods' details by id, with their newest version: how the Mods page shows them and sees that a friend
    /// uploaded an update. Fresh reads the repositories again.
    /// </summary>
    public override async Task<SourcePackagesResult> PackagesAsync(SourcePackagesParams request, CancellationToken cancellationToken)
    {
        if (request.Fresh)
        {
            _cache.Clear();
        }

        var wanted = request.PackageIds.ToHashSet(StringComparer.Ordinal);
        var packages = (await AllReleasesAsync(cancellationToken))
            .Where(r => r.Meta.Game == request.GameKey && wanted.Contains(r.Meta.Id))
            .GroupBy(r => r.Meta.Id)
            .Select(g => PackageOf(g.OrderByDescending(r => r.Meta.Version, Comparer<string>.Create(CompareVersions)).First(), g.ToList()))
            .ToList();
        return new SourcePackagesResult(packages);
    }

    /// <summary>Every version of a mod in the repositories, newest first (for Version… and updating).</summary>
    public override async Task<SourceVersionsResult> VersionsAsync(SourceVersionsParams request, CancellationToken cancellationToken)
    {
        var versions = (await AllReleasesAsync(cancellationToken))
            .Where(r => r.Meta.Game == request.GameKey && r.Meta.Id == request.PackageId)
            .Select(r => r.Meta.Version)
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(v => v, Comparer<string>.Create(CompareVersions))
            .Take(100)
            .ToList();
        return new SourceVersionsResult(versions);
    }

    public override async Task<SourceReleaseDto> ResolveAsync(SourceResolveParams request, CancellationToken cancellationToken)
    {
        var r = await FindAsync(request.GameKey, request.PackageId, request.Version, cancellationToken);
        var deps = r.Meta.Requires.Select(d => new DependencyDto(d.Id, d.Version) { Source = d.Source }).ToList();
        return new SourceReleaseDto(r.Meta.Id, r.Meta.Version, deps, r.Asset.Size) { FileType = r.Meta.Type };
    }

    public override async Task<DownloadTicket> DownloadAsync(SourceDownloadParams request, CancellationToken cancellationToken)
    {
        var r = await FindAsync(request.GameKey, request.PackageId, request.Version, cancellationToken);
        return new DownloadTicket(r.Asset.Url, r.Asset.Name, r.Asset.Size)
        {
            Sha256 = r.Asset.Digest is { } d && d.StartsWith("sha256:", StringComparison.Ordinal) ? d[7..] : null,
        };
    }

    /// <summary>Creates a release "{mod}-v{version}" with the mod file attached. Fails cleanly (and tidies up) on errors.</summary>
    public override async Task<SourcePublishResult> PublishAsync(SourcePublishParams request, CancellationToken cancellationToken)
    {
        var repo = Target(request.Target);
        var id = Slug(request.Name);
        var version = request.Version.Trim();
        if (id.Length == 0 || !VersionPattern().IsMatch(version))
        {
            throw Fail("The mod needs a name and a version made of letters, digits, '.', '-', '_' or '+' (e.g. 1.0.0).");
        }

        var releases = await ReleasesAsync(repo, cancellationToken, refresh: true);
        if (releases.Any(r => r.Meta.Id == id && r.Meta.Version == version))
        {
            throw Fail($"{request.Name} {version} is already in {repo}. Use a new version number.");
        }

        var tag = $"{id}-v{version}";
        var requires = await ReadRequirementsAsync(request, cancellationToken);
        var meta = new JsonObject { ["v"] = 1, ["game"] = request.GameKey, ["id"] = id, ["name"] = request.Name.Trim(), ["version"] = version };
        if (request.FileType is { } fileType && TypePattern().IsMatch(fileType) && fileType != "mod")
        {
            meta["type"] = fileType;
        }

        if (requires.Count > 0)
        {
            meta["requires"] = new JsonArray([.. requires.Select(d => (JsonNode)new JsonObject { ["source"] = d.Source, ["id"] = d.Id, ["version"] = d.Version })]);
        }

        var requiresText = requires.Count == 0 ? "" : "\n\nRequires: " + string.Join(", ", requires.Select(d => $"{d.Id} {d.Version}"));
        var body = $"{(request.Notes ?? "").Trim()}{requiresText}\n\n{Marker}{meta.ToJsonString()} -->";
        var create = await Host.SendAsync(new NetFetchParams($"{Api}/repos/{repo}/releases")
        {
            Method = "POST",
            Headers = JsonHeaders,
            Body = new JsonObject { ["tag_name"] = tag, ["name"] = $"{request.Name.Trim()} {version}", ["body"] = body, ["draft"] = false }.ToJsonString(),
            Auth = TokenFor(repo),
        }, cancellationToken);
        if (create.Status != 201)
        {
            throw Fail(create.Status switch
            {
                401 => "GitHub rejected the token. Save a valid token on the Plugins page.",
                403 or 404 => $"The token can't create releases in {repo}. It needs 'Contents: Read and write' for that repository.",
                422 when create.Text?.Contains("empty", StringComparison.OrdinalIgnoreCase) == true => $"{repo} is empty. Add any file (e.g. a README) on GitHub first.",
                _ => $"GitHub answered {create.Status} when creating the release: {Snippet(create.Text)}",
            });
        }

        var created = JsonNode.Parse(create.Text!)!;
        var releaseId = created["id"]!.GetValue<long>();
        var upload = await Host.SendAsync(new NetFetchParams($"https://uploads.github.com/repos/{repo}/releases/{releaseId}/assets?name={Uri.EscapeDataString(request.FileName)}")
        {
            Method = "POST",
            Headers = new Dictionary<string, string> { ["Accept"] = "application/vnd.github+json", ["Content-Type"] = "application/octet-stream" },
            BodyHandle = request.FileHandle,
            BodyPath = request.FileName,
            Auth = TokenFor(repo),
        }, cancellationToken);
        if (upload.Status != 201)
        {
            // Don't leave an empty release (or its tag) behind.
            await Host.SendAsync(new NetFetchParams($"{Api}/repos/{repo}/releases/{releaseId}") { Method = "DELETE", Headers = JsonHeaders, Auth = TokenFor(repo) }, cancellationToken);
            await Host.SendAsync(new NetFetchParams($"{Api}/repos/{repo}/git/refs/tags/{Uri.EscapeDataString(tag)}") { Method = "DELETE", Headers = JsonHeaders, Auth = TokenFor(repo) }, cancellationToken);
            throw Fail($"Uploading the file failed (GitHub answered {upload.Status}); nothing was posted.");
        }

        _cache.Remove(repo);

        // Replacing (updating a mod or a shared modlist): the earlier versions are removed once the new one is up. Only lower
        // versions of the same kind of file for the same game: another file that shares the name isn't an earlier version.
        List<string> removed = [], notRemoved = [];
        if (request.Replaces is { Length: > 0 } replaced)
        {
            var type = meta["type"]?.GetValue<string>();
            foreach (var old in releases.Where(r => r.Meta.Id == replaced && r.Meta.Game == request.GameKey && (r.Meta.Type ?? "mod") == (type ?? "mod") &&
                                                    r.Id != 0 && r.Tag != tag && CompareVersions(r.Meta.Version, version) < 0))
            {
                (await RemoveAsync(repo, old, cancellationToken) ? removed : notRemoved).Add(old.Meta.Version);
            }
        }

        return new SourcePublishResult(id, version, created["html_url"]?.GetValue<string>()) { Removed = removed, NotRemoved = notRemoved };
    }

    /// <summary>Removes a release and its tag. False when GitHub didn't: what was just posted stays posted, so that isn't an error.</summary>
    private async Task<bool> RemoveAsync(string repo, ModRelease old, CancellationToken cancellationToken)
    {
        try
        {
            var release = await Host.SendAsync(new NetFetchParams($"{Api}/repos/{repo}/releases/{old.Id}") { Method = "DELETE", Headers = JsonHeaders, Auth = TokenFor(repo) }, cancellationToken);
            if (release.Status is not (204 or 404))
            {
                return false;
            }

            if (TagPattern().IsMatch(old.Tag))
            {
                await Host.SendAsync(new NetFetchParams($"{Api}/repos/{repo}/git/refs/tags/{Uri.EscapeDataString(old.Tag)}") { Method = "DELETE", Headers = JsonHeaders, Auth = TokenFor(repo) }, cancellationToken);
            }

            return true;
        }
        catch (RpcErrorException ex)
        {
            await Host.LogAsync("warning", $"{repo}: couldn't remove {old.Tag}: {ex.Message}", cancellationToken);
            return false;
        }
    }

    private const string ThunderstoreSource = "modit.source.thunderstore";
    private const long MaxManifestScanBytes = 64L * 1024 * 1024;

    /// <summary>
    /// A Thunderstore-style package lists what it needs in manifest.json ("Owner-Name-1.2.3"). Those come from
    /// Thunderstore when a friend installs, so the group's release only has to hold the mod itself.
    /// </summary>
    private async Task<List<ModRequirement>> ReadRequirementsAsync(SourcePublishParams request, CancellationToken cancellationToken)
    {
        if (!request.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        using var buffer = new MemoryStream();
        long offset = 0;
        while (true)
        {
            var chunk = await Host.ReadBytesAsync(request.FileHandle, request.FileName, offset, 1024 * 1024, cancellationToken);
            if (chunk.FileLength > MaxManifestScanBytes)
            {
                return []; // very large archives: skip auto-detection rather than read it all
            }

            buffer.Write(chunk.Data);
            offset += chunk.Data.Length;
            if (chunk.Data.Length == 0 || offset >= chunk.FileLength)
            {
                break;
            }
        }

        return ParseRequirements(buffer.ToArray());
    }

    public static List<ModRequirement> ParseRequirements(byte[] zipBytes)
    {
        try
        {
            using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(zipBytes), System.IO.Compression.ZipArchiveMode.Read);
            var entry = zip.Entries.Where(e => e.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase) && e.FullName.Count(c => c == '/') <= 1)
                .OrderBy(e => e.FullName.Length).FirstOrDefault();
            if (entry is null || entry.Length > 256 * 1024)
            {
                return [];
            }

            using var reader = new StreamReader(entry.Open());
            if (JsonNode.Parse(reader.ReadToEnd(), documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) is not JsonObject manifest ||
                manifest["dependencies"] is not JsonArray deps)
            {
                return [];
            }

            return deps.Select(d => d?.GetValueKind() == JsonValueKind.String ? DependencyPattern().Match(d.GetValue<string>()) : null)
                .Where(m => m is { Success: true })
                .Select(m => new ModRequirement(ThunderstoreSource, m!.Groups["id"].Value, m.Groups["version"].Value))
                .Take(50)
                .ToList();
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or InvalidOperationException)
        {
            return [];
        }
    }

    [GeneratedRegex(@"^(?<id>[A-Za-z0-9_]+-[A-Za-z0-9_]+)-(?<version>\d+(\.\d+)*)$")]
    private static partial Regex DependencyPattern();

    /// <summary>The configured repositories ("repositories", one per line), plus the older single "repository" setting.</summary>
    public IReadOnlyList<string> Repositories()
    {
        var raw = (Settings.GetValueOrDefault("repositories") ?? "") + "\n" + (Settings.GetValueOrDefault("repository") ?? "");
        return raw.Split(['\n', '\r', ',', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(NormalizeRepository)
            .Where(r => r is not null)
            .Select(r => r!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>"owner/name", or a github.com URL to it, as "owner/name"; null when it isn't one.</summary>
    public static string? NormalizeRepository(string text)
    {
        var repo = text.Trim().Trim('/');
        foreach (var prefix in new[] { "https://github.com/", "http://github.com/", "github.com/" })
        {
            if (repo.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                repo = repo[prefix.Length..];
            }
        }

        if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            repo = repo[..^4];
        }

        var parts = repo.Split('/');
        return parts.Length >= 2 && RepoPattern().IsMatch($"{parts[0]}/{parts[1]}") ? $"{parts[0]}/{parts[1]}" : null;
    }

    private string Target(string? requested)
    {
        var repos = Repositories();
        if (repos.Count == 0)
        {
            throw Fail("Add a repository on the Repositories page first.");
        }

        if (requested is null)
        {
            return repos.Count == 1 ? repos[0] : throw Fail("Choose which repository to upload to.");
        }

        var wanted = NormalizeRepository(requested);
        return repos.FirstOrDefault(r => string.Equals(r, wanted, StringComparison.OrdinalIgnoreCase))
               ?? throw Fail($"'{requested}' isn't one of your repositories. Add it on the Repositories page first.");
    }

    /// <summary>The repository's own token if one is saved, otherwise the general one (the host decides; this only names it).</summary>
    private static string TokenFor(string repo) => $"token:{repo.ToLowerInvariant()}";

    private async Task<ModRelease> FindAsync(string gameKey, string id, string? version, CancellationToken cancellationToken)
    {
        var all = (await AllReleasesAsync(cancellationToken)).Where(r => r.Meta.Game == gameKey && r.Meta.Id == id).ToList();
        var match = version is null
            ? all.OrderByDescending(r => r.Meta.Version, Comparer<string>.Create(CompareVersions)).FirstOrDefault()
            : all.FirstOrDefault(r => r.Meta.Version == version);
        return match ?? throw new RpcErrorException(RpcErrorCodes.ApplicationError,
            version is null ? $"'{id}' isn't in your repositories for this game." : $"'{id}' has no version {version} in your repositories.", "MIT-SOURCE-NOT-FOUND");
    }

    /// <summary>Mods from every repository. One unreachable repository doesn't hide the others.</summary>
    private async Task<List<ModRelease>> AllReleasesAsync(CancellationToken cancellationToken)
    {
        var repos = Repositories();
        if (repos.Count == 0)
        {
            throw Fail("No repositories yet. Add one on the Repositories page (yours, or one a friend shared).");
        }

        var result = new List<ModRelease>();
        RpcErrorException? firstError = null;
        foreach (var repo in repos)
        {
            try
            {
                result.AddRange(await ReleasesAsync(repo, cancellationToken));
            }
            catch (RpcErrorException ex)
            {
                firstError ??= ex;
                await Host.LogAsync("warning", $"{repo}: {ex.Message}", cancellationToken);
            }
        }

        return result.Count == 0 && firstError is not null ? throw firstError : result;
    }

    private async Task<List<ModRelease>> ReleasesAsync(string repo, CancellationToken cancellationToken, bool refresh = false)
    {
        if (!refresh && _cache.TryGetValue(repo, out var c) && DateTimeOffset.UtcNow - c.At < CacheAge)
        {
            return c.Releases;
        }

        var result = new List<ModRelease>();
        for (var page = 1; page <= 10; page++)
        {
            var response = await Host.SendAsync(new NetFetchParams($"{Api}/repos/{repo}/releases?per_page=100&page={page}")
            {
                Headers = JsonHeaders,
                Auth = TokenFor(repo),
                AuthOptional = true, // anonymous works for public repositories; a token only raises GitHub's rate limit
            }, cancellationToken);
            if (response.Status != 200)
            {
                throw Fail(response.Status switch
                {
                    404 => $"Repository '{repo}' wasn't found. Check the name, and that the repository is public.",
                    403 or 429 => "GitHub's limit for anonymous requests was reached. Wait a while, or save a token on the Repositories page.",
                    _ => $"GitHub answered {response.Status} for {repo}.",
                });
            }

            var items = JsonNode.Parse(response.Text ?? "[]") as JsonArray ?? [];
            result.AddRange(items.Select(Parse).Where(r => r is not null).Select(r => r! with { Repo = repo }));
            if (items.Count < 100)
            {
                break;
            }
        }

        _cache[repo] = (DateTimeOffset.UtcNow, result);
        return result;
    }

    /// <summary>A published (non-draft) release with a ModIt marker and exactly the asset it describes.</summary>
    public static ModRelease? Parse(JsonNode? release)
    {
        try
        {
            if (release is not JsonObject r || r["draft"]?.GetValue<bool>() == true || r["body"]?.GetValue<string>() is not { } body)
            {
                return null;
            }

            var start = body.LastIndexOf(Marker, StringComparison.Ordinal);
            var end = start < 0 ? -1 : body.IndexOf("-->", start, StringComparison.Ordinal);
            if (end < 0 || JsonNode.Parse(body[(start + Marker.Length)..end].Trim()) is not JsonObject m)
            {
                return null;
            }

            var requires = (m["requires"] as JsonArray ?? []).OfType<JsonObject>()
                .Select(d => new ModRequirement(d["source"]?.GetValue<string>(), d["id"]!.GetValue<string>(), d["version"]?.GetValue<string>() ?? ""))
                .Take(50).ToList();
            var meta = new ModMeta(m["game"]!.GetValue<string>(), m["id"]!.GetValue<string>(), m["name"]!.GetValue<string>(), m["version"]!.GetValue<string>(), requires)
            {
                Type = m["type"] is JsonValue tv && tv.TryGetValue<string>(out var type) && TypePattern().IsMatch(type) ? type : null,
            };
            if (r["assets"] is not JsonArray { Count: > 0 } assets || assets[0] is not JsonObject a ||
                a["browser_download_url"]?.GetValue<string>() is not { } url || !url.StartsWith("https://github.com/", StringComparison.Ordinal))
            {
                return null;
            }

            var asset = new ModAsset(a["name"]!.GetValue<string>(), url, a["size"]?.GetValue<long>() ?? 0, a["download_count"]?.GetValue<long>() ?? 0, a["digest"]?.GetValue<string>());
            return new ModRelease(meta, asset, body[..start].Trim(), r["author"]?["login"]?.GetValue<string>() ?? "",
                r["html_url"]?.GetValue<string>(), r["published_at"]?.GetValue<string>() ?? "")
            {
                Id = r["id"]?.GetValue<long>() ?? 0,
                Tag = r["tag_name"]?.GetValue<string>() ?? "",
            };
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or NullReferenceException)
        {
            return null; // not a ModIt release, or malformed: ignore it
        }
    }

    public static string Slug(string name) => string.Join('-', SlugParts().Matches(name.ToLowerInvariant()).Select(m => m.Value)).Trim('-') is { Length: > 0 and <= 60 } s ? s : "";

    public static int CompareVersions(string a, string b)
    {
        var pa = a.Split('.', '-', '+');
        var pb = b.Split('.', '-', '+');
        for (var i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            // "2.0-beta.1" comes before "2.0", so the finished version is the newer one.
            if ((i >= pa.Length || i >= pb.Length) && PreReleasePattern().IsMatch(i < pa.Length ? pa[i] : pb[i]))
            {
                return i < pa.Length ? -1 : 1;
            }

            var x = i < pa.Length ? pa[i] : "0";
            var y = i < pb.Length ? pb[i] : "0";
            var c = long.TryParse(x, out var nx) && long.TryParse(y, out var ny) ? nx.CompareTo(ny) : string.CompareOrdinal(x, y);
            if (c != 0)
            {
                return c;
            }
        }

        return 0;
    }

    private static string FirstLine(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";

    private static string Snippet(string? text) => text is null ? "" : text.Length <= 200 ? text : text[..200] + "…";

    private static RpcErrorException Fail(string message) => new(RpcErrorCodes.ApplicationError, message, "MIT-SOURCE-ERROR");

    [GeneratedRegex("^[A-Za-z0-9-]{1,39}/[A-Za-z0-9._-]{1,100}$")]
    private static partial Regex RepoPattern();

    [GeneratedRegex("^[0-9A-Za-z][0-9A-Za-z._+-]{0,39}$")]
    private static partial Regex VersionPattern();

    [GeneratedRegex("^(alpha|beta|preview|pre|rc|dev)[0-9]*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PreReleasePattern();

    [GeneratedRegex("[a-z0-9]+")]
    private static partial Regex SlugParts();

    [GeneratedRegex("^[a-z][a-z0-9-]{0,23}$")]
    private static partial Regex TypePattern();

    [GeneratedRegex("^[a-z0-9-]{1,60}-v[0-9A-Za-z][0-9A-Za-z._+-]{0,39}$")]
    private static partial Regex TagPattern();
}

public sealed record ModMeta(string Game, string Id, string Name, string Version, IReadOnlyList<ModRequirement> Requires)
{
    /// <summary>The kind of file the uploader chose (a game's file type, e.g. "resourcepack"); null: a mod.</summary>
    public string? Type { get; init; }

    /// <summary>
    /// Which browse tab it shows on: resource and shader packs have their own, shared modlists (.mwlist) theirs; everything else (mods, config files,
    /// releases from before kinds were recorded) is under mods.
    /// </summary>
    public string Content => Type is "resourcepack" or "shader" or "modlist" ? Type : "mod";
}

/// <summary>A mod this one needs; Source is the plugin that hosts it (null: the group's own mods).</summary>
public sealed record ModRequirement(string? Source, string Id, string Version);

public sealed record ModAsset(string Name, string Url, long Size, long DownloadCount, string? Digest);

public sealed record ModRelease(ModMeta Meta, ModAsset Asset, string Notes, string Author, string? HtmlUrl, string PublishedAt)
{
    public string Repo { get; init; } = "";

    /// <summary>GitHub's id for the release and its tag (to remove it when a newer version replaces it).</summary>
    public long Id { get; init; }

    public string Tag { get; init; } = "";
}
