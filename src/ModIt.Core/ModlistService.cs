using System.Text.Json;
using System.Text.Json.Nodes;
using ModIt.Installation;
using ModIt.Modlists;

namespace ModIt.Core;

public enum ImportAvailability
{
    /// <summary>The exact archive (by SHA-256) is already in this ModIt's store.</summary>
    InLibrary,

    /// <summary>Can be downloaded from its original source through an installed source plugin.</summary>
    Download,

    /// <summary>The user must provide the file (e.g. it was a local archive, or no source plugin can fetch it).</summary>
    NeedsFile,
}

public sealed record ImportItem(ModlistMod Mod, ImportAvailability Availability, string? SourcePluginId, string? Detail)
{
    public ModlistFileEntry File => Mod.Files[0];
}

public sealed record ImportPreview(Modlist List, string? TargetGameId, string? GameProblem, IReadOnlyList<ImportItem> Items)
{
    public bool CanImport => TargetGameId is not null;

    public int NeedsFileCount => Items.Count(i => i.Availability == ImportAvailability.NeedsFile);
}

public enum ImportOutcome
{
    Installed,
    Skipped,
    Failed,
}

public sealed record ImportItemResult(string Key, string Version, ImportOutcome Outcome, string? Detail);

public sealed record ModlistImportResult(string ProfileName, IReadOnlyList<ImportItemResult> Items)
{
    public bool Complete => Items.All(i => i.Outcome == ImportOutcome.Installed);

    /// <summary>What happened to a modpack's own files (its configs and extras), when it had any.</summary>
    public PackFilesResult? PackFiles { get; init; }
}

/// <summary>
/// A modpack's own files: those the game shares with modlists (e.g. configs) written into the game folder, the rest
/// (e.g. extra mod files) installed as mods of the new profile; and what couldn't be used.
/// </summary>
public sealed record PackFilesResult(int Written, IReadOnlyList<string> Mods, IReadOnlyList<string> Problems, int LeftOut);

/// <summary>
/// Exports profiles as .mwlist modlists and imports them (MODLIST_FORMAT.md §11). Mod files are never put in the
/// list; they come from the receiver's store, the original source (hash-verified), or a file the user provides.
/// </summary>
public sealed class ModlistService(ModItApp app)
{
    private const string LocalSource = "local";

    /// <summary>Builds a modlist describing a profile, without saving anything.</summary>
    public Modlist Build(string gameId, string profileName, string? listName = null, string? summary = null, string? author = null, string mode = "exact",
        IReadOnlyDictionary<string, string>? recommended = null)
    {
        var game = app.ResolveGame(gameId);
        var profile = app.ResolveProfile(gameId, profileName);
        var gameKey = app.GameKey(gameId) ?? $"{game.PluginId}:{game.GameId}";
        var mods = new List<ModlistMod>();
        var usedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in app.Library.ListProfileMods(profile.Id))
        {
            var staging = app.Library.GetStaging(row.StagingId);
            var archive = app.Library.GetArchive(staging.ArchiveId);
            var provenance = app.Library.GetLatestProvenance(archive.Id);
            var sources = new List<JsonObject>();
            if (provenance is { } p && p.Source != LocalSource)
            {
                var reference = new JsonObject { ["source"] = p.Source };
                if (JsonNode.Parse(p.SourceRef) is JsonObject fields)
                {
                    foreach (var (k, v) in fields)
                    {
                        reference[k] = v?.DeepClone();
                    }
                }

                sources.Add(reference);
            }

            mods.Add(new ModlistMod
            {
                Key = KeyFor(row.ModName, usedKeys),
                Name = row.ModName,
                Version = row.Version,
                Enabled = row.Enabled,
                Priority = (int)row.Priority,
                Files =
                [
                    new ModlistFileEntry
                    {
                        FileName = archive.FileName,
                        Size = archive.Size,
                        Hashes = new ModlistHashes { Sha256 = Hashing.Hex(archive.Sha256) },
                        Sources = sources,
                        Install = new ModlistInstall("game-default", "sha256:" + Hashing.Hex(staging.PlanHash))
                        {
                            // Its installer's options (FOMOD), so importing installs the same files without asking again.
                            Choices = app.StagingFomodChoices(staging.Id) is { } choices
                                ? new JsonObject { ["fomod"] = JsonNode.Parse(ModItApp.ChoicesToJson(choices)) }
                                : null,
                        },
                        // ModIt has no license data for archives, so it never claims redistribution is allowed.
                        Redistribution = "unknown",
                    },
                ],
            });
        }

        var link = app.Library.GetProfileModlistLink(profile.Id);
        var previous = link is { } l ? app.Library.ListModlistRevisions(l.ListUid).LastOrDefault(r => r.Origin == "authored") : null;
        return new Modlist
        {
            Id = previous?.ListUid ?? Guid.NewGuid().ToString(),
            Revision = (previous?.Revision ?? 0) + 1,
            PreviousRevisionHash = previous?.DocHash,
            Name = listName ?? previous?.Name ?? $"{game.DisplayName} — {profile.Name}",
            Summary = summary,
            Authors = author is null ? [] : [new ModlistAuthor(author)],
            CreatedAt = DateTimeOffset.UtcNow,
            Generator = new ModlistGenerator("ModIt", ModItApp.AppVersion),
            Game = new ModlistGame { Id = gameKey, DisplayName = game.DisplayName },
            Mode = mode,
            Mods = mods,
            Order = new ModlistOrder { AssetPriority = mods.OrderBy(m => m.Priority).Select(m => m.Key).ToList() },
            Extensions = WithPluginStates(SettingsExtension(gameId, recommended), profile),
        };
    }

    /// <summary>
    /// Load order entries turned on or off, and the order the user put them in:
    /// { "modit": { "loadOrder": { "File.esp": false }, "pluginOrder": ["File.esp"] } }.
    /// </summary>
    private JsonObject? WithPluginStates(JsonObject? extensions, Storage.ProfileRow profile)
    {
        var states = app.ExportPluginStates(profile);
        var order = app.ExportPluginOrder(profile);
        if (states is null && order is null)
        {
            return extensions;
        }

        extensions ??= [];
        if (extensions["modit"] is not JsonObject own)
        {
            extensions["modit"] = own = [];
        }

        if (states is not null)
        {
            own["loadOrder"] = states;
        }

        if (order is not null)
        {
            own["pluginOrder"] = order;
        }

        return extensions;
    }

    private void ImportPluginChoices(Storage.ProfileRow profile, Modlist list)
    {
        var own = list.Extensions?["modit"] as JsonObject;
        app.ImportPluginStates(profile, own?["loadOrder"]);
        app.ImportPluginOrder(profile, own?["pluginOrder"]);
    }

    /// <summary>
    /// The game's settings that make the setup what it is (e.g. its mod loader and game version), so a friend's import can
    /// create a matching one: { "modit": { "settings": { … } } }. Personal ones (memory) are left out. Null when there are none.
    /// </summary>
    private JsonObject? SettingsExtension(string gameId, IReadOnlyDictionary<string, string>? recommended)
    {
        var game = app.ResolveGame(gameId);
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        var type = app.Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == definition.GameType);
        var settings = new JsonObject();
        foreach (var (key, value) in definition.Settings.Where(s => type?.Settings.FirstOrDefault(d => d.Key == s.Key) is { Kind: not "memory" }))
        {
            settings[key] = value;
        }

        // Recommended values the sharer chose (e.g. memory), applied for whoever imports it.
        foreach (var (key, value) in recommended ?? new Dictionary<string, string>())
        {
            if (type?.Settings.Any(d => d.Key == key) == true && value.Length is > 0 and <= 60)
            {
                settings[key] = value;
            }
        }

        return settings.Count == 0 ? null : new JsonObject { ["modit"] = new JsonObject { ["settings"] = settings } };
    }

    /// <summary>
    /// The mods of a profile a friend couldn't download when importing it as a modlist: ones added from a file, or from a
    /// source that isn't available for this game. Their names, in priority order.
    /// </summary>
    public IReadOnlyList<string> NotDownloadable(string gameId, string profileName)
    {
        var list = Build(gameId, profileName);
        var available = app.Sources.InstallableFor(list.Game.Id).Select(s => s.PluginId).ToHashSet(StringComparer.Ordinal);
        return list.Mods.OrderBy(m => m.Priority)
            .Where(m => !m.Files[0].Sources.Any(s => s["source"]?.GetValue<string>() is { } source && available.Contains(source) && s["package"] is not null))
            .Select(m => m.Name).ToList();
    }

    /// <summary>The game settings a modlist was made with (see SettingsExtension); empty for lists from elsewhere.</summary>
    public static IReadOnlyDictionary<string, string> SettingsIn(Modlist list)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (list.Extensions?["modit"]?["settings"] is JsonObject settings)
        {
            foreach (var (key, value) in settings)
            {
                if (value is JsonValue v && v.TryGetValue<string>(out var s) && key.Length <= 32 && s.Length <= 60)
                {
                    result[key] = s;
                }
            }
        }

        return result;
    }

    /// <summary>A shareable file or folder of a game (as its game type declares), whether it's there now, and its size.</summary>
    public sealed record ShareableChoice(GameShareableFile Entry, bool Exists, long Size, int FileCount);

    private (GameTypeDescriptor? Type, IReadOnlyDictionary<string, string> Roots) TypeAndRoots(string gameId)
    {
        var game = app.ResolveGame(gameId);
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        var type = app.Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == definition.GameType);
        return (type, ModItApp.RootsOf(app.ResolveInstallation(gameId)));
    }

    private static IEnumerable<FileInfo> FilesOf(string full) =>
        File.Exists(full) ? [new FileInfo(full)]
        : Directory.Exists(full) ? new DirectoryInfo(full).EnumerateFiles("*", SearchOption.AllDirectories).Where(f => (f.Attributes & FileAttributes.ReparsePoint) == 0)
        : [];

    /// <summary>The small files or folders that can go with this game's modlists when shared (e.g. game options, mod configs).</summary>
    public IReadOnlyList<ShareableChoice> ShareableFiles(string gameId)
    {
        var (type, roots) = TypeAndRoots(gameId);
        return (type?.ShareableFiles ?? []).Where(e => roots.ContainsKey(e.Root)).Select(e =>
        {
            var files = FilesOf(Path.Combine(roots[e.Root], e.Path)).Take(ModlistFile.MaxSharedFiles + 1).ToList();
            return new ShareableChoice(e, files.Count > 0, files.Sum(f => f.Length), files.Count);
        }).ToList();
    }

    /// <summary>
    /// The chosen shareable files, as "root/relative/path" and their contents. Files over the per-file limit are skipped;
    /// more than the total limit is refused, saying how much there is.
    /// </summary>
    private List<(string Name, byte[] Bytes)> CollectSharedFiles(string gameId, IReadOnlyList<GameShareableFile> chosen)
    {
        var (type, roots) = TypeAndRoots(gameId);
        var result = new List<(string, byte[])>();
        long total = 0;
        foreach (var entry in chosen.Where(c => type?.ShareableFiles.Contains(c) == true && roots.ContainsKey(c.Root)))
        {
            var root = Path.GetFullPath(roots[entry.Root]);
            foreach (var file in FilesOf(Path.Combine(root, entry.Path)).Where(f => f.Length <= ModlistFile.MaxSharedFileBytes))
            {
                var full = Path.GetFullPath(file.FullName);
                if (!full.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                total += file.Length;
                if (total > ModlistFile.MaxSharedTotalBytes || result.Count >= ModlistFile.MaxSharedFiles)
                {
                    throw new ModItException($"The files chosen to share are too big together (more than {ModlistFile.MaxSharedTotalBytes / (1024 * 1024)} MB or {ModlistFile.MaxSharedFiles} files). Share fewer of them.");
                }

                result.Add(($"{entry.Root}/{Path.GetRelativePath(root, full).Replace('\\', '/')}", File.ReadAllBytes(full)));
            }
        }

        return result;
    }

    /// <summary>
    /// Puts the files a shared modlist carries (see Export) into the game's folder, only where the game type allows
    /// sharing files (e.g. options.txt, config/). Returns how many were written.
    /// </summary>
    public int ApplySharedFiles(string gameId, string modlistPath)
    {
        var (type, roots) = TypeAndRoots(gameId);
        var written = 0;
        foreach (var (name, bytes) in ModlistFile.ReadFiles(modlistPath))
        {
            var slash = name.IndexOf('/');
            if (slash <= 0 || type is null)
            {
                continue;
            }

            var (rootId, rel) = (name[..slash], name[(slash + 1)..]);
            if (!roots.TryGetValue(rootId, out var rootPath)
                || !type.ShareableFiles.Any(e => e.Root == rootId && (string.Equals(rel, e.Path, StringComparison.OrdinalIgnoreCase) || rel.StartsWith(e.Path + "/", StringComparison.OrdinalIgnoreCase))))
            {
                continue; // not something this game shares
            }

            var root = Path.GetFullPath(rootPath);
            var target = Path.GetFullPath(Path.Combine(root, rel));
            if (!target.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var temp = target + ".modit-tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, target, overwrite: true);
            written++;
        }

        return written;
    }

    /// <summary>Builds the modlist, records it as the profile's next revision, and writes it to <paramref name="path"/>.</summary>
    public Modlist Export(string gameId, string profileName, string path, string? listName = null, string? summary = null, string? author = null,
        IReadOnlyList<GameShareableFile>? files = null, IReadOnlyDictionary<string, string>? recommended = null)
    {
        var list = Build(gameId, profileName, listName, summary, author, recommended: recommended);
        var shared = files is { Count: > 0 } ? CollectSharedFiles(gameId, files) : [];
        if (shared.Count > 0)
        {
            ModlistFile.WriteContainer(list, path, shared);
        }
        else
        {
            ModlistFile.Write(list, path);
        }
        Remember(list, "authored");
        app.Library.LinkProfileToModlist(app.ResolveProfile(gameId, profileName).Id, list.Id, list.Revision);
        return list;
    }

    public ImportPreview Preview(Modlist list)
    {
        var game = app.Library.ListGames().FirstOrDefault(g => app.GameKey(g.GameId) == list.Game.Id);
        string? gameProblem = null;
        if (game is null)
        {
            gameProblem = $"This modlist is for {list.Game.DisplayName ?? list.Game.Id}, which isn't added in ModIt yet. Add the game first.";
        }

        var downloadable = app.Sources.InstallableFor(list.Game.Id).Select(s => s.PluginId).ToHashSet(StringComparer.Ordinal);
        var items = new List<ImportItem>();
        foreach (var mod in list.Mods.OrderBy(m => m.Priority))
        {
            var file = mod.Files[0];
            var sha = file.Hashes?.Sha256;
            var stored = sha is null ? null : app.Library.FindArchive(Hashing.FromHex(sha));
            if (stored is not null && System.IO.File.Exists(app.Paths.ArchivePath(sha!.ToLowerInvariant())))
            {
                items.Add(new ImportItem(mod, ImportAvailability.InLibrary, null, null));
                continue;
            }

            var source = file.Sources.FirstOrDefault(s => s["source"]?.GetValue<string>() is { } name && downloadable.Contains(name) && s["package"] is not null);
            if (source is not null)
            {
                items.Add(new ImportItem(mod, ImportAvailability.Download, source["source"]!.GetValue<string>(), null));
                continue;
            }

            var detail = file.Sources.Count == 0
                ? $"Was installed from a local file ('{file.FileName}'). Provide the same file."
                : $"No installed source can download it ({string.Join(", ", file.Sources.Select(s => s["source"]?.ToString()))}). Provide '{file.FileName}'.";
            items.Add(new ImportItem(mod, ImportAvailability.NeedsFile, null, detail));
        }

        return new ImportPreview(list, game?.GameId, gameProblem, items);
    }

    /// <summary>
    /// Creates a new profile from a modlist. Every archive is checked against the list's SHA-256 (in exact mode,
    /// or for the listed version); a mismatch fails that mod instead of installing a different file.
    /// </summary>
    public ModlistImportResult Import(ImportPreview preview, string profileName, IReadOnlyDictionary<string, string>? providedFiles = null,
        IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var gameId = preview.TargetGameId ?? throw new ModItException(preview.GameProblem ?? "No target game.");
        var list = preview.List;
        app.CreateProfile(gameId, profileName);
        var gameKey = list.Game.Id;
        var results = new List<ImportItemResult>();
        var downloadDir = Path.Combine(app.Paths.TempDir, "downloads", Storage.Ids.New());
        Directory.CreateDirectory(downloadDir);
        try
        {
            var n = 0;
            foreach (var item in preview.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new JobProgress("import", ++n, preview.Items.Count, item.Mod.Key));
                results.Add(ImportOne(item, gameId, gameKey, list.Mode, profileName, providedFiles, downloadDir, cancellationToken));
            }
        }
        finally
        {
            ContentStore.DeleteDirectoryPublic(downloadDir);
        }

        ImportPluginChoices(app.ResolveProfile(gameId, profileName), list);
        Remember(list, "imported");
        app.Library.LinkProfileToModlist(app.ResolveProfile(gameId, profileName).Id, list.Id, list.Revision);
        return new ModlistImportResult(profileName, results);
    }

    /// <summary>
    /// Brings an existing profile in line with a newer version of its modlist, in place: each mod of the list is
    /// installed (at the listed version, checked as on import) or kept, mods the list no longer has are taken out of the
    /// profile (they stay installed), and the order becomes the list's. Nothing is deployed.
    /// </summary>
    public ModlistImportResult Update(ImportPreview preview, string profileName, IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var gameId = preview.TargetGameId ?? throw new ModItException(preview.GameProblem ?? "No target game.");
        var list = preview.List;
        var profile = app.ResolveProfile(gameId, profileName);
        var results = new List<ImportItemResult>();
        var downloadDir = Path.Combine(app.Paths.TempDir, "downloads", Storage.Ids.New());
        Directory.CreateDirectory(downloadDir);
        try
        {
            var n = 0;
            foreach (var item in preview.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new JobProgress("update", ++n, preview.Items.Count, item.Mod.Key));
                results.Add(ImportOne(item, gameId, list.Game.Id, list.Mode, profileName, null, downloadDir, cancellationToken));
            }
        }
        finally
        {
            ContentStore.DeleteDirectoryPublic(downloadDir);
        }

        // Only when every mod is in: a partly failed update keeps the mods the old version had.
        if (results.All(r => r.Outcome == ImportOutcome.Installed))
        {
            var wanted = list.Mods.OrderBy(m => m.Priority).Select(LocalName).ToList();
            foreach (var row in app.Library.ListProfileMods(profile.Id).Where(r => !wanted.Contains(r.ModName, StringComparer.OrdinalIgnoreCase)).ToList())
            {
                app.RemoveModFromProfile(gameId, profileName, row.ModName);
            }

            for (var i = 0; i < wanted.Count; i++)
            {
                app.MoveMod(gameId, profileName, wanted[i], i);
            }

            ImportPluginChoices(profile, list);
            Remember(list, "imported");
            app.Library.LinkProfileToModlist(profile.Id, list.Id, list.Revision);
        }

        return new ModlistImportResult(profileName, results);
    }

    private ImportItemResult ImportOne(ImportItem item, string gameId, string gameKey, string listMode, string profile,
        IReadOnlyDictionary<string, string>? providedFiles, string downloadDir, CancellationToken cancellationToken)
    {
        var mod = item.Mod;
        var file = item.File;
        // null in a starter entry: the newest file is installed as it comes, and exporting the profile records its SHA-256.
        var expected = file.Hashes?.Sha256?.ToLowerInvariant();
        var exact = (mod.VersionPolicy ?? (listMode == "exact" ? "exact" : "latest")) == "exact";
        string archivePath;
        var version = mod.Version;
        string? note = null;
        ArchiveOrigin? origin = null;
        string? packageHint = null;
        try
        {
            switch (item.Availability)
            {
                case ImportAvailability.InLibrary:
                    archivePath = app.Paths.ArchivePath(expected!);
                    break;

                case ImportAvailability.Download:
                {
                    var source = file.Sources.First(s => s["source"]?.GetValue<string>() == item.SourcePluginId);
                    var package = source["package"]!.GetValue<string>();
                    PackageRelease release;
                    try
                    {
                        release = app.Sources.Resolve(item.SourcePluginId!, gameKey, package, expected is null ? null : mod.Version, cancellationToken, app.SettingsOf(gameId));
                    }
                    catch (ModItException) when (!exact)
                    {
                        release = app.Sources.Resolve(item.SourcePluginId!, gameKey, package, null, cancellationToken, app.SettingsOf(gameId));
                        note = $"version {mod.Version} is no longer available; installed {release.Version}";
                    }

                    // The listed version isn't made for this modlist's loader or game version (e.g. a Fabric build): when the site
                    // has one that is, that's installed instead, without asking.
                    if (release.Fits == false)
                    {
                        try
                        {
                            var fitting = app.Sources.Resolve(item.SourcePluginId!, gameKey, package, null, cancellationToken, app.SettingsOf(gameId));
                            if (fitting.Fits != false)
                            {
                                note = $"version {mod.Version} isn't made for this modlist's loader or game version; installed {fitting.Version}, which is";
                                release = fitting;
                            }
                        }
                        catch (ModItException)
                        {
                            // no fitting version on the site: the listed one is installed
                        }
                    }

                    archivePath = app.Sources.Download(item.SourcePluginId!, gameKey, release, downloadDir, null, cancellationToken, app.SettingsOf(gameId));
                    version = release.Version;
                    if (expected is not null && release.Version == mod.Version && !HashMatches(archivePath, expected))
                    {
                        return new ImportItemResult(mod.Key, mod.Version, ImportOutcome.Failed,
                            "the downloaded file doesn't match the modlist's SHA-256 (the source may have changed it); not installed");
                    }

                    packageHint = $"{package}-{release.Version}";
                    origin = new ArchiveOrigin(item.SourcePluginId!, JsonSerializer.Serialize(new { package, version = release.Version }), "direct");
                    break;
                }

                default:
                    if (providedFiles is null || !providedFiles.TryGetValue(mod.Key, out var provided))
                    {
                        return new ImportItemResult(mod.Key, mod.Version, ImportOutcome.Skipped, item.Detail);
                    }

                    if (expected is null)
                    {
                        return new ImportItemResult(mod.Key, mod.Version, ImportOutcome.Failed,
                            "this modlist doesn't give the file's SHA-256, so a file you provide can't be checked; install its source plugin to download it instead");
                    }

                    if (!HashMatches(provided, expected))
                    {
                        return new ImportItemResult(mod.Key, mod.Version, ImportOutcome.Failed, $"'{Path.GetFileName(provided)}' isn't the file this modlist expects (SHA-256 differs)");
                    }

                    archivePath = provided;
                    break;
            }

            var fomodChoices = ModItApp.ChoicesFromJson(file.Install?.Choices?["fomod"]?.ToJsonString());
            var installed = app.InstallMod(gameId, archivePath, LocalName(mod), version, null, cancellationToken, packageHint, origin, fomodChoices: fomodChoices);
            var planHash = "sha256:" + Hashing.Hex(installed.Staging.PlanHash);
            if (file.Install?.PlanHash is { } listed && listed != planHash)
            {
                note = (note is null ? "" : note + "; ") + "files were laid out differently than on the sharer's PC (different game plugin version?)";
            }

            app.AddModToProfile(gameId, profile, LocalName(mod), version, mod.Enabled);
            return new ImportItemResult(mod.Key, version, ImportOutcome.Installed, note);
        }
        catch (Exception ex) when (ex is ModItException or IOException or InvalidDataException or Archives.UnsafeArchiveException)
        {
            return new ImportItemResult(mod.Key, mod.Version, ImportOutcome.Failed, ex.Message);
        }
    }

    /// <summary>Sources that say they can import another mod manager's profiles for this game.</summary>
    public IReadOnlyList<ModSourceInfo> ForeignImporters(string gameId) =>
        app.GameKey(gameId) is { } key ? app.Sources.SourcesFor(key).Where(s => s.ProfileImportLabel is not null).ToList() : [];

    /// <summary>
    /// Reads another manager's profile (a mods.yml, or an exported .r2z/zip) chosen by the user. Only that file is
    /// copied (or the export extracted with the usual archive checks) into a private temp folder for the source plugin.
    /// </summary>
    public ForeignProfile ReadForeignProfile(string gameId, string sourcePluginId, string path, CancellationToken cancellationToken = default) =>
        ReadForeignProfileFor(app.GameKey(gameId) ?? throw new ModItException("This game has no mod sources."), sourcePluginId, path, cancellationToken);

    /// <summary>Sources that can import another manager's profile or a modpack for a game type (before any installation exists).</summary>
    public IReadOnlyList<ModSourceInfo> ForeignImportersFor(GameTypeDescriptor type) =>
        app.Sources.SourcesFor(type.Key).Where(s => s.ProfileImportLabel is not null).ToList();

    /// <summary>Reads another manager's profile or a modpack for a game type ("pluginId:gameType"), e.g. to create a new installation for it.</summary>
    public ForeignProfile ReadForeignProfileFor(string gameKey, string sourcePluginId, string path, CancellationToken cancellationToken = default)
    {
        var temp = Path.Combine(app.Paths.TempDir, "foreign-" + Storage.Ids.New());
        try
        {
            var isProfileFile = Path.GetExtension(path).Equals(".yml", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(path).Equals(".yaml", StringComparison.OrdinalIgnoreCase);
            if (isProfileFile)
            {
                if (new FileInfo(path).Length > 4 * 1024 * 1024)
                {
                    throw new ModItException("That profile file is unexpectedly large.");
                }

                Directory.CreateDirectory(temp);
                System.IO.File.Copy(path, Path.Combine(temp, "mods.yml"));
            }
            else
            {
                Archives.SafeArchiveExtractor.Extract(path, temp, new Archives.ExtractionLimits { MaxTotalBytes = 2L * 1024 * 1024 * 1024, MaxEntries = 50_000 }, cancellationToken);
            }

            var profile = app.Sources.ReadForeignProfile(sourcePluginId, gameKey, temp, cancellationToken);
            // A pack archive is kept track of, so its own files (FileFolders) can be copied when importing it.
            return isProfileFile ? profile with { FileFolders = [] } : profile with { SourceArchive = Path.GetFullPath(path) };
        }
        finally
        {
            ContentStore.DeleteDirectoryPublic(temp);
        }
    }

    /// <summary>Installs another manager's profile into a new ModIt profile (packages and their dependencies from the source).</summary>
    public ModlistImportResult ImportForeignProfile(string gameId, string sourcePluginId, ForeignProfile profile, string profileName,
        IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        app.CreateProfile(gameId, profileName);
        var results = new List<ImportItemResult>();
        var n = 0;
        foreach (var mod in profile.Mods)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new JobProgress("import", ++n, profile.Mods.Count, mod.PackageId));
            try
            {
                var installed = app.InstallFromSource(gameId, sourcePluginId, mod.PackageId, mod.Version is "" ? null : mod.Version, profileName, null, cancellationToken); // "" = newest compatible
                var top = installed.Steps.LastOrDefault(s => !s.Dependency) ?? installed.Steps[^1]; // the source may name it differently
                if (!mod.Enabled)
                {
                    app.SetModEnabled(gameId, profileName, top.PackageId, false);
                }

                results.Add(new ImportItemResult(top.PackageId, top.Version, ImportOutcome.Installed, null));
            }
            catch (ModItException ex)
            {
                results.Add(new ImportItemResult(mod.PackageId, mod.Version, ImportOutcome.Failed, ex.Message));
            }
        }

        // Mods the source couldn't offer are listed too, so the result shows everything that's missing.
        results.AddRange(profile.Unavailable.Select(u => new ImportItemResult(u.Name, "", ImportOutcome.Skipped, u.Reason)));
        var packFiles = profile is { FileFolders.Count: > 0, SourceArchive: { } archive } && File.Exists(archive)
            ? ApplyPackFiles(gameId, profileName, profile.Name, archive, profile.FileFolders, progress, cancellationToken)
            : null;
        return new ModlistImportResult(profileName, results) { PackFiles = packFiles };
    }

    /// <summary>Reads another mod manager's folder for this game (its profiles and mods), through the game's integration.</summary>
    public ManagerFolder ReadManagerFolder(string gameId, string folder, CancellationToken cancellationToken = default)
    {
        var (type, _) = TypeAndRoots(gameId);
        if (type?.ManagerImportLabel is null)
        {
            throw new ModItException("This game can't import from other mod managers.");
        }

        if (!Directory.Exists(folder))
        {
            throw new ModItException("That folder doesn't exist.");
        }

        return app.Integrations.ReadManagerFolder(type.PluginId, type.GameType, Path.GetFullPath(folder), cancellationToken);
    }

    /// <summary>
    /// Makes another mod manager's profile a new ModIt profile: each mod's folder (inside <paramref name="folder"/>) is
    /// packed as it is and installed through the game's integration like any archive, then added in the same order
    /// (later wins) and enabled as it was there. The other manager's own files in mod folders are left out. Nothing in
    /// <paramref name="folder"/> is changed. Afterwards the new profile is checked as a deploy would (problems the game
    /// reports, e.g. missing masters, and files two mods both replace), without deploying.
    /// </summary>
    public ManagerImportResult ImportManagerProfile(string gameId, string folder, ManagerFolder read, ManagerProfile profile, string profileName,
        IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        app.CreateProfile(gameId, profileName);
        var root = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        var ignore = read.IgnoreFiles.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var results = new List<ImportItemResult>();
        var work = Path.Combine(app.Paths.TempDir, "manager-" + Storage.Ids.New());
        Directory.CreateDirectory(work);
        try
        {
            var n = 0;
            foreach (var mod in profile.Mods)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new JobProgress("import", ++n, profile.Mods.Count, mod.Name));
                var source = Path.GetFullPath(Path.Combine(folder, mod.Folder));
                if (!source.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(source))
                {
                    results.Add(new ImportItemResult(mod.Name, mod.Version ?? "", ImportOutcome.Failed, "Its folder wasn't found."));
                    continue;
                }

                var files = new DirectoryInfo(source).EnumerateFiles("*", SearchOption.AllDirectories)
                    .Where(f => (f.Attributes & FileAttributes.ReparsePoint) == 0 && !ignore.Contains(f.Name)).ToList();
                if (files.Count == 0)
                {
                    results.Add(new ImportItemResult(mod.Name, mod.Version ?? "", ImportOutcome.Skipped, "Its folder is empty."));
                    continue;
                }

                // Packed without compression (fast; the library keeps it like a downloaded archive), named after the mod.
                var safe = string.Concat(mod.Name.Where(c => !Path.GetInvalidFileNameChars().Contains(c))).Trim();
                var zip = Path.Combine(work, (safe.Length == 0 ? "mod" : safe.Length > 80 ? safe[..80] : safe) + ".zip");
                try
                {
                    using (var archive = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
                    {
                        foreach (var file in files)
                        {
                            System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(archive, file.FullName, Path.GetRelativePath(source, file.FullName).Replace('\\', '/'), System.IO.Compression.CompressionLevel.NoCompression);
                        }
                    }

                    var installed = app.InstallMod(gameId, zip, mod.Name, mod.Version, cancellationToken: cancellationToken);
                    app.AddModToProfile(gameId, profileName, installed.Mod.Name, installed.Version.Version, mod.Enabled);
                    results.Add(new ImportItemResult(installed.Mod.Name, installed.Version.Version, ImportOutcome.Installed,
                        installed.Notes.FirstOrDefault()));
                }
                catch (Exception ex) when (ex is ModItException or IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    results.Add(new ImportItemResult(mod.Name, mod.Version ?? "", ImportOutcome.Failed, ex.Message));
                }
                finally
                {
                    File.Delete(zip);
                }
            }
        }
        finally
        {
            ContentStore.DeleteDirectoryPublic(work);
        }

        // The checks a deploy would run, without deploying.
        IReadOnlyList<GameDiagnostic> problems = [];
        var conflicts = 0;
        try
        {
            var preview = app.PreviewDeploy(gameId, profileName);
            problems = preview.Generated?.Diagnostics.Where(d => d.Severity is "error" or "warning").ToList() ?? [];
            conflicts = preview.Conflicts.Count;
        }
        catch (ModItException)
        {
            // checked again when the profile is opened or deployed
        }

        return new ManagerImportResult(new ModlistImportResult(profileName, results), problems, conflicts);
    }

    /// <summary>
    /// Puts a modpack's own files into the new profile. The pack is extracted again (with the usual archive checks) and
    /// its file folders merged in order. Files where the game type shares files with modlists (e.g. configs) are written
    /// into the game folder, only inside it; everything else goes through the game plugin like any mod archive (so extra
    /// mod files are checked and deployed by ModIt, and can be removed), and files the game doesn't use are left out.
    /// </summary>
    private PackFilesResult ApplyPackFiles(string gameId, string profileName, string? packName, string archive, IReadOnlyList<string> folders,
        IProgress<JobProgress>? progress, CancellationToken cancellationToken)
    {
        progress?.Report(new JobProgress("import", 0, 0, "The pack's own files"));
        var work = Path.Combine(app.Paths.TempDir, "packfiles-" + Storage.Ids.New());
        var extracted = Path.Combine(work, "pack");
        var merged = Path.Combine(work, "files");
        var problems = new List<string>();
        var mods = new List<string>();
        var written = 0;
        var leftOut = 0;
        try
        {
            Archives.SafeArchiveExtractor.Extract(archive, extracted, new Archives.ExtractionLimits { MaxTotalBytes = 2L * 1024 * 1024 * 1024, MaxEntries = 50_000 }, cancellationToken);
            var extractedRoot = Path.GetFullPath(extracted).TrimEnd('\\') + "\\";
            foreach (var folder in folders)
            {
                var from = Path.GetFullPath(Path.Combine(extracted, folder));
                if (!from.StartsWith(extractedRoot, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(from))
                {
                    continue;
                }

                foreach (var file in new DirectoryInfo(from).EnumerateFiles("*", SearchOption.AllDirectories).Where(f => (f.Attributes & FileAttributes.ReparsePoint) == 0))
                {
                    var target = Path.Combine(merged, Path.GetRelativePath(from, file.FullName));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    file.CopyTo(target, overwrite: true); // a later folder wins
                }
            }

            if (!Directory.Exists(merged))
            {
                return new PackFilesResult(0, [], [], 0);
            }

            // 1. Files in the places this game shares with modlists (e.g. configs): written into the game folder.
            var (type, roots) = TypeAndRoots(gameId);
            foreach (var file in Directory.GetFiles(merged, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(merged, file).Replace('\\', '/');
                var entry = type?.ShareableFiles.FirstOrDefault(e => roots.ContainsKey(e.Root) &&
                    (string.Equals(rel, e.Path, StringComparison.OrdinalIgnoreCase) || rel.StartsWith(e.Path + "/", StringComparison.OrdinalIgnoreCase)));
                if (entry is null)
                {
                    continue;
                }

                var root = Path.GetFullPath(roots[entry.Root]);
                var target = Path.GetFullPath(Path.Combine(root, rel));
                if (!target.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(file, target, overwrite: true);
                written++;
            }

            // 2. Everything else: one archive through the game plugin, which splits separate mod files into their own mods.
            var rest = Directory.GetFiles(merged, "*", SearchOption.AllDirectories);
            if (rest.Length > 0)
            {
                var name = string.Concat((packName ?? "Modpack").Where(c => !Path.GetInvalidFileNameChars().Contains(c))).Trim();
                var zip = Path.Combine(work, (name.Length == 0 ? "Modpack" : name.Length > 80 ? name[..80] : name) + " files.zip");
                System.IO.Compression.ZipFile.CreateFromDirectory(merged, zip);
                try
                {
                    var installed = app.InstallMods(gameId, zip, progress, cancellationToken);
                    foreach (var mod in installed.Installed)
                    {
                        app.AddModToProfile(gameId, profileName, mod.Mod.Name);
                        mods.Add(mod.Mod.Name);
                        leftOut += mod.UnmappedFiles.Count;
                    }

                    problems.AddRange(installed.Failed.Select(f => $"{f.File}: {f.Error}"));
                }
                catch (Exception ex) when (ex is ModItException or IOException or InvalidDataException)
                {
                    leftOut += rest.Length;
                    problems.Add(ex.Message);
                }
            }
        }
        catch (Exception ex) when (ex is ModItException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            problems.Add($"The pack's own files couldn't be copied: {ex.Message}");
        }
        finally
        {
            ContentStore.DeleteDirectoryPublic(work);
        }

        return new PackFilesResult(written, mods, problems, leftOut);
    }

    /// <summary>Differences from a modlist (A) to a profile (B): "Added" = only in the profile, "Removed" = only in the list.</summary>
    /// <summary>
    /// A modlist key for a mod name: keys allow only letters, digits, '.', '_' and '-', so "Better Textures" becomes
    /// "Better-Textures". The readable name travels in <see cref="ModlistMod.Name"/>. Unique within one list.
    /// </summary>
    internal static string KeyFor(string modName, HashSet<string> used)
    {
        var chars = modName.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '-').ToArray();
        var key = string.Join('-', new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
        key = key.Length == 0 ? "mod" : key.Length > 120 ? key[..120] : key;
        var candidate = key;
        for (var n = 2; !used.Add(candidate); n++)
        {
            candidate = $"{key}-{n}";
        }

        return candidate;
    }

    /// <summary>The name an imported mod gets in the library: its readable name, or its key when the name is unusable.</summary>
    internal static string LocalName(ModlistMod mod) =>
        string.IsNullOrWhiteSpace(mod.Name) || mod.Name.Length > 200 || mod.Name.Any(char.IsControl) ? mod.Key : mod.Name.Trim();

    /// <summary>Removes a saved or imported modlist (all revisions) from ModIt. Profiles made from it, their mods and .mwlist files stay.</summary>
    public void Delete(string listUid)
    {
        if (!app.Library.DeleteModlist(listUid))
        {
            throw new ModItException("That modlist isn't in your library.");
        }
    }

    public ModlistDiff CompareWithProfile(Modlist list, string gameId, string profileName) =>
        ModlistDiffer.Diff(list, Build(gameId, profileName));

    public IReadOnlyList<Storage.LibraryRepository.ModlistRevisionRow> History(string? listUid = null) => app.Library.ListModlistRevisions(listUid);

    private void Remember(Modlist list, string origin) =>
        app.Library.SaveModlistRevision(list.Id, list.Name, list.Game.Id, origin, list.Revision, ModlistFile.Hash(list), list.PreviousRevisionHash,
            System.Text.Encoding.UTF8.GetString(ModlistFile.ToBytes(list)));

    private static bool HashMatches(string path, string expectedHex) =>
        string.Equals(Hashing.Hex(Hashing.Sha256File(path)), expectedHex, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Another mod manager's profile imported: each mod's outcome, and what the checks found (problems the game reports, file conflicts).</summary>
public sealed record ManagerImportResult(ModlistImportResult Import, IReadOnlyList<GameDiagnostic> Problems, int Conflicts);
