using ModIt.Storage;

namespace ModIt.Core;

/// <summary>
/// A mod whose stored files were removed outside ModIt (typically by an antivirus, or by hand in ModIt's store): the
/// modlist still opens and says which mod it is; it isn't deployed until the mod is turned off, removed or repaired.
/// </summary>
public sealed partial class ModItApp
{
    /// <summary>Code of the problem reported for such a mod.</summary>
    public const string StoredFilesMissing = "stored-files-missing";

    /// <summary>Mods shown one by one; the rest are counted.</summary>
    private const int MaxDamagedShown = 8;

    private const string WhyFilesGoMissing = "An antivirus may have removed them: check its history before you bring the mod back.";

    /// <summary>The modlist's enabled mods with stored files that aren't on disk any more, and those files.</summary>
    private List<(string Mod, List<string> Files)> ModsMissingFiles(ProfileRow profile)
    {
        var names = Library.ListProfileMods(profile.Id).ToDictionary(m => m.StagingId, m => m.ModName);
        return Library.GetProfileFiles(profile.Id)
            .Where(f => names.ContainsKey(f.File.StagingId) && !File.Exists(Paths.StagingFile(f.StagingUid, f.File.RootId, f.File.RelPath)))
            .GroupBy(f => f.File.StagingId)
            .Select(g => (names[g.Key], g.Select(f => f.File.RelPath).ToList()))
            .ToList();
    }

    private IEnumerable<GameDiagnostic> MissingFilesAdvice(ProfileRow profile)
    {
        var damaged = ModsMissingFiles(profile);
        foreach (var (mod, files) in damaged.Take(MaxDamagedShown))
        {
            yield return new GameDiagnostic("error", StoredFilesMissing, $"{mod} is missing files, so this modlist can't be deployed. {WhyFilesGoMissing}", mod)
            {
                Details = $"Missing from ModIt's stored copy: {string.Join(", ", files.Take(10))}{(files.Count > 10 ? $" and {files.Count - 10} more" : "")}. "
                          + "Remove the mod or turn it off to carry on without it. If you're sure it's safe, Verify files unpacks it again from its archive.",
                Actions = [new GameDiagnosticAction("remove", $"Remove {mod}", [mod], null, null)],
            };
        }

        if (damaged.Count > MaxDamagedShown)
        {
            yield return new GameDiagnostic("error", StoredFilesMissing, $"{damaged.Count - MaxDamagedShown} more mods are missing files. {WhyFilesGoMissing}");
        }
    }

    /// <summary>Checked before a deploy changes anything: it would fail partway, at the first file that isn't there.</summary>
    private void EnsureStoredFiles(ProfileRow profile)
    {
        var damaged = ModsMissingFiles(profile);
        if (damaged.Count > 0)
        {
            var names = string.Join(", ", damaged.Take(5).Select(d => d.Mod)) + (damaged.Count > 5 ? $" and {damaged.Count - 5} more" : "");
            throw new ModItException($"Nothing was deployed: files are missing from {names}. {WhyFilesGoMissing} Turn the mod off or remove it to carry on without it.");
        }
    }
}
