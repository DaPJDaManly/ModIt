using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModIt.Setup;

/// <summary>A ModIt release to install: its tag, the app zip and the zip's SHA-256 file.</summary>
public sealed record ReleaseInfo(string Tag, string ZipName, string ZipUrl, long ZipSize, string ShaUrl);

public static partial class Releases
{
    /// <summary>Where ModIt's releases are published.</summary>
    public const string Repository = "DaPJDaManly/ModIt";

    public const string ListUrl = "https://api.github.com/repos/" + Repository + "/releases?per_page=20";

    /// <summary>
    /// The newest published release with a Windows app zip and its .sha256 file (alpha and beta releases count: ModIt
    /// is in alpha). Drafts are skipped. Null when there's none.
    /// </summary>
    public static ReleaseInfo? Newest(string releasesJson)
    {
        using var doc = JsonDocument.Parse(releasesJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var release in doc.RootElement.EnumerateArray())
        {
            if (Bool(release, "draft") || Text(release, "tag_name") is not { } tag || !release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var list = assets.EnumerateArray()
                .Select(a => (Name: Text(a, "name") ?? "", Url: Text(a, "browser_download_url") ?? "", Size: a.TryGetProperty("size", out var s) && s.TryGetInt64(out var n) ? n : 0))
                .ToList();
            var zip = list.FirstOrDefault(a => AppZip().IsMatch(a.Name) && IsReleaseUrl(a.Url));
            var sha = list.FirstOrDefault(a => a.Name == zip.Name + ".sha256" && IsReleaseUrl(a.Url));
            if (zip.Name is { Length: > 0 } && sha.Name is { Length: > 0 })
            {
                return new ReleaseInfo(tag, zip.Name, zip.Url, zip.Size, sha.Url);
            }
        }

        return null;
    }

    /// <summary>Only files attached to the repository's own releases are downloaded.</summary>
    public static bool IsReleaseUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host == "github.com"
        && uri.AbsolutePath.StartsWith("/" + Repository + "/releases/download/", StringComparison.OrdinalIgnoreCase);

    /// <summary>The hash a .sha256 file gives ("&lt;64 hex&gt;  file name", or the hash alone), lower case; null when it has none.</summary>
    public static string? ExpectedHash(string shaFile)
    {
        var match = HashText().Match(shaFile);
        return match.Success ? match.Value.ToLowerInvariant() : null;
    }

    public static string HashOf(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [GeneratedRegex(@"^ModIt-[0-9A-Za-z.\-]+-win-x64\.zip$")]
    private static partial Regex AppZip();

    [GeneratedRegex(@"\b[0-9a-fA-F]{64}\b")]
    private static partial Regex HashText();
}
