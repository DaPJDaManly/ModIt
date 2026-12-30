using System.Text.Json;
using ModIt.Installation;
using ModIt.Storage;

namespace ModIt.Core;

/// <summary>What moving an existing data folder to the Games layout did (documentation/DIRECTORY_ARCHITECTURE.md §Migration).</summary>
public sealed record DirectoryMigrationReport(bool AlreadyDone, IReadOnlyList<string> Moved, IReadOnlyList<string> Problems)
{
    public bool Complete => Problems.Count == 0;
}

/// <summary>
/// Moves an existing data folder to the Games layout, once (layout-version.txt). Every step looks before it changes
/// anything and skips what's already done, so a migration interrupted part-way finishes at the next start; a step that
/// fails leaves its data where it was (ModIt keeps using it there) and is tried again next time. Nothing is deleted
/// unless it was moved and checked first; links (the old mods view) are removed, never what they showed.
/// </summary>
public sealed partial class ModItApp
{
    public const int LayoutVersion = 2;

    private string LayoutVersionFile => Path.Combine(Paths.Home, "layout-version.txt");

    /// <summary>Whether <see cref="UpgradeDirectories"/> has work to do: a data folder from before, not yet moved over.</summary>
    public bool NeedsDirectoryUpgrade =>
        !(File.Exists(LayoutVersionFile) && int.TryParse(File.ReadAllText(LayoutVersionFile).Trim(), out var v) && v >= LayoutVersion) &&
        (Library.ListGames().Count > 0 || Directory.Exists(Path.Combine(Paths.Home, "modlist-folders")) || Directory.Exists(Path.Combine(Paths.Home, "mods")));

    /// <summary>
    /// Brings the data folder to the current layout. Call once the game integrations are loaded (it needs each game's
    /// layout). Safe to call again: it does nothing once done.
    /// </summary>
    public DirectoryMigrationReport UpgradeDirectories(IProgress<JobProgress>? progress = null)
    {
        if (File.Exists(LayoutVersionFile) && int.TryParse(File.ReadAllText(LayoutVersionFile).Trim(), out var version) && version >= LayoutVersion)
        {
            return new DirectoryMigrationReport(true, [], []);
        }

        var moved = new List<string>();
        var problems = new List<string>();
        void Step(string name, Action action)
        {
            progress?.Report(new JobProgress("layout", 0, 0, name));
            try
            {
                action();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ModItException or JsonException or InvalidOperationException)
            {
                problems.Add($"{name}: {ex.Message}");
            }
        }

        Step("Games folder name", () =>
        {
            // The old "games" and the new "Games" are one folder to Windows: give it its new name (paths still match).
            if (new DirectoryInfo(Paths.Home).EnumerateDirectories().FirstOrDefault(d => d.Name.Equals(GamesFolderName, StringComparison.OrdinalIgnoreCase)) is { } dir &&
                dir.Name != GamesFolderName)
            {
                var temp = Path.Combine(Paths.Home, GamesFolderName + ".renaming");
                Directory.Move(dir.FullName, temp);
                Directory.Move(temp, GamesRoot);
            }
        });
        Step("Managed games", () => MoveManagedGames(moved));
        Step("Stored mods read-only", () => ContentStore.MakeImmutable(Paths.StagingDir)); // the shared, authoritative copies
        Step("Modlist game folders", () => MoveOldGameCopies(moved));
        Step("Old mods view", RemoveOldModsView);
        Step("Modlist folders", () =>
        {
            foreach (var game in Library.ListGames())
            {
                if (!GameDefinition.FromJson(game.DefinitionJson).Managed)
                {
                    GameDirectory(game, create: true);
                }

                foreach (var installation in Library.ListInstallations(game.Id))
                {
                    foreach (var profile in Library.ListProfiles(installation.Id))
                    {
                        try
                        {
                            // The folder and its mods; a game copy is made at the modlist's next deploy (not all at once now).
                            EnsureModlistDirectory(game, installation, profile, gameCopy: false, null, CancellationToken.None);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ModItException)
                        {
                            problems.Add($"{game.DisplayName} / {profile.Name}: {ex.Message}");
                        }
                    }
                }
            }
        });

        if (problems.Count == 0)
        {
            File.WriteAllText(LayoutVersionFile, LayoutVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return new DirectoryMigrationReport(false, moved, problems);
    }

    /// <summary>
    /// games\&lt;type&gt;\Instances\&lt;name&gt; → Games\&lt;type&gt;\&lt;name&gt; and games\&lt;type&gt;\Install → runtimes\&lt;type&gt;\Install, then
    /// every saved path (installations, their roots, the game's saved launch settings) follows. What the game's own
    /// launcher saved follows at the next start (<see cref="FollowMovedFolders"/>).
    /// </summary>
    private void MoveManagedGames(List<string> moved)
    {
        var oldGames = GamesRoot; // the old "games" (renamed to "Games" just before: one folder to Windows)
        if (!Directory.Exists(oldGames))
        {
            return;
        }

        foreach (var typeFolder in Directory.GetDirectories(oldGames))
        {
            var name = Path.GetFileName(typeFolder);
            var instances = Path.Combine(typeFolder, "Instances");
            var install = Path.Combine(typeFolder, "Install");
            if (!Directory.Exists(instances) && !Directory.Exists(install))
            {
                continue; // a game folder of the new layout
            }

            if (Directory.Exists(install))
            {
                var to = Path.Combine(Paths.Home, "runtimes", name, "Install");
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                if (!Directory.Exists(to))
                {
                    Directory.Move(install, to);
                    moved.Add($"{install} → {to}");
                }
            }

            if (Directory.Exists(instances))
            {
                foreach (var instance in Directory.GetDirectories(instances))
                {
                    var leaf = Path.GetFileName(instance);
                    var to = UniqueChild(typeFolder, SafeName(leaf is "Install" or "Instances" ? leaf + " modlist" : leaf), except: null);
                    Directory.Move(instance, to); // the same folder tree: a rename
                    moved.Add($"{instance} → {to}");
                    File.WriteAllText(Path.Combine(to, ".modit-moved-from"), instance); // so the saved paths can follow, even after an interruption
                }

                if (!Directory.EnumerateFileSystemEntries(instances).Any())
                {
                    Directory.Delete(instances);
                }
            }
        }

        // The saved paths follow what is on disk now (also after an interruption between moving and here).
        var moves = new List<(string From, string To)>();
        foreach (var typeFolder in Directory.GetDirectories(oldGames))
        {
            var name = Path.GetFileName(typeFolder);
            var runtime = Path.Combine(Paths.Home, "runtimes", name, "Install");
            if (Directory.Exists(runtime))
            {
                moves.Add((Path.Combine(typeFolder, "Install"), runtime));
            }

            foreach (var instance in Directory.GetDirectories(typeFolder))
            {
                var note = Path.Combine(instance, ".modit-moved-from");
                if (File.Exists(note))
                {
                    moves.Add((File.ReadAllText(note).Trim(), instance));
                }
            }
        }

        RewriteSavedPaths(moves);
        foreach (var (_, to) in moves)
        {
            File.Delete(Path.Combine(to, ".modit-moved-from"));
        }
    }

    /// <summary>
    /// The launcher's entry for each of this type's installations (the objects its start edits, e.g. a launcher profile) may
    /// still name the folders from before the move: they're pointed at where the installation and its runtime are now. All of
    /// them, not only the one being started, as they share the launcher and any can be picked there.
    /// </summary>
    private void FollowMovedFolders(GameTypeDescriptor type, string allowed)
    {
        var old = Path.Combine(GamesRoot, type.ManagedFolder!);
        var oldInstances = Path.Combine(old, "Instances") + Path.DirectorySeparatorChar;
        foreach (var game in Library.ListGames())
        {
            var definition = GameDefinition.FromJson(game.DefinitionJson);
            if (game.PluginId != type.PluginId || definition.GameType != type.GameType || definition is not { Managed: true, Launch: { } launch } ||
                Library.ListInstallations(game.Id).FirstOrDefault() is not { } installation)
            {
                continue;
            }

            var here = Path.GetFullPath(installation.RootPath);
            string Follow(string text)
            {
                if (!Path.IsPathFullyQualified(text) || !string.Equals(Relocated(text, here, old), text, StringComparison.Ordinal))
                {
                    return text; // no path, or already in the installation's folder
                }

                var full = Path.GetFullPath(text);
                if (full.StartsWith(oldInstances, StringComparison.OrdinalIgnoreCase))
                {
                    var name = full[oldInstances.Length..].Split(Path.DirectorySeparatorChar)[0];
                    return name.Length == 0 ? text : Relocated(text, oldInstances + name, here);
                }

                return Relocated(text, Path.Combine(old, "Install"), Path.Combine(ManagedRoot(type), "Install"));
            }

            foreach (var edit in launch.Before.Where(e => e.Pointer.Count > 1 && Path.GetFullPath(e.File).StartsWith(allowed, StringComparison.OrdinalIgnoreCase))
                         .DistinctBy(e => (e.File, string.Join('\n', e.Pointer.SkipLast(1)))))
            {
                JsonFileEdit.ChangeTexts(edit.File, edit.Pointer.SkipLast(1).ToList(), Follow);
            }
        }
    }

    /// <summary>Old game copies (modlist-folders, or "ModIt Modlist Folders" on a game's drive) → each modlist's "root".</summary>
    private void MoveOldGameCopies(List<string> moved)
    {
        var bases = new List<string> { Path.Combine(Paths.Home, "modlist-folders") };
        foreach (var game in Library.ListGames())
        {
            foreach (var installation in Library.ListInstallations(game.Id))
            {
                if (Path.GetPathRoot(Path.GetFullPath(installation.RootPath)) is { } drive)
                {
                    bases.Add(Path.Combine(drive, ModlistFoldersOnDrive));
                }
            }
        }

        var profiles = Library.ListGames().SelectMany(g => Library.ListInstallations(g.Id).SelectMany(i => Library.ListProfiles(i.Id).Select(p => (Game: g, Installation: i, Profile: p)))).ToList();
        foreach (var folder in bases.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists).SelectMany(Directory.GetDirectories).SelectMany(Directory.GetDirectories))
        {
            if (!File.Exists(Path.Combine(folder, ModlistFolderMarker)) || folder.EndsWith(Partial, StringComparison.Ordinal))
            {
                continue;
            }

            var leaf = Path.GetFileName(folder);
            var open = leaf.LastIndexOf('[');
            var tag = open >= 0 && leaf.EndsWith(']') ? leaf[(open + 1)..^1] : null;
            if (tag is null || profiles.FirstOrDefault(x => x.Profile.Uid.EndsWith(tag, StringComparison.Ordinal)) is not { Profile: not null } owner)
            {
                continue; // no modlist of ours: left where it is
            }

            EnsureModlistDirectory(owner.Game, owner.Installation, owner.Profile, gameCopy: false, null, CancellationToken.None);
            var target = Path.Combine(ModlistDirectory(owner.Game, owner.Installation, owner.Profile), RootFolderName);
            if (Directory.Exists(target))
            {
                continue; // done earlier
            }

            if (!SameVolume(folder, Path.GetDirectoryName(target)!))
            {
                continue; // another drive: rebuilt in place at its next deploy, which then removes the old one (keeping the person's own files)
            }

            Directory.Move(folder, target);
            moved.Add($"{folder} → {target}");
            RelocateReferences(owner.Installation, folder, target);
        }

        foreach (var root in bases.Where(Directory.Exists))
        {
            foreach (var dir in Directory.GetDirectories(root).Where(d => !Directory.EnumerateFileSystemEntries(d).Any()))
            {
                Directory.Delete(dir);
            }

            if (!Directory.EnumerateFileSystemEntries(root).Any())
            {
                Directory.Delete(root);
            }
        }
    }

    /// <summary>The old mods view (folder links to the store): the links and its readmes go; what they showed stays.</summary>
    private void RemoveOldModsView()
    {
        var mods = Path.Combine(Paths.Home, "mods");
        if (!Directory.Exists(mods))
        {
            return;
        }

        foreach (var game in Directory.GetDirectories(mods))
        {
            foreach (var entry in new DirectoryInfo(game).EnumerateDirectories())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    entry.Delete(); // the link only
                }
            }

            File.Delete(Path.Combine(game, "About this folder.txt"));
            if (!Directory.EnumerateFileSystemEntries(game).Any())
            {
                Directory.Delete(game);
            }
        }

        if (!Directory.EnumerateFileSystemEntries(mods).Any())
        {
            Directory.Delete(mods);
        }
    }

    /// <summary>After folders moved: every saved path into them (installations, roots, game definitions) points at the new place.</summary>
    private void RewriteSavedPaths(IReadOnlyList<(string From, string To)> moves)
    {
        if (moves.Count == 0)
        {
            return;
        }

        string Rewrite(string text)
        {
            foreach (var (from, to) in moves.OrderByDescending(m => m.From.Length))
            {
                // As it appears in JSON (backslashes escaped) and as a plain path.
                var jsonFrom = JsonSerializer.Serialize(Path.GetFullPath(from))[1..^1];
                var jsonTo = JsonSerializer.Serialize(Path.GetFullPath(to))[1..^1];
                text = text.Replace(jsonFrom, jsonTo, StringComparison.OrdinalIgnoreCase);
            }

            return text;
        }

        foreach (var game in Library.ListGames())
        {
            var definition = Rewrite(game.DefinitionJson);
            if (!string.Equals(definition, game.DefinitionJson, StringComparison.Ordinal))
            {
                Library.UpdateGameDefinition(game.Id, definition);
            }

            foreach (var installation in Library.ListInstallations(game.Id))
            {
                var rootPath = installation.RootPath;
                foreach (var (from, to) in moves)
                {
                    rootPath = Relocated(rootPath, from, to);
                }

                var roots = Rewrite(installation.RootsJson);
                if (!string.Equals(rootPath, installation.RootPath, StringComparison.Ordinal) || !string.Equals(roots, installation.RootsJson, StringComparison.Ordinal))
                {
                    Library.UpdateInstallationPaths(installation.Id, rootPath, roots);
                }
            }
        }
    }
}
