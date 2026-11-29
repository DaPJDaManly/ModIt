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

    public static readonly IReadOnlyDictionary<string, string> Known = new Dictionary<string, string>
    {
        [NetHttp] = "Connect to specific websites (listed below) through ModIt",
        [ArchiveRead] = "Read the files of mod archives it is asked to install",
        [Storage] = "Keep its own small settings and cache",
        [GameRead] = "Read files in installations of its own games",
        [GameDeploy] = "Propose how mods are installed into its games and files to write there (ModIt performs every write)",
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

        return problems;
    }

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
