using System.Text.Json;
using System.Text.RegularExpressions;
using ModIt.Installation;
using ModIt.Storage;

namespace ModIt.Core;

/// <summary>How a modlist folder was filled: hard links shared with ModIt's stored copies, and private copies.</summary>
public sealed record ModlistDirectoryReport(int Linked, int Copied, IReadOnlyList<string> CopyReasons);

/// <summary>
/// The Games directory (documentation/DIRECTORY_ARCHITECTURE.md): the one place that knows where games and modlists
/// live on disk and keeps that in step with ModIt's records.
/// <code>
/// Games\&lt;Game&gt;\                (made when the game is added; empty until it has a modlist)
/// Games\&lt;Game&gt;\&lt;Modlist&gt;\      (made when the modlist is created or imported, with the game's layout)
/// </code>
/// Each game's plugin gives the layout (ModlistLayout, ModlistFolder). Folders are found by the id in their marker file,
/// never by name alone, so renaming keeps everything; names are made safe (no path characters, no reserved names) and
/// never leave their parent folder. A folder is built under "&lt;name&gt;.partial" and renamed when complete, so one that
/// exists is whole; a failed creation leaves nothing behind.
/// </summary>
public sealed partial class ModItApp
{
    public const string GamesFolderName = "Games";
    public const string GameMarker = ".modit-game.json";
    public const string ModlistMarker = ".modit-modlist.json";
    public const string ModMarker = ".modit-mod.json";

    /// <summary>The modlist's own copy of the game folder, inside its modlist folder (games with ModlistFolder).</summary>
    public const string RootFolderName = "root";

    private const string Partial = ".partial";

    private sealed record GameMarkerData(string Id, string Name);

    private sealed record ModlistMarkerData(string ProfileUid, string GameId, string Name, long Created);

    private sealed record ModMarkerData(string Mod, string StagingUid, int Linked, int Copied);

    /// <summary>Where games and their modlists are. Doesn't exist until the first game is added.</summary>
    public string GamesRoot => Path.Combine(Paths.Home, GamesFolderName);

    // ================================================================ games

    /// <summary>The game's folder in Games (made, with its marker, if it isn't there yet).</summary>
    public string GameDirectoryOf(string gameId) => GameDirectory(ResolveGame(gameId), create: true);

    private string GameDirectory(GameRow game, bool create)
    {
        // A managed game type has one folder; each of its installations is one of its modlists.
        var (id, name) = ManagedTypeOf(game) is { } type
            ? ($"type:{type.PluginId}:{type.GameType}", type.ManagedFolder!)
            : ($"game:{game.GameId}", game.DisplayName);
        return MarkedFolder(GamesRoot, GameMarker, id, name, create, folder =>
            WriteMarker(folder, GameMarker, new GameMarkerData(id, name)));
    }

    private GameTypeDescriptor? ManagedTypeOf(GameRow game)
    {
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        return definition.Managed
            ? Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == definition.GameType && t.ManagedFolder is not null)
            : null;
    }

    private GameTypeDescriptor? TypeOf(GameRow game)
    {
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        return Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == definition.GameType);
    }

    /// <summary>What a modlist folder of this game holds: its plugin's layout, or ModIt's default.</summary>
    public ModlistLayoutSpec LayoutOf(GameRow game) =>
        TypeOf(game)?.ModlistLayout ?? (GameDefinition.FromJson(game.DefinitionJson).Managed ? new ModlistLayoutSpec([], null, [], []) : ModlistLayoutSpec.Default);

    // ================================================================ modlists

    /// <summary>The modlist's folder (it may not exist yet, e.g. for a modlist from before this layout, until it's made).</summary>
    public string ModlistDirectoryOf(string gameId, string profile)
    {
        var p = ResolveProfile(gameId, profile);
        return ModlistDirectory(ResolveGame(gameId), Library.GetInstallation(p.InstallationId), p);
    }

    private string ModlistDirectory(GameRow game, InstallationRow installation, ProfileRow profile)
    {
        if (GameDefinition.FromJson(game.DefinitionJson).Managed)
        {
            return Path.GetFullPath(installation.RootPath); // the instance is the modlist folder
        }

        return MarkedFolder(GameDirectory(game, create: true), ModlistMarker, profile.Uid, profile.Name, create: false, _ => { });
    }

    /// <summary>
    /// Makes the modlist's folder complete: its marker, its layout's folders, its mods, and (when <paramref name="gameCopy"/>
    /// and the game has one) its copy of the game folder. A new folder is built as "&lt;name&gt;.partial" and renamed at the
    /// end; an existing one is only filled in.
    /// </summary>
    private ModlistDirectoryReport EnsureModlistDirectory(GameRow game, InstallationRow installation, ProfileRow profile, bool gameCopy,
        IProgress<JobProgress>? progress, CancellationToken cancellationToken)
    {
        var layout = LayoutOf(game);
        var folder = ModlistDirectory(game, installation, profile);
        var fresh = !Directory.Exists(folder);
        var building = fresh && !GameDefinition.FromJson(game.DefinitionJson).Managed ? folder + Partial : folder;
        if (fresh && Directory.Exists(building))
        {
            Directory.Delete(building, recursive: true); // an earlier attempt that didn't finish
        }

        try
        {
            Directory.CreateDirectory(building);
            WriteMarker(building, ModlistMarker, new ModlistMarkerData(profile.Uid, game.GameId, profile.Name, Clock.NowMs()));
            foreach (var sub in layout.Folders)
            {
                Directory.CreateDirectory(Inside(building, sub));
            }

            var report = SyncMods(building, profile, layout, cancellationToken);
            if (gameCopy && ModlistFolderSpecOf(game) is { } spec && !ReadFolderPreferences().Off.Contains(game.GameId) &&
                !File.Exists(Path.Combine(building, RootFolderName, ModlistFolderMarker)))
            {
                var copy = MakeModlistFolder(installation.RootPath, Path.Combine(building, RootFolderName), spec, game, profile, progress, cancellationToken);
                report = report with { Linked = report.Linked + copy.Linked, Copied = report.Copied + copy.Copied, CopyReasons = [.. report.CopyReasons, .. copy.CopyReasons] };
            }

            if (!string.Equals(building, folder, StringComparison.Ordinal))
            {
                Directory.Move(building, folder);
            }

            return report;
        }
        catch when (fresh && !string.Equals(building, folder, StringComparison.Ordinal))
        {
            DeleteFolderQuietly(building);
            throw;
        }
    }

    /// <summary>Brings a modlist's folder up to date with its mods (after adding, removing or changing a mod).</summary>
    public ModlistDirectoryReport SyncModlistDirectory(string gameId, string profile, CancellationToken cancellationToken = default)
    {
        var p = ResolveProfile(gameId, profile);
        return EnsureModlistDirectory(ResolveGame(gameId), Library.GetInstallation(p.InstallationId), p, gameCopy: false, null, cancellationToken);
    }

    /// <summary>
    /// After a mod was added to or removed from a modlist: its mods folder follows. A problem there (a file in use) never
    /// undoes the change: the folder catches up at the next change, deploy or start.
    /// </summary>
    private void KeepModsFolderInStep(string gameId, ProfileRow profile)
    {
        try
        {
            var game = ResolveGame(gameId);
            var installation = Library.GetInstallation(profile.InstallationId);
            var folder = ModlistDirectory(game, installation, profile);
            if (Directory.Exists(folder))
            {
                SyncMods(folder, profile, LayoutOf(game), CancellationToken.None);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // caught up later
        }
    }

    /// <summary>
    /// The modlist's mods folder: one folder per mod in the modlist (no others), each its files as hard links to ModIt's
    /// read-only stored copy (private copies for mutable files, or where links can't be made). A mod's folder is only
    /// rebuilt when its version changes; folders of mods no longer in the modlist go (only folders ModIt made).
    /// </summary>
    private ModlistDirectoryReport SyncMods(string folder, ProfileRow profile, ModlistLayoutSpec layout, CancellationToken cancellationToken)
    {
        if (layout.ModsFolder is not { } modsName)
        {
            return new(0, 0, []);
        }

        var mods = Inside(folder, modsName);
        Directory.CreateDirectory(mods);
        var wanted = new Dictionary<string, ProfileModRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in Library.ListProfileMods(profile.Id).Where(m => m.ModName != GeneratedModName))
        {
            var name = SafeName(m.ModName);
            for (var n = 2; wanted.ContainsKey(name); n++)
            {
                name = $"{SafeName(m.ModName)} ({n})";
            }

            wanted[name] = m;
        }

        var putBack = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in new DirectoryInfo(mods).EnumerateDirectories())
        {
            if (dir.Name.EndsWith(Partial, StringComparison.Ordinal))
            {
                DeleteTree(dir.FullName);
                continue;
            }

            var marker = ReadMarker<ModMarkerData>(dir.FullName, ModMarker);
            if (marker is null)
            {
                continue; // not ModIt's: left alone
            }

            if (!wanted.TryGetValue(dir.Name, out var keep) || keep.StagingUid != marker.StagingUid)
            {
                var kept = KeepAddedFiles(folder, dir, marker, layout);
                if (kept is not null && wanted.ContainsKey(dir.Name))
                {
                    putBack[dir.Name] = kept; // only its version changed
                }

                DeleteTree(dir.FullName); // removing links and private copies; the stored copy stays
            }
        }

        var copyPatterns = layout.CopyPatterns.Select(Pattern).ToList();
        int linked = 0, copied = 0;
        var reasons = new List<string>();
        foreach (var (name, mod) in wanted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = Path.Combine(mods, name);
            if (Directory.Exists(target))
            {
                continue;
            }

            // A stored copy with files missing (damaged outside ModIt) isn't shown half: it waits for Verify files to repair
            // it, and the rest of the modlist folder carries on.
            var stored = Library.GetStagingFiles(mod.StagingId);
            if (stored.FirstOrDefault(f => !File.Exists(Paths.StagingFile(mod.StagingUid, f.RootId, f.RelPath))) is { } missing)
            {
                reasons.Add($"{name}: not shown yet, its stored copy is missing {missing.RelPath} (Verify files repairs it)");
                continue;
            }

            var partial = target + Partial;
            Directory.CreateDirectory(partial);
            int modLinked = 0, modCopied = 0;
            foreach (var file in stored)
            {
                var source = Paths.StagingFile(mod.StagingUid, file.RootId, file.RelPath);
                var dest = Inside(partial, $"{file.RootId}/{file.RelPath}");
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                var mutable = copyPatterns.Any(p => p.Matches(file.RelPath));
                string? reason = null;
                if (!mutable && Platform.TryCreateHardLink(dest, source, out reason))
                {
                    modLinked++;
                    continue;
                }

                CopyPrivately(source, dest);
                modCopied++;
                if (!mutable && reasons.Count < 20)
                {
                    reasons.Add($"{name}/{file.RootId}/{file.RelPath}: {reason}");
                }
            }

            WriteMarker(partial, ModMarker, new ModMarkerData(mod.ModName, mod.StagingUid, modLinked, modCopied));
            Directory.Move(partial, target);
            if (putBack.TryGetValue(name, out var kept))
            {
                MoveFiles(FilesAddedTo(kept, null), target);
                if (!Directory.EnumerateFiles(kept, "*", SearchOption.AllDirectories).Any())
                {
                    DeleteTree(kept);
                }
            }

            linked += modLinked;
            copied += modCopied;
        }

        return new(linked, copied, reasons);
    }

    /// <summary>After a deploy: the generated files the modlist keeps its own copy of (e.g. its load order in profiles\).</summary>
    private void KeepProfileFiles(GameRow game, InstallationRow installation, ProfileRow profile)
    {
        var layout = LayoutOf(game);
        if (layout.ProfileFiles.Count == 0)
        {
            return;
        }

        var folder = ModlistDirectory(game, installation, profile);
        var roots = RootsOf(installation);
        foreach (var file in layout.ProfileFiles)
        {
            if (roots.TryGetValue(file.Root, out var root) && File.Exists(Inside(root, file.Path)))
            {
                var dest = Inside(folder, file.To);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(Inside(root, file.Path), dest, overwrite: true);
            }
        }
    }

    /// <summary>
    /// The layout's profile files as this modlist has them now: the live ones while it's deployed (a tool may have changed
    /// them), else its own copies.
    /// </summary>
    private List<GeneratedFile> KeptProfileFiles(GameRow game, InstallationRow installation, ProfileRow profile)
    {
        var roots = RootsOf(installation);
        var live = Library.FindDeployment(installation.Id)?.ProfileId == profile.Id;
        var result = new List<GeneratedFile>();
        foreach (var file in LayoutOf(game).ProfileFiles)
        {
            var path = !live ? Inside(ModlistDirectory(game, installation, profile), file.To) : roots.TryGetValue(file.Root, out var root) ? Inside(root, file.Path) : null;
            if (path is not null && File.Exists(path) && new FileInfo(path).Length <= 1024 * 1024)
            {
                result.Add(new GeneratedFile(file.Root, file.Path, File.ReadAllText(path)));
            }
        }

        return result;
    }

    /// <summary>Where the modlist deployed at an installation keeps files ModIt took out after someone changed them.</summary>
    private string? OverwriteFolderFor(string installationUid)
    {
        try
        {
            if (Library.FindInstallationByUid(installationUid) is not { } installation || Library.FindDeployment(installation.Id)?.ProfileId is not long id)
            {
                return null;
            }

            var game = Library.GetGame(installation.GameId);
            if (!LayoutOf(game).Folders.Contains("overwrite", StringComparer.OrdinalIgnoreCase))
            {
                return null;
            }

            var folder = ModlistDirectory(game, installation, Library.GetProfile(id));
            return Directory.Exists(folder) ? Path.Combine(folder, "overwrite") : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ModItException)
        {
            return null;
        }
    }

    // ================================================================ rename, duplicate

    /// <summary>Renames a modlist: its record, its folder (and the deployed roots, if they\x27re in it).</summary>
    public ProfileRow RenameProfile(string gameId, string name, string newName)
    {
        var p = ResolveProfile(gameId, name);
        newName = newName.Trim();
        if (newName.Length is 0 or > 80)
        {
            throw new ModItException("Give the modlist a name of 1–80 characters.");
        }

        var installation = Library.GetInstallation(p.InstallationId);
        if (!string.Equals(newName, p.Name, StringComparison.Ordinal) && Library.FindProfile(installation.Id, newName) is not null)
        {
            throw new ModItException($"There's already a modlist called {newName}.");
        }

        var game = ResolveGame(gameId);
        var managed = GameDefinition.FromJson(game.DefinitionJson).Managed;
        var old = ModlistDirectory(game, installation, p);
        using var _ = InstallationLock.Acquire(Paths, installation.Uid, LockTimeout);
        EnsureNoInterrupted(installation);
        Library.RenameProfile(p.Id, newName);
        var renamed = Library.GetProfile(p.Id);
        if (!managed && Directory.Exists(old))
        {
            var parent = Path.GetDirectoryName(old)!;
            var wanted = UniqueChild(parent, SafeName(newName), except: old);
            if (!string.Equals(Path.GetFullPath(wanted), Path.GetFullPath(old), StringComparison.OrdinalIgnoreCase) || !string.Equals(Path.GetFileName(wanted), Path.GetFileName(old), StringComparison.Ordinal))
            {
                MoveFolder(old, wanted);
                RelocateReferences(installation, old, wanted);
            }

            WriteMarker(wanted, ModlistMarker, new ModlistMarkerData(renamed.Uid, game.GameId, newName, Clock.NowMs()));
        }

        return renamed;
    }

    /// <summary>
    /// A new modlist with the same mods (versions, on/off, order), in its own folder: immutable files shared with the
    /// stored copies, mutable ones its own.
    /// </summary>
    public ProfileRow DuplicateProfile(string gameId, string name, string newName, IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var source = ResolveProfile(gameId, name);
        if (GameDefinition.FromJson(ResolveGame(gameId).DefinitionJson).Managed)
        {
            throw new ModItException("This game's modlists are separate installations; make a new one and import the modlist into it instead.");
        }

        var created = CreateProfile(gameId, newName, source.Strategy, progress, cancellationToken, copyFrom: source);
        return created;
    }

    // ================================================================ helpers

    /// <summary>
    /// The child of <paramref name="parent"/> whose marker has this id; otherwise (when not creating) where it would be:
    /// the safe name, or with " (2)"… when another folder has it.
    /// </summary>
    private string MarkedFolder(string parent, string markerFile, string id, string name, bool create, Action<string> init)
    {
        if (Directory.Exists(parent))
        {
            foreach (var dir in Directory.EnumerateDirectories(parent))
            {
                if (dir.EndsWith(Partial, StringComparison.Ordinal))
                {
                    continue;
                }

                var marker = Path.Combine(dir, markerFile);
                if (File.Exists(marker) && MarkerId(marker) == id)
                {
                    return Path.GetFullPath(dir);
                }
            }
        }

        var folder = UniqueChild(parent, SafeName(name), except: null);
        if (create)
        {
            Directory.CreateDirectory(folder);
            init(folder);
        }

        return Path.GetFullPath(folder);
    }

    private static string? MarkerId(string markerFile)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(markerFile));
            return doc.RootElement.TryGetProperty("Id", out var id) ? id.GetString()
                : doc.RootElement.TryGetProperty("ProfileUid", out var uid) ? uid.GetString() : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    /// <summary>A free folder name in <paramref name="parent"/> for <paramref name="name"/> (<paramref name="except"/> counts as free).</summary>
    private static string UniqueChild(string parent, string name, string? except)
    {
        bool Free(string path) => (!Directory.Exists(path) && !File.Exists(path) && !Directory.Exists(path + Partial)) ||
                                  (except is not null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(except), StringComparison.OrdinalIgnoreCase));
        var folder = Path.Combine(parent, name);
        for (var n = 2; !Free(folder); n++)
        {
            folder = Path.Combine(parent, $"{name} ({n})");
        }

        return folder;
    }

    private static T? ReadMarker<T>(string folder, string markerFile)
    {
        try
        {
            var path = Path.Combine(folder, markerFile);
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : default;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return default;
        }
    }

    private static void WriteMarker<T>(string folder, string markerFile, T data)
    {
        var path = Path.Combine(folder, markerFile);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(data));
        File.Move(temp, path, overwrite: true);
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden);
    }

    /// <summary>A relative path inside a folder; refuses anything that would leave it.</summary>
    private static string Inside(string folder, string relative)
    {
        var full = Path.GetFullPath(Path.Combine(folder, ModItPaths.ToOs(relative)));
        var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : throw new ModItException($"'{relative}' would leave {folder}.");
    }

    /// <summary>A private, writable copy (the stored copy is read-only; its copy mustn't be).</summary>
    private static void CopyPrivately(string source, string dest)
    {
        File.Copy(source, dest, overwrite: true);
        var attributes = File.GetAttributes(dest);
        if ((attributes & FileAttributes.ReadOnly) != 0)
        {
            File.SetAttributes(dest, attributes & ~FileAttributes.ReadOnly);
        }
    }

    /// <summary>
    /// Deletes a folder of hard links and copies. Each file goes through the platform's link-safe delete, so ModIt's
    /// stored copies keep their read-only flag; folder links are removed, never followed.
    /// </summary>
    private void DeleteTree(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var dir in new DirectoryInfo(folder).EnumerateDirectories())
        {
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                dir.Delete();
            }
            else
            {
                DeleteTree(dir.FullName);
            }
        }

        foreach (var file in Directory.EnumerateFiles(folder))
        {
            Platform.DeleteFileKeepingLinks(file);
        }

        var attributes = File.GetAttributes(folder);
        if ((attributes & FileAttributes.ReadOnly) != 0)
        {
            File.SetAttributes(folder, attributes & ~FileAttributes.ReadOnly);
        }

        Directory.Delete(folder);
    }

    /// <summary>Moves a folder: a rename on the same drive; otherwise a copy, checked file by file, then the old one removed.</summary>
    private void MoveFolder(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (SameVolume(from, Path.GetDirectoryName(to)!))
        {
            Directory.Move(from, to);
            return;
        }

        var partial = to + Partial;
        DeleteFolderQuietly(partial);
        foreach (var file in Directory.EnumerateFiles(from, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            var dest = Path.Combine(partial, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest);
            if (new FileInfo(dest).Length != new FileInfo(file).Length)
            {
                throw new IOException($"Copying {file} didn't give the same file; nothing was moved.");
            }
        }

        Directory.Move(partial, to);
        Directory.Delete(from, recursive: true);
    }

    /// <summary>After a folder moved: the installation's paths (its folder and roots) that pointed into it point at the new place.</summary>
    private void RelocateReferences(InstallationRow installation, string from, string to)
    {
        // As saved now (an earlier move in the same pass may have changed it), never from a copy read before.
        var current = Library.GetInstallation(installation.Id);
        var roots = RootsOf(current).ToDictionary(kv => kv.Key, kv => Relocated(kv.Value, from, to));
        Library.UpdateInstallationRoots(installation.Id, JsonSerializer.Serialize(roots));
    }

    private static string Relocated(string path, string from, string to)
    {
        var full = Path.GetFullPath(path);
        var prefix = Path.GetFullPath(from).TrimEnd(Path.DirectorySeparatorChar);
        return string.Equals(full, prefix, StringComparison.OrdinalIgnoreCase) ? Path.GetFullPath(to)
            : full.StartsWith(prefix + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? Path.GetFullPath(to) + full[prefix.Length..]
            : path;
    }

    /// <summary>
    /// A file pattern from a game's plugin: without "/", it matches the file's name anywhere ("*.ini"); with "/", the whole
    /// relative path ("Data/*.bsa"). "*" stays within a name; "**" stands for any folders.
    /// </summary>
    private static FilePattern Pattern(string pattern) => new(pattern);

    private sealed class FilePattern(string pattern)
    {
        private readonly bool _byName = !pattern.Contains('/', StringComparison.Ordinal);
        private readonly Regex _regex = new("^" + Regex.Escape(pattern).Replace(@"\*\*/", "(?:[^/]+/)*", StringComparison.Ordinal)
            .Replace(@"\*\*", ".*", StringComparison.Ordinal).Replace(@"\*", "[^/]*", StringComparison.Ordinal) + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public bool Matches(string relPath) => _regex.IsMatch(_byName ? relPath[(relPath.LastIndexOf('/') + 1)..] : relPath);
    }
}
