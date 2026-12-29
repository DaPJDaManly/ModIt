using System.Text;
using System.Text.Json;
using ModIt.Installation;

namespace ModIt.Core;

/// <summary>A mod another one needs: by package id on the same source when known, else by name and a link to its page.</summary>
public sealed record KnownDependency(string Name, string? PackageId, string? Version, string? Url, string? Notes, bool InProfile)
{
    /// <summary>The source that hosts it, when it isn't the one the list came from.</summary>
    public string? Source { get; init; }
}

/// <summary>
/// What a mod is known to need. Known is false when nothing can tell: it was added from a file and isn't linked to a
/// mod site, or its site doesn't list requirements in a form ModIt can read.
/// </summary>
public sealed record KnownDependencies(string Mod, IReadOnlyList<KnownDependency> Items, bool Known, string? Detail = null)
{
    /// <summary>The mod source the list came from; with CanInstall, ModIt can install the ones it names by package id from there.</summary>
    public string? Source { get; init; }

    public bool CanInstall { get; init; }
}

/// <summary>A mod linked to its page on a mod site (or not), and why not.</summary>
public sealed record LinkOutcome(string Mod, string? Source, string? PackageId, string? PageName, string? Problem);

/// <summary>What Link Imports did: mods linked, and mods left as they were (with the reason).</summary>
public sealed record LinkReport(IReadOnlyList<LinkOutcome> Linked, IReadOnlyList<LinkOutcome> NotLinked);

public sealed partial class ModItApp
{
    /// <summary>
    /// The mods in the profile that aren't tied to a mod site page yet (added from a file, or imported from another mod
    /// manager), which Link Imports can look up.
    /// </summary>
    public IReadOnlyList<string> UnlinkedMods(string gameId, string profileName)
    {
        if (GameKey(gameId) is not { } gameKey || Sources.SourcesFor(gameKey).Count == 0)
        {
            return [];
        }

        var profile = ResolveProfile(gameId, profileName);
        return Library.ListProfileMods(profile.Id)
            .Where(r => SourceOf(gameId, profileName, r.ModName, anySource: true) is null)
            .Select(r => r.ModName)
            .ToList();
    }

    /// <summary>
    /// Links each mod in the profile that isn't tied to a mod site (added from a file, or imported from another manager) to
    /// its page on one of the game's mod sites, so it shows that page's name, pictures and versions. A mod is linked only
    /// when exactly one mod on the site has the same name (ignoring case, punctuation and a version at the end); the mod's
    /// files aren't changed.
    /// </summary>
    public LinkReport LinkImports(string gameId, string profileName, IProgress<JobProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var gameKey = GameKey(gameId) ?? throw new ModItException("This game wasn't added through a game plugin, so it has no mod sites to link to.");
        var sources = Sources.SourcesFor(gameKey).Where(s => s.ContentTypes.Contains("mod")).ToList();
        if (sources.Count == 0)
        {
            throw new ModItException("No mod site is set up for this game, so there's nothing to link the mods to.");
        }

        var profile = ResolveProfile(gameId, profileName);
        var adult = AllowAdultMods;
        var context = new Dictionary<string, string>(SourceContext(gameId));
        if (adult)
        {
            context[ModSourcesExtensions.AdultKey] = "1";
        }

        var unlinked = UnlinkedMods(gameId, profileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rows = Library.ListProfileMods(profile.Id).Where(r => unlinked.Contains(r.ModName)).ToList();
        var linked = new List<LinkOutcome>();
        var notLinked = new List<LinkOutcome>();
        var done = 0;
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new JobProgress("link", ++done, rows.Count, row.ModName));
            var wanted = LinkName(row.ModName);
            if (wanted.Length == 0)
            {
                notLinked.Add(new LinkOutcome(row.ModName, null, null, null, "Its name has no letters or digits to look up."));
                continue;
            }

            LinkOutcome? outcome = null;
            foreach (var source in sources)
            {
                IReadOnlyList<SourcePackage> found;
                try
                {
                    found = Sources.Search(source.PluginId, gameKey, wanted, 50, cancellationToken, context);
                }
                catch (ModItException ex)
                {
                    outcome ??= new LinkOutcome(row.ModName, null, null, null, $"{source.DisplayName} couldn't be searched: {ex.Message}");
                    continue;
                }

                var same = found.Where(p => (adult || !p.Nsfw) && LinkName(p.Name) == wanted)
                    .DistinctBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase).ToList();
                if (same.Count == 1)
                {
                    var package = same[0];
                    var archiveId = Library.GetStaging(row.StagingId).ArchiveId;
                    Library.AddProvenance(archiveId, source.PluginId, JsonSerializer.Serialize(new { package = package.PackageId }), "linked");
                    outcome = new LinkOutcome(row.ModName, source.PluginId, package.PackageId, package.Name, null);
                    break;
                }

                if (same.Count > 1)
                {
                    outcome = new LinkOutcome(row.ModName, null, null, null, $"{same.Count} mods on {source.DisplayName} have that name, so ModIt can't tell which it is.");
                }
            }

            outcome ??= new LinkOutcome(row.ModName, null, null, null, "No mod with that name was found.");
            (outcome.Problem is null ? linked : notLinked).Add(outcome);
        }

        return new LinkReport(linked, notLinked);
    }

    /// <summary>
    /// A name as Link Imports compares it: lower case, words only (no punctuation or bracketed parts), without a version
    /// at the end ("SkyUI 5.2" and "skyui" are the same).
    /// </summary>
    public static string LinkName(string name)
    {
        var text = new StringBuilder();
        var depth = 0;
        foreach (var c in name)
        {
            if (c is '(' or '[')
            {
                depth++;
            }
            else if (c is ')' or ']')
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0)
            {
                text.Append(char.IsLetterOrDigit(c) || c == '.' ? char.ToLowerInvariant(c) : ' ');
            }
        }

        var words = text.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim('.')).Where(w => w.Length > 0).ToList();
        while (words.Count > 1 && IsVersionWord(words[^1]))
        {
            words.RemoveAt(words.Count - 1);
        }

        return string.Join(' ', words.Select(w => w.Replace(".", "", StringComparison.Ordinal)));
    }

    private static bool IsVersionWord(string word)
    {
        // "v2", "5.2" or "1.0.3"; a plain number ("Mod 2") is part of the name.
        var prefixed = word.StartsWith('v') && word.Length > 1 && char.IsDigit(word[1]);
        var w = prefixed ? word[1..] : word;
        return w.Length > 0 && char.IsDigit(w[0]) && w.All(c => char.IsDigit(c) || c == '.') && (prefixed || w.Contains('.'));
    }

    /// <summary>What a mod in the profile is known to need (from its mod site), and which of those the profile has.</summary>
    public KnownDependencies ModDependencies(string gameId, string profileName, string modName, CancellationToken cancellationToken = default)
    {
        var profile = ResolveProfile(gameId, profileName);
        var row = Library.ListProfileMods(profile.Id).FirstOrDefault(r => string.Equals(r.ModName, modName, StringComparison.OrdinalIgnoreCase))
                  ?? throw new ModItException($"'{modName}' isn't in \"{profileName}\".");
        if (SourceOf(gameId, profileName, modName, anySource: true) is not { } origin)
        {
            var canLink = GameKey(gameId) is { } key && Sources.SourcesFor(key).Count > 0;
            return new KnownDependencies(modName, [], false,
                "It was added from a file and isn't linked to a mod site, so ModIt doesn't know what it needs."
                + (canLink ? " Link Imports can link it." : " Check the mod's own page or readme."));
        }

        return PackageDependencies(gameId, profileName, origin.Source, origin.Package, row.Version, cancellationToken) with { Mod = modName };
    }

    /// <summary>
    /// What a package on a mod source is known to need: the requirements its page lists when the source gives them, else
    /// the dependencies of its release (the given version, or the newest). Marks those already in the profile, if one is given.
    /// </summary>
    public KnownDependencies PackageDependencies(string gameId, string? profileName, string sourcePluginId, string packageId, string? version,
        CancellationToken cancellationToken = default)
    {
        var gameKey = GameKey(gameId) ?? throw new ModItException("This game wasn't added through a game plugin, so it has no mod sites.");
        var inProfile = profileName is null ? null : ProfileNamesAndPackages(gameId, profileName);
        bool Has(string? packageId_, string name) =>
            inProfile is { } have && ((packageId_ is not null && have.Contains(packageId_)) || have.Contains(name) || have.Contains(LinkName(name)));

        var details = Sources.Packages(sourcePluginId, gameKey, [packageId], cancellationToken)
            .FirstOrDefault(p => string.Equals(p.PackageId, packageId, StringComparison.OrdinalIgnoreCase));
        if (details?.Requirements is { } requirements)
        {
            return new KnownDependencies(details.Name, requirements
                .Select(r => new KnownDependency(r.Name, r.PackageId, null, r.Url, r.Notes, Has(r.PackageId, r.Name)))
                .ToList(), true) { Source = sourcePluginId, CanInstall = Sources.InstallableFor(gameKey).Any(s => s.PluginId == sourcePluginId) };
        }

        if (!Sources.InstallableFor(gameKey).Any(s => s.PluginId == sourcePluginId))
        {
            return new KnownDependencies(details?.Name ?? packageId, [], false, "This mod site doesn't list what its mods need in a form ModIt can read. See the mod's page.");
        }

        var context = SourceContext(gameId);
        PackageRelease release;
        try
        {
            release = Sources.Resolve(sourcePluginId, gameKey, packageId, version, cancellationToken, context);
        }
        catch (ModItException) when (version is not null)
        {
            release = Sources.Resolve(sourcePluginId, gameKey, packageId, null, cancellationToken, context); // that version is gone: the newest
        }

        return new KnownDependencies(details?.Name ?? packageId, release.Dependencies
            .Select(d => new KnownDependency(d.PackageId, d.PackageId, d.Version, null, d.Source is { } other && other != sourcePluginId ? $"From {other}." : null,
                Has(d.PackageId, d.PackageId)) { Source = d.Source })
            .ToList(), true) { Source = sourcePluginId, CanInstall = true };
    }

    /// <summary>
    /// A package's full details from its source (e.g. all its pictures, where search results carry only the main one);
    /// null when the source can't give details by id.
    /// </summary>
    public SourcePackage? PackageDetails(string gameId, string sourcePluginId, string packageId, CancellationToken cancellationToken = default) =>
        GameKey(gameId) is { } gameKey
            ? Sources.Packages(sourcePluginId, gameKey, [packageId], cancellationToken).FirstOrDefault(p => string.Equals(p.PackageId, packageId, StringComparison.OrdinalIgnoreCase))
            : null;

    /// <summary>The profile's mod names, their compared names, and the package ids they came from or are linked to.</summary>
    private HashSet<string> ProfileNamesAndPackages(string gameId, string profileName)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Library.ListProfileMods(ResolveProfile(gameId, profileName).Id))
        {
            set.Add(row.ModName);
            set.Add(LinkName(row.ModName));
            if (SourceOf(gameId, profileName, row.ModName, anySource: true) is { } origin)
            {
                set.Add(origin.Package);
            }
        }

        return set;
    }
}
