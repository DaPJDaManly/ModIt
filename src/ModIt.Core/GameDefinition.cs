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
    public Dictionary<string, string> ResolveRoots(string installationRoot, IReadOnlyDictionary<string, string>? knownFolderOverrides = null)
    {
        var install = Path.GetFullPath(installationRoot);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (id, template) in Roots)
        {
            result[id] = ResolveRoot(install, template, knownFolderOverrides);
        }

        return result;
    }

    private static string ResolveRoot(string install, string template, IReadOnlyDictionary<string, string>? overrides)
    {
        const string knownPrefix = "${known:";
        if (template.StartsWith(knownPrefix, StringComparison.Ordinal))
        {
            var end = template.IndexOf('}', StringComparison.Ordinal);
            var name = template[knownPrefix.Length..end];
            var rest = template[(end + 1)..].TrimStart('/', '\\');
            var basePath = overrides is not null && overrides.TryGetValue(name, out var overridden) ? overridden : name switch
            {
                "Documents" => KnownFolders.Documents,
                "LocalAppData" => KnownFolders.LocalAppData,
                _ => throw new InvalidDataException($"Unknown known-folder '{name}'."),
            };
            return Path.GetFullPath(Path.Combine(basePath, ModItPaths.ToOs(rest)));
        }

        if (Path.IsPathRooted(template))
        {
            throw new InvalidDataException($"Root '{template}' must be relative to the installation or use ${{known:...}}.");
        }

        var full = Path.GetFullPath(Path.Combine(install, ModItPaths.ToOs(template)));
        var installWithSep = install.EndsWith(Path.DirectorySeparatorChar) ? install : install + Path.DirectorySeparatorChar;
        if (full != install && !full.StartsWith(installWithSep, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Root '{template}' escapes the installation folder.");
        }

        return full;
    }
}
