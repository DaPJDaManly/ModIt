using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModIt.Plugins.Protocol;

namespace ModIt.Source.Modrinth;

/// <summary>
/// CurseForge modpack exports (the .zip the CurseForge app makes with "Export profile"): manifest.json names the
/// loader and Minecraft version, modlist.html names each mod and its CurseForge page. CurseForge itself is never
/// contacted (its API needs a key and its own terms); each mod is looked up on Modrinth instead, by its CurseForge
/// slug (confirmed by title) or by an exact title search, and only accepted when it has builds for the pack's loader
/// and Minecraft version. Versions are the newest compatible Modrinth builds, which may differ from the pack's.
/// </summary>
public static partial class CurseForgePack
{
    public const string Format = "CurseForge modpack (.zip)";

    public sealed record Manifest(string? Name, string? Loader, string? LoaderVersion, string? GameVersion, int FileCount, string? Overrides);

    /// <summary>A mod named in modlist.html: its CurseForge slug (null if only a numeric id is linked) and display name.</summary>
    public sealed record Entry(string? Slug, string Name, string Url);

    public static Manifest ParseManifest(string json)
    {
        CfManifest? m;
        try
        {
            m = JsonSerializer.Deserialize<CfManifest>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException)
        {
            throw new RpcErrorException(RpcErrorCodes.InvalidParams, "manifest.json in this zip isn't valid JSON.");
        }

        if (m is null || !string.Equals(m.ManifestType, "minecraftModpack", StringComparison.Ordinal))
        {
            throw new RpcErrorException(RpcErrorCodes.InvalidParams, "This zip isn't a CurseForge modpack export (its manifest.json isn't a minecraftModpack).");
        }

        var primary = m.Minecraft?.ModLoaders?.FirstOrDefault(l => l.Primary) ?? m.Minecraft?.ModLoaders?.FirstOrDefault();
        string? loader = null, loaderVersion = null;
        if (primary?.Id is { } id && id.IndexOf('-') is > 0 and var dash)
        {
            loader = id[..dash].ToLowerInvariant();
            loaderVersion = id[(dash + 1)..];
        }

        return new Manifest(Clip(m.Name, 200), loader, loaderVersion, Clip(m.Minecraft?.Version, 32), m.Files?.Count ?? 0, m.Overrides);
    }

    /// <summary>The mods listed in modlist.html (mod pages only; resource packs, shaders and others are reported separately).</summary>
    public static (List<Entry> Mods, List<Entry> Other) ParseModList(string html)
    {
        var mods = new List<Entry>();
        var other = new List<Entry>();
        foreach (Match a in LinkPattern().Matches(html))
        {
            var href = WebUtility.HtmlDecode(a.Groups["href"].Value);
            var text = WebUtility.HtmlDecode(TagPattern().Replace(a.Groups["text"].Value, "")).Trim();
            if (ByPattern().Match(text) is { Success: true } by)
            {
                text = by.Groups["name"].Value.Trim();
            }

            if (text.Length is 0 or > 200 || !Uri.TryCreate(href, UriKind.Absolute, out var uri) || !uri.Host.EndsWith("curseforge.com", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var category = segments.Length >= 3 && segments[0] == "minecraft" ? segments[1] : segments.FirstOrDefault() == "projects" ? "mc-mods" : null;
            var last = segments.LastOrDefault() ?? "";
            var slug = SlugPattern().IsMatch(last) && !last.All(char.IsAsciiDigit) ? last.ToLowerInvariant() : null;
            if (category == "mc-mods")
            {
                if (!mods.Any(e => e.Name == text))
                {
                    mods.Add(new Entry(slug, text, uri.AbsoluteUri));
                }
            }
            else
            {
                other.Add(new Entry(slug, text, uri.AbsoluteUri));
            }
        }

        return (mods, other);
    }

    /// <summary>
    /// "Just Enough Items (JEI)", "just-enough-items [Forge]" and "FerriteCore ((Neo)Forge)" become "justenoughitems" and
    /// "ferritecore": bracketed tags (nested too) and loader suffixes like " - Fabric" or " | NeoForge" are dropped.
    /// </summary>
    public static string Normalize(string title)
    {
        var withoutTags = title;
        for (var i = 0; i < 4 && BracketPattern().IsMatch(withoutTags); i++)
        {
            withoutTags = BracketPattern().Replace(withoutTags, " ");
        }

        withoutTags = LoaderSuffixPattern().Replace(withoutTags, "");
        var s = Key(withoutTags);
        return s.Length > 0 ? s : Key(title);
    }

    /// <summary>The name to search for: without bracketed tags or a loader suffix ("FerriteCore ((Neo)Forge)" → "FerriteCore").</summary>
    public static string SearchText(string title)
    {
        var s = title;
        for (var i = 0; i < 4 && BracketPattern().IsMatch(s); i++)
        {
            s = BracketPattern().Replace(s, " ");
        }

        s = string.Join(' ', LoaderSuffixPattern().Replace(s, "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return s.Length > 0 ? s : title;
    }

    /// <summary>Letters and digits only, lower case: "ferrite-core" and "FerriteCore" are both "ferritecore".</summary>
    public static string Key(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>
    /// A Modrinth project is the same mod as a CurseForge entry when: the titles match (ignoring tags, loader suffixes
    /// and punctuation); one site's page name matches the other's title ("ferrite-core" and "FerriteCore"); or both
    /// sites use the same page name and one title contains the other ("Waystones" and "Waystones Reborn"). The same page
    /// name with unrelated titles is a different mod and isn't accepted.
    /// </summary>
    public static bool SameMod(string? title, string? slug, Entry entry)
    {
        var name = Normalize(entry.Name);
        var mrTitle = title is null ? "" : Normalize(title);
        if (mrTitle.Length > 0 && mrTitle == name)
        {
            return true;
        }

        var mrSlug = slug is null ? "" : Key(slug);
        var cfSlug = entry.Slug is null ? "" : Key(entry.Slug);
        if ((mrSlug.Length >= 3 && mrSlug == name) || (cfSlug.Length >= 3 && cfSlug == mrTitle))
        {
            return true;
        }

        return mrSlug.Length >= 3 && mrSlug == cfSlug && mrTitle.Length >= 3 && name.Length >= 3
               && (mrTitle.Contains(name, StringComparison.Ordinal) || name.Contains(mrTitle, StringComparison.Ordinal));
    }

    private static string? Clip(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];

    [GeneratedRegex("""<a\s[^>]*href\s*=\s*["'](?<href>[^"']+)["'][^>]*>(?<text>.*?)</a>""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex LinkPattern();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex TagPattern();

    [GeneratedRegex(@"^(?<name>.*\S)\s*\(by [^()]*\)$")]
    private static partial Regex ByPattern();

    [GeneratedRegex(@"\([^()]*\)|\[[^\[\]]*\]")]
    private static partial Regex BracketPattern();

    [GeneratedRegex(@"(?i)(\s*[-|:/]\s*(neo\s*forge|forge|fabric|quilt)(\s*[/&,]\s*(neo\s*forge|forge|fabric|quilt))*|\s+(neo\s*forge|forge|fabric|quilt)(\s*[/&,]\s*(neo\s*forge|forge|fabric|quilt))+)\s*$")]
    private static partial Regex LoaderSuffixPattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]{0,99}$")]
    private static partial Regex SlugPattern();

    private sealed class CfManifest
    {
        public CfMinecraft? Minecraft { get; set; }

        public string? ManifestType { get; set; }

        public string? Name { get; set; }

        public List<JsonElement>? Files { get; set; }

        public string? Overrides { get; set; }
    }

    private sealed class CfMinecraft
    {
        public string? Version { get; set; }

        public List<CfLoader>? ModLoaders { get; set; }
    }

    private sealed class CfLoader
    {
        public string? Id { get; set; }

        public bool Primary { get; set; }
    }
}
