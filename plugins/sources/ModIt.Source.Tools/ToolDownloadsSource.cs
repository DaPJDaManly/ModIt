using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModIt.Plugins.Protocol;
using ModIt.Plugins.Sdk;

namespace ModIt.Source.Tools;

/// <summary>
/// Tool downloads: a game plugin's tools (GameToolDto) from their public GitHub releases. The host asks with the
/// project ("owner/name") as the package and the release-file pattern as context "asset"; this finds the newest release
/// (stable before pre-release) with a matching file, and hands the host its download link and GitHub's SHA-256.
/// Nothing is searchable: tools are only what game plugins list.
/// </summary>
public sealed partial class ToolDownloadsSource : SourcePlugin
{
    public const string Api = "https://api.github.com";
    private static readonly TimeSpan CacheAge = TimeSpan.FromMinutes(10);
    private static readonly Dictionary<string, string> JsonHeaders = new()
    {
        ["Accept"] = "application/vnd.github+json",
        ["X-GitHub-Api-Version"] = "2022-11-28",
    };

    private readonly Dictionary<string, (DateTimeOffset At, JsonArray Releases)> _cache = new(StringComparer.OrdinalIgnoreCase);

    public override Task<SourceDescribeResult> DescribeAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new SourceDescribeResult("Tool downloads (GitHub)", [new SourceGameDto("*", null)], "https://docs.github.com/site-policy/github-terms/github-terms-of-service")
        {
            ContentTypes = ["tool"],
        });

    public override Task<SourceSearchResult> SearchAsync(SourceSearchParams request, CancellationToken cancellationToken) =>
        Task.FromResult(new SourceSearchResult([]));

    public override async Task<SourceReleaseDto> ResolveAsync(SourceResolveParams request, CancellationToken cancellationToken)
    {
        var (tag, asset) = await FindAsync(request.PackageId, request.Version, request.Context, cancellationToken);
        return new SourceReleaseDto(request.PackageId, tag, [], (long?)asset["size"]);
    }

    public override async Task<DownloadTicket> DownloadAsync(SourceDownloadParams request, CancellationToken cancellationToken)
    {
        var (_, asset) = await FindAsync(request.PackageId, request.Version, request.Context, cancellationToken);
        var url = (string?)asset["browser_download_url"];
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.Host != "github.com")
        {
            throw Fail($"GitHub listed no valid download for {request.PackageId}.");
        }

        var digest = (string?)asset["digest"];
        return new DownloadTicket(uri.AbsoluteUri, (string?)asset["name"] ?? "tool", (long?)asset["size"])
        {
            Sha256 = digest is not null && Sha256Pattern().Match(digest) is { Success: true } m ? m.Groups[1].Value : null,
        };
    }

    /// <summary>The release (the given tag, or the newest stable one, else the newest pre-release) and its file matching the pattern.</summary>
    private async Task<(string Tag, JsonObject Asset)> FindAsync(string project, string? version, IReadOnlyDictionary<string, string>? context, CancellationToken cancellationToken)
    {
        if (!ProjectPattern().IsMatch(project))
        {
            throw Fail($"'{project}' isn't a project name (owner/name).");
        }

        var pattern = context?.GetValueOrDefault("asset") is { Length: > 0 and <= 200 } p ? p : throw Fail("No release file pattern was given for this tool.");
        Regex asset;
        try
        {
            asset = new Regex(pattern, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));
        }
        catch (ArgumentException)
        {
            throw Fail("The tool's release file pattern isn't valid.");
        }

        var releases = await ReleasesAsync(project, cancellationToken);
        var candidates = releases.OfType<JsonObject>()
            .Where(r => (bool?)r["draft"] != true && (version is null || (string?)r["tag_name"] == version))
            .OrderBy(r => (bool?)r["prerelease"] == true ? 1 : 0); // newest stable first (GitHub lists newest first)
        foreach (var release in candidates)
        {
            if ((release["assets"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(a => (string?)a["name"] is { } n && asset.IsMatch(n)) is { } file)
            {
                return ((string?)release["tag_name"] ?? "latest", file);
            }
        }

        throw new RpcErrorException(RpcErrorCodes.ApplicationError,
            version is null ? $"{project} has no release with a file for ModIt to download." : $"{project} has no release {version} with that file.", "MIT-SOURCE-NOT-FOUND");
    }

    private async Task<JsonArray> ReleasesAsync(string project, CancellationToken cancellationToken)
    {
        lock (_cache)
        {
            if (_cache.TryGetValue(project, out var c) && DateTimeOffset.UtcNow - c.At < CacheAge)
            {
                return c.Releases;
            }
        }

        var response = await Host.SendAsync(new NetFetchParams($"{Api}/repos/{project}/releases?per_page=20") { Headers = JsonHeaders }, cancellationToken);
        if (response.Status != 200)
        {
            throw Fail(response.Status switch
            {
                404 => $"The project {project} wasn't found on GitHub.",
                403 or 429 => "GitHub's limit for anonymous requests was reached. Try again in a while.",
                _ => $"GitHub answered {response.Status} for {project}.",
            });
        }

        var releases = JsonNode.Parse(response.Text ?? "[]") as JsonArray ?? [];
        lock (_cache)
        {
            _cache[project] = (DateTimeOffset.UtcNow, releases);
        }

        return releases;
    }

    private static RpcErrorException Fail(string message) => new(RpcErrorCodes.ApplicationError, message, "MIT-SOURCE-ERROR");

    [GeneratedRegex("^[A-Za-z0-9_.-]{1,100}/[A-Za-z0-9_.-]{1,100}$")]
    private static partial Regex ProjectPattern();

    [GeneratedRegex("^sha256:([0-9a-fA-F]{64})$")]
    private static partial Regex Sha256Pattern();
}
