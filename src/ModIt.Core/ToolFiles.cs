using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ModIt.Installation;
using ModIt.Storage;

namespace ModIt.Core;

/// <summary>
/// Files a person or a tool put in a modlist's mods folder. <see cref="Mod"/>: the mod they become when added;
/// <see cref="Version"/>: what they are now; <see cref="Added"/>: an earlier state of them is already in the modlist.
/// </summary>
internal sealed record FolderAddition(string Folder, string Mod, string Version, bool Added, bool OwnFolder, IReadOnlyList<(string Path, string RelPath)> Files);

/// <summary>What tools read and write in a modlist's folders: files they must be able to change, and files they leave there.</summary>
public sealed partial class ModItApp
{
    private static readonly EnumerationOptions AllFiles = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };

    /// <summary>The enabled mods with no plugin of their own in a load order (one that another mod replaces counts as theirs).</summary>
    public IReadOnlyList<string> ModsWithoutPlugins(string gameId, string profileName, GeneratedFiles? generated)
    {
        if (generated is not { Plugins.Count: > 0 })
        {
            return [];
        }

        var profile = ResolveProfile(gameId, profileName);
        var kinds = generated.Plugins.Select(p => Path.GetExtension(p.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var named = generated.Plugins.Select(p => p.Mod).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var with = Library.GetProfileFiles(profile.Id).Where(f => !f.File.RelPath.Contains('/') && kinds.Contains(Path.GetExtension(f.File.RelPath))).Select(f => f.File.StagingId).ToHashSet();
        return Library.ListProfileMods(profile.Id).Where(m => m.Enabled && m.ModName != GeneratedModName && !with.Contains(m.StagingId) && !named.Contains(m.ModName)).Select(m => m.ModName).ToList();
    }

    // ------------------------------------------------------------------ before a tool runs

    /// <summary>
    /// Makes sure a tool can replace its own files. Programs that copy their templates copied the read-only flag of ModIt's
    /// links with them, and then can't write to those copies. Clears it from files ModIt didn't put there, only where the
    /// game's plugin says files are changed in place, and from the tool's own work folders.
    /// </summary>
    public void PrepareForTool(string gameId, GameTool tool)
    {
        var game = ResolveGame(gameId);
        var installation = ResolveInstallation(gameId);
        var patterns = LayoutOf(game).CopyPatterns.Select(Pattern).ToList();
        if (patterns.Count > 0)
        {
            var deployed = Library.GetDeployedFiles(installation.Id).Select(f => (f.RootId, f.PathKey)).ToHashSet();
            foreach (var (id, root) in RootsOf(installation))
            {
                MakeWritable(root, rel => patterns.Any(p => p.Matches(rel)) && !deployed.Contains((id, PathKeys.For(rel))));
            }
        }

        foreach (var template in tool.WorkFolders)
        {
            MakeWritable(GameDefinition.ResolveFolder(template, _knownFolderOverrides, Paths.Home), _ => true);
        }
    }

    private static void MakeWritable(string folder, Func<string, bool> wanted)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", AllFiles))
        {
            try
            {
                if ((file.Attributes & FileAttributes.ReadOnly) != 0 && wanted(Path.GetRelativePath(folder, file.FullName).Replace('\\', '/')))
                {
                    file.Attributes &= ~FileAttributes.ReadOnly;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // the tool says so itself if it needs this one
            }
        }
    }

    // ------------------------------------------------------------------ did it work?

    /// <summary>
    /// Whether a tool that says what it makes has made it since it was started (<paramref name="started"/>, null: not known).
    /// True when that can't be told, e.g. because another modlist is in the game folder.
    /// </summary>
    private bool HasMadeItsFiles(ToolRerun rerun, ProfileRow profile, long? started)
    {
        if (rerun.Makes.Count == 0 || Library.FindDeployment(profile.InstallationId)?.ProfileId != profile.Id)
        {
            return true;
        }

        var roots = RootsOf(Library.GetInstallation(profile.InstallationId));
        HashSet<(string, string)>? deployed = null;
        foreach (var made in rerun.Makes)
        {
            var slash = made.IndexOf('/', StringComparison.Ordinal);
            if (slash < 0 || !roots.TryGetValue(made[..slash], out var root))
            {
                continue;
            }

            var pattern = made[(slash + 1)..];
            var folder = new DirectoryInfo(Path.Combine(root, ModItPaths.ToOs(Path.GetDirectoryName(pattern) ?? "")));
            if (!folder.Exists)
            {
                continue;
            }

            foreach (var file in folder.EnumerateFiles(Path.GetFileName(pattern)))
            {
                if (started is { } at)
                {
                    if (new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeMilliseconds() >= at)
                    {
                        return true;
                    }

                    continue;
                }

                deployed ??= Library.GetDeployedFiles(profile.InstallationId).Select(f => (f.RootId, f.PathKey)).ToHashSet();
                if (!deployed.Contains((made[..slash], PathKeys.For(Path.GetRelativePath(root, file.FullName).Replace('\\', '/')))))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // ------------------------------------------------------------------ files saved into the mods folder

    public const string AddedFilesCode = "added-files";

    private const string AddedVersion = "added-";

    /// <summary>Notes programs write next to themselves, and files other managers and Windows keep in folders: not mod files.</summary>
    [GeneratedRegex(@"^(?:.*\.log|.*\blog\.txt|meta\.ini|desktop\.ini|thumbs\.db|\.modit-.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NotAModFile();

    /// <summary>
    /// Files in the modlist's mods folder that its mods didn't bring and the modlist doesn't have (as they are now): tools
    /// save there, and people put whole folders there, as they do with other mod managers.
    /// </summary>
    private List<FolderAddition> FolderAdditions(GameRow game, ProfileRow profile, IReadOnlyList<ProfileModRow> rows)
    {
        var result = new List<FolderAddition>();
        if (LayoutOf(game).ModsFolder is not { } modsName)
        {
            return result;
        }

        var mods = new DirectoryInfo(Inside(ModlistDirectory(game, Library.GetInstallation(profile.InstallationId), profile), modsName));
        if (!mods.Exists)
        {
            return result;
        }

        foreach (var dir in mods.EnumerateDirectories().Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0 && !d.Name.EndsWith(Partial, StringComparison.Ordinal)))
        {
            var marker = ReadMarker<ModMarkerData>(dir.FullName, ModMarker);
            if (marker is null && File.Exists(Path.Combine(dir.FullName, ModMarker)))
            {
                continue; // ModIt's, but unreadable just now
            }

            var files = FilesAddedTo(dir.FullName, marker).Where(f => !NotAModFile().IsMatch(Path.GetFileName(f.Path))).ToList();
            if (files.Count == 0)
            {
                continue;
            }

            var mod = marker is null ? dir.Name : $"{marker.Mod} (added files)";
            var row = rows.FirstOrDefault(r => string.Equals(r.ModName, mod, StringComparison.OrdinalIgnoreCase));
            if (row is not null && !row.Version.StartsWith(AddedVersion, StringComparison.Ordinal))
            {
                continue; // a mod of that name came from elsewhere: it isn't replaced
            }

            var version = VersionOf(files);
            if (row?.Version != version)
            {
                result.Add(new FolderAddition(dir.Name, mod, version, row is not null, marker is null, files));
            }
        }

        return result;
    }

    /// <summary>The files in a folder of the mods folder that aren't its mod's own (all of them when it's not ModIt's folder).</summary>
    private List<(string Path, string RelPath)> FilesAddedTo(string folder, ModMarkerData? marker)
    {
        HashSet<string>? own = null;
        var made = DateTime.MinValue;
        if (marker is not null)
        {
            if (Library.ListStagings().FirstOrDefault(s => s.Uid == marker.StagingUid) is { } staging)
            {
                own = Library.GetStagingFiles(staging.Id).Select(f => $"{f.RootId}/{f.RelPath}").ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
            else
            {
                made = File.GetLastWriteTimeUtc(Path.Combine(folder, ModMarker)); // its list of files is gone: only what came later
            }
        }

        return new DirectoryInfo(folder).EnumerateFiles("*", AllFiles)
            .Select(f => (Info: f, Rel: Path.GetRelativePath(folder, f.FullName).Replace('\\', '/')))
            .Where(f => f.Rel != ModMarker && own?.Contains(f.Rel) != true && f.Info.LastWriteTimeUtc > made)
            .Select(f => (f.Info.FullName, f.Rel)).OrderBy(f => f.Rel, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Changes when any of the files does (by size and time: this is checked often, and folders can be large).</summary>
    private static string VersionOf(IReadOnlyList<(string Path, string RelPath)> files)
    {
        var text = new StringBuilder();
        foreach (var (path, rel) in files)
        {
            var info = new FileInfo(path);
            text.Append(rel).Append('|').Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks).Append('\n');
        }

        return AddedVersion + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..12];
    }

    private IEnumerable<GameDiagnostic> AddedFilesAdvice(GameRow game, ProfileRow profile, IReadOnlyList<ProfileModRow> rows)
    {
        List<FolderAddition> found;
        try
        {
            found = FolderAdditions(game, profile, rows);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break; // a tool is writing there: seen at the next look
        }

        foreach (var a in found)
        {
            yield return new GameDiagnostic("warning", AddedFilesCode, a.Added
                ? $"Files in the mods folder \"{a.Folder}\" have changed since you added them."
                : $"The mods folder \"{a.Folder}\" has files that aren't in this modlist yet.")
            {
                Details = $"{string.Join(", ", a.Files.Take(8).Select(f => f.RelPath))}{(a.Files.Count > 8 ? $" and {a.Files.Count - 8} more" : "")}. " +
                          $"The game doesn't get them until they're added, as the mod \"{a.Mod}\".",
                Actions = [new GameDiagnosticAction("add-files", a.Added ? "Update them" : "Add to modlist", [a.Folder], null, null)],
            };
        }
    }

    /// <summary>Adds what's in a folder of the mods folder to the modlist as a mod (on top, so it wins), or brings that mod up to date.</summary>
    private string AddFolderFiles(string gameId, string profileName, string folder, CancellationToken cancellationToken)
    {
        var game = ResolveGame(gameId);
        var profile = ResolveProfile(gameId, profileName);
        var addition = FolderAdditions(game, profile, Library.ListProfileMods(profile.Id)).FirstOrDefault(a => string.Equals(a.Folder, folder, StringComparison.OrdinalIgnoreCase))
                       ?? throw new ModItException($"There are no new files in \"{folder}\" any more. Check again.");
        var definition = GameDefinition.FromJson(game.DefinitionJson);

        // In a mod's folder, files are by root ("data/…"), and tools save next to those as if it were the mod itself:
        // those go where most of the modlist's files do. A folder of the user's own is read like any mod archive.
        InstallPlan? plan = null;
        var files = addition.Files;
        if (!addition.OwnFolder)
        {
            var main = Library.GetProfileFiles(profile.Id).GroupBy(f => f.File.RootId).OrderByDescending(g => g.Count()).Select(g => g.Key)
                .FirstOrDefault(definition.Roots.ContainsKey) ?? definition.DefaultInstallPlan.Rules[0].Root;
            files = files.Select(f => (f.Path, RelPath: definition.Roots.Keys.Any(r => f.RelPath.StartsWith(r + "/", StringComparison.Ordinal)) ? f.RelPath : $"{main}/{f.RelPath}"))
                .DistinctBy(f => f.RelPath, StringComparer.OrdinalIgnoreCase).ToList();
            plan = new InstallPlan
            {
                Rules = files.Select(f => f.RelPath[..f.RelPath.IndexOf('/', StringComparison.Ordinal)]).Distinct(StringComparer.Ordinal).Select(r => new MappingRule(r, r, "")).ToList(),
                StripSingleTopFolder = false,
            };
        }

        Directory.CreateDirectory(Paths.TempDir);
        var archive = Path.Combine(Paths.TempDir, $"added-{Storage.Ids.New()}.zip");
        try
        {
            using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
            {
                foreach (var (path, rel) in files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    zip.CreateEntryFromFile(path, rel, CompressionLevel.Fastest);
                }
            }

            var installed = InstallMod(gameId, archive, addition.Mod, addition.Version, plan, cancellationToken);
            AddModToProfile(gameId, profileName, installed.Mod.Name, addition.Version);
        }
        finally
        {
            File.Delete(archive);
        }

        return $"\"{addition.Mod}\" is {(addition.Added ? "up to date" : "added")} in \"{profileName}\".";
    }

    /// <summary>
    /// Before a mod's folder is deleted or rebuilt: files that weren't the mod's own (a tool's saves), and its own that were
    /// edited, go to the modlist's overwrite folder, so they're never lost. Returns where, or null when there were none.
    /// </summary>
    private string? KeepAddedFiles(string modlistFolder, DirectoryInfo dir, ModMarkerData marker, ModlistLayoutSpec layout)
    {
        var files = FilesAddedTo(dir.FullName, marker);
        files.AddRange(EditsIn(dir.FullName, marker.StagingUid, layout.CopyPatterns.Select(Pattern).ToList()));
        if (files.Count == 0)
        {
            return null;
        }

        var kept = UniqueChild(Path.Combine(modlistFolder, "overwrite"), dir.Name, except: null);
        MoveFiles(files, kept);
        return kept;
    }

    private static void MoveFiles(IEnumerable<(string Path, string RelPath)> files, string to)
    {
        foreach (var (path, rel) in files)
        {
            var dest = Inside(to, rel);
            if (!File.Exists(dest))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Move(path, dest);
            }
        }
    }
}
