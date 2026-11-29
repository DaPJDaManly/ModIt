namespace ModIt.Plugins.Protocol;

/// <summary>Plugin API version implemented by this build (PLUGIN_SDK.md §7).</summary>
public static class ApiVersion
{
    public const int Major = 1;
    public const int Minor = 0;

    public static string Current => $"{Major}.{Minor}.0";
}

public static class Methods
{
    // lifecycle (host → plugin)
    public const string Initialize = "initialize";
    public const string Initialized = "initialized";
    public const string Shutdown = "shutdown";
    public const string Exit = "exit";
    public const string Ping = "$/ping";

    // game contract (host → plugin)
    public const string GameDescribe = "game/describe";
    public const string GamePlanInstall = "game/planInstall";

    // host API (plugin → host)
    public const string HostLog = "host/log";
    public const string HostFsReadText = "host/fs.readText";
    public const string HostFsList = "host/fs.list";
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

public sealed record InitializeParams(string HostVersion, string ApiVersion, string PluginId, IReadOnlyList<string> GrantedPermissions, string Platform);

public sealed record InitializeResult(string ApiVersion, IReadOnlyList<string> Capabilities);

// ---------------------------------------------------------------- game contract

/// <summary>Describes one game type a game plugin manages (GAME_INTEGRATION_SPEC.md §2.1–2.2).</summary>
public sealed record GameTypeInfo
{
    public required string GameType { get; init; }

    public required string DisplayName { get; init; }

    public string? Description { get; init; }

    /// <summary>rootId → location template ("" = installation folder, "Data", "${known:Documents}/…").</summary>
    public required IReadOnlyDictionary<string, string> Roots { get; init; }

    /// <summary>How the user adds an installation: "folder" (user picks a folder) or "detect" (store detection).</summary>
    public string AddMode { get; init; } = "folder";

    public string ProfileTerm { get; init; } = "Profile";
}

public sealed record GameDescribeResult(IReadOnlyList<GameTypeInfo> Games);

public sealed record PlanInstallParams
{
    public required string GameType { get; init; }

    /// <summary>Relative paths of every file in the extracted archive.</summary>
    public required IReadOnlyList<string> Files { get; init; }

    /// <summary>Opaque handle for reading archive files through host/fs.readText (valid for this request only).</summary>
    public required string ArchiveHandle { get; init; }

    public string? ArchiveFileName { get; init; }
}

public sealed record MappingRuleDto(string From, string Root, string To);

public sealed record PlanInstallResult
{
    public required IReadOnlyList<MappingRuleDto> Rules { get; init; }

    public bool StripSingleTopFolder { get; init; } = true;

    public string? ModName { get; init; }

    public string? Version { get; init; }

    public IReadOnlyList<string> Notes { get; init; } = [];
}

// ---------------------------------------------------------------- host API

public sealed record LogParams(string Level, string Message);

public sealed record FsReadTextParams(string Handle, string Path, int MaxBytes = 1024 * 1024);

public sealed record FsReadTextResult(string Text, bool Truncated);

public sealed record FsListParams(string Handle, string Path = "");

public sealed record FsListResult(IReadOnlyList<string> Entries);

public sealed record KvGetParams(string Key);

public sealed record KvSetParams(string Key, string Value);
