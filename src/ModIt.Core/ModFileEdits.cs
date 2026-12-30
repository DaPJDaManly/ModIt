using ModIt.Installation;
using ModIt.Storage;

namespace ModIt.Core;

/// <summary>
/// Mod files people edit in a modlist's mods folder (a mod's INI, for one). Files changed in place (the plugin's
/// CopyPatterns) are the modlist's own copies there, so an edited one is what the modlist wants in the game: deploying
/// puts it there instead of the mod's original, and undoing the edit brings the original back. What the game itself
/// changes in the game folder stays, until the copy in the mods folder is edited again.
/// </summary>
public sealed partial class ModItApp
{
    /// <summary>The files people edit in the mods folder: those the game's plugin says change in place, and every INI file.</summary>
    private static List<FilePattern> EditablePatterns(ModlistLayoutSpec layout) => [.. layout.CopyPatterns.Append("*.ini").Select(Pattern)];

    /// <summary>A file in a mod's folder that's no longer as the mod brought it.</summary>
    private sealed record EditedFile(string Path, byte[] Xxh128, long Size);

    /// <summary>Whether files edited in the modlist's mods folder differ from what's deployed (quick: checked before each start).</summary>
    public bool HasUndeployedEdits(string gameId, string profileName)
    {
        var profile = ResolveProfile(gameId, profileName);
        var patterns = EditablePatterns(LayoutOf(ResolveGame(gameId)));
        if (Library.FindDeployment(profile.InstallationId)?.ProfileId != profile.Id)
        {
            return false;
        }

        var folders = ModFoldersOf(profile);
        var uids = Library.ListProfileMods(profile.Id).ToDictionary(m => m.StagingId, m => m.StagingUid);
        var originals = new Dictionary<long, Dictionary<(string, string), byte[]>>();
        foreach (var f in Library.GetDeployedFiles(profile.InstallationId))
        {
            if (!uids.TryGetValue(f.StagingId, out var uid) || !folders.TryGetValue(uid, out var folder) || !patterns.Any(p => p.Matches(f.RelPath)))
            {
                continue;
            }

            if (!originals.TryGetValue(f.StagingId, out var hashes))
            {
                originals[f.StagingId] = hashes = Library.GetStagingFiles(f.StagingId).ToDictionary(s => (s.RootId, s.PathKey), s => s.Xxh128);
            }

            if (hashes.TryGetValue((f.RootId, f.PathKey), out var original) &&
                !Hashing.Equal(EditOf(folder, uid, f.RootId, f.RelPath, original)?.Xxh128 ?? original, f.Xxh128))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The files to deploy, with the edited ones in place of their originals. <paramref name="keep"/>: a deploy follows, so
    /// each is copied aside first; finishing or undoing the deploy then never depends on a file someone may be editing.
    /// </summary>
    private List<DesiredFile> WithEdits(InstallationRow installation, ProfileRow profile, IEnumerable<DesiredFile> desired, bool keep)
    {
        var folders = ModFoldersOf(profile);
        return desired.Select(d =>
        {
            if ((!d.ForceCopy && !d.PathKey.EndsWith(".ini", StringComparison.Ordinal)) || !folders.TryGetValue(d.StagingUid, out var folder) || EditOf(folder, d.StagingUid, d.RootId, d.RelPath, d.Xxh128) is not { } edit)
            {
                return d;
            }

            if (keep)
            {
                edit = KeepEdit(installation, edit);
            }

            return d with { ForceCopy = true, Source = edit.Path, Xxh128 = edit.Xxh128, Size = edit.Size };
        }).ToList();
    }

    /// <summary>The folders ModIt made for the modlist's mods, by the stored copy each shows.</summary>
    private Dictionary<string, string> ModFoldersOf(ProfileRow profile)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var installation = Library.GetInstallation(profile.InstallationId);
        var game = Library.GetGame(installation.GameId);
        if (LayoutOf(game).ModsFolder is not { } modsName)
        {
            return result;
        }

        var mods = new DirectoryInfo(Inside(ModlistDirectory(game, installation, profile), modsName));
        foreach (var dir in mods.Exists ? mods.EnumerateDirectories() : [])
        {
            if ((dir.Attributes & FileAttributes.ReparsePoint) == 0 && !dir.Name.EndsWith(Partial, StringComparison.Ordinal) &&
                ReadMarker<ModMarkerData>(dir.FullName, ModMarker) is { } marker)
            {
                result[marker.StagingUid] = dir.FullName;
            }
        }

        return result;
    }

    /// <summary>The file in a mod's folder when it was edited; null when it's as the mod brought it, or isn't there.</summary>
    private EditedFile? EditOf(string folder, string stagingUid, string rootId, string relPath, byte[] original)
    {
        var file = new FileInfo(Inside(folder, $"{rootId}/{relPath}"));
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            return null;
        }

        var stored = new FileInfo(Paths.StagingFile(stagingUid, rootId, relPath));
        if (stored.Exists && stored.Length == file.Length && stored.LastWriteTimeUtc == file.LastWriteTimeUtc)
        {
            return null; // the copy ModIt made: nothing to read
        }

        try
        {
            var hash = Hashing.Xxh128File(file.FullName);
            return Hashing.Equal(hash, original) ? null : new EditedFile(file.FullName, hash, file.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModItException($"ModIt can't read the edited file {file.FullName}. Close the program that has it open, then try again.");
        }
    }

    private EditedFile KeepEdit(InstallationRow installation, EditedFile edit)
    {
        var folder = Paths.EditsPath(installation.Uid);
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, Ids.New() + ".tmp");
        try
        {
            CopyPrivately(edit.Path, temp);
            var hash = Hashing.Xxh128File(temp); // of what was copied: the file may have been saved again since
            var kept = Paths.EditedFile(installation.Uid, Hashing.Hex(hash));
            File.Move(temp, kept, overwrite: true);
            return new EditedFile(kept, hash, new FileInfo(kept).Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModItException($"ModIt can't copy the edited file {edit.Path}: {ex.Message}");
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>After a deploy: copies of edits that are no longer deployed go.</summary>
    private void DropOldEdits(InstallationRow installation)
    {
        var folder = Paths.EditsPath(installation.Uid);
        if (!Directory.Exists(folder))
        {
            return;
        }

        var used = Library.GetDeployedFiles(installation.Id).Select(f => Hashing.Hex(f.Xxh128)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder).Where(f => !used.Contains(Path.GetFileName(f))).ToList())
            {
                File.Delete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the next deploy tidies up
        }
    }

    /// <summary>A copied modlist plays with the same edited files.</summary>
    private void CopyEdits(ProfileRow from, ProfileRow to)
    {
        var target = ModFoldersOf(to);
        var patterns = EditablePatterns(LayoutOf(Library.GetGame(Library.GetInstallation(from.InstallationId).GameId)));
        foreach (var (uid, folder) in ModFoldersOf(from))
        {
            if (!target.TryGetValue(uid, out var dest))
            {
                continue;
            }

            foreach (var (path, rel) in EditsIn(folder, uid, patterns))
            {
                var copy = Inside(dest, rel);
                if (File.Exists(copy))
                {
                    Platform.DeleteFileKeepingLinks(copy); // it may be a link to the stored copy
                }

                CopyPrivately(path, copy);
            }
        }
    }

    /// <summary>A mod folder's edited files (path, and path in the folder).</summary>
    private List<(string Path, string RelPath)> EditsIn(string folder, string stagingUid, IReadOnlyList<FilePattern> patterns) =>
        Library.ListStagings().FirstOrDefault(s => s.Uid == stagingUid) is not { } staging
            ? []
            : Library.GetStagingFiles(staging.Id).Where(f => patterns.Any(p => p.Matches(f.RelPath)))
                .Select(f => (Edit: EditOf(folder, stagingUid, f.RootId, f.RelPath, f.Xxh128), Rel: $"{f.RootId}/{f.RelPath}"))
                .Where(f => f.Edit is not null).Select(f => (f.Edit!.Path, f.Rel)).ToList();
}
