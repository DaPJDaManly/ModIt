using ModIt.Installation;

namespace ModIt.Core;

/// <summary>A mod repository (via a source plugin) that serves a particular game type.</summary>
public sealed record ModSourceInfo(string PluginId, string DisplayName, string GameKey)
{
    /// <summary>Set when the source can import another mod manager's profiles: a label and file patterns to offer.</summary>
    public string? ProfileImportLabel { get; init; }

    public IReadOnlyList<string> ProfileImportPatterns { get; init; } = [];

    /// <summary>Users can post mods to this source from ModIt.</summary>
    public bool CanPublish { get; init; }

    /// <summary>What it can browse: "mod" and e.g. "shader", "resourcepack".</summary>
    public IReadOnlyList<string> ContentTypes { get; init; } = ModsOnly;

    /// <summary>Per content type: the sort orders and tags its search offers (search context "sort" and "tags").</summary>
    public IReadOnlyDictionary<string, BrowseOptions> BrowseOptions { get; init; } = new Dictionary<string, BrowseOptions>();

    /// <summary>Lists mods with a link to their page only; ModIt can't install from it.</summary>
    public bool BrowseOnly { get; init; }

    /// <summary>A mod's page can have several files (main, optional, miscellaneous…) that ModIt can list.</summary>
    public bool ListsFiles { get; init; }

    /// <summary>
    /// Set when the source is browse-only only because a setting it needs to install isn't saved yet: that setting's
    /// label (e.g. "Personal API key"), saved on the Plugins page.
    /// </summary>
    public string? MissingSetting { get; init; }

    /// <summary>URL schemes of the site's "download with a mod manager" links, which the user can let ModIt open.</summary>
    public IReadOnlyList<string> LinkSchemes { get; init; } = [];

    private static readonly string[] ModsOnly = ["mod"];
}

/// <summary>
/// A download link a site opened in ModIt: the source, game, mod and file it asks for, what to show the user before
/// installing (Name, Label), and context the source needs for that one download (e.g. a one-time key from the link).
/// </summary>
public sealed record SourceLink(string SourcePluginId, string SourceName, string GameKey, string PackageId, string Version, string Name)
{
    public string? Label { get; init; }

    public IReadOnlyDictionary<string, string> Context { get; init; } = new Dictionary<string, string>();
}

/// <summary>Sort orders (the first is the default) and tags a source's search offers for one content type.</summary>
public sealed record BrowseOptions(IReadOnlyList<BrowseChoice> Sorts, IReadOnlyList<BrowseChoice> Tags)
{
    /// <summary>More ways to narrow a search (see BrowseFilterDto for the kinds and what the context gets).</summary>
    public IReadOnlyList<BrowseFilter> Filters { get; init; } = [];
}

public sealed record BrowseFilter(string Id, string Label, string Kind)
{
    public static readonly IReadOnlySet<string> Kinds = new HashSet<string>(StringComparer.Ordinal) { "choices", "tags", "text", "toggle", "range" };

    public string? Unit { get; init; }

    public string? Hint { get; init; }

    public bool Adult { get; init; }
}

public sealed record BrowseChoice(string Id, string Label);

/// <summary>A package as listed by a source.</summary>
public sealed record SourcePackage(
    string PackageId,
    string Name,
    string Owner,
    string? Summary,
    string LatestVersion,
    long Downloads,
    IReadOnlyList<string> Categories,
    bool Deprecated,
    bool Nsfw,
    string? WebsiteUrl)
{
    /// <summary>A small square picture (an https link the source gave; fetch it with IModSources.Image).</summary>
    public string? IconUrl { get; init; }

    /// <summary>Screenshots and other pictures (https links), featured first.</summary>
    public IReadOnlyList<string> Images { get; init; } = [];

    /// <summary>Endorsements or likes, when the site counts them.</summary>
    public long? Endorsements { get; init; }

    /// <summary>When it was last updated on the site.</summary>
    public DateTimeOffset? Updated { get; init; }

    /// <summary>What its page says it requires; null when the source doesn't say.</summary>
    public IReadOnlyList<ModRequirement>? Requirements { get; init; }
}

/// <summary>A requirement a package's page lists: by package id on the same source, or a link (https) to elsewhere.</summary>
public sealed record ModRequirement(string Name, string? PackageId, string? Url, string? Notes)
{
    /// <summary>It replaces files of the package, so it goes above it (e.g. the build for other game versions).</summary>
    public bool Over { get; init; }
}

public static class ModSourcesExtensions
{
    /// <summary>Context key for a search the user asked to refresh: the source answers from the site, not from its cache.</summary>
    public const string FreshKey = "modit.fresh";

    /// <summary>Context key: the version of the game's program ("1.6.1170"), to choose files made for it.</summary>
    public const string GameFileVersionKey = "gameFileVersion";

    /// <summary>Context key set to "1" when the user allows adult mods; without it, sources leave them out.</summary>
    public const string AdultKey = "adult";

    /// <summary>A search context asking for fresh results.</summary>
    public static Dictionary<string, string> Fresh(IReadOnlyDictionary<string, string>? context) =>
        new(context ?? new Dictionary<string, string>()) { [FreshKey] = "1" };

    /// <summary>The game's mod sources that ModIt can install from (not browse-only ones).</summary>
    public static IReadOnlyList<ModSourceInfo> InstallableFor(this IModSources sources, string gameKey) =>
        sources.SourcesFor(gameKey).Where(s => !s.BrowseOnly).ToList();
}

/// <summary>A page of search results, with the categories they can be narrowed to and the total number of matches.</summary>
public sealed record SourceSearchPage(IReadOnlyList<SourcePackage> Packages, IReadOnlyList<BrowseChoice> Categories, long? Total)
{
    /// <summary>What the source's "choices" and "tags" filters offer, by filter id.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<BrowseChoice>> FilterChoices { get; init; } = new Dictionary<string, IReadOnlyList<BrowseChoice>>();
}

/// <summary>A dependency of a package release: package id plus the version the author pinned.</summary>
public sealed record PackageDependency(string PackageId, string Version)
{
    /// <summary>Another source plugin that hosts it (null: the same source as the package that needs it).</summary>
    public string? Source { get; init; }
}

/// <summary>A specific downloadable release.</summary>
public sealed record PackageRelease(string PackageId, string Version, IReadOnlyList<PackageDependency> Dependencies, long? FileSize)
{
    /// <summary>The kind of file (a game type's FileTypes id) when the source knows it, e.g. chosen by whoever uploaded it.</summary>
    public string? FileType { get; init; }

    /// <summary>Whether this version is made for the game's settings it was asked for (mod loader, game version); null: the source doesn't say.</summary>
    public bool? Fits { get; init; }
}

/// <summary>
/// Mod repositories, supplied from outside the core (sandboxed source plugins via the plugin host).
/// Every download goes through the source's permitted method only (MOD_SOURCE_INTEGRATION_SPEC.md).
/// </summary>
public interface IModSources
{
    IReadOnlyList<ModSourceInfo> SourcesFor(string gameKey);

    IReadOnlyList<SourcePackage> Search(string sourcePluginId, string gameKey, string query, int limit, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null);

    /// <summary>Like <see cref="Search"/>, plus the categories the results can be narrowed to ("category" in the context) and the total.</summary>
    SourceSearchPage SearchPage(string sourcePluginId, string gameKey, string query, int limit, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) =>
        new(Search(sourcePluginId, gameKey, query, limit, cancellationToken, context), [], null);

    /// <summary>
    /// Reads a download link a site opened in ModIt (a scheme from <see cref="ModSourceInfo.LinkSchemes"/>): which game,
    /// mod and file it asks for. Nothing is installed; the caller asks the user first.
    /// </summary>
    SourceLink OpenLink(string url, CancellationToken cancellationToken) => throw new ModItException("No mod source opens this kind of link.");

    /// <summary>Details of packages by id (name, summary, icon), e.g. for mods already installed; empty when the source can't look them up.</summary>
    IReadOnlyList<SourcePackage> Packages(string sourcePluginId, string gameKey, IReadOnlyList<string> packageIds, CancellationToken cancellationToken) => [];

    /// <summary>As <see cref="Packages(string, string, IReadOnlyList{string}, CancellationToken)"/>; with fresh, straight from the site (checking for updates).</summary>
    IReadOnlyList<SourcePackage> Packages(string sourcePluginId, string gameKey, IReadOnlyList<string> packageIds, CancellationToken cancellationToken, bool fresh) =>
        Packages(sourcePluginId, gameKey, packageIds, cancellationToken);

    /// <summary>Resolves a package to a release (the given version, or the latest when null).</summary>
    PackageRelease Resolve(string sourcePluginId, string gameKey, string packageId, string? version, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null);

    /// <summary>Versions of a package that suit the game (per <paramref name="context"/>), newest first, with their file's link when known; empty when the source can't list them.</summary>
    IReadOnlyList<SourceVersion> Versions(string sourcePluginId, string gameKey, string packageId, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) => [];

    /// <summary>Every file on a package's page, in the order to show them (sources with <see cref="ModSourceInfo.ListsFiles"/>).</summary>
    IReadOnlyList<SiteFile> Files(string sourcePluginId, string gameKey, string packageId, CancellationToken cancellationToken) => [];

    /// <summary>
    /// Small named files read from inside an archive on the source's site (<paramref name="url"/>, e.g. from
    /// <see cref="Versions"/>) without downloading all of it; null when it can't be read.
    /// </summary>
    IReadOnlyDictionary<string, string>? PeekArchive(string sourcePluginId, string url, IReadOnlyCollection<string> entries, CancellationToken cancellationToken, string? nestedHint = null) => null;

    /// <summary>Downloads a release into <paramref name="targetDirectory"/> and returns the file path.</summary>
    string Download(string sourcePluginId, string gameKey, PackageRelease release, string targetDirectory, IProgress<JobProgress>? progress, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null);

    /// <summary>
    /// A picture the source listed (icon or screenshot), downloaded from one of the source's own sites, checked to be
    /// an image, and cached. Returns its local path, or null if it can't be shown.
    /// </summary>
    string? Image(string sourcePluginId, string url, CancellationToken cancellationToken) => null;

    /// <summary>Reads another mod manager's profile from the files in <paramref name="folder"/> (copied there by the core).</summary>
    ForeignProfile ReadForeignProfile(string sourcePluginId, string gameKey, string folder, CancellationToken cancellationToken);

    /// <summary>Posts a mod archive to the source (only sources with CanPublish). Returns where it can be found.</summary>
    PublishedMod Publish(string sourcePluginId, string gameKey, ModToPublish mod, IProgress<JobProgress>? progress, CancellationToken cancellationToken) =>
        throw new ModItException("This mod source doesn't accept posted mods.");
}

public sealed record ModToPublish(string ArchivePath, string Name, string Version, string? Notes)
{
    /// <summary>Where to post when the source has several destinations (e.g. a repository).</summary>
    public string? Target { get; init; }

    /// <summary>The kind of file (one of the game type's FileTypes ids), so installs put it in the right place.</summary>
    public string? FileType { get; init; }

    /// <summary>
    /// Earlier (lower) versions of this package (id) in the same destination, for the same game and kind of file, are removed
    /// once it's posted: an update that replaces them.
    /// </summary>
    public string? Replaces { get; init; }
}

public sealed record PublishedMod(string PackageId, string Version, string? Url)
{
    /// <summary>Earlier versions that were removed for it, and those that should have been but couldn't.</summary>
    public IReadOnlyList<string> Removed { get; init; } = [];

    public IReadOnlyList<string> NotRemoved { get; init; } = [];
}

public sealed record ForeignMod(string PackageId, string Version, bool Enabled);

/// <summary>A mod that can't be downloaded automatically: its name, why, and an https page where the user can get it.</summary>
public sealed record UnavailableMod(string Name, string Reason, string? Url);

public sealed record ForeignProfile(string? Name, string Format, IReadOnlyList<ForeignMod> Mods)
{
    /// <summary>What the source couldn't import or wants the user to know.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>Game settings the profile was made for (e.g. "loader", "gameVersion"); used when creating a new installation for it.</summary>
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();

    /// <summary>Mods in the profile that can't be downloaded automatically (shown to the user with a page to get them from).</summary>
    public IReadOnlyList<UnavailableMod> Unavailable { get; init; } = [];

    /// <summary>Folders in the export whose files go into the game folder as they are (e.g. a modpack's configs); later ones win.</summary>
    public IReadOnlyList<string> FileFolders { get; init; } = [];

    /// <summary>The export the profile was read from (set by the core), so its <see cref="FileFolders"/> can be copied when importing.</summary>
    public string? SourceArchive { get; init; }
}

public sealed class NoModSources : IModSources
{
    public static NoModSources Instance { get; } = new();

    public IReadOnlyList<ModSourceInfo> SourcesFor(string gameKey) => [];

    public IReadOnlyList<SourcePackage> Search(string sourcePluginId, string gameKey, string query, int limit, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) => [];

    public PackageRelease Resolve(string sourcePluginId, string gameKey, string packageId, string? version, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) =>
        throw new ModItException($"The mod source '{sourcePluginId}' is not available.");

    public string Download(string sourcePluginId, string gameKey, PackageRelease release, string targetDirectory, IProgress<JobProgress>? progress, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) =>
        throw new ModItException($"The mod source '{sourcePluginId}' is not available.");

    public ForeignProfile ReadForeignProfile(string sourcePluginId, string gameKey, string folder, CancellationToken cancellationToken) =>
        throw new ModItException($"The mod source '{sourcePluginId}' is not available.");
}

/// <summary>Compares mod version strings: numeric dot-separated parts compared numerically, anything else ordinally.</summary>
public static class LooseVersion
{
    /// <summary>
    /// The site's newest version when it's newer than the one installed, else null. What ModIt adds after a '+' (such as
    /// a file id, "8.1+f300") isn't part of the version.
    /// </summary>
    public static string? Newer(string installed, string? latest)
    {
        if (string.IsNullOrWhiteSpace(latest))
        {
            return null;
        }

        return Compare(Plain(latest), Plain(installed)) > 0 ? latest.Trim() : null;
    }

    /// <summary>Whether two versions are the same, ignoring a leading "v" and what ModIt adds after a '+'.</summary>
    public static bool Same(string a, string b) => Compare(Plain(a), Plain(b)) == 0;

    private static string Plain(string version)
    {
        var v = version.Trim();
        var plus = v.IndexOf('+', StringComparison.Ordinal);
        return (plus > 0 ? v[..plus] : v).TrimStart('v', 'V');
    }

    public static int Compare(string a, string b)
    {
        var pa = a.Split('.', '-', '+');
        var pb = b.Split('.', '-', '+');
        for (var i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            var x = i < pa.Length ? pa[i] : "0";
            var y = i < pb.Length ? pb[i] : "0";
            var c = long.TryParse(x, out var nx) && long.TryParse(y, out var ny) ? nx.CompareTo(ny) : string.CompareOrdinal(x, y);
            if (c != 0)
            {
                return c;
            }
        }

        return 0;
    }
}

public sealed record SourceInstallStep(string PackageId, string Version, bool AlreadyInstalled, bool Dependency);

public sealed record SourceInstallResult(IReadOnlyList<SourceInstallStep> Steps);

/// <summary>A mod the profile's mods require that isn't in the profile (or is turned off there).</summary>
public sealed record MissingDependency(string PackageId, string Source, IReadOnlyList<string> NeededBy, bool Disabled)
{
    /// <summary>Why it's needed, when the game's plugin found it (from the mods' own files) rather than the source.</summary>
    public string? Detail { get; init; }
}

/// <summary>
/// Result of checking a profile's dependencies: how many mods were checked with their source, what's missing,
/// mods that couldn't be checked (added from a file, or their source isn't available) and lookups that failed.
/// </summary>
public sealed record DependencyReport(int Checked, IReadOnlyList<MissingDependency> Missing, IReadOnlyList<string> Unchecked, IReadOnlyList<(string Mod, string Error)> Failed)
{
    /// <summary>
    /// Other problems the game's plugin found in the mods' own files: incompatible mods, mods for another game version
    /// or mod loader, duplicates, and required mods no mod source has.
    /// </summary>
    public IReadOnlyList<GameDiagnostic> Problems { get; init; } = [];

    public bool AllPresent => Missing.Count == 0;

    public bool AllGood => Missing.Count == 0 && !Problems.Any(p => p.Severity is "error" or "warning");
}

/// <summary>A version a mod source offers, and an https link to its main file when the source gives one.</summary>
public sealed record SourceVersion(string Version, string? FileUrl)
{
    /// <summary>What to show for the version, when the source gave more than its number (e.g. its loader and game version).</summary>
    public string? Label { get; init; }
}

/// <summary>
/// One file on a mod's page. PackageId and Version install it as the mod itself, in place of the file in the modlist;
/// SeparateId installs it as a mod of its own next to it, which is the normal way when Separate is set (e.g. an optional file).
/// </summary>
public sealed record SiteFile(string PackageId, string Version, string Name, string Category)
{
    public string? SeparateId { get; init; }

    public bool Separate { get; init; }

    public string? DisplayVersion { get; init; }

    public long? Size { get; init; }

    public DateTimeOffset? Uploaded { get; init; }

    public string? Description { get; init; }

    public string? PageUrl { get; init; }
}

/// <summary>
/// Versions a mod can be switched to (newest first) and the recommended one; Exact when it was judged from the
/// version inside the file itself rather than from its name on the site.
/// </summary>
public sealed record VersionOptions(IReadOnlyList<string> Choices, string? Recommended, bool Exact)
{
    public static VersionOptions None { get; } = new([], null, false);

    /// <summary>What to show for versions whose value alone isn't readable (by version).</summary>
    public IReadOnlyDictionary<string, string> Labels { get; init; } = new Dictionary<string, string>();

    public string LabelOf(string version) => Labels.GetValueOrDefault(version, version);

    internal static IReadOnlyDictionary<string, string> LabelsOf(IEnumerable<SourceVersion> versions) =>
        versions.Where(v => v.Label is not null).DistinctBy(v => v.Version).ToDictionary(v => v.Version, v => v.Label!);
}

/// <summary>What a mod source says about an installed mod, and which source that is.</summary>
public sealed record InstalledPackage(string Source, SourcePackage Package);

/// <summary>Where a modlist was shared: the source and destination (e.g. a repository), its package id there, name and version.</summary>
public sealed record SharedModlist(string Source, string Target, string PackageId, string Name, string Version);
