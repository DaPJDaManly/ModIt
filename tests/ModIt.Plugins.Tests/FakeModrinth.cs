using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;

namespace ModIt.Plugins.Tests;

/// <summary>
/// Modrinth v2 API with the real service's shapes (search hits, project versions filtered by loaders/game_versions,
/// bulk /projects and /versions, CDN files with SHA-512). No real network is used.
/// </summary>
public sealed class FakeModrinth : HttpMessageHandler
{
    public sealed record Version(string Id, string ProjectId, string Number, string[] Loaders, string[] GameVersions, string FileName, byte[] File,
        (string? ProjectId, string? VersionId)[] Requires, string Type = "release")
    {
        public string Url => $"https://cdn.modrinth.com/data/{ProjectId}/versions/{Id}/{FileName}";
    }

    public sealed record Project(string Id, string Slug, string Title, string Author, string Type = "mod", string[]? Tags = null)
    {
        public string IconUrl => $"https://cdn.modrinth.com/data/{Id}/icon.png";

        public string ImageUrl => $"https://cdn.modrinth.com/data/{Id}/images/shot.png";
    }

    /// <summary>A tiny real PNG (served for every project icon and screenshot).</summary>
    public static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    /// <summary>Served at this URL instead of an image (to test that non-images are refused).</summary>
    public string? NotAnImageUrl { get; set; }

    public List<Project> Projects { get; } = [];

    public List<Version> Versions { get; } = [];

    public ConcurrentQueue<string> Requests { get; } = new();

    /// <summary>File requests answered with a part of the file (range requests).</summary>
    public ConcurrentQueue<string> RangeRequests { get; } = new();

    /// <summary>Answer range requests with 206 (like Modrinth's CDN); false sends whole files instead.</summary>
    public bool SupportRanges { get; set; } = true;

    public bool CorruptHashes { get; set; }

    /// <summary>A minimal mod jar: fabric.mod.json or META-INF/neoforge.mods.toml.</summary>
    public static byte[] Jar(string loader, string id, string version) => loader == "neoforge"
        ? FakeThunderstore.Zip(("META-INF/neoforge.mods.toml", $"modLoader=\"javafml\"\n[[mods]]\nmodId=\"{id}\"\nversion=\"{version}\"\ndisplayName=\"{id}\"\n"), ("META-INF/MANIFEST.MF", "Manifest-Version: 1.0\n"))
        : FakeThunderstore.Zip(("fabric.mod.json", $"{{\"schemaVersion\":1,\"id\":\"{id}\",\"version\":\"{version}\",\"name\":\"{id}\"}}"), ("META-INF/MANIFEST.MF", "Manifest-Version: 1.0\n"));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        Requests.Enqueue(uri.AbsoluteUri);
        if (uri.Host == "cdn.modrinth.com")
        {
            if (uri.AbsoluteUri == NotAnImageUrl)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>not a picture</html>") });
            }

            if (Projects.Any(p => p.IconUrl == uri.AbsoluteUri || p.ImageUrl == uri.AbsoluteUri))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Png) });
            }

            var v = Versions.FirstOrDefault(x => x.Url == uri.AbsoluteUri);
            if (v is null)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            // Like a real CDN: "Range: bytes=-N" (the last N bytes) or "bytes=a-b" gets 206 with Content-Range.
            if (SupportRanges && request.Headers.Range?.Ranges.FirstOrDefault() is { } r)
            {
                RangeRequests.Enqueue(uri.AbsoluteUri);
                var total = v.File.Length;
                var (from, to) = r.From is null ? (Math.Max(0, total - (int)r.To!.Value), total - 1) : ((int)r.From.Value, (int)Math.Min(r.To ?? total - 1, total - 1));
                var part = new ByteArrayContent(v.File[from..(to + 1)]);
                part.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(from, to, total);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = part });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(v.File) });
        }

        if (uri.Host != "api.modrinth.com")
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        var q = HttpUtility.ParseQueryString(uri.Query);
        var path = uri.AbsolutePath;
        object? body = null;
        if (path == "/v2/search")
        {
            var facets = JsonSerializer.Deserialize<string[][]>(q["facets"] ?? "[]")!;
            // Category facets are loaders (any of them) or, alone in a facet, tags (each one required).
            string[] loaderNames = ["fabric", "quilt", "neoforge", "forge"];
            var categoryFacets = facets.Where(f => f.All(x => x.StartsWith("categories:", StringComparison.Ordinal))).Select(f => f.Select(x => x["categories:".Length..]).ToArray()).ToList();
            var loaders = categoryFacets.Where(f => f.All(loaderNames.Contains)).SelectMany(f => f).ToList();
            var tags = categoryFacets.Where(f => !f.All(loaderNames.Contains)).Select(f => f.Single()).ToList();
            var gameVersion = facets.SelectMany(f => f).FirstOrDefault(x => x.StartsWith("versions:", StringComparison.Ordinal))?["versions:".Length..];
            var query = q["query"] ?? "";
            var type = facets.SelectMany(f => f).FirstOrDefault(x => x.StartsWith("project_type:", StringComparison.Ordinal))?["project_type:".Length..] ?? "mod";
            body = new
            {
                hits = Projects.Where(p => p.Slug.Contains(query, StringComparison.OrdinalIgnoreCase) || p.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
                    .Where(p => p.Type == type && Compatible(p.Id, loaders, gameVersion).Any() && tags.All(t => p.Tags?.Contains(t) == true))
                    .Select(p => new
                    {
                        project_id = p.Id, slug = p.Slug, title = p.Title, description = p.Title + " for tests", author = p.Author, downloads = 1000,
                        categories = new[] { "optimization" }, latest_version = Versions.Last(v => v.ProjectId == p.Id).Id, project_type = p.Type,
                        icon_url = p.IconUrl, featured_gallery = p.ImageUrl, gallery = new[] { p.ImageUrl },
                    }),
                total_hits = 0,
            };
        }
        else if (path.StartsWith("/v2/project/", StringComparison.Ordinal) && path.EndsWith("/version", StringComparison.Ordinal))
        {
            var key = path["/v2/project/".Length..^"/version".Length];
            var project = Projects.FirstOrDefault(p => p.Id == key || p.Slug == key);
            if (project is not null)
            {
                var loaders = q["loaders"] is { } l ? JsonSerializer.Deserialize<List<string>>(l)! : [];
                var gv = q["game_versions"] is { } g ? JsonSerializer.Deserialize<List<string>>(g)!.FirstOrDefault() : null;
                body = Compatible(project.Id, loaders, gv).Reverse().Select(Shape).ToList(); // newest first
            }
        }
        else if (path.StartsWith("/v2/version/", StringComparison.Ordinal))
        {
            var v = Versions.FirstOrDefault(x => x.Id == path["/v2/version/".Length..]);
            body = v is null ? null : Shape(v);
        }
        else if (path == "/v2/versions")
        {
            var ids = JsonSerializer.Deserialize<List<string>>(q["ids"]!)!;
            body = Versions.Where(v => ids.Contains(v.Id)).Select(Shape).ToList();
        }
        else if (path == "/v2/projects")
        {
            var ids = JsonSerializer.Deserialize<List<string>>(q["ids"]!)!;
            body = Projects.Where(p => ids.Contains(p.Id) || ids.Contains(p.Slug)).Select(p => new
            {
                id = p.Id, slug = p.Slug, title = p.Title, project_type = "mod",
                loaders = Versions.Where(v => v.ProjectId == p.Id).SelectMany(v => v.Loaders).Distinct(),
                game_versions = Versions.Where(v => v.ProjectId == p.Id).SelectMany(v => v.GameVersions).Distinct(),
            }).ToList();
        }

        return Task.FromResult(body is null
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") });
    }

    private IEnumerable<Version> Compatible(string projectId, List<string> loaders, string? gameVersion) =>
        Versions.Where(v => v.ProjectId == projectId && (loaders.Count == 0 || v.Loaders.Intersect(loaders).Any()) && (gameVersion is null || v.GameVersions.Contains(gameVersion)));

    private object Shape(Version v) => new
    {
        id = v.Id,
        project_id = v.ProjectId,
        version_number = v.Number,
        version_type = v.Type,
        loaders = v.Loaders,
        game_versions = v.GameVersions,
        dependencies = v.Requires.Select(r => new { project_id = r.ProjectId, version_id = r.VersionId, dependency_type = "required" })
            .Append(new { project_id = (string?)"OPTIONAL", version_id = (string?)null, dependency_type = "optional" }),
        files = new[]
        {
            new
            {
                hashes = new Dictionary<string, string>
                {
                    ["sha512"] = CorruptHashes ? new string('0', 128) : Convert.ToHexStringLower(SHA512.HashData(v.File)),
                    ["sha1"] = Convert.ToHexStringLower(SHA1.HashData(v.File)),
                },
                url = v.Url,
                filename = v.FileName,
                primary = true,
                size = v.File.Length,
            },
        },
    };

    public int Count(string fragment) => Requests.Count(r => r.Contains(fragment, StringComparison.Ordinal));
}
