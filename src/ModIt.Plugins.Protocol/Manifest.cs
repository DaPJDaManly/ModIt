using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ModIt.Plugins.Protocol;

/// <summary>plugin.json (PLUGIN_SDK.md §3). Only the fields this build understands are modelled.</summary>
public sealed record PluginManifest
{
    public required string Id { get; init; }

    public required string Kind { get; init; }

    public required string Name { get; init; }

    public required string Version { get; init; }

    public PublisherInfo? Publisher { get; init; }

    public string? License { get; init; }

    public string? Description { get; init; }

    public required ApiRequirement Api { get; init; }

    public required EntryPoint Entry { get; init; }

    public IReadOnlyList<PermissionRequest> Permissions { get; init; } = [];

    public IReadOnlyList<string> Platforms { get; init; } = [];

    /// <summary>Settings the user fills in on the Plugins page (e.g. a repository name, an access token).</summary>
    public IReadOnlyList<PluginSettingDefinition> Settings { get; init; } = [];

    public static PluginManifest Parse(string json)
    {
        try
        {
            var manifest = JsonSerializer.Deserialize<PluginManifest>(json, ManifestJson.Options)
                           ?? throw new ManifestException("plugin.json is empty.");
            ProtocolJson.EnsureNoNulls(manifest); // required values that are missing or null are a format error, not a crash later
            return manifest;
        }
        catch (JsonException ex)
        {
            throw new ManifestException("plugin.json is not valid: " + ex.Message);
        }
    }
}

public sealed record PublisherInfo(string Id, string Name, string? Url = null);

public sealed record ApiRequirement(string Version);

public sealed record EntryPoint
{
    /// <summary>"dotnet" (path is a .dll run with the dotnet host) or "native" (path is an executable).</summary>
    public required string Runtime { get; init; }

    public required string Path { get; init; }

    public IReadOnlyList<string> Arguments { get; init; } = [];
}

public sealed record PermissionRequest(string Name, IReadOnlyList<string>? Scope = null, string? Reason = null);

/// <summary>
/// A user setting. Non-secret values are given to the plugin at startup. Secret values (tokens) are kept in the OS
/// credential store and never given to the plugin; the host attaches them to requests the plugin makes (see net.auth).
/// </summary>
public sealed record PluginSettingDefinition(string Key, string Label, string? Description = null, bool Secret = false, string? Default = null)
{
    /// <summary>The value is a list (one item per line), e.g. several repositories.</summary>
    public bool List { get; init; }

    /// <summary>For a secret: one value may be saved per item ("key:item"), falling back to the plain key.</summary>
    public bool Keyed { get; init; }

    /// <summary>Managed by a dedicated page in ModIt rather than the plugin's settings card.</summary>
    public bool Hidden { get; init; }

    /// <summary>
    /// For a secret: the request header the host sends it in (e.g. "apikey"), for sites that don't take a bearer token.
    /// Fixed in the manifest, so the user sees it before granting net.auth; standard and ModIt's own headers aren't allowed.
    /// </summary>
    public string? Header { get; init; }
}

public sealed class ManifestException(string message) : Exception(message);

internal static class ManifestJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
    };
}

/// <summary>Permission catalog (SECURITY_MODEL.md §2.3). Undeclared or unknown permissions are never granted.</summary>
public static class Permissions
{
    public const string ArchiveRead = "fs.archive.read";
    public const string Storage = "storage";
    public const string GameRead = "fs.game.read";
    public const string GameDeploy = "fs.game.deploy";
    public const string NetHttp = "net.http";
    public const string NetAuth = "net.auth";
    public const string GameSetup = "game.setup";

    public static readonly IReadOnlyDictionary<string, string> Known = new Dictionary<string, string>
    {
        [NetHttp] = "Connect to specific websites (listed below) through ModIt",
        [ArchiveRead] = "Read the files of mod archives it is asked to install",
        [Storage] = "Keep its own small settings and cache",
        [GameRead] = "Read files in installations of its own games",
        [GameDeploy] = "Propose how mods are installed into its games and files to write there (ModIt performs every write)",
        [GameSetup] = "Set up its games in ModIt's own folder for them: download verified files from its allowed websites and run installers from there",
        [NetAuth] = "Sign in to its allowed websites with a token you saved in ModIt (ModIt adds it to requests; the plugin never sees it)",
    };
}

public static partial class ManifestValidator
{
    public static IReadOnlyList<string> Validate(PluginManifest m)
    {
        var problems = new List<string>();
        if (!IdPattern().IsMatch(m.Id))
        {
            problems.Add($"id '{m.Id}' is invalid (lowercase dotted name, e.g. 'publisher.game.name').");
        }

        if (m.Kind is not ("game" or "source"))
        {
            problems.Add($"kind '{m.Kind}' is not supported (game, source).");
        }

        if (!SemVerPattern().IsMatch(m.Version))
        {
            problems.Add($"version '{m.Version}' is not a semantic version.");
        }

        if (!IsApiCompatible(m.Api.Version))
        {
            problems.Add($"requires plugin API {m.Api.Version}, but this ModIt provides {ApiVersion.Current}.");
        }

        if (m.Entry.Runtime is not ("dotnet" or "native"))
        {
            problems.Add($"entry.runtime '{m.Entry.Runtime}' is not supported.");
        }

        if (m.Entry.Path.Contains("..", StringComparison.Ordinal) || System.IO.Path.IsPathRooted(m.Entry.Path))
        {
            problems.Add("entry.path must be a relative path inside the plugin folder.");
        }

        foreach (var p in m.Permissions)
        {
            if (!Permissions.Known.ContainsKey(p.Name))
            {
                problems.Add($"unknown permission '{p.Name}'.");
            }

            if (p.Name == Permissions.NetHttp)
            {
                if (p.Scope is not { Count: > 0 })
                {
                    problems.Add("net.http needs a scope listing the host names it may connect to.");
                }
                else
                {
                    foreach (var host in p.Scope.Where(h => !HostPattern().IsMatch(h)))
                    {
                        problems.Add($"net.http scope entry '{host}' must be a host name like 'example.com' or '*.example.com'.");
                    }
                }
            }
        }

        if (m.Settings.Count > 16)
        {
            problems.Add("at most 16 settings are allowed.");
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in m.Settings)
        {
            if (!SettingKeyPattern().IsMatch(s.Key) || !keys.Add(s.Key))
            {
                problems.Add($"setting key '{s.Key}' is invalid or repeated (letters, digits, '_', up to 32 characters).");
            }

            if (s.Label.Length is 0 or > 60 || (s.Description?.Length ?? 0) > 300)
            {
                problems.Add($"setting '{s.Key}' needs a label of at most 60 characters (description at most 300).");
            }

            if (s.Secret && s.Default is not null)
            {
                problems.Add($"secret setting '{s.Key}' can't have a default value.");
            }

            if (s.Keyed && !s.Secret)
            {
                problems.Add($"setting '{s.Key}' can only be keyed if it is secret.");
            }

            if (s.Header is not null && (!s.Secret || !IsAllowedCredentialHeader(s.Header)))
            {
                problems.Add($"setting '{s.Key}' can only name a header if it is secret, and '{s.Header}' isn't an allowed credential header.");
            }
        }

        if (m.Permissions.Any(p => p.Name == Permissions.NetAuth) &&
            (!m.Permissions.Any(p => p.Name == Permissions.NetHttp) || !m.Settings.Any(s => s.Secret)))
        {
            problems.Add("net.auth needs net.http and at least one secret setting (the credential it uses).");
        }

        return problems;
    }

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]{0,31}$")]
    private static partial Regex SettingKeyPattern();

    /// <summary>Headers that carry a request's meaning or identify ModIt; a credential can never be sent in one of them.</summary>
    private static readonly HashSet<string> ReservedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Accept", "Accept-Encoding", "Accept-Language", "Application-Name", "Application-Version", "Authorization", "Connection",
        "Content-Length", "Content-Type", "Content-Encoding", "Cookie", "Expect", "Forwarded", "Host", "Origin", "Proxy-Authorization",
        "Range", "Referer", "TE", "Trailer", "Transfer-Encoding", "Upgrade", "User-Agent", "Via",
    };

    /// <summary>A plain header name (letters, digits, '-'; at most 40) that isn't a standard or ModIt-set header.</summary>
    public static bool IsAllowedCredentialHeader(string name) =>
        CredentialHeaderPattern().IsMatch(name) && !ReservedHeaders.Contains(name) &&
        !name.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("Sec-", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9-]{0,39}$")]
    private static partial Regex CredentialHeaderPattern();

    /// <summary>Accepts "^1.0", "^1", "1.x" style ranges against the current major/minor.</summary>
    public static bool IsApiCompatible(string range)
    {
        var r = range.Trim().TrimStart('^', '~').Replace(".x", "", StringComparison.Ordinal);
        var parts = r.Split('.');
        if (!int.TryParse(parts[0], out var major) || major != ApiVersion.Major)
        {
            return false;
        }

        return parts.Length < 2 || !int.TryParse(parts[1], out var minor) || minor <= ApiVersion.Minor;
    }

    [GeneratedRegex(@"^[a-z0-9]+(\.[a-z0-9-]+){1,4}$")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$")]
    private static partial Regex SemVerPattern();

    [GeneratedRegex(@"^(\*\.)?([a-z0-9-]+\.)+[a-z]{2,}$")]
    private static partial Regex HostPattern();

    /// <summary>Whether an https URL's host is covered by a net.http scope ("example.com" or "*.example.com").</summary>
    public static bool HostInScope(Uri uri, IEnumerable<string> scope)
    {
        if (uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        var host = uri.IdnHost.ToLowerInvariant();
        foreach (var entry in scope)
        {
            var e = entry.ToLowerInvariant();
            if (e.StartsWith("*.", StringComparison.Ordinal) ? host.EndsWith(e[1..], StringComparison.Ordinal) || host == e[2..] : host == e)
            {
                return true;
            }
        }

        return false;
    }
}
