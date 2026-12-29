using System.Text.Json;
using ModIt.Installation;
using ModIt.Platform;

namespace ModIt.Core;

/// <summary>
/// What the core needs to know about a game in order to install and deploy mods: its deploy roots and the
/// default install plan. In Milestone 3+ game plugins supply this; in Milestone 1 it is supplied by the
/// caller (the CLI's developer "test game" command and the tests). The core never hardcodes any game.
/// </summary>
public sealed class GameDefinition
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    /// <summary>
    /// rootId → location template. Supported forms: "" (the installation folder), a relative path under the
    /// installation ("Data"), or "${known:Documents}/..." / "${known:LocalAppData}/...".
    /// </summary>
    public required Dictionary<string, string> Roots { get; init; }

    /// <summary>
    /// Used when the game's integration plugin is unavailable (not installed, disabled, crashed), so installed
    /// content stays manageable without it.
    /// </summary>
    public required InstallPlan DefaultInstallPlan { get; init; }

    /// <summary>The integration's game type (e.g. "folder"), when the game was added through a plugin.</summary>
    public string? GameType { get; init; }

    /// <summary>Saved from the integration so the game can still be launched if its plugin is unavailable.</summary>
    public string? LaunchUri { get; init; }

    /// <summary>The game's settings (e.g. "loader" = "fabric", "gameVersion" = "1.21.1"), declared by its integration.</summary>
    public Dictionary<string, string> Settings { get; init; } = [];

    /// <summary>ModIt created this installation in its own folder for the game type (and can set it up again).</summary>
    public bool Managed { get; init; }

    /// <summary>How to start a managed installation (set by its integration's setup).</summary>
    public LaunchCommand? Launch { get; init; }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static GameDefinition FromJson(string json) =>
        JsonSerializer.Deserialize<GameDefinition>(json, JsonOptions) ?? throw new InvalidDataException("Game definition JSON is empty.");

    public void Validate()
    {
        if (Roots.Count == 0)
        {
            throw new InvalidDataException("A game definition needs at least one deploy root.");
        }

        DefaultInstallPlan.Validate(Roots.Keys);
    }

    /// <param name="knownFolderOverrides">Test hook: replaces known folders (e.g. "LocalAppData") so tests never touch the user's real ones.</param>
    /// <param name="protectedFolder">ModIt's own data folder: a known-folder root may not be inside it or contain it.</param>
    public Dictionary<string, string> ResolveRoots(string installationRoot, IReadOnlyDictionary<string, string>? knownFolderOverrides = null, string? protectedFolder = null)
    {
        var install = Path.GetFullPath(installationRoot);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, template) in Roots)
        {
            result[id] = ResolveRoot(install, template, knownFolderOverrides, protectedFolder);
        }

        return result;
    }

    /// <summary>A folder in Documents or LocalAppData a plugin names (e.g. a game's logs), by the rules for deploy roots.</summary>
    public static string ResolveFolder(string template, IReadOnlyDictionary<string, string>? knownFolderOverrides, string? protectedFolder) =>
        template.StartsWith(KnownPrefix, StringComparison.Ordinal)
            ? ResolveRoot(Path.GetTempPath(), template, knownFolderOverrides, protectedFolder)
            : throw new InvalidDataException("Only a folder in a known folder can be named here.");

    private const string KnownPrefix = "${known:";

    /// <summary>
    /// Top-level folders a known-folder root may never start with: places Windows or other programs run code from
    /// (WindowsApps is on PATH, PowerShell profiles run at start-up), other apps' data, and ModIt's own folders.
    /// </summary>
    private static readonly Dictionary<string, string[]> ForbiddenFirstFolders = new(StringComparer.Ordinal)
    {
        ["Documents"] = ["WindowsPowerShell", "PowerShell"],
        ["LocalAppData"] = ["Microsoft", "Packages", "Programs", "Temp", "ModIt", "ModIt-build"],
    };

    /// <summary>
    /// Why a root template from a plugin isn't acceptable, or null when it is. Roots stay inside the game's
    /// installation, or inside a named subfolder of Documents or LocalAppData: no "..", ".", drive letters, stream
    /// names, or the folders in <see cref="ForbiddenFirstFolders"/>.
    /// </summary>
    public static string? RootTemplateProblem(string template)
    {
        if (template.Length == 0)
        {
            return null;
        }

        if (template.Length > 260)
        {
            return "is too long";
        }

        string rest;
        string? known = null;
        if (template.StartsWith(KnownPrefix, StringComparison.Ordinal))
        {
            var end = template.IndexOf('}', StringComparison.Ordinal);
            if (end < 0)
            {
                return "has an unfinished ${known:...}";
            }

            known = template[KnownPrefix.Length..end];
            if (!ForbiddenFirstFolders.ContainsKey(known))
            {
                return $"uses an unknown folder '{known}'";
            }

            rest = template[(end + 1)..];
            if (rest.Length < 2 || (rest[0] != '/' && rest[0] != '\\'))
            {
                return "must name a subfolder of the known folder";
            }

            rest = rest[1..];
        }
        else
        {
            if (Path.IsPathRooted(template) || template.Contains("${", StringComparison.Ordinal))
            {
                return "must be relative to the installation or use ${known:...}";
            }

            rest = template;
        }

        var segments = rest.Split('/', '\\');
        foreach (var segment in segments)
        {
            if (segment.Length == 0 || segment is "." or ".." || segment.EndsWith('.') || segment.EndsWith(' ') ||
                segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return $"has an unsafe folder name '{segment}'";
            }
        }

        if (known is not null && ForbiddenFirstFolders[known].Contains(segments[0], StringComparer.OrdinalIgnoreCase))
        {
            return $"may not use {known}\\{segments[0]}";
        }

        return null;
    }

    private static string ResolveRoot(string install, string template, IReadOnlyDictionary<string, string>? overrides, string? protectedFolder)
    {
        if (RootTemplateProblem(template) is { } problem)
        {
            throw new InvalidDataException($"Root '{template}' {problem}.");
        }

        if (template.StartsWith(KnownPrefix, StringComparison.Ordinal))
        {
            var end = template.IndexOf('}', StringComparison.Ordinal);
            var name = template[KnownPrefix.Length..end];
            var rest = template[(end + 2)..];
            var basePath = Path.GetFullPath(overrides is not null && overrides.TryGetValue(name, out var overridden) ? overridden : name switch
            {
                "Documents" => KnownFolders.Documents,
                "LocalAppData" => KnownFolders.LocalAppData,
                _ => throw new InvalidDataException($"Unknown known-folder '{name}'."),
            });
            var resolved = Path.GetFullPath(Path.Combine(basePath, ModItPaths.ToOs(rest)));
            if (!IsInside(resolved, basePath))
            {
                throw new InvalidDataException($"Root '{template}' escapes its known folder.");
            }

            if (protectedFolder is not null)
            {
                var home = Path.GetFullPath(protectedFolder).TrimEnd(Path.DirectorySeparatorChar);
                if (string.Equals(resolved, home, StringComparison.OrdinalIgnoreCase) || IsInside(resolved, home) || IsInside(home, resolved))
                {
                    throw new InvalidDataException($"Root '{template}' overlaps ModIt's own data folder.");
                }
            }

            return resolved;
        }

        var full = Path.GetFullPath(Path.Combine(install, ModItPaths.ToOs(template)));
        if (full != install && !IsInside(full, install))
        {
            throw new InvalidDataException($"Root '{template}' escapes the installation folder.");
        }

        return full;
    }

    /// <summary>Whether <paramref name="path"/> is strictly below <paramref name="folder"/>.</summary>
    private static bool IsInside(string path, string folder)
    {
        var withSep = folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar;
        return path.Length > withSep.Length && path.StartsWith(withSep, StringComparison.OrdinalIgnoreCase);
    }
}
