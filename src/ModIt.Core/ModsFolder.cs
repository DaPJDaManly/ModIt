using ModIt.Storage;

namespace ModIt.Core;

/// <summary>
/// A game's mods folder: one folder per installed mod, named after it, to look through its files. ModIt keeps mods in
/// its store under ids (store\staging\&lt;id&gt;\&lt;root&gt;\…); this folder shows each one under its own name, as a
/// folder link (a junction: nothing is copied, it takes no space). It's made again every time it's opened, so it's
/// always current; inside each mod, the folders are its roots (e.g. "data" for the game's data folder, "game" for files
/// next to the game's program).
/// </summary>
public sealed partial class ModItApp
{
    public const string ModsFolderReadme = "About this folder.txt";

    /// <summary>Makes (or remakes) the game's mods folder and returns it.</summary>
    public string MakeModsFolder(string gameId)
    {
        var game = ResolveGame(gameId);
        var folder = Path.Combine(Paths.Home, "mods", SafeName(game.DisplayName));
        Directory.CreateDirectory(folder);

        // Last time's links go (only links: a link's removal leaves the mod it showed alone), then today's are made.
        foreach (var entry in new DirectoryInfo(folder).EnumerateDirectories())
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                entry.Delete();
            }
        }

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var failed = 0;
        foreach (var mod in Library.ListMods(game.Id).Where(m => m.Name != GeneratedModName).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase))
        {
            var versions = Library.ListModVersions(mod.Id).ToDictionary(v => v.Id, v => v.Version);
            var stagings = Library.ListStagingsForMod(mod.Id).Where(s => s.State == "ready" && Directory.Exists(Paths.StagingPath(s.Uid))).ToList();
            foreach (var staging in stagings)
            {
                var name = SafeName(stagings.Count == 1 ? mod.Name : $"{mod.Name} ({versions.GetValueOrDefault(staging.ModVersionId, "?")})");
                var unique = name;
                for (var n = 2; !used.Add(unique); n++)
                {
                    unique = $"{name} #{n}"; // the same version installed with other options (e.g. an installer's choices)
                }

                var link = Path.Combine(folder, unique);
                if (Directory.Exists(link) || File.Exists(link) || !Platform.TryCreateJunction(link, Paths.StagingPath(staging.Uid), out _))
                {
                    failed++;
                }
            }
        }

        File.WriteAllText(Path.Combine(folder, ModsFolderReadme),
            $"Each folder here is one of {game.DisplayName}'s installed mods, under its own name.{Environment.NewLine}" +
            $"They're links to ModIt's own copies (nothing is copied, so they take no space). Inside each mod, the folders are{Environment.NewLine}" +
            $"where its files go: \"data\" for the game's data folder, \"game\" for files next to the game's program.{Environment.NewLine}{Environment.NewLine}" +
            $"Look, don't change: add, update or remove mods in ModIt. Changing files here changes ModIt's copy of that mod{Environment.NewLine}" +
            $"(Verify files on the game's page puts it right). ModIt makes this folder again each time you open it." +
            (failed > 0 ? $"{Environment.NewLine}{Environment.NewLine}{failed} mod(s) couldn't be shown here." : ""));
        return folder;
    }
}
