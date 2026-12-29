using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ModIt.Core;

/// <summary>
/// Mods that need a program the game must be started through (e.g. a script extender) when the modlist doesn't have it:
/// the game starts, but those mods don't work. Found from the mods' own files (the game's plugin says so, see
/// GenerateFilesResult.Requires) and from the requirements their pages on a mod site list, remembered per mod version.
/// </summary>
public sealed partial class ModItApp
{
    /// <summary>The code of the problem <see cref="LaunchProgramProblem"/> reports.</summary>
    public const string LaunchProgramMissing = "launch-program-missing";

    private const string PageRequiresKey = "pageRequires";

    /// <summary>
    /// The problem to show when mods in the modlist need one of the game's launch programs and it isn't there; null when
    /// nothing is missing. Its fix, when ModIt can do it: add the program from the library, or turn it back on.
    /// Works offline: pages' requirements are the ones <see cref="InstalledPackages"/> last read.
    /// </summary>
    public GameDiagnostic? LaunchProgramProblem(string gameId, string profileName, GeneratedFiles? generated)
    {
        var game = ResolveGame(gameId);
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        var type = Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == definition.GameType);
        var programs = (type?.LaunchPrograms ?? []).Where(p => p.Tool is null).ToList();
        if (programs.Count == 0)
        {
            return null;
        }

        var profile = ResolveProfile(gameId, profileName);
        var installation = ResolveInstallation(gameId);
        var rows = Library.ListProfileMods(profile.Id);
        foreach (var program in programs)
        {
            bool Has(Storage.ProfileModRow row) => Library.HasStagingFile(row.StagingId, program.Root, program.Exe);
            if (rows.Any(r => r.Enabled && Has(r)) || InstalledByHand(program))
            {
                continue;
            }

            var fromFiles = (generated?.Requires ?? []).Where(r => string.Equals(r.Requires, program.Name, StringComparison.OrdinalIgnoreCase))
                .Select(r => r.Mod).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var needing = rows.Where(r => r.Enabled && (fromFiles.Contains(r.ModName) || PageRequires(r).Any(program.IsNamedBy)))
                .Select(r => r.ModName).ToList();
            if (needing.Count == 0)
            {
                continue;
            }

            GameDiagnosticAction? fix = null;
            if (rows.FirstOrDefault(r => !r.Enabled && Has(r)) is { } off)
            {
                fix = new GameDiagnosticAction("add", $"Turn on {program.Name}", [off.ModName], null, null);
            }
            else if (Library.FindModWithFile(game.Id, program.Root, program.Exe) is { } stored)
            {
                fix = new GameDiagnosticAction("add", $"Add {program.Name}", [stored.Name], null, stored.Version);
            }

            var who = needing.Count == 1 ? $"{needing[0]} needs" : $"{needing.Count} mods need";
            return new GameDiagnostic("warning", LaunchProgramMissing,
                $"{who} {program.Name}, which isn't in this modlist, so {(needing.Count == 1 ? "it" : "they")} won't work properly."
                + (fix is null ? $" Install {program.Name}, add it to this modlist and deploy." : ""))
            {
                Details = needing.Count == 1 ? null : "These need it: " + string.Join(", ", needing) + ".",
                Actions = fix is null ? [] : [fix],
            };
        }

        return null;

        // In the game's folder without ModIt having put it there.
        bool InstalledByHand(LaunchProgram program) =>
            RootsOf(installation).TryGetValue(program.Root, out var root) && File.Exists(Path.Combine(root, program.Exe)) &&
            !Library.GetDeployedFiles(installation.Id).Any(f => f.RootId == program.Root && string.Equals(f.RelPath, program.Exe, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The names of what a mod's page said it needs, when ModIt last read it: for this version, or (just updated, its page
    /// not read again yet) for the newest version it was read for.
    /// </summary>
    private IReadOnlyList<string> PageRequires(Storage.ProfileModRow row) =>
        Library.ListModVersions(row.ModId).OrderByDescending(v => v.Version == row.Version).ThenByDescending(v => v.Id)
            .Select(v => Parse(v.Metadata)?[PageRequiresKey]).OfType<JsonArray>().FirstOrDefault() is { } names
            ? names.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList()
            : [];

    private static JsonObject? Parse(string? metadata)
    {
        try
        {
            return metadata is null ? null : JsonNode.Parse(metadata) as JsonObject;
        }
        catch (JsonException)
        {
            return null; // not ours
        }
    }

    /// <summary>Remembers what a mod's page lists as needed (not what its author calls optional), for use offline.</summary>
    private void RememberPageRequires(Storage.ProfileModRow row, string source, IReadOnlyList<ModRequirement> requirements)
    {
        var needed = requirements.Where(r => r.Notes is null || !Optional().IsMatch(r.Notes)).ToList();
        var names = needed.Select(r => r.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var needs = NeedsJson(source, needed);
        var metadata = Parse(Library.ListModVersions(row.ModId).FirstOrDefault(v => v.Version == row.Version)?.Metadata) ?? [];
        if (metadata[PageRequiresKey] is JsonArray && PageRequires(row).SequenceEqual(names) && metadata[PageNeedsKey]?.ToJsonString() == needs.ToJsonString())
        {
            return;
        }

        metadata[PageNeedsKey] = needs;

        metadata[PageRequiresKey] = new JsonArray(names.Select(n => (JsonNode)JsonValue.Create(n)!).ToArray());
        Library.SetModVersionMetadata(row.ModId, row.Version, metadata.ToJsonString());
    }

    [GeneratedRegex(@"(?<!\bnot )\boptional\b|\bnot (required|needed)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Optional();

    /// <summary>Adds a mod from the library to the modlist, or turns it back on there.</summary>
    private string AddFromLibrary(string gameId, string profileName, GameDiagnosticAction action)
    {
        var mod = action.Mods[0];
        if (Library.ListProfileMods(ResolveProfile(gameId, profileName).Id).Any(r => string.Equals(r.ModName, mod, StringComparison.OrdinalIgnoreCase)))
        {
            SetModEnabled(gameId, profileName, mod, true);
            return $"Turned on {mod} in \"{profileName}\".";
        }

        AddModToProfile(gameId, profileName, mod, action.Range);
        return $"Added {mod} to \"{profileName}\".";
    }
}
