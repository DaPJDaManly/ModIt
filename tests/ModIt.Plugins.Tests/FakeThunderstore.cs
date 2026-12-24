using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ModIt.Plugins.Tests;

/// <summary>
/// Recorded-shape Thunderstore: listing index → content-addressed gzipped chunk(s) → package downloads that
/// redirect to the CDN, exactly like the real service (shapes captured 2026-11-28). No real network is used.
/// </summary>
public sealed class FakeThunderstore : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpResponseMessage>> _routes = [];

    public ConcurrentQueue<string> Requests { get; } = new();

    public List<object> Packages { get; } = [];

    public bool CorruptChunk { get; set; }

    public static byte[] Zip(params (string Path, string Content)[] files) =>
        Zip(files.Select(f => (f.Path, Encoding.UTF8.GetBytes(f.Content))).ToArray());

    public static byte[] Zip(params (string Path, byte[] Content)[] files)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                using var s = zip.CreateEntry(path).Open();
                s.Write(content);
            }
        }

        return ms.ToArray();
    }

    /// <summary>Adds a package version; its download is served from the CDN after a redirect.</summary>
    public void AddPackage(string owner, string name, string version, string[] dependencies, byte[] zip, string[]? categories = null,
        string? downloadRedirectOverride = null, string? description = null)
    {
        var full = $"{owner}-{name}";
        var downloadUrl = $"https://thunderstore.io/package/download/{owner}/{name}/{version}/";
        var cdnUrl = $"https://gcdn.thunderstore.io/live/repository/packages/{full}-{version}.zip";
        _routes[downloadUrl] = () => Redirect(downloadRedirectOverride ?? cdnUrl);
        _routes[cdnUrl] = () => Bytes(zip);
        Packages.Add(new
        {
            name,
            full_name = full,
            owner,
            package_url = $"https://thunderstore.io/c/repo/p/{owner}/{name}/",
            is_deprecated = false,
            has_nsfw_content = false,
            categories = categories ?? ["Mods"],
            versions = new[]
            {
                new
                {
                    name,
                    full_name = $"{full}-{version}",
                    description = description ?? $"{name} for tests",
                    version_number = version,
                    dependencies,
                    download_url = downloadUrl,
                    downloads = 100 + Packages.Count,
                    file_size = zip.Length,
                },
            },
        });
    }

    /// <summary>
    /// Uploads a newer version of a package already added (as an author updating a mod): it's listed first, as
    /// Thunderstore lists versions newest first. Call Publish afterwards.
    /// </summary>
    public void AddNewerVersion(string owner, string name, string version, string[] dependencies, byte[] zip)
    {
        var full = $"{owner}-{name}";
        var index = Packages.FindIndex(p => JsonSerializer.SerializeToElement(p).GetProperty("full_name").GetString() == full);
        var existing = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(Packages[index]))!.AsObject();
        var downloadUrl = $"https://thunderstore.io/package/download/{owner}/{name}/{version}/";
        var cdnUrl = $"https://gcdn.thunderstore.io/live/repository/packages/{full}-{version}.zip";
        _routes[downloadUrl] = () => Redirect(cdnUrl);
        _routes[cdnUrl] = () => Bytes(zip);
        var versions = existing["versions"]!.AsArray();
        versions.Insert(0, System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(new
        {
            name,
            full_name = $"{full}-{version}",
            description = $"{name} for tests",
            version_number = version,
            dependencies,
            download_url = downloadUrl,
            downloads = 5,
            file_size = zip.Length,
        })));
        Packages[index] = existing;
    }

    /// <summary>Publishes the index; call after adding packages.</summary>
    public void Publish()
    {
        var chunk = Gzip(JsonSerializer.SerializeToUtf8Bytes(Packages));
        var sha = Convert.ToHexStringLower(SHA256.HashData(chunk));
        var chunkUrl = $"https://gcdn.thunderstore.io/live/blob-storage/sha256/{sha}.sh_test.blob";
        _routes[chunkUrl] = () => Bytes(CorruptChunk ? Gzip("[]"u8.ToArray()) : chunk);
        _routes["https://thunderstore.io/c/repo/api/v1/package-listing-index/"] = () => Bytes(Gzip(JsonSerializer.SerializeToUtf8Bytes(new[] { chunkUrl })));
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.AbsoluteUri;
        Requests.Enqueue(url);
        return Task.FromResult(_routes.TryGetValue(url, out var route) ? route() : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    public int Count(string fragment) => Requests.Count(r => r.Contains(fragment, StringComparison.Ordinal));

    private static HttpResponseMessage Bytes(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    private static HttpResponseMessage Redirect(string to)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(to);
        return response;
    }

    private static byte[] Gzip(byte[] data)
    {
        using var ms = new MemoryStream();
        using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
        {
            gz.Write(data);
        }

        return ms.ToArray();
    }
}
