using System.Text.Json;
using System.Text.RegularExpressions;
using ModIt.Storage;

namespace ModIt.Core;

/// <summary>A notice the user hid in a modlist. Key names it for <see cref="ModItApp.RestoreDismissed"/>.</summary>
public sealed record DismissedNotice(string Key, string Message);

/// <summary>
/// Problems, warnings and update notices the user hid, for each modlist: they aren't shown or notified about again until
/// the user brings them back from the modlist's settings.
/// </summary>
public sealed partial class ModItApp
{
    private const string UpdateCode = "update:";
    private const string SkipCode = "update-skip:";
    private const string ModlistUpdateCode = "modlist-update";

    private readonly Lock _dismissedLock = new();

    private string DismissedFile => Path.Combine(Paths.Home, "dismissed-problems.json");

    /// <summary>A problem is its code and sentence, so one with other versions or files in it is a different problem.</summary>
    private static string KeyOf(string code, string message) => code + "\n" + message;

    /// <summary>
    /// What tells one dismissal from another. Reminders to run a tool and update notices change their sentence each time,
    /// so their code (which names the tool or mod) is enough; elsewhere only a leading count may differ.
    /// </summary>
    private static string Identity(string key)
    {
        var (code, message) = Split(key);
        return code.StartsWith(ToolRerunCode, StringComparison.Ordinal) || code.StartsWith(UpdateCode, StringComparison.Ordinal) || code.StartsWith(SkipCode, StringComparison.Ordinal) || code == ModlistUpdateCode
            ? code : KeyOf(code, LeadingCount().Replace(message, "#"));
    }

    [GeneratedRegex(@"^\d+")]
    private static partial Regex LeadingCount();

    private static (string Code, string Message) Split(string key) => key.IndexOf('\n', StringComparison.Ordinal) is >= 0 and var at ? (key[..at], key[(at + 1)..]) : (key, key);

    /// <summary>By modlist (its uid). Entries under a game's id are from versions that hid problems for the whole game.</summary>
    private Dictionary<string, List<string>> ReadDismissed()
    {
        try
        {
            return File.Exists(DismissedFile) ? JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(DismissedFile)) ?? [] : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return [];
        }
    }

    private List<string> DismissedIn(string gameId, ProfileRow profile)
    {
        var all = ReadDismissed();
        return [.. all.GetValueOrDefault(profile.Uid) ?? [], .. all.GetValueOrDefault(ResolveGame(gameId).GameId) ?? []];
    }

    private void ChangeDismissed(string gameId, string profileName, Action<List<string>> change)
    {
        lock (_dismissedLock)
        {
            var profile = ResolveProfile(gameId, profileName);
            var all = ReadDismissed();
            if (all.Remove(ResolveGame(gameId).GameId, out var forGame))
            {
                foreach (var p in Library.ListProfiles(profile.InstallationId))
                {
                    all[p.Uid] = (all.GetValueOrDefault(p.Uid) ?? []).Concat(forGame).DistinctBy(Identity).ToList();
                }
            }

            var mine = all.GetValueOrDefault(profile.Uid) ?? [];
            change(mine);
            if (mine.Count > 0)
            {
                all[profile.Uid] = mine;
            }
            else
            {
                all.Remove(profile.Uid);
            }

            var temp = DismissedFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(all));
            File.Move(temp, DismissedFile, overwrite: true);
        }
    }

    private void Dismiss(string gameId, string profileName, string key) => ChangeDismissed(gameId, profileName, mine =>
    {
        mine.RemoveAll(k => Identity(k) == Identity(key));
        mine.Insert(0, key);
    });

    /// <summary>Hides a problem in this modlist until the user brings it back.</summary>
    public void DismissProblem(string gameId, string profileName, GameDiagnostic problem) => Dismiss(gameId, profileName, KeyOf(problem.Code, problem.Message));

    /// <summary>Stops telling the user about new versions of a mod in this modlist.</summary>
    public void DismissModUpdates(string gameId, string profileName, string modName, string title) => Dismiss(gameId, profileName, KeyOf(UpdateCode + modName, $"Updates for {title}"));

    /// <summary>
    /// Hides one version of a mod the user doesn't want in this modlist (e.g. it's for another game version). A later version
    /// is told about again. Replaces the version skipped before.
    /// </summary>
    public void SkipModUpdate(string gameId, string profileName, string modName, string title, string version) => ChangeDismissed(gameId, profileName, mine =>
    {
        mine.RemoveAll(k => k.StartsWith(SkipCode + modName + "\t", StringComparison.Ordinal));
        mine.Insert(0, KeyOf(SkipCode + modName + "\t" + version, $"{title} {version}, a version you skipped"));
    });

    /// <summary>Whether the user hid an update in this modlist, by the mod's name and its new version.</summary>
    public Func<string, string, bool> HiddenModUpdates(string gameId, string profileName)
    {
        var codes = DismissedIn(gameId, ResolveProfile(gameId, profileName)).Select(k => Split(k).Code).ToHashSet(StringComparer.Ordinal);
        return (mod, version) => codes.Contains(UpdateCode + mod) || codes.Contains(SkipCode + mod + "\t" + version);
    }

    /// <summary>Stops telling the user about new versions of the shared modlist this one follows.</summary>
    public void DismissModlistUpdates(string gameId, string profileName, string sharedName) =>
        Dismiss(gameId, profileName, KeyOf(ModlistUpdateCode, $"Updates of the shared modlist \"{sharedName}\""));

    public bool IsDismissed(string gameId, string profileName, GameDiagnostic problem) => Has(gameId, profileName, KeyOf(problem.Code, problem.Message));

    public bool AreModUpdatesDismissed(string gameId, string profileName, string modName) => Has(gameId, profileName, KeyOf(UpdateCode + modName, ""));

    public bool AreModlistUpdatesDismissed(string gameId, string profileName) => Has(gameId, profileName, KeyOf(ModlistUpdateCode, ""));

    private bool Has(string gameId, string profileName, string key) => DismissedIn(gameId, ResolveProfile(gameId, profileName)).Any(k => Identity(k) == Identity(key));

    /// <summary>Everything hidden in this modlist, the latest first.</summary>
    public IReadOnlyList<DismissedNotice> Dismissed(string gameId, string profileName) =>
        DismissedIn(gameId, ResolveProfile(gameId, profileName)).DistinctBy(Identity).Select(k => new DismissedNotice(k, Split(k).Message)).ToList();

    /// <summary>Shows a hidden notice again whenever it applies.</summary>
    public void RestoreDismissed(string gameId, string profileName, DismissedNotice notice) =>
        ChangeDismissed(gameId, profileName, mine => mine.RemoveAll(k => Identity(k) == Identity(notice.Key)));
}
