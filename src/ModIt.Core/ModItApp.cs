using System.Text.Json;
using ModIt.Archives;
using ModIt.Installation;
using ModIt.Platform;
using ModIt.Storage;

namespace ModIt.Core;

public sealed class ModItException(string message) : Exception(message)
{
    /// <summary>A mod site only allows this download from its own page (e.g. for free accounts).</summary>
    public bool SiteOnly { get; init; }
}

/// <summary>Optional outside services the core can use (all have safe "not available" defaults).</summary>
public sealed record ModItServices
{
    public IModSources? Sources { get; init; }

    public IGameStoreLocator? Stores { get; init; }

    public IUriLauncher? Launcher { get; init; }

    /// <summary>Test hook: known folders ("LocalAppData", "Documents") used when resolving deploy roots.</summary>
    public IReadOnlyDictionary<string, string>? KnownFolderOverrides { get; init; }

    /// <summary>Test hook: the clock used to decide when a windowless launcher is left over.</summary>
    public TimeProvider? Time { get; init; }
}

/// <summary>
/// Whether a managed installation's programs are running. <see cref="EndedLeftovers"/>: ModIt just closed programs
/// that kept running with no window after the person closed them.
/// </summary>
public sealed record GameRunState(bool Running, bool EndedLeftovers = false)
{
    public static GameRunState NotRunning { get; } = new(false);
}

public sealed class RecoveryRequiredException(IReadOnlyList<TxnRow> interrupted)
    : Exception($"{interrupted.Count} interrupted operation(s) must be recovered first (run 'modit recover').")
{
    public IReadOnlyList<TxnRow> Interrupted { get; } = interrupted;
}

/// <summary>Where an archive came from (recorded as provenance).</summary>
public sealed record ArchiveOrigin(string Source, string SourceRef, string Method);

public sealed record InstallResult(ModRow Mod, ModVersionRow Version, StagingRow Staging, bool ReusedExistingStaging, IReadOnlyList<string> UnmappedFiles, IReadOnlyList<string> Notes);

/// <summary>An archive installed as one mod, or a collection installed as several (with any files that failed).</summary>
public sealed record MultiInstallResult(IReadOnlyList<InstallResult> Installed, IReadOnlyList<(string File, string Error)> Failed);

public sealed record DeploymentPreview(DeploymentPlan Plan, IReadOnlyList<FileConflict> Conflicts)
{
    /// <summary>Files and diagnostics from the game integration (e.g. load order), when it generates any.</summary>
    public GeneratedFiles? Generated { get; init; }
}

public sealed record VerifyReport(
    IReadOnlyList<TxnRow> InterruptedTransactions,
    IReadOnlyList<string> MissingDeployedFiles,
    IReadOnlyList<string> ModifiedDeployedFiles,
    IReadOnlyList<string> CorruptStagings,
    IReadOnlyList<string> RepairActions)
{
    public bool Healthy => InterruptedTransactions.Count == 0 && MissingDeployedFiles.Count == 0 && ModifiedDeployedFiles.Count == 0 && CorruptStagings.Count == 0;
}

/// <summary>
/// Application services façade over storage and the installation engine. UI and CLI talk to this, never to
/// repositories or the engine directly.
/// </summary>
public sealed partial class ModItApp
{
    public const string AppVersion = "0.8.0-alpha";

    /// <summary>ModIt's public project page (sent in the User-Agent so sites can see who is calling).</summary>
    public const string ProjectUrl = "https://github.com/DaPJDaManly/ModIt";

    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(30);
    private readonly DeploymentPlanner _planner;
    private readonly DeploymentExecutor _executor;
    private readonly RecoveryService _recovery;
    private readonly StoreRow _store;

    private ModItApp(ModItPaths paths, IPlatform platform, ICrashInjector crash, IGameIntegrations integrations, ModItServices services)
    {
        Paths = paths;
        Platform = platform;
        Integrations = integrations;
        Sources = services.Sources ?? NoModSources.Instance;
        Stores = services.Stores ?? NoGameStores.Instance;
        _launcher = services.Launcher;
        _time = services.Time ?? TimeProvider.System;
        _knownFolderOverrides = services.KnownFolderOverrides;
        paths.EnsureCreated();

        var libraryDb = new SqliteDatabase(paths.LibraryDb, DatabaseKind.Library);
        var journalDb = new SqliteDatabase(paths.JournalDb, DatabaseKind.Journal);
        libraryDb.Migrate(AppVersion);
        journalDb.Migrate(AppVersion);

        Library = new LibraryRepository(libraryDb);
        paths.OverwriteFolderFor = OverwriteFolderFor; // changed files a deploy takes out go to that modlist's overwrite folder
        Journal = new JournalRepository(journalDb);
        Content = new ContentStore(paths);
        _store = Library.EnsureStore(paths.StoreRoot, platform.GetVolumeId(paths.StoreRoot));
        _planner = new DeploymentPlanner(paths);
        _executor = new DeploymentExecutor(Journal, Library, platform, paths, AppVersion, crash);
        _recovery = new RecoveryService(Journal, Library, _executor);
    }

    public ModItPaths Paths { get; }

    public IPlatform Platform { get; }

    public LibraryRepository Library { get; }

    public JournalRepository Journal { get; }

    public ContentStore Content { get; }

    public IGameIntegrations Integrations { get; }

    public IModSources Sources { get; }

    private ModlistService? _modlists;

    public ModlistService Modlists => _modlists ??= new ModlistService(this);

    private ToolService? _tools;

    /// <summary>Programs people use with their games: downloaded, kept and started by ModIt.</summary>
    public ToolService Tools => _tools ??= new ToolService(this);

    public IGameStoreLocator Stores { get; }

    /// <summary>Starts programs (games, tools, setup programs); null where that isn't available.</summary>
    internal IUriLauncher? ProgramLauncher => _launcher;

    private readonly IUriLauncher? _launcher;
    private readonly TimeProvider _time;

    /// <summary>Per managed folder: since when none of its programs has shown a window, and their CPU time then.</summary>
    private readonly Dictionary<string, (DateTimeOffset Since, TimeSpan Cpu)> _windowless = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How long a managed folder's programs may run with no window (and nearly idle) before they count as left over.</summary>
    public static readonly TimeSpan LeftoverAfter = TimeSpan.FromSeconds(20);
    private readonly IReadOnlyDictionary<string, string>? _knownFolderOverrides;

    public static ModItApp Open(string home, IPlatform platform, ICrashInjector? crash = null, IGameIntegrations? integrations = null, ModItServices? services = null) =>
        new(new ModItPaths(home), platform, crash ?? NoCrashInjector.Instance, integrations ?? NoGameIntegrations.Instance, services ?? new ModItServices());

    /// <summary>Adds a game through an integration's game type and registers its installation folder.</summary>
    public GameRow AddGame(GameTypeDescriptor type, string displayName, string installationRoot, string gameId, IReadOnlyDictionary<string, string>? settings = null)
    {
        var missing = type.RequiredFiles.Where(f => !File.Exists(Path.Combine(installationRoot, f))).ToList();
        if (missing.Count > 0)
        {
            throw new ModItException($"'{installationRoot}' doesn't look like {type.DisplayName}: {string.Join(", ", missing)} not found.");
        }

        var definition = new GameDefinition
        {
            Roots = new Dictionary<string, string>(type.Roots),
            DefaultInstallPlan = InstallPlan.Everything(type.Roots.Keys.First()),
            GameType = type.GameType,
            LaunchUri = type.LaunchUri,
            Settings = CheckSettings(type, settings),
        };
        var game = RegisterGame(gameId, displayName, type.PluginId, definition);
        AddInstallation(gameId, installationRoot, type.SteamAppId is null ? null : "steam", type.SteamAppId);
        GameDirectory(game, create: true); // Games\<Game>, empty until it has a modlist
        return game;
    }

    /// <summary>
    /// ModIt's own folder for a managed game type's runtime (its "Install": e.g. a launcher, Java and game versions),
    /// internal, outside Games. Its installations, one per modlist, are in Games\&lt;type&gt;.
    /// </summary>
    public string ManagedRoot(GameTypeDescriptor type) =>
        Path.Combine(Paths.Home, "runtimes", type.ManagedFolder ?? throw new ModItException($"ModIt can't create {type.DisplayName} installations itself."));

    /// <summary>Where a managed game type's installations (its modlists) are: Games\&lt;type&gt;.</summary>
    public string ManagedInstances(GameTypeDescriptor type) =>
        MarkedFolder(GamesRoot, GameMarker, $"type:{type.PluginId}:{type.GameType}", type.ManagedFolder!, create: true,
            folder => WriteMarker(folder, GameMarker, new GameMarkerData($"type:{type.PluginId}:{type.GameType}", type.ManagedFolder!)));

    /// <summary>
    /// Creates a new installation in ModIt's folder for the game type (Instances/&lt;name&gt;) and registers it. Call
    /// <see cref="SetUpManagedGame"/> next; until that succeeds the installation exists but can't be started.
    /// </summary>
    public GameRow CreateManagedGame(GameTypeDescriptor type, string displayName, string gameId, IReadOnlyDictionary<string, string>? settings = null)
    {
        var name = displayName.Trim();
        if (name.Length is 0 or > 60)
        {
            throw new ModItException("Give the new installation a name of 1–60 characters.");
        }

        var folderName = new string(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
        if (folderName.Length == 0 || folderName.Equals("con", StringComparison.OrdinalIgnoreCase) || folderName.Equals("nul", StringComparison.OrdinalIgnoreCase))
        {
            folderName = "Instance";
        }

        var folder = UniqueChild(ManagedInstances(type), SafeName(folderName), except: null); // Games\<type>\<modlist>
        Directory.CreateDirectory(folder);
        foreach (var sub in type.ModlistLayout?.Folders ?? [])
        {
            Directory.CreateDirectory(Inside(folder, sub)); // the instance's own folders (e.g. mods, config)
        }

        Directory.CreateDirectory(Path.Combine(ManagedRoot(type), "Install"));
        var definition = new GameDefinition
        {
            Roots = new Dictionary<string, string>(type.Roots),
            DefaultInstallPlan = InstallPlan.Everything(type.Roots.Keys.First()),
            GameType = type.GameType,
            Settings = CheckSettings(type, settings),
            Managed = true,
        };
        var game = RegisterGame(gameId, name, type.PluginId, definition);
        AddInstallation(gameId, folder);
        return game;
    }

    /// <summary>
    /// Sets up (or repairs) a managed installation through its integration: downloads and installs what the game needs
    /// into ModIt's folder for the game type, then remembers how to start it. Safe to run again, e.g. after changing settings.
    /// </summary>
    public GameSetupOutcome SetUpManagedGame(string gameId, IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var game = ResolveGame(gameId);
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        if (!definition.Managed)
        {
            throw new ModItException($"{game.DisplayName} wasn't created by ModIt, so ModIt can't set it up.");
        }

        var type = Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == definition.GameType)
                   ?? throw new ModItException("The game's plugin isn't available, so it can't be set up right now.");
        var installation = ResolveInstallation(gameId);
        var install = Path.Combine(ManagedRoot(type), "Install");
        Directory.CreateDirectory(install);
        var outcome = Integrations.Setup(type.PluginId, type.GameType, definition.Settings, game.DisplayName, ManagedInstanceId(game.GameId), install,
            installation.RootPath, progress, cancellationToken);
        var updated = new GameDefinition
        {
            Roots = definition.Roots,
            DefaultInstallPlan = definition.DefaultInstallPlan,
            GameType = definition.GameType,
            LaunchUri = definition.LaunchUri,
            Settings = MergeSettings(type, definition.Settings, outcome.Settings), // e.g. the loader version it installed
            Managed = true,
            Launch = outcome.Launch,
        };
        Library.UpdateGameDefinition(game.Id, updated.ToJson());
        return outcome;
    }

    /// <summary>
    /// Removes a game (or one setup of a grouped game) from ModIt.
    /// <list type="bullet">
    /// <item><paramref name="deleteFolder"/>: deletes its folder too, everything in it (worlds, configs). Only allowed for
    /// installations ModIt created in its own folder; a folder the user chose is never deleted.</item>
    /// <item>Otherwise: everything ModIt deployed there is removed and originals are put back first, then the folder
    /// is left as it is.</item>
    /// </list>
    /// Its profiles and mods go too; mod archives other games use stay. Launcher entries its setup created are removed.
    /// </summary>
    public void RemoveGame(string gameId, bool deleteFolder, IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var game = ResolveGame(gameId);
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        var installations = Library.ListInstallations(game.Id);
        foreach (var installation in installations)
        {
            EnsureNoInterrupted(installation);
        }

        if (deleteFolder)
        {
            var type = Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == definition.GameType);
            var instances = type?.ManagedFolder is null ? null : Path.GetFullPath(ManagedInstances(type)) + Path.DirectorySeparatorChar;
            foreach (var installation in installations)
            {
                var folder = Path.GetFullPath(installation.RootPath);
                if (!definition.Managed || instances is null || !folder.StartsWith(instances, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ModItException($"{game.DisplayName}'s folder wasn't created by ModIt, so ModIt won't delete it. Remove it from ModIt and keep the folder instead.");
                }
            }

            foreach (var installation in installations.Where(i => Directory.Exists(i.RootPath)))
            {
                progress?.Report(new JobProgress("remove", 0, 0, Path.GetFileName(installation.RootPath)));
                try
                {
                    Directory.Delete(installation.RootPath, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    throw new ModItException($"Couldn't delete {installation.RootPath}: {ex.Message} Close the game (and anything else using the folder), then try again.");
                }
            }
        }
        else if (installations.Any(i => Library.FindDeployment(i.Id) is not null))
        {
            Purge(gameId, progress, cancellationToken); // leave the folder as it was before ModIt
        }

        foreach (var edit in definition.Launch?.OnRemove ?? [])
        {
            JsonFileEdit.Remove(edit.File, edit.Pointer);
        }

        // Its folder in Games, with its modlist folders (ModIt's, made for it; the app asked first). Not for a managed
        // type: its folder holds the type's other installations.
        var gameFolder = definition.Managed ? null : GameDirectory(game, create: false);

        foreach (var staging in Library.DeleteGame(game.Id))
        {
            Content.DiscardStaging(staging);
        }

        if (gameFolder is not null && File.Exists(Path.Combine(gameFolder, GameMarker)))
        {
            DeleteFolderQuietly(gameFolder);
        }
    }

    /// <summary>
    /// The game type's official pictures, found by its integration in the files the game downloaded into ModIt's folder
    /// for it (e.g. the title screen once the game has been started once). Null when there are none (yet).
    /// </summary>
    public GameArtworkFiles? OfficialArtwork(GameTypeDescriptor type, CancellationToken cancellationToken = default)
    {
        if (!type.ArtworkFromGameFiles || type.ManagedFolder is null)
        {
            return null;
        }

        var install = Path.Combine(ManagedRoot(type), "Install");
        return Directory.Exists(install) ? Integrations.GameArtwork(type.PluginId, type.GameType, install, cancellationToken) : null;
    }

    /// <summary>A stable id for a managed installation (letters, digits, '-'), e.g. for a launcher profile key.</summary>
    public static string ManagedInstanceId(string gameId)
    {
        var id = new string(gameId.Select(c => char.IsAsciiLetterOrDigit(c) ? char.ToLowerInvariant(c) : '-').ToArray()).Trim('-');
        return "modit-" + (id.Length == 0 ? "instance" : id.Length > 40 ? id[..40] : id);
    }

    /// <summary>"pluginId:gameType" of a game, or null for games not added through an integration.</summary>
    public string? GameKey(string gameId)
    {
        var game = ResolveGame(gameId);
        var type = GameDefinition.FromJson(game.DefinitionJson).GameType;
        return type is null ? null : $"{game.PluginId}:{type}";
    }

    /// <summary>The game's settings (e.g. mod loader and game version), passed to its plugin and to mod sources.</summary>
    public IReadOnlyDictionary<string, string> SettingsOf(string gameId) => GameDefinition.FromJson(ResolveGame(gameId).DefinitionJson).Settings;

    /// <summary>
    /// What mod sources are told about the game: its settings, plus "contentType" when browsing something other than
    /// mods (e.g. "shader", "resourcepack").
    /// </summary>
    public IReadOnlyDictionary<string, string> SourceContext(string gameId, string? contentType = null)
    {
        var context = new Dictionary<string, string>(SettingsOf(gameId));
        if (GameFileVersion(gameId) is { } version)
        {
            context[ModSourcesExtensions.GameFileVersionKey] = version;
        }

        if (contentType is not (null or "mod"))
        {
            context["contentType"] = contentType;
        }

        return context;
    }

    /// <summary>Reads a program's version ("1.6.1170"); null when it has none. Tests replace it.</summary>
    public Func<string, string?> ReadFileVersion { get; set; } = path =>
        System.Diagnostics.FileVersionInfo.GetVersionInfo(path) is { FileMajorPart: var major, FileMinorPart: var minor, FileBuildPart: var build } && (major, minor, build) != (0, 0, 0)
            ? $"{major}.{minor}.{build}" : null;

    /// <summary>The version of the game's own program where it's played from, for games that have one; null otherwise.</summary>
    private string? GameFileVersion(string gameId)
    {
        if (TypeOf(gameId)?.RequiredFiles.FirstOrDefault(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) is not { } program)
        {
            return null;
        }

        var installation = ResolveInstallation(gameId);
        try
        {
            return new[] { RootsOf(installation).GetValueOrDefault("game"), installation.RootPath }.OfType<string>()
                .Select(folder => Path.Combine(folder, program)).FirstOrDefault(File.Exists) is { } path ? ReadFileVersion(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Changes the game's settings. Already-installed mods aren't re-checked; new installs and searches use the new values.</summary>
    public void UpdateGameSettings(string gameId, IReadOnlyDictionary<string, string> settings)
    {
        var game = ResolveGame(gameId);
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        var type = Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == definition.GameType)
                   ?? throw new ModItException("The game's plugin isn't available, so its settings can't be changed right now.");

        // Settings chosen when the game was added (e.g. its mod loader) keep their value.
        var merged = new Dictionary<string, string>(settings, StringComparer.Ordinal);
        foreach (var locked in type.Settings.Where(s => s.Locked))
        {
            if (definition.Settings.TryGetValue(locked.Key, out var kept))
            {
                merged[locked.Key] = kept;
            }
            else
            {
                merged.Remove(locked.Key);
            }
        }

        settings = merged;
        var updated = new GameDefinition
        {
            Roots = definition.Roots,
            DefaultInstallPlan = definition.DefaultInstallPlan,
            GameType = definition.GameType,
            LaunchUri = definition.LaunchUri,
            Settings = CheckSettings(type, settings),
            Managed = definition.Managed,
            Launch = definition.Launch,
        };
        Library.UpdateGameDefinition(game.Id, updated.ToJson());
    }

    /// <summary>
    /// Records values the game integration found in the game folder (e.g. the mod loader version an older instance
    /// runs), only for declared settings that have no value yet; a value someone chose is never replaced.
    /// </summary>
    private void RecordFoundSettings(long gameRowId, GameTypeDescriptor type, IReadOnlyDictionary<string, string> found)
    {
        var game = Library.GetGame(gameRowId);
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        var settings = new Dictionary<string, string>(definition.Settings, StringComparer.Ordinal);
        var added = false;
        foreach (var (key, value) in found)
        {
            if (type.Settings.FirstOrDefault(s => s.Key == key) is { } setting && !settings.ContainsKey(key)
                && value.Trim() is { Length: > 0 and <= 60 } v && (setting.Options.Count == 0 || setting.Options.Contains(v, StringComparer.Ordinal)))
            {
                settings[key] = v;
                added = true;
            }
        }

        if (!added)
        {
            return;
        }

        Library.UpdateGameDefinition(game.Id, new GameDefinition
        {
            Roots = definition.Roots,
            DefaultInstallPlan = definition.DefaultInstallPlan,
            GameType = definition.GameType,
            LaunchUri = definition.LaunchUri,
            Settings = settings,
            Managed = definition.Managed,
            Launch = definition.Launch,
        }.ToJson());
    }

    /// <summary>Only declared settings are kept; choices must be one of the options; missing values take their default.</summary>
    private static Dictionary<string, string> CheckSettings(GameTypeDescriptor type, IReadOnlyDictionary<string, string>? settings)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var s in type.Settings)
        {
            var value = settings is not null && settings.TryGetValue(s.Key, out var v) ? v.Trim() : s.Default;
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            if (value.Length > 60 || (s.Options.Count > 0 && !s.Options.Contains(value, StringComparer.Ordinal)))
            {
                throw new ModItException($"'{value}' isn't a valid {s.Label}.");
            }

            result[s.Key] = value;
        }

        var unknown = settings?.Keys.Where(k => type.Settings.All(s => s.Key != k)).ToList() ?? [];
        if (unknown.Count > 0)
        {
            throw new ModItException($"Unknown setting(s) for {type.DisplayName}: {string.Join(", ", unknown)}.");
        }

        return result;
    }

    public string? LaunchUriFor(string gameId) => GameDefinition.FromJson(ResolveGame(gameId).DefinitionJson).LaunchUri;

    /// <summary>The game can be started: through its store, or (managed) with the program its setup installed.</summary>
    public bool CanLaunch(string gameId)
    {
        var definition = GameDefinition.FromJson(ResolveGame(gameId).DefinitionJson);
        return definition.LaunchUri is not null || definition.Launch is not null || LaunchProgramFor(gameId) is not null || ToolLaunchFor(gameId) is not null;
    }

    /// <summary>Starts the game through its store client (or its managed launcher). Refuses while an interrupted operation is pending.</summary>
    public void Launch(string gameId)
    {
        var installation = ResolveInstallation(gameId);
        EnsureNoInterrupted(installation);
        var game = ResolveGame(gameId);
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        var launcher = _launcher ?? throw new ModItException("Launching games isn't available on this platform.");
        if (definition.Launch is { } command)
        {
            // Only programs inside ModIt's own folder for this game type, put there by its verified setup.
            var type = Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == definition.GameType);
            var allowed = Path.GetFullPath(type?.ManagedFolder is null ? Path.Combine(Paths.Home, "games") : ManagedRoot(type)) + Path.DirectorySeparatorChar;
            var program = Path.GetFullPath(command.Program);
            if (!definition.Managed || !program.StartsWith(allowed, StringComparison.OrdinalIgnoreCase))
            {
                throw new ModItException("This game's start command points outside ModIt's folder for it, so it wasn't run.");
            }

            if (!File.Exists(program))
            {
                throw new ModItException($"{Path.GetFileName(program)} is missing. Use Repair to set {game.DisplayName} up again.");
            }

            if (type is not null && RunState(gameId).Running)
            {
                throw new ModItException($"{game.DisplayName}'s launcher or game is still running. Close it first.");
            }

            var now = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);
            var settings = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var s in type?.Settings ?? [])
            {
                var value = definition.Settings.GetValueOrDefault(s.Key) is { Length: > 0 } v ? v : s.Default;
                if (!string.IsNullOrEmpty(value))
                {
                    settings[s.Key] = value; // an instance made before a setting existed gets its default
                }
            }

            if (type is not null)
            {
                FollowMovedFolders(type, allowed);
            }

            foreach (var edit in command.Before)
            {
                if (!Path.GetFullPath(edit.File).StartsWith(allowed, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var value = JsonFileEdit.Replace(System.Text.Json.Nodes.JsonNode.Parse(edit.ValueJson), s => FillSettings(s.Replace("${now}", now, StringComparison.Ordinal), settings));
                JsonFileEdit.Set(edit.File, edit.Pointer, value);
            }

            launcher.Start(program, command.Args, command.WorkingDirectory);
            return;
        }

        // A program the game's plugin names (e.g. a script extender's loader) when it's in the game's folder: it starts
        // the game with the extender, which the store launch wouldn't.
        if (LaunchProgramFor(gameId) is { } extender)
        {
            launcher.Start(extender.Path, [], Path.GetDirectoryName(extender.Path));
            return;
        }

        if (definition.LaunchUri is null && ToolLaunchFor(gameId) is { } needed)
        {
            throw new ModItException($"Play starts the game through {needed.Name}. Download it on the Tools page and start it there once first.");
        }

        // Played from a modlist's own game folder: its copy of the game's program (the store would start the store's copy).
        if (ModlistGameProgram(game, installation) is { } own)
        {
            launcher.Start(own, [], Path.GetDirectoryName(own));
            return;
        }


        var uri = definition.LaunchUri ?? throw new ModItException("This game has no launch method.");
        launcher.Open(new Uri(uri));
    }

    /// <summary>
    /// The program Play starts in place of the store launch, if one the game's plugin names is present: only that file
    /// name, at the top of that root of this installation (e.g. the game folder), never a path from anywhere else.
    /// </summary>
    public (string Name, string Path)? LaunchProgramFor(string gameId)
    {
        var game = ResolveGame(gameId);
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        if (definition.Managed)
        {
            return null;
        }

        var type = Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == definition.GameType);
        var roots = RootsOf(ResolveInstallation(gameId));
        foreach (var program in type?.LaunchPrograms ?? [])
        {
            if (Path.GetFileName(program.Exe) != program.Exe)
            {
                continue;
            }

            if (program.Tool is { } toolId)
            {
                // Next to a tool ModIt downloaded and the person agreed to run (e.g. a replacement engine).
                if (type!.Tools.FirstOrDefault(t => t.Id == toolId) is { } tool && Tools.Installed(type, tool) is { Trusted: true } installed &&
                    Path.GetDirectoryName(installed.ExePath) is { } folder && File.Exists(Path.Combine(folder, program.Exe)))
                {
                    return (program.Name, Path.GetFullPath(Path.Combine(folder, program.Exe)));
                }

                continue;
            }

            if (roots.TryGetValue(program.Root, out var root) && File.Exists(Path.Combine(root, program.Exe)))
            {
                return (program.Name, Path.GetFullPath(Path.Combine(root, program.Exe)));
            }
        }

        return null;
    }

    /// <summary>The tool the game starts through (a launch program next to a tool), whether or not it's downloaded yet.</summary>
    public GameTool? ToolLaunchFor(string gameId)
    {
        var game = ResolveGame(gameId);
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        var type = Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == definition.GameType);
        return definition.Managed || type is null ? null
            : type.LaunchPrograms.Where(p => p.Tool is not null).Select(p => type.Tools.FirstOrDefault(t => t.Id == p.Tool)).FirstOrDefault(t => t is not null);
    }

    /// <summary>"${setting:key}" in a start-time edit becomes that setting's current value.</summary>
    private static string FillSettings(string s, IReadOnlyDictionary<string, string> settings)
    {
        foreach (var (key, value) in settings)
        {
            s = s.Replace("${setting:" + key + "}", value, StringComparison.Ordinal);
        }

        return s;
    }

    /// <summary>The managed installation's start-time edits use this setting, so changing it needs no new setup.</summary>
    public bool AppliesWhenStarting(string gameId, string settingKey) =>
        GameDefinition.FromJson(ResolveGame(gameId).DefinitionJson).Launch?.Before.Any(b => b.ValueJson.Contains("${setting:" + settingKey + "}", StringComparison.Ordinal)) == true;

    /// <summary>
    /// Whether programs from ModIt's folder for this managed game type (its launcher, its game) are running. Programs
    /// that have shown no window and stayed nearly idle for <see cref="LeftoverAfter"/> are what's left after the
    /// person closed them (some launchers keep running in the background); they're ended, so the game can start again.
    /// Games started through a store aren't tracked.
    /// </summary>
    public GameRunState RunState(string gameId)
    {
        var game = ResolveGame(gameId);
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        var type = Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == definition.GameType);
        if (_launcher is null || !definition.Managed || definition.Launch is null || type?.ManagedFolder is null)
        {
            return GameRunState.NotRunning;
        }

        var root = ManagedRoot(type);
        var programs = _launcher.ProgramsUnder(root);
        lock (_windowless)
        {
            if (programs.Count == 0 || programs.Any(p => p.HasWindow))
            {
                _windowless.Remove(root);
                return new GameRunState(programs.Count > 0);
            }

            var now = _time.GetUtcNow();
            var cpu = programs.Aggregate(TimeSpan.Zero, (sum, p) => sum + p.CpuTime);
            if (!_windowless.TryGetValue(root, out var since))
            {
                _windowless[root] = (now, cpu);
                return new GameRunState(true);
            }

            if (now - since.Since < LeftoverAfter)
            {
                return new GameRunState(true);
            }

            // Busy (more than a tenth of one core on average) means a game is still loading: keep waiting.
            if (cpu - since.Cpu > (now - since.Since) / 10)
            {
                _windowless[root] = (now, cpu);
                return new GameRunState(true);
            }

            foreach (var p in programs)
            {
                _launcher.End(p);
            }

            _windowless.Remove(root);
            return new GameRunState(_launcher.ProgramsUnder(root).Count > 0, EndedLeftovers: true);
        }
    }

    // ================================================================ games

    public GameRow RegisterGame(string gameId, string displayName, string pluginId, GameDefinition definition)
    {
        definition.Validate();
        if (Library.FindGame(gameId) is not null)
        {
            throw new ModItException($"A game with id '{gameId}' is already registered.");
        }

        return Library.InsertGame(gameId, pluginId, displayName, definition.ToJson());
    }

    public InstallationRow AddInstallation(string gameId, string installationRoot, string? store = null, string? storeRef = null, string? version = null)
    {
        var game = ResolveGame(gameId);
        var root = Path.GetFullPath(installationRoot);
        if (!Directory.Exists(root))
        {
            throw new ModItException($"Installation folder '{root}' does not exist.");
        }

        var roots = GameDefinition.FromJson(game.DefinitionJson).ResolveRoots(root, _knownFolderOverrides, Paths.Home);
        return Library.InsertInstallation(game.Id, root, JsonSerializer.Serialize(roots), store, storeRef, version);
    }

    public GameRow ResolveGame(string gameId) =>
        Library.FindGame(gameId) ?? throw new ModItException($"Unknown game '{gameId}'. Use 'modit games' to list registered games.");

    public InstallationRow ResolveInstallation(string gameId)
    {
        var game = ResolveGame(gameId);
        var installations = Library.ListInstallations(game.Id);
        return installations.Count switch
        {
            0 => throw new ModItException($"Game '{gameId}' has no installation registered."),
            1 => installations[0],
            _ => throw new ModItException($"Game '{gameId}' has several installations; multi-installation selection is not implemented yet."),
        };
    }

    public static IReadOnlyDictionary<string, string> RootsOf(InstallationRow installation) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(installation.RootsJson)!;

    // ================================================================ mods

    public InstallResult InstallMod(string gameId, string archivePath, string? modName = null, string? version = null, InstallPlan? plan = null,
        CancellationToken cancellationToken = default, string? packageHint = null, ArchiveOrigin? origin = null, string? fileType = null,
        ModIt.Installation.Fomod.FomodChoices? fomodChoices = null) =>
        InstallModCore(gameId, archivePath, modName, version, plan, cancellationToken, packageHint, origin, splitTo: null, fileType, fomodChoices)!;

    /// <summary>
    /// Installs an archive the user chose. When the game's integration says it's a collection of separate mods (e.g. a
    /// zip of mod files), each one is installed as its own mod; otherwise it's one mod, as with <see cref="InstallMod"/>.
    /// A file in the collection that can't be installed is reported and the rest still are.
    /// </summary>
    public MultiInstallResult InstallMods(string gameId, string archivePath, IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var splitDir = Path.Combine(Paths.TempDir, "split-" + Storage.Ids.New());
        try
        {
            var single = InstallModCore(gameId, archivePath, null, null, null, cancellationToken, null, null, splitDir);
            if (single is not null)
            {
                return new MultiInstallResult([single], []);
            }

            var installed = new List<InstallResult>();
            var failed = new List<(string File, string Error)>();
            var parts = Directory.GetDirectories(splitDir).Order(StringComparer.Ordinal).SelectMany(Directory.GetFiles).ToList();
            var n = 0;
            foreach (var part in parts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new JobProgress("install", ++n, parts.Count, Path.GetFileName(part)));
                try
                {
                    installed.Add(InstallMod(gameId, part, cancellationToken: cancellationToken));
                }
                catch (Exception ex) when (ex is ModItException or IOException or InvalidDataException)
                {
                    failed.Add((Path.GetFileName(part), ex.Message));
                }
            }

            return new MultiInstallResult(installed, failed);
        }
        finally
        {
            ContentStore.DeleteDirectoryPublic(splitDir);
        }
    }

    private InstallResult? InstallModCore(string gameId, string archivePath, string? modName, string? version, InstallPlan? plan,
        CancellationToken cancellationToken, string? packageHint, ArchiveOrigin? origin, string? splitTo, string? fileType = null,
        ModIt.Installation.Fomod.FomodChoices? fomodChoices = null)
    {
        var game = ResolveGame(gameId);
        ModIt.Installation.Fomod.FomodChoices? usedChoices = null;
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        var fileName = Path.GetFileName(archivePath);
        var imported = Content.ImportArchive(archivePath, cancellationToken);
        // A file reused from the library (e.g. by a modlist import) is stored under its hash, with no extension: it keeps
        // the name it came with, which is where it goes and how the game plugin recognises it ("connector-…-full.jar").
        if (IsInLibraryStore(archivePath) && Library.FindArchive(imported.Sha256) is { } stored && stored.FileName.Length > 0)
        {
            fileName = stored.FileName;
        }

        // With no origin given (e.g. a modlist reusing a file already in the library), a file ModIt already knows keeps
        // where it came from, so it can still be updated from, and shared as coming from, its mod site.
        if (origin is null && Library.FindArchive(imported.Sha256) is { } known && Library.GetLatestProvenance(known.Id) is { } before)
        {
            origin = new ArchiveOrigin(before.Source, before.SourceRef, before.Method);
        }

        origin ??= new ArchiveOrigin("local", JsonSerializer.Serialize(new { file = fileName }), "import");
        var archive = Library.InsertArchive(imported.Sha256, imported.Size, fileName, _store.Id, origin.Source, origin.SourceRef, origin.Method);

        // Who decides where files go: an explicit plan, else the game's integration, else the stored fallback.
        var useIntegration = plan is null && definition.GameType is not null && Integrations.IsAvailable(game.PluginId);
        InstallPlanProposal? proposal = null;
        var (staged, usedPlan) = Content.Stage(imported.StoredPath, (root, files) =>
        {
            InstallPlan chosen;
            if (plan is not null)
            {
                chosen = plan;
            }
            else if (useIntegration)
            {
                proposal = Integrations.PlanInstall(game.PluginId, definition.GameType!, root, files, fileName, packageHint, definition.Settings, fileType, cancellationToken);
                chosen = proposal.Plan;
                if (proposal.Fomod is { } fomod)
                {
                    var (fomodPlan, notes, choices) = FomodPlan(game, root, files, fomod, fomodChoices, cancellationToken);
                    chosen = fomodPlan;
                    usedChoices = choices;
                    proposal = proposal with { Notes = [.. proposal.Notes, .. notes] };
                }
                if (splitTo is not null && proposal.Split.Count > 1)
                {
                    // A collection: keep a copy of each mod file (in its own folder, so names stay as they were).
                    var i = 0;
                    foreach (var part in proposal.Split)
                    {
                        var source = Path.GetFullPath(Path.Combine(root, part));
                        if (!source.StartsWith(Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase) || !File.Exists(source))
                        {
                            continue;
                        }

                        var target = Path.Combine(splitTo, (i++).ToString("D4", System.Globalization.CultureInfo.InvariantCulture), Path.GetFileName(source));
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        File.Copy(source, target);
                    }
                }
            }
            else
            {
                chosen = definition.DefaultInstallPlan;
            }

            chosen.Validate(definition.Roots.Keys);
            return chosen;
        }, null, cancellationToken);

        if (splitTo is not null && Directory.Exists(splitTo))
        {
            Content.DiscardStaging(staged.StagingUid); // installed piece by piece instead
            return null;
        }

        var mod = Library.GetOrCreateMod(game.Id, modName ?? proposal?.ModName ?? Path.GetFileNameWithoutExtension(fileName), author: null);
        var modVersion = Library.GetOrCreateModVersion(mod.Id, version ?? proposal?.Version ?? Hashing.Hex(imported.Sha256)[..8], archive.Id);

        var planHash = usedPlan.ComputeHash();
        var existing = Library.FindStaging(modVersion.Id, planHash, _store.Id);
        if (existing is not null)
        {
            Content.DiscardStaging(staged.StagingUid);
            RecordChoices(existing.Id, usedChoices);
            return new InstallResult(mod, modVersion, existing, true, [], proposal?.Notes ?? []);
        }

        var staging = Library.InsertStaging(staged.StagingUid, modVersion.Id, archive.Id, _store.Id, planHash, usedPlan.ToCanonicalJson(), staged.Files);
        RecordChoices(staging.Id, usedChoices);
        return new InstallResult(mod, modVersion, staging, false, staged.Unmapped, proposal?.Notes ?? []);
    }

    private bool IsInLibraryStore(string path)
    {
        var store = Path.GetFullPath(Paths.ArchivesDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(store, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Installs a package from a mod source together with every dependency it needs (dependencies first).
    /// A dependency already installed at the pinned version or newer is reused, not downloaded again.
    /// Every archive is downloaded only by the source's permitted method, then installed like a local archive.
    /// </summary>
    /// <summary>
    /// Asks each enabled mod's source what that mod requires (at its installed version) and lists required mods the
    /// profile lacks or has turned off. Mods added from a file, or whose source isn't available, can't be checked.
    /// </summary>
    public DependencyReport CheckDependencies(string gameId, string profileName, IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var gameKey = GameKey(gameId) ?? throw new ModItException("This game wasn't added through a game plugin, so it has no mod sources to check with.");
        var profile = ResolveProfile(gameId, profileName);
        var context = SourceContext(gameId);
        var available = Sources.InstallableFor(gameKey).Select(s => s.PluginId).ToHashSet(StringComparer.Ordinal);
        var rows = Library.ListProfileMods(profile.Id);
        var enabledByName = rows.GroupBy(r => r.ModName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Any(r => r.Enabled), StringComparer.OrdinalIgnoreCase);

        var work = new List<(ProfileModRow Row, string Source, string Package)>();
        var unchecked_ = new List<string>();
        foreach (var row in rows.Where(r => r.Enabled))
        {
            var provenance = Library.GetLatestProvenance(Library.GetStaging(row.StagingId).ArchiveId);
            string? package = null;
            if (provenance is { } p && available.Contains(p.Source))
            {
                try
                {
                    package = JsonDocument.Parse(p.SourceRef).RootElement is { ValueKind: JsonValueKind.Object } o
                              && o.TryGetProperty("package", out var pkg) && pkg.ValueKind == JsonValueKind.String ? pkg.GetString() : null;
                }
                catch (JsonException)
                {
                }
            }

            if (package is { Length: > 0 })
            {
                work.Add((row, provenance!.Value.Source, package));
            }
            else
            {
                unchecked_.Add(row.ModName);
            }
        }

        var missing = new Dictionary<string, (string Source, List<string> NeededBy)>(StringComparer.OrdinalIgnoreCase);
        var failed = new List<(string, string)>();
        var done = 0;
        Parallel.ForEach(work, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = cancellationToken }, item =>
        {
            try
            {
                var release = Sources.Resolve(item.Source, gameKey, item.Package, item.Row.Version, cancellationToken, context);
                foreach (var dep in release.Dependencies)
                {
                    if (enabledByName.GetValueOrDefault(dep.PackageId))
                    {
                        continue;
                    }

                    lock (missing)
                    {
                        if (!missing.TryGetValue(dep.PackageId, out var entry))
                        {
                            missing[dep.PackageId] = entry = (dep.Source ?? item.Source, []);
                        }

                        entry.NeededBy.Add(item.Row.ModName);
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lock (failed)
                {
                    failed.Add((item.Row.ModName, ex.Message));
                }
            }

            progress?.Report(new JobProgress("check", Interlocked.Increment(ref done), work.Count, item.Row.ModName));
        });

        var result = missing.OrderBy(m => m.Key, StringComparer.OrdinalIgnoreCase)
            .Select(m => new MissingDependency(m.Key, m.Value.Source, m.Value.NeededBy.Order(StringComparer.OrdinalIgnoreCase).ToList(), enabledByName.ContainsKey(m.Key)))
            .ToList();

        // Sites that list requirements on the mod's page rather than with its download.
        InstalledPackages(gameId, profileName, cancellationToken);
        var onPages = MissingNeeds(gameId, profileName, rows);
        result.AddRange(onPages.Where(n => n.Need.PackageId is { } id && available.Contains(n.Need.Source) && result.All(r => !string.Equals(r.PackageId, id, StringComparison.OrdinalIgnoreCase)))
            .Select(n => new MissingDependency(n.Need.PackageId!, n.Need.Source, n.By, false)));

        // 2. What the game's plugin finds in the mods' own files (requirements authors didn't list on the site,
        // incompatibilities, wrong game version or loader). A required mod it names is looked up on the mod sources.
        var problems = onPages.Where(n => n.Need.PackageId is null || !available.Contains(n.Need.Source))
            .Select(n => new GameDiagnostic("warning", RequirementMissing, $"{n.Need.Name} is needed by {string.Join(", ", n.By)}. Get it from its page: {n.Need.Url ?? "see the mod's page"}")).ToList();
        progress?.Report(new JobProgress("check", work.Count, work.Count, "Reading the mods' own files"));
        var generated = PreviewDeploy(gameId, profileName).Generated;
        if (LaunchProgramProblem(gameId, profileName, generated) is { } launch)
        {
            problems.Add(launch);
        }

        foreach (var d in generated?.Diagnostics ?? [])
        {
            if (d.Code == "missing-mod" && d.ModId is { } modId)
            {
                var already = result.Any(r => SameModId(r.PackageId, modId));
                var found = already ? null : FindOnSources(gameKey, available, modId, context, cancellationToken);
                if (already)
                {
                    continue;
                }

                if (found is { } f)
                {
                    result.Add(new MissingDependency(f.PackageId, f.Source, [], enabledByName.ContainsKey(f.PackageId)) { Detail = d.Message });
                    continue;
                }

                problems.Add(d with { Message = d.Message + " No mod site ModIt can use has it under that name; look for it by name." });
                continue;
            }

            problems.Add(d);
        }

        return new DependencyReport(work.Count, result, unchecked_, failed.OrderBy(f => f.Item1, StringComparer.OrdinalIgnoreCase).ToList())
        {
            Problems = problems,
        };
    }

    /// <summary>
    /// Where a mod in the profile was downloaded from, or was linked to (its source plugin and package id), if from a mod
    /// source that's available: one ModIt can install from, or with anySource, also one it can only browse.
    /// </summary>
    private (string Source, string Package)? SourceOf(string gameId, string profileName, string modName, bool anySource = false)
    {
        var gameKey = GameKey(gameId);
        if (gameKey is null)
        {
            return null;
        }

        var profile = ResolveProfile(gameId, profileName);
        var row = Library.ListProfileMods(profile.Id).FirstOrDefault(r => string.Equals(r.ModName, modName, StringComparison.OrdinalIgnoreCase));
        if (row is null || Library.GetLatestProvenance(Library.GetStaging(row.StagingId).ArchiveId) is not { } p
            || !(anySource ? Sources.SourcesFor(gameKey) : Sources.InstallableFor(gameKey)).Any(s => s.PluginId == p.Source))
        {
            return null;
        }

        try
        {
            return JsonDocument.Parse(p.SourceRef).RootElement is { ValueKind: JsonValueKind.Object } o
                   && o.TryGetProperty("package", out var pkg) && pkg.GetString() is { Length: > 0 } package
                ? (p.Source, package)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The versions of a package on a mod source that suit this game (its loader and game version), newest first; the
    /// newest is the recommended one. For choosing a version before installing.
    /// </summary>
    public VersionOptions PackageVersions(string gameId, string sourcePluginId, string packageId, string? contentType = null, CancellationToken cancellationToken = default)
    {
        var gameKey = GameKey(gameId) ?? throw new ModItException("This game has no mod sources.");
        var versions = Sources.Versions(sourcePluginId, gameKey, packageId, cancellationToken, SourceContext(gameId, contentType));
        var choices = versions.Select(v => v.Version).ToList();
        return choices.Count == 0 ? VersionOptions.None : new VersionOptions(choices, choices[0], Exact: true) { Labels = VersionOptions.LabelsOf(versions) };
    }

    /// <summary>Every file on a mod's page on its site (main, optional, miscellaneous…), for looking through and picking one.</summary>
    public IReadOnlyList<SiteFile> PackageFiles(string gameId, string sourcePluginId, string packageId, CancellationToken cancellationToken = default) =>
        Sources.Files(sourcePluginId, GameKey(gameId) ?? throw new ModItException("This game has no mod sources."), packageId, cancellationToken);

    /// <summary>
    /// Which of the profile's enabled mods require which: what the game integration read from the mods themselves
    /// (e.g. each jar's own description) plus what mod sources said when the mods were installed.
    /// </summary>
    public IReadOnlyList<(string Mod, string Requires)> ModRequirements(string gameId, string profileName)
    {
        var profile = ResolveProfile(gameId, profileName);
        var rows = Library.ListProfileMods(profile.Id);
        var names = rows.Select(r => r.ModName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var edges = new HashSet<(string, string)>();
        foreach (var (mod, requires) in PreviewDeploy(gameId, profileName).Generated?.Requires ?? [])
        {
            edges.Add((mod, requires));
        }

        foreach (var row in rows)
        {
            var metadata = Library.ListModVersions(row.ModId).FirstOrDefault(v => v.Version == row.Version)?.Metadata;
            if (metadata is null)
            {
                continue;
            }

            try
            {
                if (JsonDocument.Parse(metadata).RootElement is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty("requires", out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    foreach (var id in list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!))
                    {
                        if (names.FirstOrDefault(n => string.Equals(n, id, StringComparison.OrdinalIgnoreCase)) is { } required && !string.Equals(required, row.ModName, StringComparison.OrdinalIgnoreCase))
                        {
                            edges.Add((row.ModName, required));
                        }
                    }
                }
            }
            catch (JsonException)
            {
                // not ours
            }
        }

        return edges.ToList();
    }

    /// <summary>The enabled mods that need <paramref name="modName"/>, directly or through other mods (nearest first).</summary>
    public IReadOnlyList<string> DependentsOf(string gameId, string profileName, string modName)
    {
        var profile = ResolveProfile(gameId, profileName);
        var enabled = Library.ListProfileMods(profile.Id).Where(r => r.Enabled).Select(r => r.ModName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var edges = ModRequirements(gameId, profileName);
        var result = new List<string>();
        var queue = new Queue<string>([modName]);
        var seen = new HashSet<string>([modName], StringComparer.OrdinalIgnoreCase);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var (mod, _) in edges.Where(e => string.Equals(e.Requires, current, StringComparison.OrdinalIgnoreCase)))
            {
                if (enabled.Contains(mod) && seen.Add(mod))
                {
                    result.Add(mod);
                    queue.Enqueue(mod);
                }
            }
        }

        return result;
    }

    /// <summary>Turns a mod off together with every enabled mod that needs it; returns those dependents.</summary>
    public IReadOnlyList<string> DisableWithDependents(string gameId, string profileName, string modName)
    {
        var dependents = DependentsOf(gameId, profileName, modName);
        SetModEnabled(gameId, profileName, modName, false);
        foreach (var mod in dependents)
        {
            SetModEnabled(gameId, profileName, mod, false);
        }

        return dependents;
    }

    /// <summary>Settings plus what the setup decided, for settings the game type declares (others are ignored).</summary>
    private static Dictionary<string, string> MergeSettings(GameTypeDescriptor type, IReadOnlyDictionary<string, string> settings, IReadOnlyDictionary<string, string> decided)
    {
        var merged = new Dictionary<string, string>(settings, StringComparer.Ordinal);
        foreach (var (key, value) in decided)
        {
            if (type.Settings.Any(s => s.Key == key) && value.Length is > 0 and <= 100)
            {
                merged[key] = value;
            }
        }

        return merged;
    }

    /// <summary>
    /// The choices for a setting that depends on others (e.g. the mod loader versions for the chosen loader and game
    /// version), newest first, with labels to show. Empty when the game plugin can't list them.
    /// </summary>
    public IReadOnlyList<(string Value, string Label)> SettingOptions(GameTypeDescriptor type, string key, IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken = default) =>
        Integrations.SettingOptions(type.PluginId, type.GameType, key, settings, cancellationToken);

    // ---------------------------------------------------------------- editable documents (options, servers…)

    /// <summary>The game's editable documents (from its game plugin).</summary>
    public IReadOnlyList<GameDocument> Documents(string gameId)
    {
        var game = ResolveGame(gameId);
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        return Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == definition.GameType)?.Documents ?? [];
    }

    private (GameRow Game, GameDocument Document, string Folder, string GameType) ResolveDocument(string gameId, string documentId)
    {
        var game = ResolveGame(gameId);
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        var document = Documents(gameId).FirstOrDefault(d => d.Id == documentId) ?? throw new ModItException($"This game has no document '{documentId}'.");
        if (!Integrations.IsAvailable(game.PluginId))
        {
            throw new ModItException("The game's plugin isn't available, so this can't be edited right now.");
        }

        return (game, document, ResolveInstallation(gameId).RootPath, definition.GameType!);
    }

    /// <summary>Reads an editable document (e.g. the game's options) from the game folder.</summary>
    public IReadOnlyList<DocumentRow> ReadDocument(string gameId, string documentId, CancellationToken cancellationToken = default)
    {
        var (game, document, folder, gameType) = ResolveDocument(gameId, documentId);
        return Integrations.ReadDocument(game.PluginId, gameType, document.Id, folder, cancellationToken);
    }

    /// <summary>
    /// Saves an edited document into the game folder: the game plugin turns the rows into file contents and ModIt
    /// writes only the document's own files (atomically). Refused while the game is running, which would overwrite them.
    /// </summary>
    public void WriteDocument(string gameId, string documentId, IReadOnlyList<DocumentRow> rows, CancellationToken cancellationToken = default)
    {
        var (game, document, folder, gameType) = ResolveDocument(gameId, documentId);
        if (RunState(gameId).Running)
        {
            throw new ModItException($"Close {game.DisplayName} first: the game rewrites this file when it closes, which would undo your changes.");
        }

        var files = Integrations.WriteDocument(game.PluginId, gameType, document.Id, folder, rows, cancellationToken);
        var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var (relPath, content) in files)
        {
            if (!document.Files.Contains(relPath, StringComparer.Ordinal))
            {
                throw new ModItException($"The game plugin tried to write '{relPath}', which isn't part of {document.Label}; nothing was saved.");
            }

            var target = Path.GetFullPath(Path.Combine(folder, relPath.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new ModItException("The file is outside the game folder; nothing was saved.");
            }
        }

        foreach (var (relPath, content) in files)
        {
            var target = Path.Combine(folder, relPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var temp = target + ".modit-new";
            File.WriteAllBytes(temp, content);
            File.Move(temp, target, overwrite: true);
        }
    }

    // ================================================================ shared modlists

    private string SharedFile => Path.Combine(Paths.Home, "shared-modlists.json");

    private Dictionary<string, SharedModlist> ReadShared()
    {
        try
        {
            return File.Exists(SharedFile)
                ? new Dictionary<string, SharedModlist>(JsonSerializer.Deserialize<Dictionary<string, SharedModlist>>(File.ReadAllText(SharedFile)) ?? [], StringComparer.Ordinal)
                : new Dictionary<string, SharedModlist>(StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return new Dictionary<string, SharedModlist>(StringComparer.Ordinal);
        }
    }

    /// <summary>Where a modlist (a game's profile) was last shared, so sharing it again updates that one; null if never.</summary>
    public SharedModlist? SharedAs(string gameId, string profileName) =>
        ReadShared().GetValueOrDefault(ResolveProfile(gameId, profileName).Uid);

    /// <summary>Remembers where a modlist was shared (replacing what was remembered before), and which version it now is.</summary>
    public void RecordShared(string gameId, string profileName, SharedModlist shared)
    {
        var all = ReadShared();
        all[ResolveProfile(gameId, profileName).Uid] = shared;
        var temp = SharedFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(all));
        File.Move(temp, SharedFile, overwrite: true);
        Follow(gameId, profileName, new FollowedModlist(shared.Source, shared.PackageId, shared.Name, shared.Version));
    }

    /// <summary>The mod came from a mod source that's available, so its version can be changed from there.</summary>
    public bool CanChangeVersion(string gameId, string profileName, string modName) => SourceOf(gameId, profileName, modName) is not null;

    /// <summary>The versions a mod in the profile can be switched to (from its source, suiting this game), newest first.</summary>
    public VersionOptions ModVersions(string gameId, string profileName, string modName, CancellationToken cancellationToken = default) =>
        VersionChoices(gameId, profileName, new GameDiagnosticAction("change-version", "", [modName], null, null), cancellationToken);

    /// <summary>Switches a mod in the profile to another version from its source (with anything that version needs).</summary>
    public string ChangeModVersion(string gameId, string profileName, string modName, string version, IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default) =>
        ApplyDiagnosticAction(gameId, profileName, new GameDiagnosticAction("change-version", "", [modName], null, null), version, progress, cancellationToken);

    /// <summary>
    /// What the mod sources say about the profile's mods (title, summary, icon, pictures), by ModIt mod name, for the
    /// ones that came from a source. Asks each source once for all of its mods; with fresh, straight from the sites
    /// (checking for updates).
    /// </summary>
    public IReadOnlyDictionary<string, InstalledPackage> InstalledPackages(string gameId, string profileName, CancellationToken cancellationToken = default, bool fresh = false)
    {
        var result = new Dictionary<string, InstalledPackage>(StringComparer.OrdinalIgnoreCase);
        if (GameKey(gameId) is not { } gameKey)
        {
            return result;
        }

        var profile = ResolveProfile(gameId, profileName);
        var rows = Library.ListProfileMods(profile.Id);
        var bySource = rows
            .Select(r => (r.ModName, Origin: SourceOf(gameId, profileName, r.ModName, anySource: true)))
            .Where(x => x.Origin is not null)
            .GroupBy(x => x.Origin!.Value.Source);
        foreach (var group in bySource)
        {
            foreach (var chunk in group.Chunk(100))
            {
                var found = Sources.Packages(group.Key, gameKey, chunk.Select(x => x.Origin!.Value.Package).ToList(), cancellationToken, fresh);
                foreach (var (modName, origin) in chunk)
                {
                    if (found.FirstOrDefault(p => string.Equals(p.PackageId, origin!.Value.Package, StringComparison.OrdinalIgnoreCase)) is { } package)
                    {
                        result[modName] = new InstalledPackage(group.Key, package);
                        if (package.Requirements is { } requirements)
                        {
                            RememberPageRequires(rows.First(r => r.ModName == modName), group.Key, requirements);
                        }

                        if (package.Nsfw && !AllowAdultMods)
                        {
                            // Installed, but the user hasn't allowed adult mods: no pictures or description.
                            result[modName] = new InstalledPackage(group.Key, package with { Summary = "Its site marks this mod as adult.", IconUrl = null, Images = [] });
                        }
                    }
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Whether ModIt can carry out a suggested fix for this profile: removing needs the mods to be in it; changing a
    /// version needs the mod to have come from an available mod source; downloading needs a mod source.
    /// </summary>
    public bool CanApply(string gameId, string profileName, GameDiagnosticAction action)
    {
        var profile = ResolveProfile(gameId, profileName);
        var names = Library.ListProfileMods(profile.Id).Select(r => r.ModName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return action.Kind switch
        {
            "remove" => action.Mods.Count > 0 && action.Mods.All(names.Contains),
            "change-version" => action.Mods.Count > 0 && SourceOf(gameId, profileName, action.Mods[0]) is not null,
            "install" => action.ModId is not null && GameKey(gameId) is { } key && Sources.InstallableFor(key).Count > 0,
            "settings" or "tools" => true, // opens the game's settings (e.g. to pick another mod loader version) or its Tools page
            "open-page" => action.Url is not null,
            "add-files" => action.Mods.Count == 1,
            "get" => action.ModId is not null && action.Range is { } source && GameKey(gameId) is { } site && Sources.InstallableFor(site).Any(s => s.PluginId == source),
            "add" => action.Mods.Count > 0 && Library.FindMod(ResolveGame(gameId).Id, action.Mods[0]) is not null,
            _ => false,
        };
    }

    /// <summary>
    /// The versions a "change-version" fix can switch to (newest first, from the mod's source, suiting this game's
    /// settings) and the one to recommend: the newest that meets what's needed. With nothing specific needed, that's
    /// the newest. Otherwise each candidate's own files are read from the site (only a few kilobytes each) and the game
    /// plugin judges the version inside them, by the game's own rules (Exact); when a file can't be read, its name on
    /// the site is used instead.
    /// </summary>
    public VersionOptions VersionChoices(string gameId, string profileName, GameDiagnosticAction action, CancellationToken cancellationToken = default)
    {
        if (action.Kind != "change-version" || action.Mods.Count == 0 || SourceOf(gameId, profileName, action.Mods[0]) is not { } origin)
        {
            return VersionOptions.None;
        }

        IReadOnlyList<SourceVersion> versions;
        try
        {
            versions = Sources.Versions(origin.Source, GameKey(gameId)!, origin.Package, cancellationToken, SourceContext(gameId));
        }
        catch (ModItException)
        {
            return VersionOptions.None;
        }

        var choices = versions.Select(v => v.Version).ToList();
        if (choices.Count == 0)
        {
            return VersionOptions.None;
        }

        var labels = VersionOptions.LabelsOf(versions);
        if (action.Range is null)
        {
            return new VersionOptions(choices, choices[0], Exact: true) { Labels = labels };
        }

        var game = ResolveGame(gameId);
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        var type = Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == definition.GameType);
        if (type is null || !Integrations.IsAvailable(game.PluginId))
        {
            return new VersionOptions(choices, null, false) { Labels = labels };
        }

        // Newest first; stop at the first that fits. Each check reads that candidate's own files when possible.
        foreach (var candidate in versions.Take(15))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var metadata = type.ModInfoFiles.Count > 0 && candidate.FileUrl is { } url
                ? Sources.PeekArchive(origin.Source, url, type.ModInfoFiles, cancellationToken, action.ModId) // and the bundled jar of that mod, if it is bundled
                : null;
            var pick = Integrations.PickVersion(game.PluginId, type.GameType, action.Range, action.ModId, [candidate.Version], [metadata], definition.Settings, cancellationToken);
            if (pick is not null && pick.Version == candidate.Version)
            {
                return new VersionOptions(choices, pick.Version, pick.Exact) { Labels = labels };
            }
        }

        return new VersionOptions(choices, null, false) { Labels = labels };
    }

    /// <summary>
    /// Carries out a suggested fix and returns what was done. "change-version" installs <paramref name="version"/> of the
    /// mod from its source in place of the current one (null: the newest that suits the game).
    /// </summary>
    public string ApplyDiagnosticAction(string gameId, string profileName, GameDiagnosticAction action, string? version = null,
        IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!CanApply(gameId, profileName, action))
        {
            throw new ModItException("That fix can't be done any more (the profile has changed). Check again.");
        }

        switch (action.Kind)
        {
            case "remove":
                foreach (var mod in action.Mods)
                {
                    RemoveModFromProfile(gameId, profileName, mod);
                }

                return $"Removed {string.Join(", ", action.Mods)} from \"{profileName}\" (still in your library).";
            case "change-version":
            {
                var origin = SourceOf(gameId, profileName, action.Mods[0])!.Value;
                var result = InstallFromSource(gameId, origin.Source, origin.Package, version, profileName, progress, cancellationToken);
                var main = result.Steps.LastOrDefault(s => !s.Dependency) ?? result.Steps.Last();
                return $"{action.Mods[0]} is now version {main.Version} in \"{profileName}\".";
            }

            case "install":
            {
                var gameKey = GameKey(gameId)!;
                var sources = Sources.InstallableFor(gameKey).Select(s => s.PluginId).ToHashSet(StringComparer.Ordinal);
                var found = FindOnSources(gameKey, sources, action.ModId!, SourceContext(gameId), cancellationToken)
                            ?? throw new ModItException($"No mod site ModIt can use has '{action.ModId}' under that name. Look for it by name and install it from a file.");
                var result = InstallFromSource(gameId, found.Source, found.PackageId, null, profileName, progress, cancellationToken);
                return $"Added {found.PackageId}{(result.Steps.Count > 1 ? $" and {result.Steps.Count - 1} mod(s) it needs" : "")} to \"{profileName}\".";
            }

            case "add-files":
                return AddFolderFiles(gameId, profileName, action.Mods[0], cancellationToken);

            case "add":
                return AddFromLibrary(gameId, profileName, action);

            case "get":
            {
                InstallFromSource(gameId, action.Range!, action.ModId!, null, profileName, progress, cancellationToken);
                var more = InstallPageRequirements(gameId, action.Range!, action.ModId!, profileName, progress, cancellationToken);
                return $"Added {action.ModId}{(more.Installed.Count > 0 ? $" and {more.Installed.Count} mod(s) it needs" : "")} to \"{profileName}\".";
            }

            default:
                throw new ModItException($"Unknown fix '{action.Kind}'.");
        }
    }

    /// <summary>"some_mod" and "some-mod" are the same mod id.</summary>
    private static bool SameModId(string a, string b) =>
        string.Equals(a.Replace('_', '-'), b.Replace('_', '-'), StringComparison.OrdinalIgnoreCase);

    /// <summary>A mod id from a mod's own files, looked up on the game's sources (sites usually name mods the same way).</summary>
    /// <summary>
    /// Deletes the mod files added to the library after <paramref name="afterArchiveId"/> (see Library.LatestArchiveId) that
    /// nothing uses any more, e.g. what a cancelled import downloaded. Files already there before are never touched.
    /// </summary>
    public int ForgetUnusedArchivesAfter(long afterArchiveId)
    {
        var removed = 0;
        foreach (var sha in Library.DeleteUnusedArchivesAfter(afterArchiveId))
        {
            var path = Paths.ArchivePath(Hashing.Hex(sha));
            try
            {
                if (File.Exists(path))
                {
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path);
                    removed++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // in use: it stays, unreferenced
            }
        }

        return removed;
    }

    /// <summary>
    /// Swaps mods the game integration says are made for another mod loader or game version for a version that is, when
    /// their mod site has one (no asking: there is nothing to choose). Mods with no fitting version stay, and keep being
    /// reported so the user decides. Returns what changed ("name → version").
    /// </summary>
    public IReadOnlyList<string> FitModVersions(string gameId, string profileName, IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var changed = new List<string>();
        if (GameKey(gameId) is not { } gameKey)
        {
            return changed;
        }

        var context = SourceContext(gameId);
        var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var problems = PreviewDeploy(gameId, profileName).Generated?.Diagnostics ?? [];
        foreach (var action in problems.SelectMany(d => d.Actions).Where(a => a.Kind == "change-version" && a.AnyFittingVersion && a.Mods.Count > 0))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mod = action.Mods[0];
            if (!tried.Add(mod) || SourceOf(gameId, profileName, mod) is not { } origin)
            {
                continue;
            }

            try
            {
                var fitting = Sources.Resolve(origin.Source, gameKey, origin.Package, null, cancellationToken, context);
                if (fitting.Fits == false)
                {
                    continue;
                }

                var installed = InstallFromSource(gameId, origin.Source, origin.Package, fitting.Version, profileName, progress, cancellationToken);
                var main = installed.Steps.LastOrDefault(s => !s.Dependency)?.PackageId;
                if (main is not null && !string.Equals(main, mod, StringComparison.OrdinalIgnoreCase))
                {
                    RemoveModFromProfile(gameId, profileName, mod); // the fitting one came in under its site name
                }

                changed.Add($"{mod} → {fitting.Version}");
            }
            catch (ModItException)
            {
                // no version for this loader and game version on its site: left as it is
            }
        }

        return changed;
    }

    /// <summary>A name or id with only its letters and digits, lowercase ("Kotlin for Forge" and "kotlin_for-forge" both "kotlinforforge").</summary>
    public static string Squash(string text) => new(text.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());

    private (string PackageId, string Source)? FindOnSources(string gameKey, IReadOnlySet<string> sources, string modId, IReadOnlyDictionary<string, string> context, CancellationToken cancellationToken)
    {
        foreach (var source in sources)
        {
            foreach (var candidate in SiteNumber(modId) is not null ? [modId] : new[] { modId.Replace('_', '-').ToLowerInvariant(), modId }.Distinct(StringComparer.Ordinal))
            {
                try
                {
                    var release = Sources.Resolve(source, gameKey, candidate, null, cancellationToken, context);
                    return (release.PackageId, source);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // not on this source under that name
                }
            }
        }

        // Ids often drop the spaces and dashes of the site's name ("kotlinforforge" is "Kotlin for Forge",
        // kotlin-for-forge): search by name and accept a result whose name or id is the same once those are ignored.
        var wanted = Squash(modId);
        if (wanted.Length < 3)
        {
            return null;
        }

        var queries = new[] { modId.Replace('_', ' ').Replace('-', ' '), wanted[..Math.Min(wanted.Length, Math.Max(4, wanted.Length / 2))], wanted[..Math.Min(wanted.Length, 6)] }
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
        {
            foreach (var query in queries)
            {
                try
                {
                    if (Sources.Search(source, gameKey, query, 50, cancellationToken, context)
                            .FirstOrDefault(p => Squash(p.PackageId) == wanted || Squash(p.Name) == wanted) is { } match)
                    {
                        return (match.PackageId, source);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // the site couldn't search right now: try the next
                }
            }
        }

        return null;
    }

    /// <summary>Turns on required mods that are turned off, and installs the rest (with their own dependencies) into the profile.</summary>
    public SourceInstallResult AddMissingDependencies(string gameId, string profileName, IReadOnlyList<MissingDependency> missing,
        IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var steps = new List<SourceInstallStep>();
        foreach (var m in missing)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (m.Disabled)
            {
                SetModEnabled(gameId, profileName, m.PackageId, true);
                steps.Add(new SourceInstallStep(m.PackageId, "", AlreadyInstalled: true, Dependency: true));
            }
            else
            {
                steps.AddRange(InstallFromSource(gameId, m.Source, m.PackageId, null, profileName, progress, cancellationToken).Steps);
            }
        }

        return new SourceInstallResult(steps);
    }

    public SourceInstallResult InstallFromSource(string gameId, string sourcePluginId, string packageId, string? version = null,
        string? addToProfile = null, IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default, string? contentType = null,
        IReadOnlyDictionary<string, string>? linkContext = null)
    {
        var game = ResolveGame(gameId);
        var gameKey = GameKey(gameId) ?? throw new ModItException("This game wasn't added through a game plugin, so it has no mod sources.");
        var context = SourceContext(gameId, contentType);

        // 1. Resolve the dependency closure (depth-first, dependencies before dependents).
        var order = new List<(PackageRelease Release, string? InstalledVersion, bool Dependency, string Source)>();
        var available = Sources.InstallableFor(gameKey).Select(s => s.PluginId).ToHashSet(StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Visit(string id, string? wantedVersion, bool isDependency, string source)
        {
            if (done.Contains(id))
            {
                return;
            }

            if (!visiting.Add(id))
            {
                throw new ModItException($"Dependency cycle detected at '{id}'.");
            }

            cancellationToken.ThrowIfCancellationRequested();
            var installed = InstalledVersions(game.Id, id);
            string? satisfied;
            if (isDependency && wantedVersion is "")
            {
                satisfied = installed.FirstOrDefault(); // "any compatible version": whatever is installed will do
                wantedVersion = null;
            }
            else
            {
                satisfied = isDependency && wantedVersion is not null
                    ? installed.FirstOrDefault(v => LooseVersion.Compare(v, wantedVersion) >= 0)
                    : installed.FirstOrDefault(v => wantedVersion is not null && LooseVersion.Compare(v, wantedVersion) == 0);
            }

            if (satisfied is not null)
            {
                order.Add((new PackageRelease(id, satisfied, [], null), satisfied, isDependency, source));
            }
            else
            {
                progress?.Report(new JobProgress("resolve", order.Count, 0, id));
                var release = Sources.Resolve(source, gameKey, id, wantedVersion, cancellationToken, context);
                if (!string.Equals(release.PackageId, id, StringComparison.OrdinalIgnoreCase))
                {
                    // The source knows the package by another id (e.g. a stable project id vs. its readable name).
                    done.Add(id);
                    if (done.Contains(release.PackageId))
                    {
                        visiting.Remove(id);
                        return;
                    }

                    installed = InstalledVersions(game.Id, release.PackageId);
                }

                foreach (var dep in release.Dependencies)
                {
                    // A dependency may live on another source (e.g. a group mod needing a library hosted elsewhere).
                    var depSource = dep.Source ?? source;
                    if (!available.Contains(depSource))
                    {
                        throw new ModItException($"{release.PackageId} needs {dep.PackageId}, which comes from a mod source that isn't available for this game ({depSource}).");
                    }

                    Visit(dep.PackageId, dep.Version, isDependency: true, depSource);
                }

                var alreadyHave = installed.FirstOrDefault(v => LooseVersion.Compare(v, release.Version) == 0);
                order.Add((release, alreadyHave, isDependency, source));
            }

            visiting.Remove(id);
            done.Add(id);
            done.Add(order[^1].Release.PackageId);
        }

        Visit(packageId, version, isDependency: false, sourcePluginId);

        // 2. Download and install what's missing, then add everything to the profile.
        var downloadDir = Path.Combine(Paths.TempDir, "downloads", Ids.New());
        Directory.CreateDirectory(downloadDir);
        var steps = new List<SourceInstallStep>();
        try
        {
            var i = 0;
            foreach (var (release, installedVersion, isDependency, source) in order)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new JobProgress("install", ++i, order.Count, release.PackageId));
                if (installedVersion is null)
                {
                    // A download link's context (e.g. its one-time key) is for the file it named only, not its dependencies.
                    var downloadContext = linkContext is { Count: > 0 } && !isDependency && source == sourcePluginId
                        ? new Dictionary<string, string>(context.Concat(linkContext.Where(l => !context.ContainsKey(l.Key))).ToDictionary(c => c.Key, c => c.Value), StringComparer.Ordinal)
                        : context;
                    var file = Sources.Download(source, gameKey, release, downloadDir, progress, cancellationToken, downloadContext);
                    var origin = new ArchiveOrigin(source,
                        JsonSerializer.Serialize(new { package = release.PackageId, version = release.Version }), "direct");
                    InstallMod(gameId, file, release.PackageId, release.Version, null, cancellationToken, $"{release.PackageId}-{release.Version}", origin, release.FileType);
                    File.Delete(file);
                }

                // Remember what this version requires (by package id), e.g. to turn those mods' dependents off with them.
                if (release.Dependencies.Count > 0 && Library.FindMod(game.Id, release.PackageId) is { } installedMod)
                {
                    Library.SetModVersionMetadata(installedMod.Id, release.Version,
                        JsonSerializer.Serialize(new { requires = release.Dependencies.Select(d => d.PackageId).Distinct().ToList() }));
                }

                if (addToProfile is not null)
                {
                    AddModToProfile(gameId, addToProfile, release.PackageId, release.Version);
                }

                steps.Add(new SourceInstallStep(release.PackageId, release.Version, installedVersion is not null, isDependency));
            }
        }
        finally
        {
            ContentStore.DeleteDirectoryPublic(downloadDir);
        }

        return new SourceInstallResult(steps);
    }

    private List<string> InstalledVersions(long gameDbId, string modName)
    {
        var mod = Library.FindMod(gameDbId, modName);
        if (mod is null)
        {
            return [];
        }

        var withStaging = Library.ListStagingsForMod(mod.Id).Select(s => s.ModVersionId).ToHashSet();
        return Library.ListModVersions(mod.Id).Where(v => withStaging.Contains(v.Id)).Select(v => v.Version)
            .OrderByDescending(v => v, Comparer<string>.Create(LooseVersion.Compare)).ToList();
    }

    public ModRow ResolveMod(string gameId, string modNameOrUid)
    {
        var game = ResolveGame(gameId);
        return Library.FindMod(game.Id, modNameOrUid) ?? throw new ModItException($"Mod '{modNameOrUid}' is not installed for '{gameId}'.");
    }

    // ================================================================ profiles

    /// <summary>
    /// Creates a modlist and its folder (Games\&lt;Game&gt;\&lt;Modlist&gt;, with the game's layout and, for games that
    /// play from a copy, its copy of the game folder). <paramref name="copyFrom"/>: start with that modlist's mods. If the
    /// folder can't be made, the modlist isn't kept: nothing half-made remains.
    /// </summary>
    public ProfileRow CreateProfile(string gameId, string name, string strategy = Strategies.Hardlink, IProgress<JobProgress>? progress = null,
        CancellationToken cancellationToken = default, ProfileRow? copyFrom = null)
    {
        Strategies.Validate(strategy);
        var installation = ResolveInstallation(gameId);
        if (Library.FindProfile(installation.Id, name) is not null)
        {
            throw new ModItException($"Profile '{name}' already exists.");
        }

        var profile = Library.InsertProfile(installation.Id, name, strategy);
        try
        {
            foreach (var mod in copyFrom is null ? Enumerable.Empty<ProfileModRow>() : Library.ListProfileMods(copyFrom.Id).OrderBy(m => m.Priority))
            {
                Library.UpsertProfileMod(profile.Id, mod.ModId, mod.StagingId, mod.Enabled); // lowest first: the same order
            }

            if (copyFrom is not null && ExportPluginStates(copyFrom) is { } states)
            {
                ImportPluginStates(profile, states);
            }

            EnsureModlistDirectory(ResolveGame(gameId), installation, profile, gameCopy: true, progress, cancellationToken);
            if (copyFrom is not null)
            {
                CopyEdits(copyFrom, profile);
            }

            if (copyFrom is not null && ExportPluginOrder(copyFrom) is { } order)
            {
                ImportPluginOrder(profile, order);
            }

            if (copyFrom is not null && CategoriesOf(copyFrom) is { } categories && categories != ModCategories.None)
            {
                SaveCategories(profile, categories);
            }
        }
        catch
        {
            Library.DeleteProfile(profile.Id);
            throw;
        }

        return profile;
    }

    /// <summary>
    /// Deletes a profile (a modlist of a game with one folder). Its mods stay installed in the library. When it's the one
    /// deployed, the game folder is restored first (ModIt's files taken out, originals put back).
    /// </summary>
    public void DeleteProfile(string gameId, string name, IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var profile = ResolveProfile(gameId, name);
        if (Library.FindDeployment(profile.InstallationId)?.ProfileId == profile.Id)
        {
            Purge(gameId, progress, cancellationToken);
        }

        Library.DeleteProfile(profile.Id);
        ImportPluginStates(profile, null);
        ImportPluginOrder(profile, null);
        SaveCategories(profile, null);
        RemoveModlistFolder(Library.GetInstallation(profile.InstallationId), ResolveGame(gameId), profile); // its own game folder too
    }

    public ProfileRow ResolveProfile(string gameId, string nameOrUid)
    {
        var installation = ResolveInstallation(gameId);
        return Library.FindProfile(installation.Id, nameOrUid) ?? throw new ModItException($"Profile '{nameOrUid}' does not exist for '{gameId}'.");
    }

    /// <summary>Adds a mod to a profile (top priority) or re-pins it to a version. Defaults to the newest installed version.</summary>
    public void AddModToProfile(string gameId, string profile, string mod, string? version = null, bool enabled = true)
    {
        var p = ResolveProfile(gameId, profile);
        var m = ResolveMod(gameId, mod);
        var stagings = Library.ListStagingsForMod(m.Id);
        StagingRow? staging;
        if (version is null)
        {
            staging = stagings.LastOrDefault();
        }
        else
        {
            var v = Library.ListModVersions(m.Id).FirstOrDefault(x => x.Version == version)
                ?? throw new ModItException($"Version '{version}' of '{m.Name}' is not installed.");
            staging = stagings.LastOrDefault(s => s.ModVersionId == v.Id);
        }

        if (staging is null)
        {
            throw new ModItException($"'{m.Name}' has no staged files.");
        }

        Library.UpsertProfileMod(p.Id, m.Id, staging.Id, enabled);
        KeepModsFolderInStep(gameId, p);
    }

    public void SetModEnabled(string gameId, string profile, string mod, bool enabled)
    {
        var p = ResolveProfile(gameId, profile);
        var m = ResolveMod(gameId, mod);
        Library.SetProfileModEnabled(p.Id, m.Id, enabled);
    }

    public void RemoveModFromProfile(string gameId, string profile, string mod)
    {
        var p = ResolveProfile(gameId, profile);
        var m = ResolveMod(gameId, mod);
        Library.RemoveProfileMod(p.Id, m.Id);
        KeepModsFolderInStep(gameId, p);
    }

    /// <summary>Moves a mod to a 0-based position in the priority order (0 = lowest priority; last = wins all conflicts).</summary>
    public void MoveMod(string gameId, string profile, string mod, int newIndex)
    {
        var p = ResolveProfile(gameId, profile);
        var m = ResolveMod(gameId, mod);
        var order = Library.ListProfileMods(p.Id).Select(x => x.ModId).ToList();
        if (!order.Remove(m.Id))
        {
            throw new ModItException($"'{m.Name}' is not part of profile '{p.Name}'.");
        }

        order.Insert(Math.Clamp(newIndex, 0, order.Count), m.Id);
        Library.SetProfileModOrder(p.Id, order);
    }

    // ================================================================ deployment

    public DeploymentPreview PreviewDeploy(string gameId, string profile)
    {
        var p = ResolveProfile(gameId, profile);
        var installation = Library.GetInstallation(p.InstallationId);
        var (desired, conflicts, generated) = BuildDesired(gameId, installation, p, stageGenerated: false, CancellationToken.None);
        // Deploying would move it to its own game folder: everything is new there.
        var input = RootsAfterPrepare(installation, p) is { } moved
            ? new DeploymentPlanInput(installation.Uid, "preview", moved, desired, [], [], [], Library.ListStagings().ToDictionary(s => s.Id, s => s.Uid), p.Strategy)
            : BuildInput(installation, "preview", desired, p.Strategy);
        var plan = _planner.Plan(input, DiskProbe.Instance);
        return new DeploymentPreview(plan with { Ops = WithoutKeptFolders(plan.Ops) }, conflicts) { Generated = generated };
    }

    /// <summary>
    /// Leaves out removing folders that will stay because something else is in them (e.g. settings a mod wrote while
    /// playing). Every deploy tries them again, in case they're empty by then, but they aren't a change waiting to be deployed.
    /// </summary>
    private static List<OpRow> WithoutKeptFolders(IReadOnlyList<OpRow> ops)
    {
        var gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changes = new List<OpRow>(ops.Count);
        foreach (var op in ops) // files first, then folders from the deepest up
        {
            if (op.Kind == OpKinds.Rmdir && Directory.Exists(op.Target) && Directory.EnumerateFileSystemEntries(op.Target).Any(e => !gone.Contains(e)))
            {
                continue;
            }

            if (op.Kind is OpKinds.Remove or OpKinds.Rmdir)
            {
                gone.Add(op.Target);
            }

            changes.Add(op);
        }

        return changes;
    }

    /// <summary>
    /// The problems the game integration would report for the profile with some settings changed (e.g. before changing
    /// the mod loader version), without changing anything.
    /// </summary>
    public IReadOnlyList<GameDiagnostic> ProblemsWithSettings(string gameId, string profile, IReadOnlyDictionary<string, string> settings)
    {
        var p = ResolveProfile(gameId, profile);
        var installation = Library.GetInstallation(p.InstallationId);
        var (_, _, generated) = BuildDesired(gameId, installation, p, stageGenerated: false, CancellationToken.None, settings);
        return generated?.Diagnostics ?? [];
    }

    public const string GeneratedModName = "[generated]";

    /// <summary>
    /// The profile's files after conflict resolution, plus any files the game integration generates for it
    /// (always copied; they override mod files at the same path). Generated content is staged like any mod
    /// (as a deterministic archive) so deployment, verification and rollback treat it the same way.
    /// </summary>
    private (IReadOnlyList<DesiredFile> Desired, IReadOnlyList<FileConflict> Conflicts, GeneratedFiles? Generated) BuildDesired(
        string gameId, InstallationRow installation, ProfileRow profile, bool stageGenerated, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? settingsOverride = null)
    {
        var resolved = ConflictResolver.Resolve(Library.GetProfileFiles(profile.Id));
        var game = Library.GetGame(installation.GameId);
        // Files games or tools change in place (the plugin's CopyPatterns) are this modlist's private copies, never links
        // to ModIt's stored copy (which every modlist using the mod shares).
        var mutable = LayoutOf(game).CopyPatterns.Select(Pattern).ToList();
        var resolution = resolved with { Desired = WithEdits(installation, profile, resolved.Desired.Select(d => mutable.Any(p => p.Matches(d.RelPath)) ? d with { ForceCopy = true } : d), keep: stageGenerated) };
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        var type = definition.GameType is null ? null : Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == definition.GameType);
        if (type is not { GeneratesFiles: true } || !Integrations.IsAvailable(game.PluginId))
        {
            return (resolution.Desired, resolution.Conflicts, null);
        }

        var mods = Library.ListProfileMods(profile.Id).Where(m => m.Enabled).ToList();
        var modByStaging = mods.ToDictionary(m => m.StagingId, m => m.ModName);
        var desiredKeys = resolution.Desired.Select(d => (d.RootId, d.PathKey)).ToHashSet();
        var removed = Library.GetDeployedFiles(installation.Id).Select(f => (f.RootId, f.PathKey)).Where(k => !desiredKeys.Contains(k)).ToHashSet();
        var kept = KeptProfileFiles(game, installation, profile);
        var order = PluginOrderOf(profile);
        var context = new GenerationContext(
            profile.Name,
            RootsOf(installation),
            resolution.Desired.Select(d => new GenerationFile(d.RootId, d.RelPath, d.Source ?? Paths.StagingFile(d.StagingUid, d.RootId, d.RelPath),
                modByStaging.GetValueOrDefault(d.StagingId, "?")))
                .Where(f => File.Exists(f.StagedPath)).ToList(), // one that's gone (see MissingModFiles) mustn't stop the checks of the rest
            removed,
            mods.Select(m => (m.ModName, (int)m.Priority)).ToList())
        {
            Settings = settingsOverride is null ? definition.Settings : definition.Settings.Concat(settingsOverride).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.Ordinal),
            Originals = Library.GetBaselines(installation.Id).Where(b => removed.Contains((b.RootId, b.PathKey)))
                .Select(b => new GenerationOriginal(b.RootId, b.PathKey, Paths.BaselineBlob(installation.Uid, Hashing.Hex(b.Sha256)))).ToList(),
            Kept = kept,
            GameFileVersion = GameFileVersion(gameId),
            LoadOrderStates = PluginStatesOf(profile),
            LoadOrder = order?.Order ?? [],
            KeptChanged = order is not null && order.Kept != FingerprintOf(kept),
        };

        var generated = Integrations.GenerateFiles(game.PluginId, definition.GameType!, context, cancellationToken);
        if (settingsOverride is null && generated is { FoundSettings.Count: > 0 })
        {
            RecordFoundSettings(game.Id, type, generated.FoundSettings);
        }
        if (generated is null || generated.Files.Count == 0)
        {
            return (resolution.Desired, resolution.Conflicts, generated);
        }

        var extra = GeneratedDesired(gameId, definition, generated.Files, stageGenerated);
        var overridden = extra.Select(e => (e.RootId, e.PathKey)).ToHashSet();
        var combined = resolution.Desired.Where(d => !overridden.Contains((d.RootId, d.PathKey))).Concat(extra).ToList();
        return (combined, resolution.Conflicts, generated);
    }

    private List<DesiredFile> GeneratedDesired(string gameId, GameDefinition definition, IReadOnlyList<GeneratedFile> files, bool stage)
    {
        if (files.Count > 32)
        {
            throw new ModItException("The game plugin tried to generate too many files.");
        }

        // Deterministic archive: sorted entries, fixed timestamps, no compression → same content, same hash.
        var entries = new SortedDictionary<string, (string Root, string Rel, byte[] Bytes)>(StringComparer.Ordinal);
        foreach (var f in files)
        {
            if (!definition.Roots.ContainsKey(f.RootId))
            {
                throw new ModItException($"The game plugin tried to write to an unknown location '{f.RootId}'.");
            }

            var rel = Archives.ArchivePathValidator.Normalize(f.RelPath);
            var bytes = System.Text.Encoding.UTF8.GetBytes(f.Content);
            if (bytes.Length > 1024 * 1024)
            {
                throw new ModItException("A generated file is larger than 1 MB.");
            }

            entries[$"{f.RootId}/{rel}"] = (f.RootId, rel, bytes);
        }

        using var ms = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, e) in entries)
            {
                var entry = zip.CreateEntry(name, System.IO.Compression.CompressionLevel.NoCompression);
                entry.LastWriteTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
                using var s = entry.Open();
                s.Write(e.Bytes);
            }
        }

        var zipBytes = ms.ToArray();
        var version = Hashing.Hex(Hashing.Sha256(zipBytes))[..12];
        var plan = new InstallPlan
        {
            Rules = entries.Values.Select(e => e.Root).Distinct().Select(r => new MappingRule(r, r, "")).ToList(),
            StripSingleTopFolder = false,
        };

        var game = ResolveGame(gameId);
        var existing = Library.FindMod(game.Id, GeneratedModName) is { } mod
            ? Library.ListModVersions(mod.Id).FirstOrDefault(v => v.Version == version) is { } v
                ? Library.ListStagingsForMod(mod.Id).FirstOrDefault(s => s.ModVersionId == v.Id)
                : null
            : null;

        if (existing is null && stage)
        {
            var temp = Path.Combine(Paths.TempDir, $"generated-{Ids.New()}.zip");
            File.WriteAllBytes(temp, zipBytes);
            try
            {
                existing = InstallMod(gameId, temp, GeneratedModName, version, plan,
                    origin: new ArchiveOrigin("modit", "{\"generated\":true}", "generated")).Staging;
            }
            finally
            {
                File.Delete(temp);
            }
        }

        if (existing is not null)
        {
            return Library.GetStagingFiles(existing.Id)
                .Select(f => new DesiredFile(f.RootId, f.PathKey, f.RelPath, existing.Id, existing.Uid, f.Xxh128, f.Size) { ForceCopy = true })
                .ToList();
        }

        // Preview of content not staged yet: it will certainly be (re)written.
        return entries.Values.Select(e =>
        {
            var h = new System.IO.Hashing.XxHash128();
            h.Append(e.Bytes);
            return new DesiredFile(e.Root, PathKeys.For(e.Rel), e.Rel, -1, "", h.GetHashAndReset(), e.Bytes.Length) { ForceCopy = true };
        }).ToList();
    }

    public DeploymentReport Deploy(string gameId, string profile, IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var p = ResolveProfile(gameId, profile);
        var installation = Library.GetInstallation(p.InstallationId);
        using var _ = InstallationLock.Acquire(Paths, installation.Uid, LockTimeout);
        EnsureNoInterrupted(installation);

        progress?.Report(new JobProgress("prepare", 0, 0));
        EnsureStoredFiles(p);
        var files = Library.GetProfileFiles(p.Id);
        var corrupt = files.Select(f => f.File.StagingId).Distinct().Select(Library.GetStaging).Where(s => s.State != "ready").ToList();
        if (corrupt.Count > 0)
        {
            throw new ModItException($"{corrupt.Count} staged mod(s) are marked corrupt; run 'modit verify --repair' first.");
        }

        // Another modlist's load order, as a tool may have left it, is kept with that modlist before this one takes its place.
        if (Library.FindDeployment(installation.Id)?.ProfileId is long before && before != p.Id)
        {
            KeepProfileFiles(Library.GetGame(installation.GameId), installation, Library.GetProfile(before));
        }

        // Where this modlist plays from: its own copy of the game folder (made now if needed) when the game uses them.
        (installation, var fresh) = PrepareModlistFolder(installation, p, progress, cancellationToken);
        progress?.Report(new JobProgress("prepare", 0, 0));
        var (desired, _, generated) = BuildDesired(gameId, installation, p, stageGenerated: true, cancellationToken);
        var force = fresh ? desired.Select(d => (d.RootId, d.PathKey)).ToHashSet() : null; // a new copy has none of them yet
        var report = Run(installation, p, "deploy", desired, p.Strategy, force, progress, cancellationToken);
        foreach (var d in generated?.Diagnostics ?? [])
        {
            report.Warnings.Add($"[{d.Severity}] {d.Message}");
        }

        // The modlist folder stays whole (e.g. one from before this layout) and keeps what this deploy generated for it.
        progress?.Report(new JobProgress("finish", 0, 0));
        var game = Library.GetGame(installation.GameId);
        EnsureModlistDirectory(game, installation, p, gameCopy: false, null, cancellationToken);
        KeepProfileFiles(game, installation, p);
        return report;
    }

    /// <summary>Removes every deployed file and restores every displaced original: the game returns to its baseline.</summary>
    public DeploymentReport Purge(string gameId, IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var installation = ResolveInstallation(gameId);
        using var _ = InstallationLock.Acquire(Paths, installation.Uid, LockTimeout);
        EnsureNoInterrupted(installation);
        var strategy = Library.FindDeployment(installation.Id)?.Strategy ?? Strategies.Copy;
        return Run(installation, null, "purge", [], strategy, null, progress, cancellationToken);
    }

    /// <summary>
    /// Deployed files that are no longer in the game folder (removed outside ModIt). Only checks that each file exists,
    /// so it's quick enough to run before every start; <see cref="Verify"/> with repair puts them back. Files the game's
    /// tools delete as they work don't count.
    /// </summary>
    public IReadOnlyList<string> MissingDeployedFiles(string gameId)
    {
        var installation = ResolveInstallation(gameId);
        var roots = RootsOf(installation);
        var removedByTools = LayoutOf(ResolveGame(gameId)).RemovedByTools.Select(Pattern).ToList();
        return Library.GetDeployedFiles(installation.Id)
            .Where(f => roots.TryGetValue(f.RootId, out var root) && !File.Exists(Path.Combine(root, ModItPaths.ToOs(f.RelPath))) && !removedByTools.Any(p => p.Matches(f.RelPath)))
            .Select(f => f.RelPath)
            .ToList();
    }

    /// <summary>
    /// Checks the deployed and stored files; with <paramref name="repair"/>, puts them right. <paramref name="keepChanged"/>:
    /// only puts back missing files, so what tools made of the others stays.
    /// </summary>
    public VerifyReport Verify(string gameId, bool repair, IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default, bool keepChanged = false)
    {
        var removedByTools = LayoutOf(ResolveGame(gameId)).RemovedByTools.Select(Pattern).ToList();
        var installation = ResolveInstallation(gameId);
        var interrupted = _recovery.FindInterrupted(installation.Uid);
        var roots = RootsOf(installation);
        var missing = new List<string>();
        var modified = new List<string>();
        var force = new HashSet<(string, string)>();

        foreach (var f in Library.GetDeployedFiles(installation.Id))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(roots[f.RootId], ModItPaths.ToOs(f.RelPath));
            if (!File.Exists(path))
            {
                if (removedByTools.Any(p => p.Matches(f.RelPath)))
                {
                    continue;
                }

                missing.Add($"{f.RootId}/{f.RelPath}");
                force.Add((f.RootId, f.PathKey));
            }
            else if (!Hashing.Equal(Hashing.Xxh128File(path), f.Xxh128))
            {
                modified.Add($"{f.RootId}/{f.RelPath}");
                if (!keepChanged)
                {
                    force.Add((f.RootId, f.PathKey));
                }
            }
        }

        var corrupt = new List<string>();
        var actions = new List<string>();
        foreach (var staging in Library.ListStagings())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stagingFiles = Library.GetStagingFiles(staging.Id);
            var problems = Content.VerifyStaging(staging.Uid, stagingFiles);
            if (problems.Count == 0)
            {
                continue;
            }

            corrupt.Add($"{staging.Uid}: {string.Join(", ", problems.Take(5))}{(problems.Count > 5 ? ", …" : "")}");
            if (repair)
            {
                var archive = Library.GetArchive(staging.ArchiveId);
                Content.RebuildStaging(staging.Uid, Paths.ArchivePath(Hashing.Hex(archive.Sha256)), InstallPlan.FromJson(staging.PlanJson), stagingFiles, cancellationToken);
                Library.SetStagingState(staging.Id, "ready");
                actions.Add($"rebuilt staging {staging.Uid} from its archive");
            }
            else
            {
                Library.SetStagingState(staging.Id, "corrupt");
            }
        }

        if (repair && interrupted.Count == 0 && force.Count > 0)
        {
            var deployment = Library.FindDeployment(installation.Id);
            if (deployment?.ProfileId is long profileId)
            {
                var p = Library.GetProfile(profileId);
                using var _ = InstallationLock.Acquire(Paths, installation.Uid, LockTimeout);
                var (desired, _, _) = BuildDesired(gameId, installation, p, stageGenerated: true, cancellationToken);
                var report = Run(installation, p, "deploy", desired, p.Strategy, force, progress, cancellationToken);
                actions.Add($"redeployed {force.Count} file(s); {report.Quarantined.Count} modified file(s) moved to the overwrite folder");
            }
        }

        return new VerifyReport(interrupted, missing, modified, corrupt, actions);
    }

    public IReadOnlyList<TxnRow> FindInterrupted(string? gameId = null) =>
        _recovery.FindInterrupted(gameId is null ? null : ResolveInstallation(gameId).Uid);

    public IReadOnlyList<RecoveryOutcome> Recover(string? gameId, RecoveryMode mode, IProgress<JobProgress>? progress = null)
    {
        var outcomes = new List<RecoveryOutcome>();
        foreach (var txn in FindInterrupted(gameId))
        {
            using var _ = InstallationLock.Acquire(Paths, txn.InstallationUid, LockTimeout);
            outcomes.Add(_recovery.Recover(txn, mode, progress));
        }

        return outcomes;
    }

    private DeploymentReport Run(InstallationRow installation, ProfileRow? profile, string kind, IReadOnlyList<DesiredFile> desired, string strategy,
        IReadOnlySet<(string, string)>? force, IProgress<JobProgress>? progress, CancellationToken cancellationToken)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var txnUid = Ids.New();
        var input = BuildInput(installation, txnUid, desired, strategy) with { ForceRedeploy = force };
        var plan = _planner.Plan(input, DiskProbe.Instance);
        var planTime = sw.Elapsed;
        var txn = new TxnRow(txnUid, installation.Uid, profile?.Uid, kind, TxnStates.Running, strategy, Clock.NowMs(), null);
        var report = _executor.Execute(txn, installation.Id, profile?.Id, plan, progress, cancellationToken);
        report.Timings["plan"] = planTime;
        DropOldEdits(installation);
        return report;
    }

    private DeploymentPlanInput BuildInput(InstallationRow installation, string txnUid, IReadOnlyList<DesiredFile> desired, string strategy) =>
        new(installation.Uid, txnUid, RootsOf(installation), desired,
            Library.GetDeployedFiles(installation.Id), Library.GetDeployedDirs(installation.Id), Library.GetBaselines(installation.Id),
            Library.ListStagings().ToDictionary(s => s.Id, s => s.Uid), strategy);

    private void EnsureNoInterrupted(InstallationRow installation)
    {
        var interrupted = _recovery.FindInterrupted(installation.Uid);
        if (interrupted.Count > 0)
        {
            throw new RecoveryRequiredException(interrupted);
        }
    }
}
