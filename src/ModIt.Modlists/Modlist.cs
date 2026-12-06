using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ModIt.Modlists;

/// <summary>
/// A modlist document (MODLIST_FORMAT.md §3), format 0.1. Only the parts ModIt reads or writes are modelled;
/// unknown "extensions" are preserved verbatim.
/// </summary>
public sealed record Modlist
{
    public string Format { get; init; } = "mwlist";

    public string FormatVersion { get; init; } = ModlistFile.FormatVersion;

    /// <summary>Stable identity across revisions (UUID).</summary>
    public required string Id { get; init; }

    public int Revision { get; init; } = 1;

    /// <summary>"sha256:&lt;hex&gt;" of the previous revision's canonical document, forming a verifiable history.</summary>
    public string? PreviousRevisionHash { get; init; }

    public required string Name { get; init; }

    public string? Summary { get; init; }

    public IReadOnlyList<ModlistAuthor> Authors { get; init; } = [];

    public DateTimeOffset CreatedAt { get; init; }

    public ModlistGenerator? Generator { get; init; }

    /// <summary>License of the modlist document itself (not of the mods).</summary>
    public string? License { get; init; }

    public required ModlistGame Game { get; init; }

    /// <summary>"exact" (pinned versions, hashes must match) or "flexible" (newer versions allowed).</summary>
    public string Mode { get; init; } = "exact";

    public IReadOnlyList<ModlistMod> Mods { get; init; } = [];

    public ModlistOrder? Order { get; init; }

    public IReadOnlyList<ModlistInstruction> Instructions { get; init; } = [];

    public JsonObject? Extensions { get; init; }
}

public sealed record ModlistAuthor(string Name);

public sealed record ModlistGenerator(string Name, string Version);

/// <summary>Game identity. Id is the ModIt game key ("gamePluginId:gameType").</summary>
public sealed record ModlistGame
{
    public required string Id { get; init; }

    public string? DisplayName { get; init; }

    public ModlistGameVersion? Version { get; init; }
}

public sealed record ModlistGameVersion(string? Exact, string? Compatible);

public sealed record ModlistMod
{
    /// <summary>Unique within the list (ModIt uses the mod's name, e.g. a package's "Owner-Name").</summary>
    public required string Key { get; init; }

    public required string Name { get; init; }

    public required string Version { get; init; }

    /// <summary>"exact" | "compatible" | "latest"; null inherits the list's mode.</summary>
    public string? VersionPolicy { get; init; }

    public bool Required { get; init; } = true;

    public bool Enabled { get; init; } = true;

    public int Priority { get; init; }

    public IReadOnlyList<ModlistFileEntry> Files { get; init; } = [];

    public IReadOnlyList<ModlistDependency> Dependencies { get; init; } = [];

    public string? Notes { get; init; }

    public ModlistAttribution? Attribution { get; init; }
}

public sealed record ModlistFileEntry
{
    public string Role { get; init; } = "main";

    public required string FileName { get; init; }

    public required long Size { get; init; }

    /// <summary>Required, with a sha256, except in a starter entry (see ModlistFile.Validate).</summary>
    public ModlistHashes Hashes { get; init; } = new();

    /// <summary>Ordered alternatives; each is an opaque source reference with at least a "source" property.</summary>
    public IReadOnlyList<JsonObject> Sources { get; init; } = [];

    public ModlistInstall? Install { get; init; }

    /// <summary>"not-permitted" | "permitted" | "unknown". ModIt never bundles anything but "permitted".</summary>
    public string Redistribution { get; init; } = "unknown";
}

public sealed record ModlistHashes
{
    /// <summary>
    /// The file's SHA-256. Only a starter entry leaves it out: a file the list asks for at its source's current version
    /// ("latest"), which can't be checked until it's downloaded. Exporting the installed profile writes it.
    /// </summary>
    public string? Sha256 { get; init; }

    public string? Md5 { get; init; }
}

public sealed record ModlistInstall(string Plan, string? PlanHash)
{
    /// <summary>
    /// Choices made in the mod's own installer, by installer kind: "fomod" holds steps → groups → chosen option names
    /// (MODLIST_FORMAT.md §4), replayed on import.
    /// </summary>
    public JsonObject? Choices { get; init; }
}

public sealed record ModlistDependency(string Key);

public sealed record ModlistAttribution(string? Author, string? Url, string? License);

public sealed record ModlistOrder
{
    /// <summary>Mod keys, lowest priority first (later entries win file conflicts).</summary>
    public IReadOnlyList<string> AssetPriority { get; init; } = [];
}

public sealed record ModlistInstruction(string Id, string Title, string Body, string When = "before-deploy", bool Required = false, string? Url = null);
