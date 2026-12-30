using ModIt.Installation;

namespace ModIt.Core;

/// <summary>A kind of game that an installed game integration (plugin) can manage.</summary>
public sealed record GameTypeDescriptor(
    string PluginId,
    string GameType,
    string DisplayName,
    string? Description,
    IReadOnlyDictionary<string, string> Roots,
    string AddMode)
{
    /// <summary>Set when each modlist plays from its own copy of the game folder (see ModlistFolders.cs).</summary>
    public ModlistFolderSpec? ModlistFolder { get; init; }

    /// <summary>What each modlist's folder holds besides its game copy (null: the default; see GameDirectories.cs).</summary>
    public ModlistLayoutSpec? ModlistLayout { get; init; }

    /// <summary>Steam app id used to find the installation automatically.</summary>
    public string? SteamAppId { get; init; }

    /// <summary>Files that must exist in a folder for it to be this game (e.g. the game executable).</summary>
    public IReadOnlyList<string> RequiredFiles { get; init; } = [];

    /// <summary>URI that starts the game (e.g. steam://rungameid/…), if the game can be launched.</summary>
    public string? LaunchUri { get; init; }

    /// <summary>The integration writes files at deploy time (e.g. a plugin load-order file).</summary>
    public bool GeneratesFiles { get; init; }

    /// <summary>Settings the user picks when adding the game (e.g. mod loader, game version).</summary>
    public IReadOnlyList<GameSetting> Settings { get; init; } = [];

    /// <summary>The workspace layout the plugin asked for (empty: the default layout).</summary>
    public IReadOnlyList<GameView> Views { get; init; } = [];

    /// <summary>Set when ModIt can create installations itself: the folder name it keeps for them under its data folder.</summary>
    public string? ManagedFolder { get; init; }

    /// <summary>What one managed installation is called (e.g. "Instance").</summary>
    public string InstanceTerm { get; init; } = "Installation";

    /// <summary>The game's own picture from its plugin (a local PNG), used when no store artwork exists.</summary>
    public string? ArtworkHeader { get; init; }

    /// <summary>The default picture for each setup of the game (a local PNG).</summary>
    public string? InstanceArtwork { get; init; }

    /// <summary>The integration can find the game's own official pictures in the files it downloaded (see GameArtwork).</summary>
    public bool ArtworkFromGameFiles { get; init; }

    /// <summary>Files inside a mod archive that identify the mod and its version (read from mod-site files to recommend a version).</summary>
    public IReadOnlyList<string> ModInfoFiles { get; init; } = [];

    /// <summary>Small files in the game folder people can edit in ModIt (e.g. options, saved servers).</summary>
    public IReadOnlyList<GameDocument> Documents { get; init; } = [];

    /// <summary>The kinds of files a mod for this game can be (e.g. mods, resource packs), the first being the default. Empty: just mods.</summary>
    public IReadOnlyList<GameFileType> FileTypes { get; init; } = [];

    /// <summary>Small files or folders that can be shared with a modlist (e.g. game options, mod configs).</summary>
    public IReadOnlyList<GameShareableFile> ShareableFiles { get; init; } = [];

    /// <summary>Set when the integration can read another mod manager's folder for this game: what it's called.</summary>
    public string? ManagerImportLabel { get; init; }

    /// <summary>Which folder to choose for that import.</summary>
    public string? ManagerImportHint { get; init; }

    /// <summary>The folder with the game's logs, as a root template in a known folder; ModIt reads it, never writes there.</summary>
    public string? LogsFolder { get; init; }

    /// <summary>Programs people use with this game, which ModIt can download (or point to) and start.</summary>
    public IReadOnlyList<GameTool> Tools { get; init; } = [];

    /// <summary>Programs that start the game in place of its store launch when present (the first present one is used).</summary>
    public IReadOnlyList<LaunchProgram> LaunchPrograms { get; init; } = [];

    /// <summary>Key identifying this game type across plugins ("pluginId:gameType").</summary>
    public string Key => $"{PluginId}:{GameType}";
}

/// <summary>A workspace view: Kind is one of GameView.Kinds; PathPrefix narrows a "mods" view to mods with files under that folder.</summary>
public sealed record GameView(string Id, string Label, string Kind, string? PathPrefix, string? Description, string? Content = null)
{
    public static readonly IReadOnlySet<string> Kinds = new HashSet<string>(StringComparer.Ordinal) { "overview", "mods", "browse", "order", "files", "settings" };
}

/// <summary>A per-game setting: free text when <see cref="Options"/> is empty, otherwise one of them.</summary>
public sealed record GameSetting(string Key, string Label, IReadOnlyList<string> Options, string? Default, string? Description)
{
    /// <summary>Chosen only when the game is added; shown but not changeable afterwards.</summary>
    public bool Locked { get; init; }

    /// <summary>"memory": the options are gigabytes of RAM.</summary>
    public string? Kind { get; init; }

    /// <summary>The options depend on these settings and come from the game plugin (see IGameIntegrations.SettingOptions).</summary>
    public IReadOnlyList<string> OptionsFrom { get; init; } = [];

    /// <summary>Changing it means setting the game up again (e.g. a different mod loader version to install).</summary>
    public bool NeedsSetup { get; init; }
}

/// <summary>A file or folder (Path, '/'-separated, relative to Root) that can be shared with a modlist.</summary>
public sealed record GameShareableFile(string Root, string Path, string Label);

/// <summary>A kind of file for a game (e.g. "resourcepack", "Resource packs"), see GameTypeDescriptor.FileTypes.</summary>
public sealed record GameFileType(string Id, string Label, string? Description);

/// <summary>A file the profile deploys: where it goes, where its staged copy is, and which mod provides it.</summary>
public sealed record GenerationFile(string RootId, string RelPath, string StagedPath, string ModName);

/// <summary>What a game integration sees when generating files: each root as it will look after deployment.</summary>
public sealed record GenerationContext(
    string ProfileName,
    IReadOnlyDictionary<string, string> Roots,
    IReadOnlyList<GenerationFile> Files,
    IReadOnlySet<(string RootId, string PathKey)> Removed,
    IReadOnlyList<(string Name, int Priority)> Mods)
{
    /// <summary>The game's settings (e.g. mod loader and game version).</summary>
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// Removed paths whose original (the file there before ModIt first deployed) comes back: what the integration sees there
    /// is that original, e.g. a settings file it rewrites from the version the person had.
    /// </summary>
    public IReadOnlyList<GenerationOriginal> Originals { get; init; } = [];

    /// <summary>The layout's profile files as this modlist last had them, with changes tools made since.</summary>
    public IReadOnlyList<GeneratedFile> Kept { get; init; } = [];

    /// <summary>The version of the game's own program, e.g. "1.6.1170"; null when it isn't known.</summary>
    public string? GameFileVersion { get; init; }

    /// <summary>Load order entries the user turned on or off in this modlist, by name.</summary>
    public IReadOnlyDictionary<string, bool> LoadOrderStates { get; init; } = new Dictionary<string, bool>();

    /// <summary>The order the user put this modlist's load order entries in; empty when they didn't.</summary>
    public IReadOnlyList<string> LoadOrder { get; init; } = [];

    /// <summary>Whether <see cref="Kept"/> changed since the user set <see cref="LoadOrder"/>.</summary>
    public bool KeptChanged { get; init; }
}

/// <summary>An original file ModIt backed up (BlobPath) that returns to RootId/PathKey when the deployed file there goes.</summary>
public sealed record GenerationOriginal(string RootId, string PathKey, string BlobPath);

/// <summary>A problem a game integration found). ModId: for Code "missing-mod", the id of the needed mod.</summary>
public sealed record GameDiagnostic(string Severity, string Code, string Message, string? ModId = null)
{
    /// <summary>A longer explanation shown on request (file names, versions, the author's reason).</summary>
    public string? Details { get; init; }

    /// <summary>One-click fixes the game integration suggests (see <see cref="GameDiagnosticAction"/>).</summary>
    public IReadOnlyList<GameDiagnosticAction> Actions { get; init; } = [];
}

/// <summary>
/// A suggested fix: "remove" Mods from the profile; "install" ModId from a mod source; "change-version" of Mods[0]
/// (the user picks a version from its source; Range says what's needed); "settings" opens the game's settings; "add" (only
/// ModIt's own) adds Mods[0] from the library, at version Range, or turns it back on; "open-page" opens Url; "get" (only
/// ModIt's own) installs package ModId from the source in Range; "tools" (only ModIt's own) opens the Tools page.
/// </summary>
public sealed record GameDiagnosticAction(string Kind, string Label, IReadOnlyList<string> Mods, string? ModId, string? Range)
{
    public string? Url { get; init; }

    /// <summary>"change-version": any version made for the game's settings fixes it (ModIt may switch to one without asking).</summary>
    public bool AnyFittingVersion { get; init; }
}

public sealed record GeneratedFile(string RootId, string RelPath, string Content);

/// <summary>An entry of the game's load order, whether it's loaded, and what to know about it (see LoadOrderEntryDto).</summary>
public sealed record LoadOrderPlugin(string Name, string State)
{
    public const string Active = "active";
    public const string Inactive = "inactive";
    public const string Failed = "failed";

    public bool IsActive => State == Active;

    public string? Index { get; init; }

    public string? Kind { get; init; }

    public string? Mod { get; init; }

    public bool Required { get; init; }

    /// <summary>The user can move it in the order.</summary>
    public bool Movable { get; init; }

    public IReadOnlyList<string> Masters { get; init; } = [];

    public IReadOnlyList<(string Severity, string Text)> Notes { get; init; } = [];
}

public sealed record GeneratedFiles(IReadOnlyList<GeneratedFile> Files, IReadOnlyList<GameDiagnostic> Diagnostics, IReadOnlyList<string> Order)
{
    /// <summary>The load order with its inactive entries, where the integration gives more than names.</summary>
    public IReadOnlyList<LoadOrderPlugin> Plugins { get; init; } = [];

    /// <summary>Which of the profile's mods require which (by ModIt mod name), as the game integration worked out.</summary>
    public IReadOnlyList<(string Mod, string Requires)> Requires { get; init; } = [];

    /// <summary>Values the integration found in the game folder for settings that have none yet (e.g. an older instance's mod loader version).</summary>
    public IReadOnlyDictionary<string, string> FoundSettings { get; init; } = new Dictionary<string, string>();
}

/// <summary>A game integration's decision about how an archive is installed.</summary>
public sealed record InstallPlanProposal(InstallPlan Plan, string? ModName, string? Version, IReadOnlyList<string> Notes)
{
    /// <summary>Files inside the archive that are each a mod of their own (a collection), relative with '/'.</summary>
    public IReadOnlyList<string> Split { get; init; } = [];

    /// <summary>The archive has a FOMOD installer: run it, and install the chosen files into its root (Plan is then ignored).</summary>
    public FomodInstall? Fomod { get; init; }
}

/// <summary>A FOMOD installer in an archive: Folder ("" or ending in '/') holds "fomod/ModuleConfig.xml"; its paths go into deploy root Root.</summary>
public sealed record FomodInstall(string Folder, string Root);

/// <summary>
/// Asks the user a FOMOD installer's options (the desktop shows a wizard). Called on a background job thread; it blocks
/// until the user finishes (the session then holds their choices: true) or cancels (false). ImagePath turns an image the
/// installer names into a file on disk, or null.
/// </summary>
public interface IFomodPrompt
{
    bool Choose(ModIt.Installation.Fomod.FomodSession session, Func<string, string?> imagePath, CancellationToken cancellationToken);
}

/// <summary>
/// Game-specific knowledge supplied from outside the core (in practice: sandboxed game plugins via the plugin host).
/// The core never talks to plugins directly; it only uses this interface, so it stays testable without them.
/// </summary>
public interface IGameIntegrations
{
    IReadOnlyList<GameTypeDescriptor> GameTypes { get; }

    bool IsAvailable(string pluginId);

    /// <summary>
    /// Asks the integration how to install an extracted archive. <paramref name="extractedRoot"/> may be read
    /// (through the integration's own brokered access) only for the duration of the call.
    /// <paramref name="packageHint"/> identifies the package when it came from a mod source (e.g. "Owner-Name-1.0.0").
    /// </summary>
    InstallPlanProposal PlanInstall(string pluginId, string gameType, string extractedRoot, IReadOnlyList<string> files, string archiveFileName, string? packageHint,
        IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken);

    /// <summary>The same, when the kind of file is known (<paramref name="fileType"/>: one of the game type's FileTypes ids, e.g. chosen by whoever uploaded it).</summary>
    InstallPlanProposal PlanInstall(string pluginId, string gameType, string extractedRoot, IReadOnlyList<string> files, string archiveFileName, string? packageHint,
        IReadOnlyDictionary<string, string> settings, string? fileType, CancellationToken cancellationToken) =>
        PlanInstall(pluginId, gameType, extractedRoot, files, archiveFileName, packageHint, settings, cancellationToken);

    /// <summary>Files the integration wants written at deploy time, with diagnostics. Null when it has none.</summary>
    GeneratedFiles? GenerateFiles(string pluginId, string gameType, GenerationContext context, CancellationToken cancellationToken) => null;

    /// <summary>What the game's logs in <paramref name="folder"/> say (read-only, for this call); nothing when the integration doesn't read them.</summary>
    GameLogs ReadLogs(string pluginId, string gameType, string folder, string? gameFolder, IReadOnlyList<ModLibrary> libraries, CancellationToken cancellationToken) => GameLogs.None;

    /// <summary>
    /// Sets up (or repairs) an installation ModIt manages: the integration says what to download, write and run in
    /// <paramref name="installRoot"/> (shared by its game type) and <paramref name="instanceRoot"/>, and how to start it.
    /// </summary>
    GameSetupOutcome Setup(string pluginId, string gameType, IReadOnlyDictionary<string, string> settings, string instanceName, string instanceId,
        string installRoot, string instanceRoot, IProgress<JobProgress>? progress, CancellationToken cancellationToken) =>
        throw new ModItException($"The game integration '{pluginId}' can't set up installations.");

    /// <summary>
    /// The game's own official pictures found in <paramref name="installRoot"/> (copied to a cache, checked to be images):
    /// a background, a logo and a line under it. Null when there are none (yet).
    /// </summary>
    GameArtworkFiles? GameArtwork(string pluginId, string gameType, string installRoot, CancellationToken cancellationToken) => null;

    /// <summary>
    /// The version (one of <paramref name="candidates"/>, newest first) the game plugin recommends for a version fix, judged
    /// from each candidate's own files when <paramref name="metadata"/> has them (Exact), else from its name; null if none fits.
    /// </summary>
    /// <summary>Reads an editable document from the game folder.</summary>
    IReadOnlyList<DocumentRow> ReadDocument(string pluginId, string gameType, string documentId, string gameFolder, CancellationToken cancellationToken) => [];

    /// <summary>Reads another mod manager's folder for this game (read-only): its profiles and their mods (each a folder in it).</summary>
    ManagerFolder ReadManagerFolder(string pluginId, string gameType, string folder, CancellationToken cancellationToken) =>
        throw new ModItException("This game can't import from other mod managers.");

    /// <summary>Turns a document's edited rows into file contents (relative path to bytes), for the core to write.</summary>
    IReadOnlyDictionary<string, byte[]> WriteDocument(string pluginId, string gameType, string documentId, string gameFolder, IReadOnlyList<DocumentRow> rows, CancellationToken cancellationToken) =>
        new Dictionary<string, byte[]>();

    /// <summary>Choices for a setting that depends on others (value, label), newest first; empty when unknown.</summary>
    IReadOnlyList<(string Value, string Label)> SettingOptions(string pluginId, string gameType, string key, IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken) => [];

    VersionPick? PickVersion(string pluginId, string gameType, string? range, string? modId, IReadOnlyList<string> candidates,
        IReadOnlyList<IReadOnlyDictionary<string, string>?> metadata, IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken) =>
        range is null && candidates.Count > 0 ? new VersionPick(candidates[0], true) : null;
}

public sealed class NoGameIntegrations : IGameIntegrations
{
    public static NoGameIntegrations Instance { get; } = new();

    public IReadOnlyList<GameTypeDescriptor> GameTypes => [];

    public bool IsAvailable(string pluginId) => false;

    public InstallPlanProposal PlanInstall(string pluginId, string gameType, string extractedRoot, IReadOnlyList<string> files, string archiveFileName, string? packageHint,
        IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken) =>
        throw new ModItException($"The game integration '{pluginId}' is not available.");
}

/// <summary>Local copies of a game's official pictures: a background, and optionally a logo and the line under it.</summary>
public sealed record GameArtworkFiles(string? Header, string? Logo, string? Subtitle);

/// <summary>A recommended version; Exact when it was judged from the version inside its own files.</summary>
public sealed record VersionPick(string Version, bool Exact);

/// <summary>An editable document of two-column rows (e.g. option and value), stored in Files in the game folder.</summary>
public sealed record GameDocument(string Id, string Label, string ColumnA, string ColumnB, IReadOnlyList<string> Files, string? Description);

/// <summary>One row of a document; Extra is the plugin's, kept as is (e.g. a saved server's icon).</summary>
public sealed record DocumentRow(string A, string B)
{
    public IReadOnlyDictionary<string, string> Extra { get; init; } = new Dictionary<string, string>();
}

/// <summary>Another mod manager's folder as read by a game integration: its profiles, and notes for the user.</summary>
public sealed record ManagerFolder(string Format, IReadOnlyList<ManagerProfile> Profiles)
{
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>File names inside mod folders that belong to that manager, not the mod; left out when importing.</summary>
    public IReadOnlyList<string> IgnoreFiles { get; init; } = [];
}

/// <summary>A profile: its mods, lowest priority first (a later mod's files win).</summary>
public sealed record ManagerProfile(string Name, IReadOnlyList<ManagerMod> Mods)
{
    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>A mod: a folder (relative to the chosen one) whose files are the mod.</summary>
public sealed record ManagerMod(string Name, string Folder, bool Enabled, string? Version = null);

/// <summary>
/// A program people use with a game. Downloadable when Package, Asset (a regex for the release file) and Exe are set
/// (by a source offering content type "tool"); otherwise people get it from PageUrl. Arguments may name a root of the
/// game as ${root:id}.
/// </summary>
public sealed record GameTool(string Id, string Name, string Description)
{
    public string? Package { get; init; }

    public string? Asset { get; init; }

    public string? Exe { get; init; }

    public IReadOnlyList<string> Arguments { get; init; } = [];

    public string? PageUrl { get; init; }

    /// <summary>The release file is a setup program ModIt runs (${folder}: the tool's folder) instead of an archive it unpacks.</summary>
    public IReadOnlyList<string> InstallerArguments { get; init; } = [];

    public bool IsInstaller => InstallerArguments.Count > 0;

    /// <summary>Where its program is when it's installed as a mod (a root of the game, and the path in it).</summary>
    public (string Root, string Path)? ModExe { get; init; }

    /// <summary>The mod that brings it (a source and its package there), which Download installs into the modlist.</summary>
    public (string Source, string Package)? Mod { get; init; }

    public ToolRerun? Rerun { get; init; }

    /// <summary>Folders of its own outside the game (known-folder templates) whose files it must be able to replace.</summary>
    public IReadOnlyList<string> WorkFolders { get; init; } = [];

    public bool CanDownload => Package is not null && Asset is not null && Exe is not null;
}

/// <summary>When to recommend running a tool again (see ToolRerunDto). Files are "root/path" patterns with * for any text.</summary>
public sealed record ToolRerun(string Group, string Label, IReadOnlyList<string> Files, IReadOnlyList<string> RequiredAs, bool WhenRemoved, bool Needed)
{
    /// <summary>Files a run that worked writes ("root/path", * within a name); none: a run always counts.</summary>
    public IReadOnlyList<string> Makes { get; init; } = [];
}

/// <summary>A crash log the game's plugin found: its file name in the logs folder, when, and what it says in short.</summary>
public sealed record CrashReport(string File, DateTimeOffset Time, string Title, string? Summary);

/// <summary>What a game's logs say: the crash logger installed (if any), its crash logs (newest first), and problems found.</summary>
public sealed record GameLogs(string? CrashLogger, IReadOnlyList<CrashReport> Reports, IReadOnlyList<GameDiagnostic> Diagnostics)
{
    public static GameLogs None { get; } = new(null, [], []);
}

/// <summary>A library file (.dll) a modlist's mod brings, and when ModIt installed that mod.</summary>
public sealed record ModLibrary(string RootId, string RelPath, string ModName, DateTimeOffset Installed);

/// <summary>
/// A program that starts the game in place of its store launch: at the top of one of the game's roots (e.g. a script
/// extender's loader), or, with Tool set, next to that downloaded tool's program (e.g. a replacement engine).
/// </summary>
/// <summary>A modlist's own copy of the game folder: the game's program, and the files shared with the store's copy as hard links.</summary>
public sealed record ModlistFolderSpec(string Executable, IReadOnlyList<string> Link)
{
    /// <summary>The folder the game's real program runs in, when Executable only starts it.</summary>
    public string? ProgramFolder { get; init; }
}

/// <summary>A modlist folder's layout: its folders, its mods folder, the generated files it keeps, and mutable file patterns.</summary>
public sealed record ModlistLayoutSpec(IReadOnlyList<string> Folders, string? ModsFolder, IReadOnlyList<ProfileFileSpec> ProfileFiles, IReadOnlyList<string> CopyPatterns)
{
    /// <summary>For games whose plugin doesn't say: the modlist's mods (one folder each) and an overwrite folder.</summary>
    public static ModlistLayoutSpec Default { get; } = new(["overwrite"], "mods", [], []);

    /// <summary>Mod files the game's tools delete as they work: not missing when they're gone.</summary>
    public IReadOnlyList<string> RemovedByTools { get; init; } = [];
}

/// <summary>A generated file the modlist keeps its own copy of.</summary>
public sealed record ProfileFileSpec(string Root, string Path, string To);

public sealed record LaunchProgram(string Root, string Exe, string Name)
{
    public string? Tool { get; init; }

    /// <summary>How mods' pages name it in their requirements (part of the name is enough).</summary>
    public IReadOnlyList<string> RequiredAs { get; init; } = [];

    public bool IsNamedBy(string requirement) => RequiredAs.Any(r => requirement.Contains(r, StringComparison.OrdinalIgnoreCase));
}
