namespace ModIt.Plugins.Protocol;

/// <summary>Plugin API version implemented by this build (PLUGIN_SDK.md Â§7).</summary>
public static class ApiVersion
{
    public const int Major = 1;
    public const int Minor = 0;

    public static string Current => $"{Major}.{Minor}.0";
}

public static class Methods
{
    // lifecycle (host â plugin)
    public const string Initialize = "initialize";
    public const string Initialized = "initialized";
    public const string Shutdown = "shutdown";
    public const string Exit = "exit";
    public const string Ping = "$/ping";

    // game contract (host â plugin)
    public const string GameDescribe = "game/describe";
    public const string GamePlanInstall = "game/planInstall";
    public const string GameGenerateFiles = "game/generateFiles";
    public const string GameSetup = "game/setup";
    public const string GameArtwork = "game/artwork";
    public const string GamePickVersion = "game/pickVersion";
    public const string GameSettingOptions = "game/settingOptions";
    public const string GameReadDocument = "game/readDocument";
    public const string GameWriteDocument = "game/writeDocument";
    public const string GameReadManagerFolder = "game/readManagerFolder";
    public const string GameReadLogs = "game/readLogs";

    // source contract (host â plugin)
    public const string SourceDescribe = "source/describe";
    public const string SourceSearch = "source/search";
    public const string SourcePackages = "source/packages";
    public const string SourceResolve = "source/resolve";
    public const string SourceVersions = "source/versions";
    public const string SourceFiles = "source/files";
    public const string SourceDownload = "source/download";
    public const string SourceOpenLink = "source/openLink";
    public const string SourceReadProfile = "source/readProfile";
    public const string SourcePublish = "source/publish";

    // host API (plugin â host)
    public const string HostLog = "host/log";
    public const string HostNetFetch = "host/net.fetch";
    public const string HostFsReadText = "host/fs.readText";
    public const string HostFsList = "host/fs.list";
    public const string HostFsReadBytes = "host/fs.readBytes";
    public const string HostFsReadBytesMany = "host/fs.readBytesMany";
    public const string HostFsReadArchiveText = "host/fs.readArchiveText";
    public const string HostKvGet = "host/kv.get";
    public const string HostKvSet = "host/kv.set";
    public const string HostKvDelete = "host/kv.delete";
}

public static class ErrorCodes
{
    public const string PermissionDenied = "MIT-PLUGIN-PERMISSION-DENIED";
    public const string NotSupported = "MIT-NOT-SUPPORTED";
    public const string InvalidHandle = "MIT-PLUGIN-INVALID-HANDLE";
    public const string LimitExceeded = "MIT-PLUGIN-LIMIT";
}

public sealed record InitializeParams(string HostVersion, string ApiVersion, string PluginId, IReadOnlyList<string> GrantedPermissions, string Platform)
{
    /// <summary>Values of the plugin's non-secret settings (declared in plugin.json). Secret settings are never sent.</summary>
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();
}

public sealed record InitializeResult(string ApiVersion, IReadOnlyList<string> Capabilities);

// ---------------------------------------------------------------- game contract

/// <summary>Describes one game type a game plugin manages (GAME_INTEGRATION_SPEC.md Â§2.1â2.2).</summary>
public sealed record GameTypeInfo
{
    public required string GameType { get; init; }

    /// <summary>
    /// Small files inside a mod archive that say which mod and version it is (e.g. a .jar's fabric.mod.json). ModIt
    /// reads them from a mod site's candidate files (without downloading them all) when recommending a version. At most 8.
    /// </summary>
    public IReadOnlyList<string> ModInfoFiles { get; init; } = [];

    /// <summary>Small files in the game folder people can edit in ModIt (e.g. a game's options or its saved servers).</summary>
    public IReadOnlyList<GameDocumentDto> Documents { get; init; } = [];

    /// <summary>
    /// The kinds of files a mod for this game can be (e.g. mods, resource packs, shader packs), offered when uploading a
    /// file so it lands in the right place for whoever installs it (PlanInstallParams.FileType). The first is the default.
    /// Empty: one kind (mods).
    /// </summary>
    public IReadOnlyList<FileTypeDto> FileTypes { get; init; } = [];

    /// <summary>
    /// Small files or folders worth sharing with a modlist (e.g. game options, mod configs), relative to a root. People pick
    /// which to include when sharing; ModIt copies them (size-limited) and recreates them for whoever imports it.
    /// </summary>
    public IReadOnlyList<ShareableFileDto> ShareableFiles { get; init; } = [];

    /// <summary>
    /// Set when the plugin can read another mod manager's folder for this game (game/readManagerFolder): what to call it
    /// and what folder to choose (e.g. "Choose the instance folder").
    /// </summary>
    public ManagerImportDto? ManagerImport { get; init; }

    /// <summary>
    /// Programs that start the game in place of its store launch when they're in one of its roots (e.g. a script
    /// extender's loader in the game folder). Play uses the first one present.
    /// </summary>
    public IReadOnlyList<LaunchProgramDto> LaunchPrograms { get; init; } = [];

    /// <summary>
    /// Set when each modlist can play from its own copy of the game folder, so its mods, and the files that go next to
    /// the game's program (script extenders, graphics injectors, DLLs), never go into the store's game folder.
    /// </summary>
    public ModlistFolderDto? ModlistFolder { get; init; }

    /// <summary>
    /// What each modlist's folder (Games\&lt;Game&gt;\&lt;Modlist&gt;) holds for this game, besides its own copy of the game
    /// folder (ModlistFolder). Null: ModIt's default (the modlist's mods, one folder each, and an overwrite folder).
    /// </summary>
    public ModlistLayoutDto? ModlistLayout { get; init; }
    /// <summary>Programs people use with this game (e.g. a load-order sorter): ModIt downloads, keeps and starts them.</summary>
    public IReadOnlyList<GameToolDto> Tools { get; init; } = [];

    /// <summary>
    /// The folder the game (or a crash logger mod) writes logs to, as a root template (e.g. "${known:Documents}/My Games/X").
    /// With fs.game.read, game/readLogs gets a read-only handle to it for that call. ModIt never installs anything there.
    /// </summary>
    public string? LogsFolder { get; init; }

    public required string DisplayName { get; init; }

    public string? Description { get; init; }

    /// <summary>rootId â location template ("" = installation folder, "Data", "${known:Documents}/â¦").</summary>
    public required IReadOnlyDictionary<string, string> Roots { get; init; }

    /// <summary>How the user adds an installation: "folder" (user picks a folder) or "detect" (store detection).</summary>
    public string AddMode { get; init; } = "folder";

    public string ProfileTerm { get; init; } = "Profile";

    /// <summary>Steam app id; the host finds the installation (plugins never scan disks).</summary>
    public string? SteamAppId { get; init; }

    /// <summary>Files that must exist in the installation folder (e.g. the game executable).</summary>
    public IReadOnlyList<string> RequiredFiles { get; init; } = [];

    /// <summary>How to start the game (only steam:// URIs are accepted by the host today).</summary>
    public string? LaunchUri { get; init; }

    /// <summary>The plugin implements game/generateFiles (e.g. a plugin load-order file written at deploy time).</summary>
    public bool GeneratesFiles { get; init; }

    /// <summary>
    /// Per-game settings the user chooses when adding the game (e.g. a mod loader and game version). They are passed to
    /// game/planInstall and, as context, to mod sources so they can filter to compatible releases.
    /// </summary>
    public IReadOnlyList<GameSettingDto> Settings { get; init; } = [];

    /// <summary>
    /// How ModIt's workspace for this game is laid out: which views (tabs) it has, in what order, and what they're
    /// called. Empty: ModIt's default layout. See GameViewDto for the kinds.
    /// </summary>
    public IReadOnlyList<GameViewDto> Views { get; init; } = [];

    /// <summary>
    /// Set when ModIt can create installations of this game itself (game/setup): each is one modlist, in its own folder in
    /// Games\Folder, and they share one runtime ("Install") in ModIt's internal runtimes\Folder.
    /// </summary>
    public ManagedGameDto? Managed { get; init; }

    /// <summary>Pictures shipped in the plugin's own folder (relative PNG paths), shown where the store has none.</summary>
    public GameArtworkDto? Artwork { get; init; }
}

/// <summary>
/// Header: the game's picture (e.g. its tile in My Games). Instance: the default picture for each setup of it.
/// FromGameFiles: the plugin implements game/artwork, finding the game's own official pictures in the files the game
/// downloaded into ModIt's folder for it (they're used instead of Header once they exist).
/// </summary>
public sealed record GameArtworkDto(string? Header = null, string? Instance = null, bool FromGameFiles = false)
{
    /// <summary>
    /// Install subfolders game/artwork may look at. The plugin gets a copy: files up to 1 MiB as they are, larger ones as
    /// empty placeholders (names only). Nothing else in the install folder (e.g. a launcher's sign-in files) is shared.
    /// </summary>
    public IReadOnlyList<string> ReadFolders { get; init; } = [];
}

/// <summary>game/artwork: Handle reads the shared "install" folder of a managed game type.</summary>
public sealed record GameArtworkParams(string GameType, string Handle);

/// <summary>A picture in the install folder: a file, or (Entry set) a file inside a zip/jar archive there.</summary>
public sealed record ArtFileDto(string Path, string? Entry = null);

/// <summary>The game's own pictures, each with fallbacks in order: a background, a logo, and a line under the logo.</summary>
public sealed record GameArtworkResult
{
    public IReadOnlyList<ArtFileDto> Header { get; init; } = [];

    public IReadOnlyList<ArtFileDto> Logo { get; init; } = [];

    public IReadOnlyList<ArtFileDto> Subtitle { get; init; } = [];
}

/// <summary>A game type ModIt can set up itself. Folder is a plain folder name (e.g. the game's name).</summary>
public sealed record ManagedGameDto(string Folder, string? InstanceTerm = null);

// ---------------------------------------------------------------- game/setup

/// <summary>
/// Set up (or repair) one installation ModIt manages. Runs again whenever the installation is repaired, so steps must
/// be safe to repeat: downloads whose file already matches are skipped, "run" steps can be skipped with Unless.
/// </summary>
public sealed record GameSetupParams
{
    public required string GameType { get; init; }

    public required IReadOnlyDictionary<string, string> Settings { get; init; }

    /// <summary>The installation's display name and a stable id (letters, digits, '-'), e.g. for a launcher profile key.</summary>
    public required string InstanceName { get; init; }

    public required string InstanceId { get; init; }
}

/// <summary>
/// What the host should do, in order, and how to start the game afterwards. Paths are relative to "install" (shared by
/// every installation of this game type) or "instance" (this installation's folder). In setJson values and in Text
/// arguments, "${install}" and "${instance}" are replaced with the absolute folders, and "${now}" with the time.
/// </summary>
public sealed record GameSetupResult
{
    public required IReadOnlyList<SetupStepDto> Steps { get; init; }

    public LaunchDto? Launch { get; init; }

    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>Settings the setup decided (e.g. which mod loader version it installed), stored with the game's settings.</summary>
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();
}

/// <summary>A file location: Root is "install" or "instance"; Path is relative, with '/' separators and no "..".</summary>
public sealed record PathRefDto(string Root, string Path);

/// <summary>A program argument: literal Text (placeholders allowed) or a Path the host makes absolute.</summary>
public sealed record SetupArgDto(string? Text = null, PathRefDto? Path = null);

/// <summary>
/// One setup step. Kind:
/// "download" (Url, Target, and Sha1/Sha256/Sha512 or Signers; the URL must be in the plugin's net.http scope),
/// "writeText" (Target, Text), "setJson" (Target, Pointer, Value: sets one property in a JSON file, creating it),
/// "run" (Program, Args; Program must be a file downloaded and verified by this same setup; skipped when Unless exists).
/// </summary>
public sealed record SetupStepDto
{
    public required string Kind { get; init; }

    /// <summary>Shown as progress, e.g. "Java runtime" or "Fabric loader".</summary>
    public string? Label { get; init; }

    public string? Url { get; init; }

    public PathRefDto? Target { get; init; }

    public long? Size { get; init; }

    public string? Sha1 { get; init; }

    public string? Sha256 { get; init; }

    public string? Sha512 { get; init; }

    /// <summary>Accepted Authenticode signers (certificate common names) when no hash is published.</summary>
    public IReadOnlyList<string>? Signers { get; init; }

    public string? Text { get; init; }

    public IReadOnlyList<string>? Pointer { get; init; }

    public System.Text.Json.Nodes.JsonNode? Value { get; init; }

    public PathRefDto? Program { get; init; }

    public IReadOnlyList<SetupArgDto>? Args { get; init; }

    public PathRefDto? Unless { get; init; }
}

/// <summary>How to start the game: a program set up by game/setup, its arguments, and setJson steps to apply first.</summary>
public sealed record LaunchDto
{
    public required PathRefDto Program { get; init; }

    public IReadOnlyList<SetupArgDto> Args { get; init; } = [];

    public IReadOnlyList<SetupStepDto> Before { get; init; } = [];

    /// <summary>When the installation is removed: setJson steps whose key path is deleted (Value is ignored), e.g. its launcher profile.</summary>
    public IReadOnlyList<SetupStepDto> OnRemove { get; init; } = [];
}

/// <summary>
/// One view of a game's workspace, rendered by ModIt from a fixed catalog of kinds (plugins describe, they don't draw):
/// "overview" (status, settings, diagnostics), "mods" (the profile's mods; PathPrefix shows only mods with files under
/// that folder, e.g. "resourcepacks/"), "browse" (mod sources), "order" (the order the plugin generates, e.g. a load
/// order), "files" (what deploying will change, and file conflicts), "settings" (the game's settings).
/// </summary>
/// <para>A "browse" view may name a Content type (e.g. "shader", "resourcepack"; none: mods) that mod sources filter by.</para>
public sealed record GameViewDto(string Id, string Label, string Kind, string? PathPrefix = null, string? Description = null, string? Content = null);

/// <summary>A setting: free text when Options is empty, otherwise one of Options.</summary>
public sealed record GameSettingDto(string Key, string Label, IReadOnlyList<string> Options, string? Default = null, string? Description = null)
{
    /// <summary>Chosen only when the game is added (e.g. a mod loader); shown but not changeable afterwards.</summary>
    public bool Locked { get; init; }

    /// <summary>How to present it: "memory" means the options are gigabytes of RAM (shown as "8 GB", limited to what the PC has).</summary>
    public string? Kind { get; init; }

    /// <summary>
    /// The options depend on these other settings and come from game/settingOptions (e.g. the mod loader versions for the
    /// chosen loader and game version). Options is then empty here.
    /// </summary>
    public IReadOnlyList<string> OptionsFrom { get; init; } = [];

    /// <summary>Changing it means setting the game up again (game/setup), e.g. a different mod loader version to install.</summary>
    public bool NeedsSetup { get; init; }
}

/// <summary>A file or folder (Path, relative to Root) that can be shared with a modlist; see GameTypeInfo.ShareableFiles.</summary>
public sealed record ShareableFileDto(string Root, string Path, string Label);

/// <summary>A kind of file for a game (see GameTypeInfo.FileTypes). Id: lowercase letters, digits and '-'.</summary>
public sealed record FileTypeDto(string Id, string Label, string? Description = null);

/// <summary>Deploy the whole archive file (not extracted) at Path under Root, e.g. a .jar the game loads directly.</summary>
public sealed record WholeArchiveDto(string Root, string Path);

/// <summary>A deploy root as it will look after deployment: game files on disk, plus staged mods, minus mods being removed.</summary>
public sealed record RootViewDto(string RootId, string Handle)
{
    /// <summary>
    /// The root's folder on this computer, for files that must name it (e.g. a config file listing the game's data
    /// folder, which is a modlist's own copy when it plays from one). Only to write into generated files: reading and
    /// listing still go through <see cref="Handle"/>.
    /// </summary>
    public string? Path { get; init; }
}

public sealed record DeployedModDto(string Name, int Priority);

/// <summary>A file the profile deploys, and which mod provides it.</summary>
public sealed record DeployedFileDto(string RootId, string RelPath, string ModName);

public sealed record GenerateFilesParams
{
    public required string GameType { get; init; }

    /// <summary>The game's settings (e.g. mod loader and game version).</summary>
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();

    public required string ProfileName { get; init; }

    public required IReadOnlyList<RootViewDto> Roots { get; init; }

    /// <summary>Enabled mods, lowest priority first.</summary>
    public required IReadOnlyList<DeployedModDto> Mods { get; init; }

    public required IReadOnlyList<DeployedFileDto> Files { get; init; }

    /// <summary>
    /// The files in ModlistLayoutDto.ProfileFiles as this modlist last had them, with changes tools made since (e.g. a
    /// sorted load order).
    /// </summary>
    public IReadOnlyList<GeneratedFileDto> Kept { get; init; } = [];

    /// <summary>The version of the game's own program (the first .exe in RequiredFiles), e.g. "1.6.1170"; null when unknown.</summary>
    public string? GameFileVersion { get; init; }

    /// <summary>Entries of GenerateFilesResult.LoadOrder the user turned on (true) or off (false) in this modlist, by name.</summary>
    public IReadOnlyDictionary<string, bool> LoadOrderStates { get; init; } = new Dictionary<string, bool>();

    /// <summary>
    /// The order the user put the Movable entries of GenerateFilesResult.LoadOrder in, first loaded first; empty when they
    /// didn't. Follow it as far as the game allows. It may name entries that are gone and miss new ones.
    /// </summary>
    public IReadOnlyList<string> LoadOrder { get; init; } = [];

    /// <summary>Whether Kept changed since the user set LoadOrder: by the last deploy, or by a tool that sorted it later.</summary>
    public bool KeptChanged { get; init; }
}

/// <summary>
/// An entry of the game's load order (e.g. a plugin file), for ModIt's list. State: "active", "inactive" (present, not
/// loaded) or "failed" (can't be loaded). Entries that aren't Required get a switch; see GenerateFilesParams.LoadOrderStates.
/// </summary>
public sealed record LoadOrderEntryDto(string Name, string State)
{
    /// <summary>Its place as the game counts it (e.g. "0A" or "FE:003"); null when it isn't loaded.</summary>
    public string? Index { get; init; }

    /// <summary>What kind of entry it is, in a word or two (e.g. "Master").</summary>
    public string? Kind { get; init; }

    /// <summary>The mod it comes from; null when no mod of the modlist brought it.</summary>
    public string? Mod { get; init; }

    /// <summary>The game loads it whatever the user chooses.</summary>
    public bool Required { get; init; }

    /// <summary>The user can move it; see GenerateFilesParams.LoadOrder. The entries that can move are next to each other.</summary>
    public bool Movable { get; init; }

    public IReadOnlyList<string> Masters { get; init; } = [];

    public IReadOnlyList<LoadOrderNoteDto> Notes { get; init; } = [];
}

/// <summary>Severity: "error" | "warning" | "info".</summary>
public sealed record LoadOrderNoteDto(string Severity, string Text);

public sealed record GeneratedFileDto(string RootId, string RelPath, string Content);

/// <summary>
/// Severity: "error" | "warning" | "info". ModId: for Code "missing-mod", the id of the mod that is needed, so ModIt can
/// look for it on the game's mod sources.
/// </summary>
public sealed record DiagnosticDto(string Severity, string Code, string Message, string? ModId = null)
{
    /// <summary>A longer explanation (file names, versions, the mod author's reason), shown on request. Message stays one short sentence.</summary>
    public string? Details { get; init; }

    /// <summary>Fixes the user can pick with one click (ModIt checks and carries them out; at most 6).</summary>
    public IReadOnlyList<DiagnosticActionDto> Actions { get; init; } = [];
}

/// <summary>
/// Reads the game's logs: Handle is GameTypeInfo.LogsFolder, Logs the files at its top (newest first, at most 500), and
/// Libraries the .dll files the modlist's enabled mods bring, with the mod and when ModIt installed it (a log older than
/// that says nothing about it).
/// </summary>
public sealed record GameReadLogsParams(string GameType, string Handle)
{
    /// <summary>The game folder this modlist is deployed in; null while it isn't deployed (logs then say nothing about it).</summary>
    public string? GameFolder { get; init; }

    public IReadOnlyList<LogFileDto> Logs { get; init; } = [];

    public IReadOnlyList<ModLibraryDto> Libraries { get; init; } = [];
}

public sealed record LogFileDto(string Name, DateTimeOffset Modified, long Size);

public sealed record ModLibraryDto(string RootId, string RelPath, string ModName, DateTimeOffset Installed);

/// <summary>
/// What the logs say. CrashLogger: the name of the installed mod that writes crash logs (null: none). Reports: its crash
/// logs, newest first. Diagnostics: problems found, shown like those of game/generateFiles.
/// </summary>
public sealed record GameReadLogsResult
{
    public string? CrashLogger { get; init; }

    public IReadOnlyList<CrashReportDto> Reports { get; init; } = [];

    public IReadOnlyList<DiagnosticDto> Diagnostics { get; init; } = [];
}

/// <summary>A crash log: its file (a name in the logs folder), when, and in a few plain lines what it says.</summary>
public sealed record CrashReportDto(string File, DateTimeOffset Time, string Title)
{
    public string? Summary { get; init; }
}

/// <summary>
/// A suggested fix. Kind "remove": take <see cref="Mods"/> (ModIt mod names) out of the profile. "install": find
/// <see cref="ModId"/> on the game's mod sources and add it. "change-version": let the user pick another version of
/// Mods[0] from its source; <see cref="Range"/> says what's needed, for display. "settings": open the game's settings
/// (e.g. to choose another mod loader version). "open-page": open <see cref="Url"/> (https) in the browser.
/// </summary>
public sealed record DiagnosticActionDto(string Kind, string Label)
{
    public string? Url { get; init; }

    public IReadOnlyList<string> Mods { get; init; } = [];

    public string? ModId { get; init; }

    public string? Range { get; init; }

    /// <summary>
    /// For "change-version": any version made for the game's settings (its mod loader and game version) fixes it, so ModIt
    /// may switch to one without asking when the mod's site has one (e.g. after importing a modlist).
    /// </summary>
    public bool AnyFittingVersion { get; init; }
}

/// <summary>
/// Reads small text files inside many archives at once (e.g. each .jar's mod metadata), and lists entry names under
/// <see cref="ListPrefixes"/> (e.g. bundled jars). ≤ 500 archives, ≤ 8 entry names, ≤ 4 prefixes, ≤ 256 KiB per entry.
/// </summary>
public sealed record FsReadArchiveTextParams(string Handle, IReadOnlyList<string> Archives, IReadOnlyList<string> Entries, int MaxBytes)
{
    public IReadOnlyList<string> ListPrefixes { get; init; } = [];

    /// <summary>Also read Entries inside the .jar/.zip files under these prefixes (one level deep; at most 64 per archive, 32 MiB each).</summary>
    public IReadOnlyList<string> NestedPrefixes { get; init; } = [];
}

/// <summary>Per archive (same order; null when it isn't there or isn't a readable zip): the entries found, and listed names.</summary>
public sealed record ArchiveTextDto(IReadOnlyDictionary<string, string> Entries, IReadOnlyList<string> Listed)
{
    /// <summary>For each bundled archive read (by its path), the Entries found inside it.</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Nested { get; init; } = new Dictionary<string, IReadOnlyDictionary<string, string>>();

    /// <summary>For each bundled archive read, the names under NestedPrefixes inside it (archives bundled one level deeper).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> NestedListed { get; init; } = new Dictionary<string, IReadOnlyList<string>>();
}

public sealed record FsReadArchiveTextResult(IReadOnlyList<ArchiveTextDto?> Results);

public sealed record GenerateFilesResult
{
    public IReadOnlyList<GeneratedFileDto> Files { get; init; } = [];

    public IReadOnlyList<DiagnosticDto> Diagnostics { get; init; } = [];

    /// <summary>Optional human-readable ordering the plugin decided (e.g. the plugin load order), for display.</summary>
    public IReadOnlyList<string> Order { get; init; } = [];

    /// <summary>The load order with what isn't loaded too, each entry with its state and problems. Shown in place of Order.</summary>
    public IReadOnlyList<LoadOrderEntryDto> LoadOrder { get; init; } = [];

    /// <summary>Which of the profile's mods require which (ModIt mod names, from the files list), e.g. to turn off mods that need one being turned off.</summary>
    public IReadOnlyList<ModRequiresDto> Requires { get; init; } = [];

    /// <summary>
    /// Values the plugin found in the game folder for settings that aren't set (e.g. the mod loader version an older
    /// instance runs). ModIt records them only where the setting has no value yet.
    /// </summary>
    public IReadOnlyDictionary<string, string> FoundSettings { get; init; } = new Dictionary<string, string>();
}

public sealed record FsReadBytesParams(string Handle, string Path, long Offset, int Length);

public sealed record FsReadBytesResult(byte[] Data, long FileLength);

/// <summary>Reads the same byte range from many files in one call (e.g. plugin headers). â¤ 500 paths, â¤ 64 KiB each.</summary>
public sealed record FsReadBytesManyParams(string Handle, IReadOnlyList<string> Paths, long Offset, int Length);

public sealed record FsReadBytesManyResult(IReadOnlyList<FsReadBytesResult?> Results);

public sealed record GameDescribeResult(IReadOnlyList<GameTypeInfo> Games);

public sealed record PlanInstallParams
{
    public required string GameType { get; init; }

    /// <summary>Relative paths of every file in the extracted archive.</summary>
    public required IReadOnlyList<string> Files { get; init; }

    /// <summary>Opaque handle for reading archive files through host/fs.readText (valid for this request only).</summary>
    public required string ArchiveHandle { get; init; }

    public string? ArchiveFileName { get; init; }

    /// <summary>Package identity when the archive came from a mod source (e.g. "Owner-Name-1.0.0").</summary>
    public string? PackageHint { get; init; }

    /// <summary>The game's settings (see GameTypeInfo.Settings).</summary>
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();

    /// <summary>The kind of file it is (a GameTypeInfo.FileTypes id), when the person who uploaded it said so; null: work it out.</summary>
    public string? FileType { get; init; }
}

public sealed record MappingRuleDto(string From, string Root, string To);

/// <summary>Where a FOMOD installer is in the archive (the folder holding "fomod/") and the deploy root its paths are relative to.</summary>
public sealed record FomodDto(string Folder, string Root);

public sealed record PlanInstallResult
{
    public required IReadOnlyList<MappingRuleDto> Rules { get; init; }

    public bool StripSingleTopFolder { get; init; } = true;

    public string? ModName { get; init; }

    public string? Version { get; init; }

    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>When set, Rules are ignored and the archive file itself is deployed here.</summary>
    public WholeArchiveDto? KeepArchive { get; init; }

    /// <summary>
    /// The archive has a FOMOD installer (Folder + "fomod/ModuleConfig.xml"; Folder "" or ending in '/'): the host runs it
    /// (asking the user its options) and installs the chosen files into Root. Rules are then ignored.
    /// </summary>
    public FomodDto? Fomod { get; init; }

    /// <summary>
    /// The archive is a collection of separate mods (e.g. a zip of mod files): these files inside it, each installed as
    /// its own mod when the user installs the archive from a file. Rules still describe installing it as one bundle.
    /// </summary>
    public IReadOnlyList<string> Split { get; init; } = [];
}

// ---------------------------------------------------------------- source contract (MOD_SOURCE_INTEGRATION_SPEC.md Â§3)

/// <summary>A game the source serves. GameKey is "gamePluginId:gameType" (e.g. "modit.game.repo:repo").</summary>
public sealed record SourceGameDto(string GameKey, string? Community);

public sealed record SourceDescribeResult(string DisplayName, IReadOnlyList<SourceGameDto> Games, string? TermsUrl = null)
{
    /// <summary>The source implements source/publish (users can post mods to it from ModIt).</summary>
    public bool CanPublish { get; init; }

    /// <summary>If the source can import other managers' profiles (source/readProfile): what to call it and which files to offer.</summary>
    public ProfileImportDto? ProfileImport { get; init; }

    /// <summary>
    /// What the source can browse (passed as "contentType" in the context of search, resolve and download): "mod"
    /// (the default) and e.g. "shader", "resourcepack".
    /// </summary>
    public IReadOnlyList<string> ContentTypes { get; init; } = ["mod"];

    /// <summary>
    /// Per content type, the sort orders and tags search offers (passed back in the search context as "sort", one
    /// Sorts id, and "tags", Tags ids joined by commas: results have every tag given). None: just relevance, no tags.
    /// </summary>
    public IReadOnlyDictionary<string, BrowseOptionsDto> BrowseOptions { get; init; } = new Dictionary<string, BrowseOptionsDto>();

    /// <summary>
    /// The source only lists mods, each with a link to its page on the site: ModIt doesn't install from it (e.g. a site
    /// whose download rules ModIt doesn't support yet). Resolve and download aren't called.
    /// </summary>
    public bool BrowseOnly { get; init; }

    /// <summary>
    /// The source implements source/files: a package's page has several files (main, optional, miscellaneous…) that the
    /// user can look through, also while it's browse-only.
    /// </summary>
    public bool ListsFiles { get; init; }

    /// <summary>
    /// One of the plugin's secret settings that installing needs (e.g. an API key): until the user saves it, the host
    /// treats the source as browse-only and says which setting to save.
    /// </summary>
    public string? InstallsNeed { get; init; }

    /// <summary>
    /// URL schemes of download links the site opens in a mod manager (e.g. a site's "download with manager" button), which
    /// the user can let ModIt open. Such links are passed to source/openLink. Lowercase letters and digits only.
    /// </summary>
    public IReadOnlyList<string> LinkSchemes { get; init; } = [];
}

/// <summary>Sort orders (the first is the default) and tags a source's search offers for one content type.</summary>
public sealed record BrowseOptionsDto(IReadOnlyList<BrowseChoiceDto> Sorts, IReadOnlyList<BrowseChoiceDto> Tags)
{
    /// <summary>More ways to narrow a search, shown together behind a Filters button.</summary>
    public IReadOnlyList<BrowseFilterDto> Filters { get; init; } = [];
}

/// <summary>
/// A search filter. The search context gets what the user set, under "filter.&lt;Id&gt;": Kind "choices" (tick boxes; any of
/// them) and "tags" (each included or excluded) as the choices' ids, one per line, excluded ones under
/// "filter.&lt;Id&gt;.not"; "text" as typed; "toggle" as "1"; "range" as whole numbers under "filter.&lt;Id&gt;.min" and
/// ".max", in Unit. The choices come with the results (SourceSearchResult.FilterChoices). Adult: only offered while the
/// user allows adult mods.
/// </summary>
public sealed record BrowseFilterDto(string Id, string Label, string Kind)
{
    public string? Unit { get; init; }

    public string? Hint { get; init; }

    public bool Adult { get; init; }
}

public sealed record BrowseChoiceDto(string Id, string Label);

public sealed record ProfileImportDto(string Label, IReadOnlyList<string> FilePatterns);

/// <summary>Context: the game's settings (e.g. loader, gameVersion), so sources can filter to compatible releases.</summary>
public sealed record SourceSearchParams(string GameKey, string Query, int Limit = 50)
{
    public IReadOnlyDictionary<string, string>? Context { get; init; }

    /// <summary>The user asked to refresh: answer from the site, not from anything kept from earlier requests.</summary>
    public bool Fresh { get; init; }
}

public sealed record SourcePackageDto
{
    public required string PackageId { get; init; }

    public required string Name { get; init; }

    public required string Owner { get; init; }

    public string? Summary { get; init; }

    public required string LatestVersion { get; init; }

    public long Downloads { get; init; }

    public IReadOnlyList<string> Categories { get; init; } = [];

    public bool Deprecated { get; init; }

    public bool Nsfw { get; init; }

    public string? WebsiteUrl { get; init; }

    /// <summary>A small square picture of the package (https; the host downloads and checks it).</summary>
    public string? IconUrl { get; init; }

    /// <summary>Screenshots and other pictures of the package (https), featured first.</summary>
    public IReadOnlyList<string> Images { get; init; } = [];

    /// <summary>Endorsements, likes or similar, when the site counts them.</summary>
    public long? Endorsements { get; init; }

    /// <summary>When the package was last updated on the site.</summary>
    public DateTimeOffset? Updated { get; init; }

    /// <summary>
    /// What its page says it requires (the site's own requirements list), when the source gives details by id; null when
    /// the source doesn't say (its releases' Dependencies are then the only list).
    /// </summary>
    public IReadOnlyList<RequirementDto>? Requirements { get; init; }
}

/// <summary>
/// One requirement a package's page lists: its name, and the package id when it's on the same source and game, or a link
/// (https) when it's elsewhere; the author's notes about it (e.g. "optional").
/// </summary>
public sealed record RequirementDto(string Name)
{
    public string? PackageId { get; init; }

    public string? Url { get; init; }

    public string? Notes { get; init; }

    /// <summary>It replaces files of the package, so ModIt puts it above it (e.g. the build for other game versions).</summary>
    public bool Over { get; init; }
}

public sealed record SourceSearchResult(IReadOnlyList<SourcePackageDto> Packages)
{
    /// <summary>
    /// Categories this game's results can be narrowed to (passed back in the search context as "category", one id).
    /// Empty: the source has no categories. Includes the chosen one, so the choice stays listed.
    /// </summary>
    public IReadOnlyList<BrowseChoiceDto> Categories { get; init; } = [];

    /// <summary>How many packages match in all, when the site says (results show only the first page).</summary>
    public long? Total { get; init; }

    /// <summary>What the "choices" and "tags" filters offer for this game, by filter id (at most 300 each).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<BrowseChoiceDto>> FilterChoices { get; init; } = new Dictionary<string, IReadOnlyList<BrowseChoiceDto>>();
}

public sealed record SourceResolveParams(string GameKey, string PackageId, string? Version)
{
    public IReadOnlyDictionary<string, string>? Context { get; init; }
}

/// <summary>The versions of a package that suit the game (its Context: loader, game version), newest first.</summary>
public sealed record SourceVersionsParams(string GameKey, string PackageId)
{
    public IReadOnlyDictionary<string, string>? Context { get; init; }
}

public sealed record SourceVersionsResult(IReadOnlyList<string> Versions)
{
    /// <summary>Optional, same order as Versions: an https link to each version's main file (null when unknown).</summary>
    public IReadOnlyList<string?> Files { get; init; } = [];

    /// <summary>Optional, same order as Versions: what to show for each version (e.g. "2.1 · Fabric · 1.21.1"), when the value alone isn't readable.</summary>
    public IReadOnlyList<string?> Labels { get; init; } = [];
}

/// <summary>Every file on a package's page, in the order to show them.</summary>
public sealed record SourceFilesParams(string GameKey, string PackageId);

public sealed record SourceFilesResult(IReadOnlyList<SourceFileDto> Files);

/// <summary>
/// One file on a package's page. PackageId and Version install it as the package itself, in place of the file in the
/// modlist; SeparateId (with the same Version) installs it as a mod of its own, next to it. Category is what the site
/// calls its kind (e.g. "Main files").
/// </summary>
public sealed record SourceFileDto(string PackageId, string Version, string Name, string Category)
{
    public string? SeparateId { get; init; }

    /// <summary>It belongs next to the package's main file (e.g. an optional file or a patch), so it installs under SeparateId.</summary>
    public bool Separate { get; init; }

    /// <summary>The file's version as the site shows it (Version may carry more, such as a file id).</summary>
    public string? DisplayVersion { get; init; }

    public long? Size { get; init; }

    public DateTimeOffset? Uploaded { get; init; }

    public string? Description { get; init; }

    /// <summary>An https link to the file on the site.</summary>
    public string? PageUrl { get; init; }
}

/// <summary>Version is the pinned/minimum version, or "" when any compatible version will do.</summary>
public sealed record DependencyDto(string PackageId, string Version)
{
    /// <summary>The source plugin that hosts the dependency, when it isn't the same source (e.g. a group mod needing a library hosted elsewhere).</summary>
    public string? Source { get; init; }
}

public sealed record SourceReleaseDto(string PackageId, string Version, IReadOnlyList<DependencyDto> Dependencies, long? FileSize)
{
    /// <summary>The kind of file (a game's FileTypes id), when the uploader said; passed on to the game plugin when installing.</summary>
    public string? FileType { get; init; }

    /// <summary>Whether this version is made for the game's settings in the request context (e.g. its mod loader and game version); null: unknown.</summary>
    public bool? Fits { get; init; }
}


/// <summary>A download link the site opened in ModIt (its scheme is one of the source's LinkSchemes).</summary>
public sealed record SourceOpenLinkParams(string Url);

/// <summary>
/// What a link asks to install: the game, the package and version, a name and file label to show the user before anything
/// is installed, and context the source needs to download it (e.g. a one-time key the link carries).
/// </summary>
public sealed record SourceLinkDto(string GameKey, string PackageId, string Version, string Name)
{
    public string? Label { get; init; }

    public IReadOnlyDictionary<string, string>? Context { get; init; }
}
public sealed record SourceDownloadParams(string GameKey, string PackageId, string Version)
{
    public IReadOnlyDictionary<string, string>? Context { get; init; }
}

/// <summary>
/// Where the host may download a release from. The host performs the download itself, only from hosts in the
/// plugin's declared net.http scope, and checks the size.
/// </summary>
public sealed record DownloadTicket(string Url, string FileName, long? ExpectedSize)
{
    /// <summary>When the source publishes a SHA-256 (hex), the host verifies the downloaded file against it.</summary>
    public string? Sha256 { get; init; }

    /// <summary>When the source publishes a SHA-512 (hex), the host verifies the downloaded file against it.</summary>
    public string? Sha512 { get; init; }
}

/// <summary>Reads another mod manager's profile export, made available through a read-only handle.</summary>
public sealed record SourceReadProfileParams(string GameKey, string Handle);

public sealed record ForeignModDto(string PackageId, string Version, bool Enabled);

public sealed record SourceReadProfileResult(string? ProfileName, IReadOnlyList<ForeignModDto> Mods, string Format)
{
    /// <summary>What couldn't be imported or needs attention (shown to the user).</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>Game settings the profile was made for (e.g. "loader", "gameVersion"), used when creating a new installation for it.</summary>
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();

    /// <summary>Mods in the profile the source can't download, with why and (optionally) a page where the user can get them.</summary>
    public IReadOnlyList<UnavailableModDto> Unavailable { get; init; } = [];

    /// <summary>
    /// Folders in the profile export whose files go into the game folder as they are (e.g. a modpack's configs), in
    /// order: a later folder's file wins. The host copies them, only inside the installation, after the mods.
    /// </summary>
    public IReadOnlyList<string> FileFolders { get; init; } = [];
}

public sealed record UnavailableModDto(string Name, string Reason, string? Url = null);

// ---------------------------------------------------------------- host API

/// <summary>
/// HTTPS GET through the host. With SaveTo set, the body is written to that path inside the plugin's own data
/// folder (for large data such as package indexes); otherwise the body is returned as text (â¤ 4 MiB).
/// </summary>
public sealed record NetFetchParams(string Url, string? SaveTo = null, long MaxBytes = 64L * 1024 * 1024)
{
    /// <summary>GET (default), POST, PATCH or DELETE. Only GET follows redirects.</summary>
    public string Method { get; init; } = "GET";

    /// <summary>Extra request headers (Accept, Content-Type and X-* only; never Authorization or cookies).</summary>
    public IReadOnlyDictionary<string, string>? Headers { get; init; }

    /// <summary>A text body (≤ 1 MiB), e.g. JSON.</summary>
    public string? Body { get; init; }

    /// <summary>Upload a file as the body: a file inside a host-issued handle (e.g. the file given to source/publish).</summary>
    public string? BodyHandle { get; init; }

    public string? BodyPath { get; init; }

    /// <summary>
    /// Name of one of the plugin's secret settings (e.g. "token"). The host adds it as a bearer Authorization header (needs
    /// net.auth); the plugin never sees the value. It is only sent to the request's own host and dropped on redirects to others.
    /// </summary>
    public string? Auth { get; init; }

    /// <summary>With Auth: proceed without credentials when the user hasn't stored the secret (e.g. for higher rate limits only).</summary>
    public bool AuthOptional { get; init; }
}

public sealed record NetFetchResult(int Status, string? Text, long? SavedBytes, string? Sha256)
{
    /// <summary>
    /// The response's rate-limit headers (X-RL-*, X-RateLimit-*, Retry-After), so a plugin can say which limit was
    /// reached and when it resets. No other response headers are passed on.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Headers { get; init; }
}

public sealed record LogParams(string Level, string Message);

public sealed record FsReadTextParams(string Handle, string Path, int MaxBytes = 1024 * 1024);

public sealed record FsReadTextResult(string Text, bool Truncated);

public sealed record FsListParams(string Handle, string Path = "");

public sealed record FsListResult(IReadOnlyList<string> Entries);

public sealed record KvGetParams(string Key);

public sealed record KvSetParams(string Key, string Value);

/// <summary>Posts a mod to the source. The file is readable through a one-request handle (FileHandle + FileName).</summary>
public sealed record SourcePublishParams(string GameKey, string Name, string Version, string? Notes, string FileHandle, string FileName)
{
    /// <summary>Where to post, when the source has several destinations (e.g. one of the user's repositories).</summary>
    public string? Target { get; init; }

    /// <summary>The kind of file (one of the game's FileTypes ids); stored with it so installs put it in the right place.</summary>
    public string? FileType { get; init; }

    /// <summary>
    /// A package id whose earlier versions (lower ones, of the same game and kind of file) in the same destination are
    /// removed once this one is posted (an update that replaces them).
    /// </summary>
    public string? Replaces { get; init; }
}

public sealed record SourcePublishResult(string PackageId, string Version, string? Url)
{
    /// <summary>The earlier versions removed for Replaces, and those that couldn't be: the new version is posted either way.</summary>
    public IReadOnlyList<string> Removed { get; init; } = [];

    public IReadOnlyList<string> NotRemoved { get; init; } = [];
}

/// <summary>
/// Which of a mod site's versions (newest first) to recommend for a "change-version" fix: the newest that meets Range
/// ("not …": the newest that doesn't), judged by the game plugin, which knows how the game reads versions.
/// </summary>
public sealed record GamePickVersionParams(string GameType, string? Range, IReadOnlyList<string> Candidates)
{
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();

    /// <summary>Same order as Candidates: the ModInfoFiles read from each candidate's file (null when they couldn't be read).</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, string>?> Metadata { get; init; } = [];

    /// <summary>The id of the mod whose version Range is about (the files may describe several mods).</summary>
    public string? ModId { get; init; }
}

/// <summary>The recommended candidate, or null when none fits.</summary>
public sealed record GamePickVersionResult(string? Recommended)
{
    /// <summary>True when the choice was made from the version inside the candidate's own files, not its name on the site.</summary>
    public bool Exact { get; init; }
}

/// <summary>Details of packages by id (name, summary, icon...), e.g. for mods already installed. At most 100 ids.</summary>
public sealed record SourcePackagesParams(string GameKey, IReadOnlyList<string> PackageIds)
{
    /// <summary>The user is checking for updates: answer from the site, not from anything kept from earlier requests.</summary>
    public bool Fresh { get; init; }
}

public sealed record SourcePackagesResult(IReadOnlyList<SourcePackageDto> Packages);

/// <summary>One requirement between two of the profile's mods: Mod needs Requires (ModIt mod names).</summary>
public sealed record ModRequiresDto(string Mod, string Requires);

/// <summary>The options for a setting whose choices depend on other settings (GameSettingDto.OptionsFrom).</summary>
public sealed record GameSettingOptionsParams(string GameType, string Key, IReadOnlyDictionary<string, string> Settings);

/// <summary>Newest first; Labels (optional, same order) are shown instead of the raw values.</summary>
public sealed record GameSettingOptionsResult(IReadOnlyList<string> Options)
{
    public IReadOnlyList<string> Labels { get; init; } = [];
}

/// <summary>
/// An editable document: rows of two columns (e.g. option and value, or server name and address), stored in Files
/// (relative to the game folder). The plugin reads and writes the files' format; ModIt writes only those files.
/// </summary>
public sealed record GameDocumentDto(string Id, string Label, string ColumnA, string ColumnB, IReadOnlyList<string> Files)
{
    public string? Description { get; init; }
}

/// <summary>One row; Extra keeps what the plugin needs to write it back unchanged (e.g. a server's icon). Keys aren't shown.</summary>
public sealed record DocumentRowDto(string A, string B)
{
    public IReadOnlyDictionary<string, string> Extra { get; init; } = new Dictionary<string, string>();
}

/// <summary>Reads a document from the game folder (Handle: read-only, the game folder as it is).</summary>
public sealed record GameReadDocumentParams(string GameType, string DocumentId, string Handle);

public sealed record GameReadDocumentResult(IReadOnlyList<DocumentRowDto> Rows);

/// <summary>The edited rows to turn into file contents (Handle: the game folder, to keep anything the rows don't cover).</summary>
public sealed record GameWriteDocumentParams(string GameType, string DocumentId, string Handle, IReadOnlyList<DocumentRowDto> Rows);

/// <summary>Files to write (paths among the document's Files), base64 contents.</summary>
public sealed record GameWriteDocumentResult(IReadOnlyList<DocumentFileDto> Files);

public sealed record DocumentFileDto(string Path, string ContentBase64);

/// <summary>Another mod manager's folder the plugin can read: what it's called, and what folder the user should choose.</summary>
public sealed record ManagerImportDto(string Label, string FolderHint);

/// <summary>Reads another mod manager's folder (Handle: read-only, the folder the user chose).</summary>
public sealed record GameReadManagerFolderParams(string GameType, string Handle);

/// <summary>
/// What the folder holds: one or more profiles (each a list of mods, lowest priority first, so a later mod's files win)
/// and notes for the user. Each mod is a folder (relative to the chosen one) whose files are the mod.
/// </summary>
public sealed record GameReadManagerFolderResult(string Format, IReadOnlyList<ManagerProfileDto> Profiles)
{
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>File names inside mod folders that belong to the other manager, not the mod (e.g. its own notes file); left out.</summary>
    public IReadOnlyList<string> IgnoreFiles { get; init; } = [];
}

public sealed record ManagerProfileDto(string Name, IReadOnlyList<ManagerModDto> Mods)
{
    public IReadOnlyList<string> Notes { get; init; } = [];
}

public sealed record ManagerModDto(string Name, string Folder, bool Enabled)
{
    public string? Version { get; init; }
}

/// <summary>
/// A program people use with a game. With Package (e.g. a project "owner/name"), Asset (a regex for the release file)
/// and Exe (the program's file name), a source plugin offering content type "tool" downloads it; without them, people
/// get it themselves from PageUrl. Arguments may name a root of the game as ${root:id} (e.g. ${root:game}).
/// </summary>
public sealed record GameToolDto(string Id, string Name, string Description)
{
    public string? Package { get; init; }

    public string? Asset { get; init; }

    public string? Exe { get; init; }

    public IReadOnlyList<string> Arguments { get; init; } = [];

    public string? PageUrl { get; init; }

    /// <summary>
    /// The release file is a setup program, not an archive: ModIt runs it (after the person agrees) with these arguments,
    /// ${folder} being the folder ModIt keeps the tool in, then finds Exe there. The last argument is passed exactly as
    /// written (setup programs such as NSIS read their install folder from it unquoted).
    /// </summary>
    public IReadOnlyList<string> InstallerArguments { get; init; } = [];

    /// <summary>
    /// Where the program is when it's installed as a mod: "root/path" (e.g. "data/Tool/Tool.exe"). ModIt then runs it from
    /// the modlist's own game folder when it doesn't have a downloaded copy.
    /// </summary>
    public string? ModExe { get; init; }

    /// <summary>The mod that brings it: a source plugin's id and its package id there. Download then installs that mod into the modlist.</summary>
    public string? ModSource { get; init; }

    public string? ModPackage { get; init; }

    /// <summary>When to run it again: after mods with certain files change.</summary>
    public ToolRerunDto? Rerun { get; init; }

    /// <summary>
    /// Folders the tool keeps its own work files in, as "${known:LocalAppData}/Name" (by the rules for deploy roots). ModIt
    /// clears a leftover read-only flag from files there before each run, so the tool can replace them.
    /// </summary>
    public IReadOnlyList<string> WorkFolders { get; init; } = [];
}

/// <summary>
/// ModIt remembers which of a modlist's mods a tool was last run with, and recommends running it again when others came.
/// A mod counts when it has a file matching <see cref="Files"/> ("root/path", * for any text) or its page names one of
/// <see cref="RequiredAs"/>. Tools with the same Group stand in for each other. Label: what the mods are, e.g. "animation
/// mods". WhenRemoved: also after such a mod was taken out. Needed: the mods don't work without it (a warning, not a tip).
/// </summary>
public sealed record ToolRerunDto(string Group, string Label)
{
    public IReadOnlyList<string> Files { get; init; } = [];

    public IReadOnlyList<string> RequiredAs { get; init; } = [];

    public bool WhenRemoved { get; init; }

    public bool Needed { get; init; }

    /// <summary>
    /// Files a run that worked always writes ("root/path", * within a file name). With these, a run only counts once one of
    /// them was written after it began, so ModIt keeps reminding when the tool failed or was closed too early.
    /// </summary>
    public IReadOnlyList<string> Makes { get; init; } = [];
}

/// <summary>
/// A program that starts the game; Name is what to call it. Exe is a file name at the top of Root, or, with Tool set,
/// next to that tool's program once ModIt has downloaded it (e.g. a replacement engine kept as a tool).
/// </summary>
/// <summary>
/// A modlist folder's layout. <see cref="Folders"/>: folders it needs (relative, "/" between folders), made with it.
/// <see cref="ModsFolder"/>: where each of its mods' files go, one folder per mod (hard links to ModIt's stored copies);
/// null: none (e.g. when the modlist folder is the game's instance, its mods already in place). <see cref="ProfileFiles"/>:
/// generated files the modlist keeps its own copy of after each deploy (e.g. its load order). <see cref="CopyPatterns"/>:
/// mod files games or tools change in place (plugins, configs), deployed as the modlist's private copies, never links.
/// <see cref="RemovedByTools"/>: mod files the game's tools delete as they work and nothing needs afterwards, so ModIt
/// doesn't report them as missing.
/// </summary>
public sealed record ModlistLayoutDto
{
    public IReadOnlyList<string> Folders { get; init; } = [];

    public string? ModsFolder { get; init; }

    public IReadOnlyList<ProfileFileDto> ProfileFiles { get; init; } = [];

    public IReadOnlyList<string> CopyPatterns { get; init; } = [];

    public IReadOnlyList<string> RemovedByTools { get; init; } = [];
}

/// <summary>A generated file (<paramref name="Path"/> in root <paramref name="Root"/>) kept in the modlist folder at <paramref name="To"/>.</summary>
public sealed record ProfileFileDto(string Root, string Path, string To);

/// <summary>
/// How a modlist's own copy of the game folder is made and started: <paramref name="Executable"/> is the game's program
/// (in the game folder), which Play starts when no launch program is there. <see cref="Link"/>: patterns (relative to
/// the game folder, "/" between folders, "*" within a name) of large files that never change and can be shared with the
/// store's copy as hard links on the same drive (e.g. archives, videos); everything else is copied, so editing a file in
/// a modlist's folder never changes the store's.
/// </summary>
public sealed record ModlistFolderDto(string Executable)
{
    public IReadOnlyList<string> Link { get; init; } = [];

    /// <summary>
    /// The folder the game's real program runs in, when Executable only starts it (e.g. "Project/Binaries/Win64"). The file
    /// with the game's store app id goes there too, which the game needs when its store didn't start it.
    /// </summary>
    public string? ProgramFolder { get; init; }
}

public sealed record LaunchProgramDto(string Root, string Exe, string Name)
{
    public string? Tool { get; init; }

    /// <summary>
    /// How mods' pages name this program in their requirements (part of the name is enough). ModIt warns when a mod in a
    /// modlist needs it and it isn't there: from those pages, and from GenerateFilesResult.Requires naming <c>Name</c>.
    /// </summary>
    public IReadOnlyList<string> RequiredAs { get; init; } = [];
}
