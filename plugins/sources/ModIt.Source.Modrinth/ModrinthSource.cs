using System.Text.Json;
using System.Text.RegularExpressions;
using ModIt.Plugins.Protocol;
using ModIt.Plugins.Sdk;

namespace ModIt.Source.Modrinth;

/// <summary>
/// Modrinth via its public v2 API (MOD_SOURCE_INTEGRATION_SPEC.md). Results are filtered to the game's settings
/// ("loader", "gameVersion") passed as context. The host sends ModIt's own User-Agent, as Modrinth asks, and
/// limits network access to api.modrinth.com and cdn.modrinth.com. Packages are identified by their slug.
/// </summary>
public sealed partial class ModrinthSource : SourcePlugin
{
    public const string Api = "https://api.modrinth.com/v2";
    public const string GameKey = "modit.game.minecraft:instance";
    private static readonly TimeSpan CacheAge = TimeSpan.FromMinutes(5);

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, PropertyNameCaseInsensitive = true };
    private static readonly JsonSerializerOptions PackJson = new() { PropertyNameCaseInsensitive = true }; // .mrpack uses camelCase
    private readonly Dictionary<string, (DateTimeOffset At, string Body)> _cache = [];

    /// <summary>Modrinth's search orders, as on its site (relevance first).</summary>
    public static readonly BrowseChoiceDto[] Sorts =
    [
        new("relevance", "Relevance"), new("downloads", "Downloads"), new("follows", "Follows"), new("newest", "Date published"), new("updated", "Date updated"),
    ];

    /// <summary>Modrinth's modpack categories (a pack can have several; search can ask for all of the chosen ones).</summary>
    public static readonly BrowseChoiceDto[] PackTags =
    [
        new("adventure", "Adventure"), new("challenging", "Challenging"), new("combat", "Combat"), new("kitchen-sink", "Kitchen Sink"),
        new("lightweight", "Lightweight"), new("magic", "Magic"), new("multiplayer", "Multiplayer"), new("optimization", "Optimization"),
        new("quests", "Quests"), new("technology", "Technology"),
    ];

    public override Task<SourceDescribeResult> DescribeAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new SourceDescribeResult("Modrinth", [new SourceGameDto(GameKey, null)], "https://modrinth.com/legal/terms")
        {
            ProfileImport = new ProfileImportDto("modpack (.mrpack or CurseForge .zip)", ["*.mrpack", "*.zip"]),
            ContentTypes = ["mod", "shader", "resourcepack", "modpack"],
            BrowseOptions = new Dictionary<string, BrowseOptionsDto> { ["modpack"] = new(Sorts, PackTags) },
        });

    public override async Task<SourceSearchResult> SearchAsync(SourceSearchParams request, CancellationToken cancellationToken)
    {
        Require(request.GameKey);
        if (request.Fresh)
        {
            lock (_cache)
            {
                _cache.Clear(); // the user refreshed: ask Modrinth again
            }
        }
        var content = ContentType(request.Context);
        var facets = new List<string[]> { new[] { "project_type:" + content } };
        var (loaders, gameVersion) = Filters(request.Context);
        if (loaders.Count > 0)
        {
            facets.Add(loaders.Select(l => "categories:" + l).ToArray());
        }

        if (gameVersion is not null)
        {
            facets.Add(["versions:" + gameVersion]);
        }

        // Tags: each its own facet, so a result has every chosen one (only tags Modrinth lists for this kind).
        var known = content == "modpack" ? PackTags.Select(t => t.Id).ToHashSet(StringComparer.Ordinal) : [];
        foreach (var tag in (request.Context?.GetValueOrDefault("tags") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct())
        {
            if (known.Contains(tag))
            {
                facets.Add(["categories:" + tag]);
            }
        }

        var sort = request.Context?.GetValueOrDefault("sort") is { } s && Sorts.Any(x => x.Id == s) ? s : "relevance";
        var url = $"{Api}/search?query={Uri.EscapeDataString(request.Query)}&limit={Math.Clamp(request.Limit, 1, 100)}&index={sort}&facets={Uri.EscapeDataString(JsonSerializer.Serialize(facets))}";
        var result = await GetAsync<SearchResponse>(url, cancellationToken);
        var hits = result.Hits ?? [];

        // The hit's "latest_version" ignores filters; show the newest compatible version number when we can get it cheaply.
        var latestIds = hits.Select(h => h.LatestVersion).Where(v => v is not null).Distinct().ToList();
        var numbers = latestIds.Count == 0 ? [] : (await GetAsync<List<MrVersion>>($"{Api}/versions?ids={Uri.EscapeDataString(JsonSerializer.Serialize(latestIds))}", cancellationToken))
            .ToDictionary(v => v.Id, v => v.VersionNumber);

        return new SourceSearchResult(hits.Select(h => new SourcePackageDto
        {
            PackageId = h.Slug ?? h.ProjectId,
            Name = h.Title ?? h.Slug ?? h.ProjectId,
            Owner = h.Author ?? "",
            Summary = h.Description,
            LatestVersion = h.LatestVersion is not null && numbers.TryGetValue(h.LatestVersion, out var n) ? n : "",
            Downloads = h.Downloads,
            Categories = h.Categories ?? [],
            WebsiteUrl = $"https://modrinth.com/{content}/{h.Slug ?? h.ProjectId}",
            IconUrl = string.IsNullOrEmpty(h.IconUrl) ? null : h.IconUrl,
            Images = new[] { h.FeaturedGallery }.Concat(h.Gallery ?? []).OfType<string>().Where(u => u.Length > 0).Distinct().ToList(),
        }).ToList());
    }

    public override async Task<SourceReleaseDto> ResolveAsync(SourceResolveParams request, CancellationToken cancellationToken)
    {
        Require(request.GameKey);
        var (version, fits) = await FindVersionFitAsync(request.PackageId, request.Version, request.Context, cancellationToken);

        // Required dependencies, named by slug. Some name only a version; look up its project.
        var required = version.Dependencies.Where(d => d.DependencyType == "required").ToList();
        var pinned = required.Where(d => d.VersionId is not null).Select(d => d.VersionId!).Distinct().ToList();
        var pinnedVersions = pinned.Count == 0 ? [] : await GetAsync<List<MrVersion>>($"{Api}/versions?ids={Uri.EscapeDataString(JsonSerializer.Serialize(pinned))}", cancellationToken);
        var projectIds = required.Select(d => d.ProjectId ?? pinnedVersions.FirstOrDefault(v => v.Id == d.VersionId)?.ProjectId)
            .Where(p => p is not null).Append(version.ProjectId).Distinct().ToList();
        var slugs = (await GetAsync<List<MrProject>>($"{Api}/projects?ids={Uri.EscapeDataString(JsonSerializer.Serialize(projectIds))}", cancellationToken))
            .ToDictionary(p => p.Id, p => p.Slug ?? p.Id);

        var deps = new List<DependencyDto>();
        foreach (var d in required)
        {
            var projectId = d.ProjectId ?? pinnedVersions.FirstOrDefault(v => v.Id == d.VersionId)?.ProjectId;
            if (projectId is null || projectId == version.ProjectId)
            {
                continue;
            }

            // A pinned build names an exact version; otherwise any version compatible with the instance will do.
            var pinnedNumber = pinnedVersions.FirstOrDefault(v => v.Id == d.VersionId)?.VersionNumber;
            deps.Add(new DependencyDto(slugs.GetValueOrDefault(projectId, projectId), pinnedNumber ?? ""));
        }

        return new SourceReleaseDto(slugs.GetValueOrDefault(version.ProjectId, request.PackageId), version.VersionNumber, deps, Primary(version)?.Size) { Fits = fits };
    }

    /// <summary>Details of projects by id or slug (one request for up to 100), for mods already installed.</summary>
    public override async Task<SourcePackagesResult> PackagesAsync(SourcePackagesParams request, CancellationToken cancellationToken)
    {
        Require(request.GameKey);
        var ids = request.PackageIds.Where(i => i.Length is > 0 and <= 100).Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToList();
        if (ids.Count == 0)
        {
            return new SourcePackagesResult([]);
        }

        var projects = await GetAsync<List<MrProject>>($"{Api}/projects?ids={Uri.EscapeDataString(JsonSerializer.Serialize(ids))}", cancellationToken);
        return new SourcePackagesResult(projects.Select(p => new SourcePackageDto
        {
            PackageId = p.Slug ?? p.Id,
            Name = p.Title ?? p.Slug ?? p.Id,
            Owner = "",
            Summary = p.Description,
            LatestVersion = "",
            Downloads = p.Downloads,
            Categories = p.Categories ?? [],
            WebsiteUrl = $"https://modrinth.com/{(p.ProjectType is { Length: > 0 } t ? t : "mod")}/{p.Slug ?? p.Id}",
            IconUrl = string.IsNullOrEmpty(p.IconUrl) ? null : p.IconUrl,
            Images = (p.Gallery ?? []).OrderByDescending(g => g.Featured).Select(g => g.Url).OfType<string>().Where(u => u.Length > 0).Distinct().ToList(),
        }).ToList());
    }

    /// <summary>The project's versions for the instance's loader and Minecraft version, newest first (stable builds first).</summary>
    public override async Task<SourceVersionsResult> VersionsAsync(SourceVersionsParams request, CancellationToken cancellationToken)
    {
        Require(request.GameKey);
        var (loaders, gameVersion) = Filters(request.Context);
        var query = new List<string>();
        if (loaders.Count > 0)
        {
            query.Add("loaders=" + Uri.EscapeDataString(JsonSerializer.Serialize(loaders)));
        }

        if (gameVersion is not null)
        {
            query.Add("game_versions=" + Uri.EscapeDataString(JsonSerializer.Serialize(new[] { gameVersion })));
        }

        var url = $"{Api}/project/{Uri.EscapeDataString(request.PackageId)}/version" + (query.Count == 0 ? "" : "?" + string.Join('&', query));
        var versions = await GetAsync<List<MrVersion>>(url, cancellationToken, notFound: $"'{request.PackageId}' was not found on Modrinth.");
        if (ContentType(request.Context) == "modpack")
        {
            // A pack's builds often share a number across loaders and Minecraft versions: each is listed by its id, with
            // what it's for (an .mrpack only: other files on a pack's page are e.g. server packs).
            var packs = versions.Where(v => v.Id.Length > 0 && Primary(v)?.Filename?.EndsWith(".mrpack", StringComparison.OrdinalIgnoreCase) == true)
                .OrderBy(v => v.VersionType is null or "release" ? 0 : 1).Take(50).ToList(); // newest release first, then betas
            return new SourceVersionsResult(packs.Select(v => v.Id).ToList())
            {
                Files = packs.Select(v => Primary(v)?.Url).ToList(),
                Labels = packs.Select(PackLabel).ToList(),
            };
        }

        var listed = versions.Where(v => !string.IsNullOrEmpty(v.VersionNumber)).DistinctBy(v => v.VersionNumber).Take(50).ToList();
        return new SourceVersionsResult(listed.Select(v => v.VersionNumber).ToList()) { Files = listed.Select(v => Primary(v)?.Url).ToList() };
    }

    /// <summary>"2.1.0 · Fabric · Minecraft 1.21.1 (beta)": a pack build with what it's made for.</summary>
    internal static string PackLabel(MrVersion v)
    {
        static string Loader(string l) => l switch
        {
            "neoforge" => "NeoForge",
            "fabric" => "Fabric",
            "quilt" => "Quilt",
            "forge" => "Forge",
            _ => l,
        };

        var parts = new List<string> { v.VersionNumber.Length > 0 ? v.VersionNumber : v.Name ?? v.Id };
        if (v.Loaders is { Count: > 0 } loaders)
        {
            parts.Add(string.Join("/", loaders.Select(Loader)));
        }

        if (v.GameVersions is { Count: > 0 } mc)
        {
            parts.Add("Minecraft " + (mc.Count > 3 ? $"{mc[0]} … {mc[^1]}" : string.Join(", ", mc)));
        }

        var label = string.Join(" · ", parts) + (v.VersionType is "beta" or "alpha" ? $" ({v.VersionType})" : "");
        return label.Length > 200 ? label[..200] : label;
    }

    public override async Task<DownloadTicket> DownloadAsync(SourceDownloadParams request, CancellationToken cancellationToken)
    {
        Require(request.GameKey);
        var version = await FindVersionAsync(request.PackageId, request.Version, request.Context, cancellationToken);
        var file = Primary(version) ?? throw new RpcErrorException(RpcErrorCodes.ApplicationError, $"Modrinth lists no file for {request.PackageId} {request.Version}.");
        if (!Uri.TryCreate(file.Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
        {
            throw new RpcErrorException(RpcErrorCodes.ApplicationError, $"Modrinth listed no valid download for {request.PackageId} {request.Version}.");
        }

        return new DownloadTicket(url.AbsoluteUri, file.Filename ?? $"{request.PackageId}-{request.Version}.jar", file.Size)
        {
            Sha512 = file.Hashes?.GetValueOrDefault("sha512"),
        };
    }

    /// <summary>Reads an extracted .mrpack (modrinth.index.json) or a CurseForge modpack export (manifest.json + modlist.html).</summary>
    public override async Task<SourceReadProfileResult> ReadProfileAsync(SourceReadProfileParams request, CancellationToken cancellationToken)
    {
        var entries = await Host.ListAsync(request.Handle, "", cancellationToken);
        bool Has(string name) => entries.Contains(name, StringComparer.OrdinalIgnoreCase);
        if (Has("manifest.json") && !Has("modrinth.index.json"))
        {
            return await ReadCurseForgeAsync(request.Handle, entries, cancellationToken);
        }

        if (!Has("modrinth.index.json"))
        {
            throw new RpcErrorException(RpcErrorCodes.InvalidParams, "Not a Modrinth modpack (no modrinth.index.json) or a CurseForge modpack export (no manifest.json).");
        }

        var text = await Host.ReadTextAsync(request.Handle, "modrinth.index.json", 8 * 1024 * 1024, cancellationToken);
        // The pack's own files: overrides for every side, then client-overrides (which win).
        var folders = new[] { "overrides", "client-overrides" }.Where(Has).ToList();
        return ParseIndex(text.Text, folders);
    }

    private async Task<SourceReadProfileResult> ReadCurseForgeAsync(string handle, IReadOnlyList<string> entries, CancellationToken cancellationToken)
    {
        var manifest = CurseForgePack.ParseManifest((await Host.ReadTextAsync(handle, "manifest.json", 4 * 1024 * 1024, cancellationToken)).Text);
        if (!entries.Contains("modlist.html", StringComparer.OrdinalIgnoreCase))
        {
            throw new RpcErrorException(RpcErrorCodes.InvalidParams,
                "This CurseForge export has no modlist.html, so ModIt can't tell which mods it contains without CurseForge's own API. Export it again from the CurseForge app (Export profile), which includes the list.");
        }

        var (listed, other) = CurseForgePack.ParseModList((await Host.ReadTextAsync(handle, "modlist.html", 4 * 1024 * 1024, cancellationToken)).Text);
        var target = string.Join(" ", new[] { manifest.Loader, manifest.GameVersion }.Where(s => s is not null));
        var context = new Dictionary<string, string>();
        if (manifest.Loader is not null)
        {
            context["loader"] = manifest.Loader;
        }

        if (manifest.GameVersion is not null)
        {
            context["gameVersion"] = manifest.GameVersion;
        }

        var (loaders, gameVersion) = Filters(context);
        bool Fits(MrProject p) =>
            (loaders.Count == 0 || (p.Loaders ?? []).Intersect(loaders).Any()) && (gameVersion is null || (p.GameVersions ?? []).Contains(gameVersion));

        // 1. The same slug on Modrinth, confirmed by its title (one request per 100 mods).
        var slugs = listed.Where(e => e.Slug is not null).Select(e => e.Slug!).Distinct().ToList();
        var bySlug = new Dictionary<string, MrProject>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in slugs.Chunk(100))
        {
            foreach (var p in await GetAsync<List<MrProject>>($"{Api}/projects?ids={Uri.EscapeDataString(JsonSerializer.Serialize(chunk))}", cancellationToken))
            {
                if (p.Slug is not null)
                {
                    bySlug[p.Slug] = p;
                }
            }
        }

        var matched = new Dictionary<int, string>();
        var incompatible = new List<int>();
        var missing = new List<int>();
        var needSearch = new List<int>();
        for (var i = 0; i < listed.Count; i++)
        {
            var e = listed[i];
            if (e.Slug is not null && bySlug.TryGetValue(e.Slug, out var p) && p.ProjectType is null or "mod" && CurseForgePack.SameMod(p.Title, p.Slug, e) && Fits(p))
            {
                matched[i] = p.Slug!;
            }
            else
            {
                needSearch.Add(i);
            }
        }

        // 2. Otherwise an exact title match among mods for this loader and version (a few searches at a time).
        var facets = new List<string[]> { new[] { "project_type:mod" } };
        if (loaders.Count > 0)
        {
            facets.Add(loaders.Select(l => "categories:" + l).ToArray());
        }

        if (gameVersion is not null)
        {
            facets.Add(["versions:" + gameVersion]);
        }

        var facetText = Uri.EscapeDataString(JsonSerializer.Serialize(facets));
        var anyModFacet = Uri.EscapeDataString(JsonSerializer.Serialize(new List<string[]> { new[] { "project_type:mod" } }));
        using var gate = new SemaphoreSlim(6);

        // Searches by the mod's name, then by its CurseForge page name (often the Modrinth slug), until one matches.
        async Task<MrHit?> FindAsync(CurseForgePack.Entry entry, string facetsParam)
        {
            var queries = new List<string> { CurseForgePack.SearchText(entry.Name) };
            if (entry.Slug is { } slug && !queries.Contains(slug.Replace('-', ' '), StringComparer.OrdinalIgnoreCase))
            {
                queries.Add(slug.Replace('-', ' '));
            }

            foreach (var query in queries.Where(q => q.Length > 0))
            {
                await gate.WaitAsync(cancellationToken);
                try
                {
                    var url = $"{Api}/search?query={Uri.EscapeDataString(query)}&limit=10&index=relevance&facets={facetsParam}";
                    var hits = (await GetAsync<SearchResponse>(url, cancellationToken)).Hits ?? [];
                    if (hits.FirstOrDefault(h => CurseForgePack.SameMod(h.Title, h.Slug, entry)) is { } hit)
                    {
                        return hit;
                    }
                }
                finally
                {
                    gate.Release();
                }
            }

            return null;
        }

        var searches = needSearch.Select(async i =>
        {
            var hit = await FindAsync(listed[i], facetText);

            // Not found for this loader and version: is it on Modrinth at all? (Tells "not for this version" apart.)
            var elsewhere = hit is null && (loaders.Count > 0 || gameVersion is not null)
                ? (listed[i].Slug is { } s && bySlug.TryGetValue(s, out var sameSlug) && CurseForgePack.SameMod(sameSlug.Title, sameSlug.Slug, listed[i])) || await FindAsync(listed[i], anyModFacet) is not null
                : false;
            return (Index: i, Hit: hit, Elsewhere: elsewhere);
        }).ToList();

        foreach (var (i, hit, elsewhere) in await Task.WhenAll(searches))
        {
            if (hit is not null)
            {
                matched[i] = hit.Slug ?? hit.ProjectId;
            }
            else if (elsewhere)
            {
                incompatible.Add(i); // the mod is on Modrinth, just not for this loader/version
            }
            else
            {
                missing.Add(i);
            }
        }

        // Everything that won't be downloaded, in the pack's order, with the page to get it from.
        var forTarget = target.Length > 0 ? target : "this setup";
        var unavailable = missing.Select(i => (i, new UnavailableModDto(listed[i].Name, "Not on Modrinth; download it from CurseForge", listed[i].Url)))
            .Concat(incompatible.Select(i => (i, new UnavailableModDto(listed[i].Name, $"On Modrinth, but not for {forTarget}", listed[i].Url))))
            .OrderBy(x => x.i).Select(x => x.Item2)
            .Concat(other.Select(e => new UnavailableModDto(e.Name, "Resource packs, shaders and other extras aren't imported", e.Url)))
            .ToList();

        var mods = matched.OrderBy(m => m.Key).Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(slug => new ForeignModDto(slug, "", true)).ToList();
        var notes = new List<string>
        {
            $"CurseForge pack{(target.Length > 0 ? $" for {target}" : "")}. ModIt doesn't download from CurseForge, so it looked for the same mods on Modrinth and found {mods.Count} of {listed.Count}. " +
            "Each gets the newest Modrinth build for that loader and Minecraft version, which may not be the exact version the pack used.",
        };
        if (manifest.Loader is not null)
        {
            notes.Add($"The pack is made for {manifest.Loader} {manifest.LoaderVersion} on Minecraft {manifest.GameVersion}. Check that this instance's settings match.");
        }

        if (manifest.FileCount > listed.Count + other.Count)
        {
            notes.Add($"The manifest lists {manifest.FileCount} files but modlist.html names only {listed.Count + other.Count}; the rest can't be identified.");
        }

        if (unavailable.Count > 0)
        {
            notes.Add($"{unavailable.Count} can't be downloaded automatically; they're listed with a link to each one's page.");
        }

        string[] folders = manifest.Overrides is { Length: > 0 } o && entries.Contains(o, StringComparer.OrdinalIgnoreCase) ? new[] { o } : [];
        return new SourceReadProfileResult(manifest.Name, mods, CurseForgePack.Format) { Notes = notes, Settings = context, Unavailable = unavailable, FileFolders = folders };
    }

    public static SourceReadProfileResult ParseIndex(string json, IReadOnlyList<string>? fileFolders = null)
    {
        var index = JsonSerializer.Deserialize<MrPackIndex>(json, PackJson) ?? throw new RpcErrorException(RpcErrorCodes.InvalidParams, "The modpack index is empty.");
        if (index.FormatVersion != 1 || index.Game != "minecraft")
        {
            throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"Unsupported modpack (format {index.FormatVersion}, game '{index.Game}').");
        }

        var mods = new List<ForeignModDto>();
        var notes = new List<string>();
        var unavailable = new List<UnavailableModDto>();
        if (index.Dependencies is { Count: > 0 } deps)
        {
            notes.Add("The pack is made for " + string.Join(", ", deps.Select(d => $"{d.Key} {d.Value}")) + ". Check that this instance's settings match.");
        }

        foreach (var file in index.Files ?? [])
        {
            if (file.Env?.GetValueOrDefault("client") == "unsupported")
            {
                continue; // server-only file
            }

            var match = file.Downloads?.Select(d => CdnPattern().Match(d)).FirstOrDefault(m => m.Success);
            if (match is null)
            {
                notes.Add($"{file.Path} is hosted outside Modrinth, so ModIt can't download it; add it yourself if you need it.");
                unavailable.Add(new UnavailableModDto(Path.GetFileName(file.Path), "Hosted outside Modrinth", file.Downloads?.FirstOrDefault()));
                continue;
            }

            mods.Add(new ForeignModDto(match.Groups["project"].Value, match.Groups["version"].Value, true));
        }

        if (fileFolders is { Count: > 0 })
        {
            notes.Add("The pack's own files (configs and other extras) are copied into the instance too.");
        }

        return new SourceReadProfileResult(index.Name, mods, "Modrinth modpack (.mrpack)")
        {
            Notes = notes, Settings = PackSettings(index.Dependencies), Unavailable = unavailable, FileFolders = fileFolders ?? [],
        };
    }

    /// <summary>The loader and Minecraft version an .mrpack was made for (from its "dependencies").</summary>
    public static Dictionary<string, string> PackSettings(Dictionary<string, string>? dependencies)
    {
        var settings = new Dictionary<string, string>();
        if (dependencies is null)
        {
            return settings;
        }

        if (dependencies.TryGetValue("minecraft", out var mc))
        {
            settings["gameVersion"] = mc;
        }

        foreach (var (key, loader) in new[] { ("neoforge", "neoforge"), ("forge", "forge"), ("quilt-loader", "quilt"), ("fabric-loader", "fabric") })
        {
            if (dependencies.TryGetValue(key, out var build))
            {
                settings["loader"] = loader;

                // The loader build the pack was made with (Forge's may be written "1.20.1-47.2.0"; the instance setting is "47.2.0").
                build = build.Trim();
                if (loader == "forge" && mc is not null && build.StartsWith(mc + "-", StringComparison.Ordinal))
                {
                    build = build[(mc.Length + 1)..];
                }

                if (LoaderBuildPattern().IsMatch(build))
                {
                    settings["loaderVersion"] = build;
                }

                break;
            }
        }

        return settings;
    }

    [GeneratedRegex(@"^[0-9][0-9A-Za-z.+_-]{0,59}$")]
    private static partial Regex LoaderBuildPattern();

    [GeneratedRegex(@"^https://cdn\.modrinth\.com/data/(?<project>[A-Za-z0-9]{8})/versions/(?<version>[A-Za-z0-9]{8})/[^/]+$")]
    private static partial Regex CdnPattern();

    /// <summary>
    /// A version of a project: the given version number or id among builds for this instance's loader and game version,
    /// else among all builds (a modpack may pin a specific build), else by id. With no version: the newest compatible
    /// release (or newest compatible pre-release when there is no release).
    /// </summary>
    private async Task<MrVersion> FindVersionAsync(string project, string? version, IReadOnlyDictionary<string, string>? context, CancellationToken cancellationToken) =>
        (await FindVersionFitAsync(project, version, context, cancellationToken)).Version;

    /// <summary>The version asked for (or the newest that suits the instance), and whether it suits the instance's loader and game version.</summary>
    private async Task<(MrVersion Version, bool Fits)> FindVersionFitAsync(string project, string? version, IReadOnlyDictionary<string, string>? context, CancellationToken cancellationToken)
    {
        var (loaders, gameVersion) = Filters(context);
        var query = new List<string>();
        if (loaders.Count > 0)
        {
            query.Add("loaders=" + Uri.EscapeDataString(JsonSerializer.Serialize(loaders)));
        }

        if (gameVersion is not null)
        {
            query.Add("game_versions=" + Uri.EscapeDataString(JsonSerializer.Serialize(new[] { gameVersion })));
        }

        var baseUrl = $"{Api}/project/{Uri.EscapeDataString(project)}/version";
        var compatible = await GetAsync<List<MrVersion>>(query.Count == 0 ? baseUrl : baseUrl + "?" + string.Join('&', query), cancellationToken, notFound: $"'{project}' was not found on Modrinth.");
        if (version is null)
        {
            return (compatible.FirstOrDefault(v => v.VersionType == "release") ?? compatible.FirstOrDefault()
                ?? throw new RpcErrorException(RpcErrorCodes.ApplicationError,
                    $"{project} has no version on Modrinth for {DescribeFilter(loaders, gameVersion)}.", "MIT-SOURCE-NOT-FOUND"), true);
        }

        bool Matches(MrVersion v) => v.Id == version || v.VersionNumber == version;
        if (compatible.FirstOrDefault(Matches) is { } exact)
        {
            return (exact, true);
        }

        // That version exists, but not for this loader or game version (e.g. only a Fabric build).
        if (query.Count > 0 && (await GetAsync<List<MrVersion>>(baseUrl, cancellationToken)).FirstOrDefault(Matches) is { } any)
        {
            return (any, false);
        }

        if (IdPattern().IsMatch(version))
        {
            var byId = await GetAsync<MrVersion>($"{Api}/version/{version}", cancellationToken, notFound: $"{project} has no version {version} on Modrinth.");
            return (byId, query.Count == 0);
        }

        throw new RpcErrorException(RpcErrorCodes.ApplicationError, $"{project} has no version {version} on Modrinth.", "MIT-SOURCE-NOT-FOUND");
    }

    [GeneratedRegex("^[A-Za-z0-9]{8}$")]
    private static partial Regex IdPattern();

    private static string DescribeFilter(List<string> loaders, string? gameVersion) =>
        string.Join(" ", new[] { loaders.FirstOrDefault(), gameVersion }.Where(s => s is not null)) is { Length: > 0 } s ? s : "this game";

    /// <summary>What is browsed: "mod" (default), "shader", "resourcepack" or "modpack" (Modrinth's project types).</summary>
    private static string ContentType(IReadOnlyDictionary<string, string>? context) =>
        context?.GetValueOrDefault("contentType") is "shader" or "resourcepack" or "modpack" ? context["contentType"] : "mod";

    /// <summary>
    /// Quilt instances also accept Fabric mods (a modpack, though, is for the loader it names). Shader and resource packs
    /// don't depend on the mod loader.
    /// </summary>
    private static (List<string> Loaders, string? GameVersion) Filters(IReadOnlyDictionary<string, string>? context)
    {
        var content = ContentType(context);
        var loader = content is "mod" or "modpack" ? context?.GetValueOrDefault("loader") : null;
        var loaders = loader switch
        {
            null or "" => new List<string>(),
            "quilt" when content == "mod" => ["quilt", "fabric"],
            _ => [loader],
        };
        var gameVersion = context?.GetValueOrDefault("gameVersion") is { Length: > 0 } g ? g : null;
        return (loaders, gameVersion);
    }

    private static MrFile? Primary(MrVersion v) => v.Files?.FirstOrDefault(f => f.Primary) ?? v.Files?.FirstOrDefault();

    private static void Require(string gameKey)
    {
        if (gameKey != GameKey)
        {
            throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"Modrinth isn't set up for '{gameKey}'.", ErrorCodes.NotSupported);
        }
    }

    private async Task<T> GetAsync<T>(string url, CancellationToken cancellationToken, string? notFound = null)
    {
        string body;
        (DateTimeOffset At, string Body) cached;
        bool hit;
        lock (_cache)
        {
            hit = _cache.TryGetValue(url, out cached);
        }

        if (hit && DateTimeOffset.UtcNow - cached.At < CacheAge)
        {
            body = cached.Body;
        }
        else
        {
            var result = await Host.NetFetchAsync(url, null, 4 * 1024 * 1024, cancellationToken);

            // Modrinth allows 300 requests a minute; checking a big modlist can hit that. Wait for the window to reset.
            for (var attempt = 0; result.Status == 429 && attempt < 4; attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(15), cancellationToken);
                result = await Host.NetFetchAsync(url, null, 4 * 1024 * 1024, cancellationToken);
            }

            if (result.Status == 404)
            {
                throw new RpcErrorException(RpcErrorCodes.ApplicationError, notFound ?? "Not found on Modrinth.", "MIT-SOURCE-NOT-FOUND");
            }

            if (result.Status == 429)
            {
                throw new RpcErrorException(RpcErrorCodes.ApplicationError, "Modrinth is rate-limiting requests; try again in a minute.", "MIT-SOURCE-RATE-LIMITED");
            }

            if (result.Status is < 200 or > 299 || result.Text is null)
            {
                throw new RpcErrorException(RpcErrorCodes.ApplicationError, $"Modrinth answered {result.Status}.", "MIT-NET-ERROR");
            }

            body = result.Text;
            lock (_cache)
            {
                if (_cache.Count > 500)
                {
                    _cache.Clear();
                }

                _cache[url] = (DateTimeOffset.UtcNow, body);
            }
        }

        try
        {
            return JsonSerializer.Deserialize<T>(body, Json) ?? throw new JsonException("empty");
        }
        catch (JsonException)
        {
            throw new RpcErrorException(RpcErrorCodes.ApplicationError, "Unexpected response from Modrinth.", "MIT-NET-ERROR");
        }
    }
}

internal sealed class SearchResponse
{
    public List<MrHit>? Hits { get; set; }
}

internal sealed class MrHit
{
    public string ProjectId { get; set; } = "";

    public string? Slug { get; set; }

    public string? Title { get; set; }

    public string? Description { get; set; }

    public string? Author { get; set; }

    public long Downloads { get; set; }

    public List<string>? Categories { get; set; }

    public string? LatestVersion { get; set; }

    public string? IconUrl { get; set; }

    public List<string>? Gallery { get; set; }

    public string? FeaturedGallery { get; set; }
}

internal sealed class MrProject
{
    public string Id { get; set; } = "";

    public string? Slug { get; set; }

    public string? Title { get; set; }

    public string? Description { get; set; }

    public string? IconUrl { get; set; }

    public long Downloads { get; set; }

    public List<string>? Categories { get; set; }

    public List<MrGalleryImage>? Gallery { get; set; }

    public string? ProjectType { get; set; }

    public List<string>? Loaders { get; set; }

    public List<string>? GameVersions { get; set; }
}

internal sealed class MrVersion
{
    public string Id { get; set; } = "";

    public string ProjectId { get; set; } = "";

    public string VersionNumber { get; set; } = "";

    public string? VersionType { get; set; }

    public string? Name { get; set; }

    public List<string>? Loaders { get; set; }

    public List<string>? GameVersions { get; set; }

    public List<MrDependency> Dependencies { get; set; } = [];

    public List<MrFile>? Files { get; set; }
}

internal sealed class MrDependency
{
    public string? VersionId { get; set; }

    public string? ProjectId { get; set; }

    public string? DependencyType { get; set; }
}

internal sealed class MrFile
{
    public Dictionary<string, string>? Hashes { get; set; }

    public string? Url { get; set; }

    public string? Filename { get; set; }

    public bool Primary { get; set; }

    public long Size { get; set; }
}

internal sealed class MrPackIndex
{
    public int FormatVersion { get; set; }

    public string? Game { get; set; }

    public string? Name { get; set; }

    public List<MrPackFile>? Files { get; set; }

    public Dictionary<string, string>? Dependencies { get; set; }
}

internal sealed class MrPackFile
{
    public string Path { get; set; } = "";

    public Dictionary<string, string>? Env { get; set; }

    public List<string>? Downloads { get; set; }

    public long FileSize { get; set; }
}

internal sealed class MrGalleryImage
{
    public string? Url { get; set; }

    public bool Featured { get; set; }
}
