using System.Text.Json;
using System.Text.RegularExpressions;
using ModIt.Installation;
using ModIt.Storage;

namespace ModIt.Core;

/// <summary>A modlist's own game folder: where it is, whether it has been made, and whether it's the one in use.</summary>
public sealed record ModlistFolderInfo(string Path, bool Exists, bool Active);

/// <summary>
/// Modlist folders: for games whose plugin allows it (GameTypeDescriptor.ModlistFolder), each modlist plays from its
/// own copy of the game folder, made automatically the first time it's deployed. Its mods and the files that go next
/// to the game's program (script extenders, graphics injectors, DLLs) go there, so the store's game folder stays as the
/// store installed it. Large files that never change (the plugin's Link patterns) are hard links to the store's copies
/// when on the same drive, so a copy costs little space; everything else is a real copy, so nothing edited in a
/// modlist's folder can change the store's. The copies live beside ModIt's data on the same drive, or in
/// "ModIt Modlist Folders" at the top of the game's drive (so hard links work).
/// <para>
/// One modlist is deployed at a time, as before: the installation's roots point at the deployed modlist's folder, and
/// deploying another modlist first returns the current folder to the game's own files, then points the roots at the
/// new one. Play, the launch programs and the tools all use those roots, so they run that modlist's copy.
/// </para>
/// </summary>
public sealed partial class ModItApp
{
    /// <summary>Written last into a finished folder: what it was copied from, and when.</summary>
    public const string ModlistFolderMarker = ".modit-modlist-folder.json";

    /// <summary>The folder name at the top of a game's drive, when ModIt's data is on another drive.</summary>
    public const string ModlistFoldersOnDrive = "ModIt Modlist Folders";

    private sealed record FolderMarker(string Source, string Modlist, long Created, int Linked, int Copied);

    private sealed record FolderPreferences(List<string> Off);

    private string FolderPreferencesFile => Path.Combine(Paths.Home, "modlist-folders.json");

    /// <summary>Whether this game's plugin lets each modlist have its own game folder.</summary>
    public bool SupportsModlistFolders(string gameId) => ModlistFolderSpecOf(ResolveGame(gameId)) is not null;

    /// <summary>Whether modlists of this game get their own folders (supported, and not turned off for the game).</summary>
    public bool ModlistFoldersOn(string gameId) => SupportsModlistFolders(gameId) && !ReadFolderPreferences().Off.Contains(gameId);

    /// <summary>
    /// Turns modlist folders on or off for a game. Off moves the deployed modlist back into the game's own folder at its
    /// next deploy (the folders are kept until their modlists are deleted).
    /// </summary>
    public void SetModlistFolders(string gameId, bool on)
    {
        var preferences = ReadFolderPreferences();
        preferences.Off.Remove(gameId);
        if (!on)
        {
            preferences.Off.Add(gameId);
        }

        var temp = FolderPreferencesFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(preferences));
        File.Move(temp, FolderPreferencesFile, overwrite: true);
    }

    /// <summary>Where a modlist's own game folder is (or will be), whether it exists yet, and whether it's in use.</summary>
    public ModlistFolderInfo ModlistFolderOf(string gameId, string profile)
    {
        var p = ResolveProfile(gameId, profile);
        var installation = Library.GetInstallation(p.InstallationId);
        var game = ResolveGame(gameId);
        var folder = FolderFor(installation, game, p);
        var active = GameFolderKey(game) is { } key && RootsOf(installation).TryGetValue(key, out var root) &&
                     string.Equals(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar), folder.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
        return new ModlistFolderInfo(folder, File.Exists(Path.Combine(folder, ModlistFolderMarker)), active);
    }

    /// <summary>
    /// Before a deploy: points the installation's roots at where this modlist plays from (its own folder, or the game's
    /// folder when modlist folders are off), first returning wherever is deployed now to the game's own files, and
    /// making the modlist's folder when it doesn't exist yet. <c>Fresh</c>: the folder was just made (so every file must
    /// be deployed again, whatever the records say).
    /// </summary>
    private (InstallationRow Installation, bool Fresh) PrepareModlistFolder(InstallationRow installation, ProfileRow profile,
        IProgress<JobProgress>? progress, CancellationToken cancellationToken)
    {
        var game = Library.GetGame(installation.GameId);
        var spec = ModlistFolderSpecOf(game);
        var on = spec is not null && !ReadFolderPreferences().Off.Contains(game.GameId);
        var target = on ? FolderFor(installation, game, profile) : Path.GetFullPath(installation.RootPath);
        var wanted = GameDefinition.FromJson(game.DefinitionJson).ResolveRoots(target, _knownFolderOverrides, Paths.Home);
        var current = RootsOf(installation);
        var moving = !SameRoots(current, wanted);
        if (!moving && (!on || File.Exists(Path.Combine(target, ModlistFolderMarker))))
        {
            return (installation, false);
        }

        // What's deployed now goes back first, where it is (the game folder returns to its own files).
        if (moving && (Library.GetDeployedFiles(installation.Id).Count > 0 || Library.GetBaselines(installation.Id).Count > 0))
        {
            var strategy = Library.FindDeployment(installation.Id)?.Strategy ?? Strategies.Copy;
            Run(installation, null, "purge", [], strategy, null, progress, cancellationToken);
        }

        var fresh = false;
        if (on && !File.Exists(Path.Combine(target, ModlistFolderMarker)))
        {
            // Its modlist folder first (a modlist from before this layout may not have one), then the game copy inside it.
            EnsureModlistDirectory(game, installation, profile, gameCopy: true, progress, cancellationToken);
            fresh = true;
        }

        // A copy from the old layout (outside Games, e.g. on the game's drive), now back to the game's own files: what the
        // person added there (files the game folder doesn't have) comes along, then it goes.
        var old = GameFolderKey(game) is { } key && current.TryGetValue(key, out var oldRoot) ? Path.GetFullPath(oldRoot) : null;
        if (moving && old is not null && File.Exists(Path.Combine(old, ModlistFolderMarker)) && !IsInside(old, GamesRoot) && on)
        {
            CarryOverOwnFiles(old, installation.RootPath, target);
            DeleteFolderQuietly(old);
        }

        if (moving)
        {
            Library.UpdateInstallationRoots(installation.Id, JsonSerializer.Serialize(wanted));
        }

        return (Library.GetInstallation(installation.Id), fresh);
    }

    /// <summary>The roots a deploy of this profile would use (for a preview, before anything moves).</summary>
    private IReadOnlyDictionary<string, string>? RootsAfterPrepare(InstallationRow installation, ProfileRow profile)
    {
        var game = Library.GetGame(installation.GameId);
        var on = ModlistFolderSpecOf(game) is not null && !ReadFolderPreferences().Off.Contains(game.GameId);
        var target = on ? FolderFor(installation, game, profile) : Path.GetFullPath(installation.RootPath);
        var wanted = GameDefinition.FromJson(game.DefinitionJson).ResolveRoots(target, _knownFolderOverrides, Paths.Home);
        return SameRoots(RootsOf(installation), wanted) ? null : wanted;
    }

    /// <summary>
    /// Copies the game folder into a modlist's folder: hard links for the plugin's never-changing large files (same
    /// drive only), real copies for everything else. Built under a temporary name and renamed when complete, so a folder
    /// that exists is always whole.
    /// </summary>
    private ModlistDirectoryReport MakeModlistFolder(string source, string target, ModlistFolderSpec spec, GameRow game, ProfileRow profile,
        IProgress<JobProgress>? progress, CancellationToken cancellationToken)
    {
        source = Path.GetFullPath(source);
        if (!File.Exists(Path.Combine(source, spec.Executable)))
        {
            throw new ModItException($"{spec.Executable} isn't in {source}, so there's nothing to copy for this modlist's own game folder.");
        }

        var partial = target + ".partial";
        DeleteTree(partial); // an earlier attempt that didn't finish
        DeleteTree(target); // no marker: never finished, or not complete any more

        Directory.CreateDirectory(partial);
        var canLink = SameVolume(source, Path.GetDirectoryName(target)!);
        var reasons = new List<string>();
        if (!canLink && spec.Link.Count > 0)
        {
            reasons.Add("The game is on another drive than ModIt's data, so its archives were copied (hard links only work on one drive).");
        }

        var patterns = spec.Link.Select(Glob).ToList();
        var files = Directory.EnumerateFiles(source, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
            .ToList();
        int linked = 0, copied = 0, done = 0;
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(source, file);
            var dest = Path.Combine(partial, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            var relKey = rel.Replace(Path.DirectorySeparatorChar, '/');
            var shareable = canLink && patterns.Any(p => p.IsMatch(relKey));
            string? reason = null;
            if (shareable && Platform.TryCreateHardLink(dest, file, out reason))
            {
                linked++;
            }
            else if (shareable && reasons.Count < 20)
            {
                reasons.Add($"{relKey}: copied ({reason})");
                File.Copy(file, dest);
                copied++;
            }
            else
            {
                File.Copy(file, dest);
                copied++;
            }

            progress?.Report(new JobProgress("modlist-folder", ++done, files.Count, $"Making {profile.Name}'s game folder: {Path.GetFileName(file)}"));
        }

        WriteAppId(partial, spec, game);

        File.WriteAllText(Path.Combine(partial, "ModIt modlist folder.txt"),
            $"This is the game folder for the modlist \"{profile.Name}\", made by ModIt from {source}.{Environment.NewLine}" +
            $"ModIt deploys this modlist's mods here (and Play starts the game from here), so {source} stays unmodded.{Environment.NewLine}" +
            "Deleting the modlist in ModIt deletes this folder.");
        File.WriteAllText(Path.Combine(partial, ModlistFolderMarker),
            JsonSerializer.Serialize(new FolderMarker(source, profile.Name, Clock.NowMs(), linked, copied)));
        Directory.Move(partial, target);
        return new ModlistDirectoryReport(linked, copied, reasons);
    }

    /// <summary>
    /// Started from its own folder, a store game finds its app id in a file (with the store running), as it would in
    /// place. It looks in the folder it runs in, which for some games isn't the one with the program that starts it.
    /// </summary>
    private void WriteAppId(string root, ModlistFolderSpec spec, GameRow game)
    {
        var type = Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == GameDefinition.FromJson(game.DefinitionJson).GameType);
        if (type?.SteamAppId is not { Length: > 0 } appId)
        {
            return;
        }

        foreach (var folder in new[] { root, spec.ProgramFolder is { } program ? Path.Combine(root, program.Replace('/', Path.DirectorySeparatorChar)) : root })
        {
            var file = Path.Combine(folder, "steam_appid.txt");
            if (Directory.Exists(folder) && !File.Exists(file))
            {
                File.WriteAllText(file, appId);
            }
        }
    }

    /// <summary>
    /// After a modlist is deleted: its modlist folder goes (its links released; ModIt's stored mods stay for the others);
    /// if its game copy was in use, the roots return to the game folder.
    /// </summary>
    private void RemoveModlistFolder(InstallationRow installation, GameRow game, ProfileRow profile)
    {
        var folder = FolderFor(installation, game, profile);
        var modlistFolder = ModlistDirectory(game, installation, profile);
        if (GameFolderKey(game) is { } key && RootsOf(installation).TryGetValue(key, out var root) &&
            string.Equals(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar), folder.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            var roots = GameDefinition.FromJson(game.DefinitionJson).ResolveRoots(installation.RootPath, _knownFolderOverrides, Paths.Home);
            Library.UpdateInstallationRoots(installation.Id, JsonSerializer.Serialize(roots));
        }

        if (!GameDefinition.FromJson(game.DefinitionJson).Managed && File.Exists(Path.Combine(modlistFolder, ModlistMarker)))
        {
            DeleteFolderQuietly(modlistFolder);
        }

        DeleteFolderQuietly(modlistFolder + ".partial");
    }

    /// <summary>
    /// The game folder Play should start the game's own program in, when that's a modlist's folder (its store would
    /// start the store's copy instead).
    /// </summary>
    private string? ModlistGameProgram(GameRow game, InstallationRow installation)
    {
        if (ModlistFolderSpecOf(game) is not { } spec || GameFolderKey(game) is not { } key || !RootsOf(installation).TryGetValue(key, out var root) ||
            string.Equals(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(installation.RootPath).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var program = Path.Combine(root, spec.Executable);
        if (!File.Exists(program))
        {
            return null;
        }

        WriteAppId(root, spec, game); // folders made before the plugin said where the program runs
        return program;
    }

    // ------------------------------------------------------------------ helpers

    private ModlistFolderSpec? ModlistFolderSpecOf(GameRow game)
    {
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        return definition.Managed ? null
            : Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == definition.GameType)?.ModlistFolder;
    }

    /// <summary>The root that is the game folder itself (its template is the installation folder).</summary>
    private static string? GameFolderKey(GameRow game) =>
        GameDefinition.FromJson(game.DefinitionJson).Roots.FirstOrDefault(r => r.Value.Length == 0).Key;

    /// <summary>The modlist's copy of the game folder: "root" in its modlist folder.</summary>
    private string FolderFor(InstallationRow installation, GameRow game, ProfileRow profile) =>
        Path.Combine(ModlistDirectory(game, installation, profile), RootFolderName);

    private static bool IsInside(string path, string folder) =>
        Path.GetFullPath(path).StartsWith(Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>Files the person put in an old game copy that the game folder doesn't have: copied into the new one.</summary>
    private static void CarryOverOwnFiles(string oldCopy, string gameFolder, string newCopy)
    {
        foreach (var file in Directory.EnumerateFiles(oldCopy, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            var rel = Path.GetRelativePath(oldCopy, file);
            if (rel is ModlistFolderMarker or "ModIt modlist folder.txt" or "steam_appid.txt" || File.Exists(Path.Combine(gameFolder, rel)) || File.Exists(Path.Combine(newCopy, rel)))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(newCopy, rel))!);
            File.Copy(file, Path.Combine(newCopy, rel));
        }
    }

    private bool SameVolume(string a, string b)
    {
        try
        {
            return string.Equals(Platform.GetVolumeId(ExistingAncestor(a)), Platform.GetVolumeId(ExistingAncestor(b)), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string ExistingAncestor(string path)
    {
        var p = Path.GetFullPath(path);
        while (!Directory.Exists(p) && Path.GetDirectoryName(p) is { } parent)
        {
            p = parent;
        }

        return p;
    }

    private static bool SameRoots(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) &&
            string.Equals(Path.GetFullPath(kv.Value).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(v).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase));

    private static Regex Glob(string pattern) =>
        new("^" + string.Join("/", pattern.Split('/').Select(s => Regex.Escape(s).Replace(@"\*", "[^/]*", StringComparison.Ordinal))) + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return safe.Length == 0 ? "Modlist" : safe.Length > 60 ? safe[..60].TrimEnd() : safe;
    }

    private void DeleteFolderQuietly(string folder)
    {
        try
        {
            DeleteTree(folder); // links released, ModIt's stored copies untouched (read-only flag included)
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // in use (the game running): left for the person to delete
        }
    }

    private FolderPreferences ReadFolderPreferences()
    {
        try
        {
            return File.Exists(FolderPreferencesFile)
                ? JsonSerializer.Deserialize<FolderPreferences>(File.ReadAllText(FolderPreferencesFile)) ?? new([])
                : new([]);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return new([]);
        }
    }
}
