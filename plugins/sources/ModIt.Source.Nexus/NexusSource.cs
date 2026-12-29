using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModIt.Plugins.Protocol;
using ModIt.Plugins.Sdk;

namespace ModIt.Source.Nexus;

/// <summary>
/// Nexus Mods. Browsing uses its public GraphQL API without a key (Nexus says its GraphQL endpoint can be used for
/// metadata without registering an application). Installing uses the v1 API with the user's own personal API key, which
/// Nexus' Acceptable Use Policy allows for testers until ModIt is registered and can sign users in with OAuth; the host
/// keeps the key in Windows Credential Manager and sends it in the "apikey" header, so this plugin never sees it. The host
/// identifies every request with Application-Name, Application-Version and a User-Agent naming the system, as the
/// policy asks. Requests are only made for what the user is looking at or installing, and cached briefly; nothing is
/// collected in bulk.
/// </summary>
public sealed partial class NexusSource : SourcePlugin
{
    public const string Api = "https://api.nexusmods.com/v2/graphql";

    /// <summary>The most mods Nexus returns per request.</summary>
    public const int PageSize = 80;

    private static readonly TimeSpan CacheAge = TimeSpan.FromMinutes(5);

    /// <summary>ModIt game key → Nexus game domain.</summary>
    public static readonly IReadOnlyDictionary<string, string> Games = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["modit.game.skyrimse:skyrimse"] = "skyrimspecialedition",
        ["modit.game.morrowind:morrowind"] = "morrowind",
        ["modit.game.chernobylite:chernobylite"] = "chernobylite",
    };

    /// <summary>Nexus' own number for each game domain (its file list asks for the game by number).</summary>
    private static readonly IReadOnlyDictionary<string, int> GameIds = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["skyrimspecialedition"] = 1704,
        ["morrowind"] = 100,
        ["chernobylite"] = 3928,
    };

    /// <summary>Nexus' sort orders (the first is the default): id → (GraphQL sort field, direction).</summary>
    private static readonly (string Id, string Label, string Field, string Direction)[] SortOrders =
    [
        ("endorsements", "Most endorsed", "endorsements", "DESC"),
        ("downloads", "Most downloaded", "downloads", "DESC"),
        ("unique-downloads", "Unique downloads", "uniqueDownloads", "DESC"),
        ("updated", "Recently updated", "updatedAt", "DESC"),
        ("newest", "Newest", "createdAt", "DESC"),
        ("relevance", "Best match", "relevance", "DESC"),
        ("name", "Name", "name", "ASC"),
        ("last-comment", "Latest comment", "lastComment", "DESC"),
    ];

    public static IReadOnlyList<BrowseChoiceDto> Sorts { get; } = SortOrders.Select(s => new BrowseChoiceDto(s.Id, s.Label)).ToList();

    private const string Query = """
        query ModItBrowse($filter: ModsFilter, $postFilter: ModsFilter, $sort: [ModsSort!], $count: Int, $offset: Int) {
          mods(filter: $filter, postFilter: $postFilter, sort: $sort, count: $count, offset: $offset, facets: { categoryName: [], tag: [], languageName: [] }) {
            totalCount
            facetsData
            nodes { modId name summary author uploader { name } category version endorsements downloads updatedAt adultContent thumbnailUrl pictureUrl game { domainName } }
          }
        }
        """;

    private readonly Dictionary<string, (DateTimeOffset At, string Body)> _cache = [];

    public override Task<SourceDescribeResult> DescribeAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new SourceDescribeResult("Nexus Mods", Games.Keys.Select(k => new SourceGameDto(k, null)).ToList(), "https://help.nexusmods.com/article/114-api-acceptable-use-policy")
        {
            InstallsNeed = "apikey", // browse-only until the user saves a key
            ListsFiles = true, // main, update, optional, miscellaneous and old files, without a key
            LinkSchemes = ["nxm"], // the site's Mod Manager Download button
            BrowseOptions = new Dictionary<string, BrowseOptionsDto> { ["mod"] = new(Sorts, []) { Filters = Filters } },
        });

    /// <summary>The site's own search filters; categories, tags and languages come with each search, as they differ per game.</summary>
    public static IReadOnlyList<BrowseFilterDto> Filters { get; } =
    [
        new("category", "Categories", "choices"),
        new("tag", "Tags", "tags") { Hint = "Click once to include a tag, twice to leave it out." },
        new("language", "Languages", "choices"),
        new("description", "Description contains", "text"),
        new("author", "Author", "text"),
        new("uploader", "Uploader", "text"),
        new("size", "File size", "range") { Unit = "MB" },
        new("downloads", "Downloads", "range"),
        new("endorsements", "Endorsements", "range"),
        new("updated", "Only mods updated since release", "toggle"),
        new("vortex", "Only mods that support mod managers", "toggle"),
        new("adult-only", "Only adult mods", "toggle") { Adult = true },
    ];

    public override async Task<SourceSearchResult> SearchAsync(SourceSearchParams request, CancellationToken cancellationToken)
    {
        if (request.Fresh)
        {
            lock (_cache)
            {
                _cache.Clear(); // the user refreshed: ask Nexus Mods again
            }
        }

        if (!Games.TryGetValue(request.GameKey, out var domain))
        {
            throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"Nexus Mods browsing isn't set up for '{request.GameKey}'.", "MIT-SOURCE-UNSUPPORTED");
        }

        var variables = Variables(domain, request.Query, request.Context, Math.Clamp(request.Limit, 1, PageSize));
        var body = JsonSerializer.Serialize(new JsonObject { ["query"] = Query, ["variables"] = variables });
        var mods = (await PostAsync(body, cancellationToken))["data"]?["mods"]
                   ?? throw new RpcErrorException(RpcErrorCodes.ApplicationError, "Nexus Mods sent an answer ModIt couldn't read.", "MIT-NET-ERROR");

        var packages = new List<SourcePackageDto>();
        var adult = AllowsAdult(request.Context);
        foreach (var node in mods["nodes"]?.AsArray() ?? [])
        {
            if (node is null || (!adult && node["adultContent"]?.GetValue<bool>() == true) || node["modId"]?.GetValue<int>() is not int modId)
            {
                continue; // adult content is filtered out by the request too, unless the user allows it
            }

            packages.Add(PackageOf(node, modId, domain));
        }

        // Categories for the whole game (or search), in alphabetical order; the chosen one stays listed.
        var categories = (mods["facetsData"]?["categoryName"] as JsonObject ?? [])
            .Select(c => (Name: c.Key, Count: c.Value?.GetValue<long>() ?? 0))
            .Where(c => c.Name.Length is > 0 and <= 80)
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c => new BrowseChoiceDto(c.Name, c.Name.Length > 60 ? c.Name[..60] : c.Name))
            .ToList();

        return new SourceSearchResult(packages)
        {
            Categories = categories,
            Total = mods["totalCount"]?.GetValue<long>(),
            FilterChoices = new Dictionary<string, IReadOnlyList<BrowseChoiceDto>>
            {
                ["category"] = categories,
                ["tag"] = Choices(mods["facetsData"]?["tag"]),
                ["language"] = Choices(mods["facetsData"]?["languageName"]),
            },
        };
    }

    /// <summary>A facet's values as choices, in alphabetical order.</summary>
    private static List<BrowseChoiceDto> Choices(JsonNode? facet) =>
        (facet as JsonObject ?? []).Select(c => c.Key).Where(n => n.Length is > 0 and <= 80 && !n.Any(char.IsControl))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).Select(n => new BrowseChoiceDto(n, n.Length > 60 ? n[..60] : n)).ToList();

    /// <summary>The user turned adult mods on in ModIt's settings.</summary>
    private static bool AllowsAdult(IReadOnlyDictionary<string, string>? context) => context?.GetValueOrDefault("adult") == "1";

    /// <summary>A mod as Nexus lists it, in ModIt's terms.</summary>
    private static SourcePackageDto PackageOf(JsonNode node, int modId, string domain)
    {
        var name = Text(node["name"]) ?? $"Mod {modId}";
        return new SourcePackageDto
        {
            PackageId = PackageIdFor(name, modId),
            Name = name,
            Owner = Text(node["author"]) ?? Text(node["uploader"]?["name"]) ?? "",
            Summary = Text(node["summary"]),
            LatestVersion = Text(node["version"]) ?? "",
            Downloads = node["downloads"]?.GetValue<long>() ?? 0,
            Endorsements = node["endorsements"]?.GetValue<long>(),
            Updated = DateTimeOffset.TryParse(node["updatedAt"]?.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var updated) ? updated : null,
            Categories = Text(node["category"]) is { } category ? [category] : [],
            Nsfw = node["adultContent"]?.GetValue<bool>() == true,
            WebsiteUrl = $"https://www.nexusmods.com/{domain}/mods/{modId}",
            IconUrl = Https(node["thumbnailUrl"]),
            Images = PicturesOf(node),
            Requirements = node["modRequirements"] is JsonObject requirements ? RequirementsOf(requirements, node["game"]?["id"]?.ToString(), domain, OtherBuildOf(domain, node["modId"]?.ToString())) : null,
        };
    }

    /// <summary>
    /// Skyrim mods whose own file is only for 1.5.97 (as it says), and the mod that has the build for every other version,
    /// which goes over it. Checked on their pages.
    /// </summary>
    private static readonly Dictionary<string, (int Id, string Name)> OtherBuilds = new()
    {
        ["78146"] = (78159, "Behavior Data Injector Universal Support"),
        ["72014"] = (77285, "SCAR AE Support"),
        ["63057"] = (77350, "Detection Meter - AE Support"),
    };

    private static RequirementDto? OtherBuildOf(string domain, string? modId) =>
        domain == "skyrimspecialedition" && modId is not null && OtherBuilds.TryGetValue(modId, out var build)
            ? new RequirementDto(build.Name) { PackageId = PackageIdFor(build.Name, build.Id), Url = $"https://www.nexusmods.com/{domain}/mods/{build.Id}", Over = true }
            : null;

    /// <summary>
    /// The requirements a mod's page lists: mods on Nexus for the same game by package id (so ModIt can tell whether they're
    /// installed), and the rest (another game's page, or a site outside Nexus) by link. Adult-only pages aren't named.
    /// </summary>
    private static List<RequirementDto> RequirementsOf(JsonObject requirements, string? gameId, string domain, RequirementDto? otherBuild)
    {
        var result = new List<RequirementDto>();
        if (otherBuild is not null)
        {
            result.Add(otherBuild);
        }

        foreach (var r in requirements["nexusRequirements"]?["nodes"]?.AsArray() ?? [])
        {
            if (r is null || Text(r["modName"]) is not { } name)
            {
                continue;
            }

            var notes = Text(r["notes"]);
            var external = r["externalRequirement"] is JsonValue e && e.TryGetValue<bool>(out var x) && x;
            var sameGame = gameId is not null && r["gameId"]?.ToString() == gameId;
            if (!external && sameGame && int.TryParse(r["modId"]?.ToString(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0)
            {
                result.Add(new RequirementDto(name) { PackageId = PackageIdFor(name, id), Url = $"https://www.nexusmods.com/{domain}/mods/{id}", Notes = notes });
            }
            else
            {
                result.Add(new RequirementDto(name) { Url = Https(r["url"]), Notes = notes });
            }
        }

        return result;
    }

    private const string PackagesQuery = """
        query ModItPackages($ids: [CompositeDomainWithIdInput!]!, $count: Int) {
          legacyModsByDomain(ids: $ids, count: $count) {
            nodes { modId name summary description author uploader { name } category version endorsements downloads updatedAt adultContent thumbnailUrl pictureUrl game { id domainName }
              modRequirements { nexusRequirements { nodes { modId modName notes url gameId externalRequirement } } } }
          }
        }
        """;

    /// <summary>Nexus answers at most this many mods by id at once (its limit on how much one query may ask).</summary>
    private const int PackagesPerQuery = 20;

    /// <summary>Installed mods' details by package id (names, pictures, versions and what each requires), 20 per request.</summary>
    public override async Task<SourcePackagesResult> PackagesAsync(SourcePackagesParams request, CancellationToken cancellationToken)
    {
        var domain = DomainOf(request.GameKey);
        var ids = request.PackageIds.Select(p => { try { return ModIdOf(p); } catch (RpcErrorException) { return 0; } }).Where(id => id > 0).Distinct().Take(100).ToList();
        var packages = new List<SourcePackageDto>();
        foreach (var chunk in ids.Chunk(PackagesPerQuery))
        {
            var variables = new JsonObject
            {
                ["count"] = PackagesPerQuery,
                ["ids"] = new JsonArray(chunk.Select(id => (JsonNode)new JsonObject { ["gameDomain"] = domain, ["modId"] = id }).ToArray()),
            };
            var body = JsonSerializer.Serialize(new JsonObject { ["query"] = PackagesQuery, ["variables"] = variables });
            var answer = await PostAsync(body, cancellationToken);
            foreach (var node in answer["data"]?["legacyModsByDomain"]?["nodes"]?.AsArray() ?? [])
            {
                if (node?["modId"]?.GetValue<int>() is not int modId)
                {
                    continue;
                }

                // The package ids the request named, so ModIt can match them (names on the site may have changed since). A
                // mod can be asked about more than once: its main file, and extra files installed next to it.
                var package = PackageOf(node, modId, domain);
                foreach (var asked in request.PackageIds.Where(p => { try { return ModIdOf(p) == modId; } catch (RpcErrorException) { return false; } }).Distinct())
                {
                    packages.Add(ExtraSlugOf(asked) is { } extra
                        ? package with
                        {
                            PackageId = asked,
                            Name = $"{package.Name}: {extra.Replace('-', ' ')}",
                            LatestVersion = "", // the page's version is the main file's, not this one's
                            Requirements = [new RequirementDto(package.Name) { PackageId = package.PackageId, Url = package.WebsiteUrl }],
                        }
                        : package with { PackageId = asked });
                }
            }
        }

        return new SourcePackagesResult(packages);
    }

    /// <summary>
    /// The GraphQL variables: always this game, and no adult content unless the user allows it; search text, sort and
    /// filters as chosen (see <see cref="Filters"/>).
    /// </summary>
    public static JsonObject Variables(string domain, string query, IReadOnlyDictionary<string, string>? context, int count)
    {
        var filter = new JsonObject
        {
            ["gameDomainName"] = new JsonArray(Op(domain, "EQUALS")),
        };
        var adultOnly = AllowsAdult(context) && context?.GetValueOrDefault("filter.adult-only") == "1";
        if (!AllowsAdult(context) || adultOnly)
        {
            filter["adultContent"] = new JsonArray(new JsonObject { ["value"] = adultOnly, ["op"] = "EQUALS" });
        }

        var text = Clean(query);
        if (text.Length > 0)
        {
            filter["nameStemmed"] = new JsonArray(Op(text, "MATCHES"));
        }

        // One author, uploader or description, as typed (names match in part).
        foreach (var (id, field, op) in new[] { ("description", "description", "MATCHES"), ("author", "author", "WILDCARD"), ("uploader", "uploader", "WILDCARD") })
        {
            if (Clean(context?.GetValueOrDefault("filter." + id) ?? "").Replace("*", "", StringComparison.Ordinal) is { Length: > 0 } typed)
            {
                filter[field] = new JsonArray(Op(typed, op));
            }
        }

        foreach (var (id, field) in new[] { ("updated", "hasUpdated"), ("vortex", "supportsVortex") })
        {
            if (context?.GetValueOrDefault("filter." + id) == "1")
            {
                filter[field] = new JsonArray(new JsonObject { ["value"] = true, ["op"] = "EQUALS" });
            }
        }

        // Nexus counts file sizes in KB.
        var ranges = new JsonObject();
        foreach (var (id, field, times) in new[] { ("size", "fileSize", 1024L), ("downloads", "downloads", 1L), ("endorsements", "endorsements", 1L) })
        {
            var limits = new JsonArray();
            foreach (var (end, op) in new[] { ("min", "GTE"), ("max", "LTE") })
            {
                if (long.TryParse(context?.GetValueOrDefault($"filter.{id}.{end}"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n))
                {
                    limits.Add(new JsonObject { ["value"] = (int)Math.Min(n, int.MaxValue / times) * times, ["op"] = op });
                }
            }

            if (limits.Count > 0)
            {
                ranges[field] = limits;
            }
        }

        if (ranges.Count > 0)
        {
            ranges["op"] = "AND";
            filter["filter"] = new JsonArray(ranges);
        }

        // Categories, tags and languages narrow the results after the site's lists of them are made, so all stay listed.
        // Any of the ticked categories and languages; all of the included tags and none of the excluded ones.
        var narrowed = new JsonArray();
        void Narrow(string field, string op, IEnumerable<JsonNode> values)
        {
            var list = new JsonArray(values.ToArray());
            if (list.Count > 0)
            {
                narrowed.Add(new JsonObject { ["op"] = op, [field] = list });
            }
        }

        Narrow("categoryName", "OR", Lines(context, "filter.category").Concat(Lines(context, "category")).Select(v => Op(v, "EQUALS")));
        Narrow("languageName", "OR", Lines(context, "filter.language").Select(v => Op(v, "EQUALS")));
        Narrow("tag", "AND", Lines(context, "filter.tag").Select(v => Op(v, "EQUALS")).Concat(Lines(context, "filter.tag.not").Select(v => Op(v, "NOT_EQUALS"))));
        var postFilter = narrowed.Count > 0 ? new JsonObject { ["filter"] = narrowed } : null;

        var chosen = context?.GetValueOrDefault("sort");
        var sort = SortOrders.FirstOrDefault(s => s.Id == chosen);
        if (sort.Id is null || (sort.Id == "relevance" && text.Length == 0))
        {
            sort = SortOrders[0]; // "best match" means nothing without search text
        }

        var variables = new JsonObject
        {
            ["filter"] = filter,
            ["sort"] = new JsonArray(new JsonObject { [sort.Field] = new JsonObject { ["direction"] = sort.Direction } }),
            ["count"] = count,
            ["offset"] = 0,
        };

        // Left out when nothing is ticked: Nexus refuses an explicit null postFilter ("A name [] was not found").
        if (postFilter is not null)
        {
            variables["postFilter"] = postFilter;
        }

        return variables;
    }

    /// <summary>The choices ticked in a filter: one per line.</summary>
    private static IEnumerable<string> Lines(IReadOnlyDictionary<string, string>? context, string key) =>
        (context?.GetValueOrDefault(key) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(v => v.Length <= 80 && !v.Any(char.IsControl)).Take(50);

    private static JsonObject Op(string value, string op) => new() { ["value"] = value, ["op"] = op };

    /// <summary>Search text as plain words (no query syntax), at most 100 characters.</summary>
    private static string Clean(string query)
    {
        var text = WhitespaceRun().Replace(new string(query.Where(c => !char.IsControl(c)).ToArray()), " ").Trim();
        return text.Length > 100 ? text[..100] : text;
    }

    private async Task<JsonNode> PostAsync(string body, CancellationToken cancellationToken)
    {
        lock (_cache)
        {
            if (_cache.TryGetValue(body, out var cached) && DateTimeOffset.UtcNow - cached.At < CacheAge)
            {
                return JsonNode.Parse(cached.Body)!;
            }
        }

        var result = await Host.SendAsync(new NetFetchParams(Api, null, 4 * 1024 * 1024)
        {
            Method = "POST",
            Headers = new Dictionary<string, string> { ["Content-Type"] = "application/json", ["Accept"] = "application/json" },
            Body = body,
        }, cancellationToken);

        if (result.Status == 429)
        {
            throw new RpcErrorException(RpcErrorCodes.ApplicationError, RateLimitMessage(result.Headers), "MIT-SOURCE-RATE-LIMITED");
        }

        if (result.Status is < 200 or > 299 || result.Text is null)
        {
            throw new RpcErrorException(RpcErrorCodes.ApplicationError, $"Nexus Mods answered {result.Status}.", "MIT-NET-ERROR");
        }

        JsonNode answer;
        try
        {
            answer = JsonNode.Parse(result.Text) ?? throw new JsonException();
        }
        catch (JsonException)
        {
            throw new RpcErrorException(RpcErrorCodes.ApplicationError, "Nexus Mods sent an answer ModIt couldn't read.", "MIT-NET-ERROR");
        }

        if (answer["errors"] is JsonArray { Count: > 0 } errors)
        {
            var message = Text(errors[0]?["message"]) ?? "unknown error";
            throw new RpcErrorException(RpcErrorCodes.ApplicationError, $"Nexus Mods couldn't list mods: {(message.Length > 200 ? message[..200] : message)}", "MIT-NET-ERROR");
        }

        lock (_cache)
        {
            if (_cache.Count > 200)
            {
                _cache.Clear();
            }

            _cache[body] = (DateTimeOffset.UtcNow, result.Text);
        }

        return answer;
    }

    // ------------------------------------------------------------------ files and downloads (v1 API, with the user's key)

    /// <summary>
    /// A mod's files that can be installed, newest first: main files, updates, optional and miscellaneous files, then old
    /// versions (archived files are left out). Asked once per mod within the cache age, and only when the user acts.
    /// </summary>
    public async Task<IReadOnlyList<NexusFile>> FilesAsync(string domain, int modId, CancellationToken cancellationToken)
    {
        var answer = await GetV1Async($"games/{domain}/mods/{modId}/files.json", "list the mod's files", cancellationToken);
        var files = new List<NexusFile>();
        foreach (var node in answer["files"]?.AsArray() ?? [])
        {
            if (node?["file_id"]?.GetValue<long>() is not long fileId || fileId <= 0)
            {
                continue;
            }

            var category = node["category_name"] is JsonValue c && c.TryGetValue<string>(out var cat) ? cat.ToUpperInvariant() : "";
            if (category is "ARCHIVED" or "DELETED" or "")
            {
                continue;
            }

            files.Add(new NexusFile(
                fileId,
                Text(node["name"]) ?? $"File {fileId}",
                Text(node["version"]) ?? Text(node["mod_version"]) ?? "",
                category,
                node["is_primary"] is JsonValue p && p.TryGetValue<bool>(out var primary) && primary,
                node["size_in_bytes"] is JsonValue s && s.TryGetValue<long>(out var bytes) && bytes > 0 ? bytes
                    : node["size_kb"] is JsonValue k && k.TryGetValue<long>(out var kb) && kb > 0 ? kb * 1024 : null,
                FileName(node["file_name"]) ?? $"{modId}-{fileId}.zip",
                node["uploaded_timestamp"] is JsonValue t && t.TryGetValue<long>(out var at) ? at : 0)
            {
                Description = node["description"] is JsonValue d && d.TryGetValue<string>(out var about) && about.Length <= 200_000 ? about : null,
            });
        }

        return InOrder(files, f => f).ToList();
    }

    /// <summary>A file Nexus lists for a mod. <see cref="Category"/> is Nexus' category name (MAIN, UPDATE, OPTIONAL, …).</summary>
    public sealed record NexusFile(long FileId, string Name, string Version, string Category, bool Primary, long? Size, string FileName, long Uploaded)
    {
        /// <summary>
        /// The version ModIt records: the file's own version plus its Nexus file id ("1.2+f12345"), since several files
        /// of one mod can share a version (a main file and its optional files).
        /// </summary>
        public string Token => $"{SafeVersion(Version)}+f{FileId.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

        public string? Description { get; init; }

        public string Label => $"{Name}{(Version.Length > 0 ? $" {Version}" : "")} · {CategoryLabel(Category)}";
    }

    private static int CategoryRank(string category) => category switch
    {
        "MAIN" => 0,
        "UPDATE" => 1,
        "OPTIONAL" => 2,
        "MISCELLANEOUS" => 3,
        _ => 4, // OLD_VERSION and anything new
    };

    private static string CategoryLabel(string category) => category switch
    {
        "MAIN" => "Main file",
        "UPDATE" => "Update",
        "OPTIONAL" => "Optional file",
        "MISCELLANEOUS" => "Miscellaneous",
        "OLD_VERSION" => "Old version",
        _ => "File",
    };

    /// <summary>Letters, digits, '.', '-' and '_' only, at most 40 characters ("0" when the file has no version).</summary>
    private static string SafeVersion(string version)
    {
        var safe = new string(version.Select(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_' ? ch : '-').ToArray()).Trim('-', '.');
        return safe.Length == 0 ? "0" : safe.Length > 40 ? safe[..40] : safe;
    }

    /// <summary>The Nexus file id in a version ModIt recorded ("1.2+f12345"), or a plain file id.</summary>
    public static long? FileIdOf(string? version)
    {
        if (string.IsNullOrEmpty(version))
        {
            return null;
        }

        var match = FileIdPattern().Match(version);
        return match.Success && long.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
    }

    [GeneratedRegex(@"(?:^|\+f)(\d{1,12})$")]
    private static partial Regex FileIdPattern();

    private const string FilesQuery = """
        query ModItFiles($ids: [CompositeDomainWithIdInput!]!, $game: ID!, $mod: ID!) {
          legacyModsByDomain(ids: $ids) { nodes { name } }
          modFiles(gameId: $game, modId: $mod) { fileId name version category sizeInBytes description primary date }
        }
        """;

    /// <summary>
    /// Every file on the mod's Files tab except archived and removed ones, for looking through: Nexus' public API lists
    /// them without a key. Main and old files take the mod's place in a modlist; the others go next to it.
    /// </summary>
    public override async Task<SourceFilesResult> FilesAsync(SourceFilesParams request, CancellationToken cancellationToken)
    {
        var domain = DomainOf(request.GameKey);
        var modId = ModIdOf(request.PackageId);
        var variables = new JsonObject
        {
            ["ids"] = new JsonArray(new JsonObject { ["gameDomain"] = domain, ["modId"] = modId }),
            ["game"] = GameIds[domain].ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["mod"] = modId.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        var data = (await PostAsync(JsonSerializer.Serialize(new JsonObject { ["query"] = FilesQuery, ["variables"] = variables }), cancellationToken))["data"];
        if (data?["legacyModsByDomain"]?["nodes"]?.AsArray().FirstOrDefault() is not { } mod)
        {
            throw new RpcErrorException(RpcErrorCodes.ApplicationError, "Nexus Mods couldn't find that mod (it may have been hidden or removed).", "MIT-SOURCE-NOT-FOUND");
        }

        var files = new List<(NexusFile File, string? Description)>();
        foreach (var node in data["modFiles"]?.AsArray() ?? [])
        {
            if (node?["fileId"]?.GetValue<long>() is not long fileId || fileId <= 0
                || Text(node["category"])?.ToUpperInvariant() is not { } category || category is "ARCHIVED" or "REMOVED" or "DELETED")
            {
                continue;
            }

            long? size = long.TryParse(node["sizeInBytes"]?.ToString(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var bytes) && bytes > 0 ? bytes : null;
            var uploaded = node["date"] is JsonValue d && d.TryGetValue<long>(out var at) && at > 0 ? at : 0;
            files.Add((new NexusFile(fileId, Text(node["name"]) ?? $"File {fileId}", Text(node["version"]) ?? "", category, node["primary"]?.ToString() is "1" or "true", size, "", uploaded),
                node["description"] is JsonValue v && v.TryGetValue<string>(out var text) && text.Length <= 200_000 ? Text(JsonValue.Create(Markup().Replace(text, " "))) : null));
        }

        // The mod's own id as asked for, so an installed mod keeps its name; an extra file's page belongs to the mod itself.
        var package = ExtraSlugOf(request.PackageId) is null ? request.PackageId : PackageIdFor(Text(mod["name"]) ?? "", modId);
        return new SourceFilesResult(InOrder(files, f => f.File).Take(300).Select(f => new SourceFileDto(package, f.File.Token, f.File.Name, CategoryHeading(f.File.Category))
        {
            SeparateId = ExtraIdFor(f.File, modId),
            Separate = IsExtra(f.File),
            DisplayVersion = f.File.Version.Length > 0 ? f.File.Version : null,
            Size = f.File.Size,
            Uploaded = f.File.Uploaded > 0 ? DateTimeOffset.FromUnixTimeSeconds(f.File.Uploaded) : null,
            Description = f.Description,
            PageUrl = $"https://www.nexusmods.com/{domain}/mods/{modId}?tab=files&file_id={f.File.FileId}",
        }).ToList());
    }

    [GeneratedRegex(@"<[^<>]{1,300}>|\[(?:/?(?:b|i|u|s|url|img|size|color|font|list|center|left|right|quote|code|spoiler|youtube|line|heading)(?:=[^\[\]]{0,300})?|\*)\]", RegexOptions.IgnoreCase)]
    private static partial Regex Markup();

    private static IEnumerable<T> InOrder<T>(IEnumerable<T> files, Func<T, NexusFile> of) =>
        files.OrderBy(f => CategoryRank(of(f).Category)).ThenByDescending(f => of(f).Primary).ThenByDescending(f => of(f).Uploaded);

    private static string CategoryHeading(string category) => category switch
    {
        "MAIN" => "Main files",
        "UPDATE" => "Update files",
        "OPTIONAL" => "Optional files",
        "MISCELLANEOUS" => "Miscellaneous files",
        "OLD_VERSION" => "Old versions",
        _ => "Other files",
    };

    /// <summary>A file meant to go next to the mod's main file, not in its place.</summary>
    private static bool IsExtra(NexusFile file) => file.Category is "UPDATE" or "OPTIONAL" or "MISCELLANEOUS";

    private const string ExtraMark = "-extrafile-";

    /// <summary>
    /// The package id of a file installed next to its mod's main file: the file's own name, a mark, then the Nexus mod id
    /// ("Patch-Pack-extrafile-3479"). A newer upload of the same file has the same id, so it takes the older one's place.
    /// </summary>
    private static string ExtraIdFor(NexusFile file, int modId) =>
        $"{ExtraSlug(file)}{ExtraMark}{modId.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    private static string ExtraSlug(NexusFile file) => SlugOf(file.Name) is { Length: > 0 } slug ? slug : $"File-{file.FileId}";

    /// <summary>The file name part of an extra file's package id; null for a mod itself.</summary>
    private static string? ExtraSlugOf(string packageId) =>
        packageId.LastIndexOf(ExtraMark, StringComparison.Ordinal) is > 0 and var at ? packageId[..at] : null;

    /// <summary>
    /// The files a package id stands for: for an extra file, the uploads under its name; for a mod, its main files and
    /// their old versions (every file when it has no main file).
    /// </summary>
    private static List<NexusFile> FilesFor(string packageId, IReadOnlyList<NexusFile> files, string? gameVersion)
    {
        if (OtherBuilds.ContainsKey(ModIdOf(packageId).ToString(System.Globalization.CultureInfo.InvariantCulture)))
        {
            gameVersion = null; // its main file, with the other build over it
        }

        // Main files for the user's game version first, then ones that don't say, then old versions made for it.
        int Rank(NexusFile f) => (f.Category == "MAIN", GameVersionFit.Of(f.Name, f.Description, gameVersion)) switch
        {
            (true, GameVersionFit.Fit.Yes) => 0,
            (true, GameVersionFit.Fit.Unknown) => 1,
            (false, GameVersionFit.Fit.Yes) => 2,
            (true, _) => 3,
            (_, GameVersionFit.Fit.Unknown) => 4,
            _ => 5,
        };

        if (ExtraSlugOf(packageId) is { } slug)
        {
            return files.Where(f => string.Equals(ExtraSlug(f), slug, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return files.Any(f => f.Category == "MAIN") ? files.Where(f => !IsExtra(f)).OrderBy(Rank).ToList() : files.ToList();
    }

    public override async Task<SourceVersionsResult> VersionsAsync(SourceVersionsParams request, CancellationToken cancellationToken)
    {
        var version = GameVersionIn(request.GameKey, request.Context);
        var files = FilesFor(request.PackageId, await FilesAsync(DomainOf(request.GameKey), ModIdOf(request.PackageId), cancellationToken), version);
        var shown = files.Take(50).ToList();
        return new SourceVersionsResult(shown.Select(f => f.Token).ToList()) { Labels = shown.Select(f => (string?)(GameVersionFit.Of(f.Name, f.Description, version) switch
        {
            GameVersionFit.Fit.Yes => $"{f.Label} · for your game version",
            GameVersionFit.Fit.No => $"{f.Label} · for another game version",
            _ => f.Label,
        })).ToList() };
    }

    /// <summary>The user's game version, for the game whose files are made for particular ones.</summary>
    private static string? GameVersionIn(string gameKey, IReadOnlyDictionary<string, string>? context) =>
        DomainOf(gameKey) == "skyrimspecialedition" ? context?.GetValueOrDefault("gameFileVersion") : null;

    public override async Task<SourceReleaseDto> ResolveAsync(SourceResolveParams request, CancellationToken cancellationToken)
    {
        var file = await PickAsync(request.GameKey, request.PackageId, request.Version, request.Context, cancellationToken);
        return new SourceReleaseDto(request.PackageId, file.Token, [], file.Size); // Nexus doesn't list requirements in a form ModIt can install
    }

    public override async Task<DownloadTicket> DownloadAsync(SourceDownloadParams request, CancellationToken cancellationToken)
    {
        var domain = DomainOf(request.GameKey);
        var modId = ModIdOf(request.PackageId);
        var file = await PickAsync(request.GameKey, request.PackageId, request.Version, request.Context, cancellationToken);

        // Premium members get a link straight away; anyone else needs the one-time key from the site's
        // "Mod Manager Download" button (an nxm:// link), passed in the context.
        var path = $"games/{domain}/mods/{modId}/files/{file.FileId}/download_link.json";
        if (request.Context?.GetValueOrDefault("nxmKey") is { } key && request.Context.GetValueOrDefault("nxmExpires") is { } expires)
        {
            if (!NxmValue().IsMatch(key) || !long.TryParse(expires, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _))
            {
                throw new RpcErrorException(RpcErrorCodes.InvalidParams, "That Nexus Mods download link isn't valid.", "MIT-SOURCE-BAD-LINK");
            }

            path += $"?key={Uri.EscapeDataString(key)}&expires={expires}";
        }

        var links = await GetV1Async(path, "get a download link", cancellationToken, premiumOnly: true);
        var url = (links as JsonArray ?? [])
            .Select(l => l?["URI"] is JsonValue u && u.TryGetValue<string>(out var s) ? s : null)
            .FirstOrDefault(s => s is not null && s.StartsWith("https://", StringComparison.Ordinal) && Uri.TryCreate(s, UriKind.Absolute, out _))
            ?? throw new RpcErrorException(RpcErrorCodes.ApplicationError, "Nexus Mods didn't give a download link for this file.", "MIT-NET-ERROR");
        return new DownloadTicket(url, file.FileName, file.Size);
    }

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,100}$")]
    private static partial Regex NxmValue();

    /// <summary>The file a version names, or with none, the mod's main file: one made for the user's game version, else the one Nexus marks primary, else the newest.</summary>
    private async Task<NexusFile> PickAsync(string gameKey, string packageId, string? version, IReadOnlyDictionary<string, string>? context, CancellationToken cancellationToken)
    {
        var files = await FilesAsync(DomainOf(gameKey), ModIdOf(packageId), cancellationToken);
        if (FileIdOf(version) is long wanted)
        {
            return files.FirstOrDefault(f => f.FileId == wanted)
                   ?? throw new RpcErrorException(RpcErrorCodes.ApplicationError, "That file is no longer available on Nexus Mods (it may have been archived or removed).", "MIT-SOURCE-NOT-FOUND");
        }

        var own = FilesFor(packageId, files, GameVersionIn(gameKey, context));
        return own.FirstOrDefault()
               ?? throw new RpcErrorException(RpcErrorCodes.ApplicationError, "This mod has no files to download on Nexus Mods.", "MIT-SOURCE-NOT-FOUND");
    }

    private static string DomainOf(string gameKey) =>
        Games.TryGetValue(gameKey, out var domain) ? domain
            : throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"Nexus Mods isn't set up for '{gameKey}'.", "MIT-SOURCE-UNSUPPORTED");

    /// <summary>
    /// The package id ModIt names the mod by: its name as a readable slug, then its Nexus mod id ("Immersive-Armors-3479"),
    /// so modlists show what the mod is. Only the trailing id is used to reach Nexus.
    /// </summary>
    public static string PackageIdFor(string name, int modId)
    {
        var slug = SlugOf(name);
        var id = modId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return slug.Length == 0 ? id : $"{slug}-{id}";
    }

    /// <summary>A name as letters, digits and single dashes, at most 60 characters (empty when it has none).</summary>
    private static string SlugOf(string name)
    {
        var slug = SlugRun().Replace(new string(name.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()), "-").Trim('-');
        return slug.Length > 60 ? slug[..60].TrimEnd('-') : slug;
    }

    [GeneratedRegex("-{2,}")]
    private static partial Regex SlugRun();

    /// <summary>The Nexus mod id at the end of a package id ("Immersive-Armors-3479"), or a plain mod id.</summary>
    public static int ModIdOf(string packageId)
    {
        var match = ModIdPattern().Match(packageId);
        return match.Success && int.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0
            ? id
            : throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"'{(packageId.Length > 20 ? packageId[..20] : packageId)}' isn't a Nexus Mods mod.", "MIT-SOURCE-NOT-FOUND");
    }

    [GeneratedRegex(@"^(?:[A-Za-z0-9]+(?:-[A-Za-z0-9]+)*-)?(\d{1,9})$")]
    private static partial Regex ModIdPattern();

    // ------------------------------------------------------------------ nxm:// links (the site's Mod Manager Download button)

    /// <summary>
    /// Reads nxm://&lt;game&gt;/mods/&lt;mod id&gt;/files/&lt;file id&gt;?key=…&amp;expires=…: the game, mod and file, and
    /// the one-time key and expiry Nexus gives a free account for that one download. The mod's name and the file are
    /// looked up so the user can see what they're installing before anything is downloaded.
    /// </summary>
    public override async Task<SourceLinkDto> OpenLinkAsync(SourceOpenLinkParams request, CancellationToken cancellationToken)
    {
        var link = ParseNxm(request.Url)
                   ?? throw new RpcErrorException(RpcErrorCodes.InvalidParams, "That isn't a Nexus Mods download link ModIt can open.", "MIT-SOURCE-BAD-LINK");
        var gameKey = Games.FirstOrDefault(g => g.Value == link.Domain).Key
                      ?? throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"ModIt doesn't support that game on Nexus Mods yet ({link.Domain}).", "MIT-SOURCE-UNSUPPORTED");
        if (link.Expires is long expires && DateTimeOffset.FromUnixTimeSeconds(expires) < DateTimeOffset.UtcNow)
        {
            throw new RpcErrorException(RpcErrorCodes.ApplicationError, "That Nexus Mods download link has expired. Click Mod Manager Download on the site again.", "MIT-SOURCE-BAD-LINK");
        }

        var mod = await GetV1Async($"games/{link.Domain}/mods/{link.ModId}.json", "look up the mod", cancellationToken);
        var name = Text(mod["name"]) ?? $"Mod {link.ModId}";
        var files = await FilesAsync(link.Domain, link.ModId, cancellationToken);
        var file = files.FirstOrDefault(f => f.FileId == link.FileId)
                   ?? throw new RpcErrorException(RpcErrorCodes.ApplicationError, "That file is no longer available on Nexus Mods (it may have been archived or removed).", "MIT-SOURCE-NOT-FOUND");

        var context = new Dictionary<string, string>(StringComparer.Ordinal);
        if (link.Key is not null && link.Expires is long until)
        {
            context["nxmKey"] = link.Key;
            context["nxmExpires"] = until.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        // An optional, update or miscellaneous file goes next to the mod's main file, not in its place.
        return new SourceLinkDto(gameKey, IsExtra(file) ? ExtraIdFor(file, link.ModId) : PackageIdFor(name, link.ModId), file.Token, name) { Label = file.Label, Context = context };
    }

    public sealed record NxmLink(string Domain, int ModId, long FileId, string? Key, long? Expires);

    /// <summary>The parts of an nxm:// link, or null when it isn't one (any other shape, or a key or expiry that isn't plain).</summary>
    public static NxmLink? ParseNxm(string url)
    {
        if (url.Length > 1024 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.Scheme.Equals("nxm", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var path = NxmPath().Match(uri.AbsolutePath);
        var domain = uri.Host.ToLowerInvariant();
        if (!path.Success || !NxmDomain().IsMatch(domain) ||
            !int.TryParse(path.Groups[1].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var modId) || modId <= 0 ||
            !long.TryParse(path.Groups[2].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var fileId) || fileId <= 0)
        {
            return null;
        }

        string? key = null;
        long? expires = null;
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            var value = parts.Length == 2 ? Uri.UnescapeDataString(parts[1]) : "";
            switch (parts[0])
            {
                case "key" when NxmValue().IsMatch(value):
                    key = value;
                    break;
                case "key":
                    return null;
                case "expires" when long.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var at):
                    expires = at;
                    break;
                case "expires":
                    return null;
            }
        }

        return new NxmLink(domain, modId, fileId, key, expires);
    }

    [GeneratedRegex(@"^/mods/(\d{1,9})/files/(\d{1,12})/?$")]
    private static partial Regex NxmPath();

    [GeneratedRegex(@"^[a-z0-9]{1,40}$")]
    private static partial Regex NxmDomain();

    /// <summary>
    /// A GET to the v1 API with the user's key (the host adds it in the "apikey" header; this plugin never sees it).
    /// Answers are cached briefly so one install asks once. Rate limits are reported with which limit and when it resets.
    /// </summary>
    private async Task<JsonNode> GetV1Async(string path, string doing, CancellationToken cancellationToken, bool premiumOnly = false)
    {
        var url = V1 + path;
        lock (_cache)
        {
            if (!premiumOnly && _cache.TryGetValue(url, out var cached) && DateTimeOffset.UtcNow - cached.At < CacheAge)
            {
                return JsonNode.Parse(cached.Body)!;
            }
        }

        var result = await Host.SendAsync(new NetFetchParams(url, null, 4 * 1024 * 1024)
        {
            Headers = new Dictionary<string, string> { ["Accept"] = "application/json" },
            Auth = "apikey",
        }, cancellationToken);
        LastLimits = result.Headers;

        switch (result.Status)
        {
            case 401:
                throw new RpcErrorException(RpcErrorCodes.ApplicationError,
                    "Nexus Mods didn't accept your API key. Check it on the Plugins page (Nexus Mods → Personal API key).", "MIT-SOURCE-AUTH");
            case 403 when premiumOnly:
                throw new RpcErrorException(RpcErrorCodes.ApplicationError,
                    "Nexus Mods only lets Premium members download straight from an app. On the mod's Files tab on nexusmods.com, click Mod Manager Download instead (first let ModIt open nxm:// links on the Plugins page), or download the file and use Install from file….",
                    "MIT-SOURCE-PREMIUM-ONLY");
            case 403:
                throw new RpcErrorException(RpcErrorCodes.ApplicationError, $"Nexus Mods refused to {doing} (the mod may be hidden or under moderation).", "MIT-SOURCE-AUTH");
            case 404:
                throw new RpcErrorException(RpcErrorCodes.ApplicationError, "Nexus Mods couldn't find that mod or file (it may have been removed).", "MIT-SOURCE-NOT-FOUND");
            case 410:
                throw new RpcErrorException(RpcErrorCodes.ApplicationError, "That Nexus Mods download link has expired. Click Mod Manager Download on the site again.", "MIT-SOURCE-BAD-LINK");
            case 429:
                throw new RpcErrorException(RpcErrorCodes.ApplicationError, RateLimitMessage(result.Headers), "MIT-SOURCE-RATE-LIMITED");
        }

        if (result.Status is < 200 or > 299 || result.Text is null)
        {
            throw new RpcErrorException(RpcErrorCodes.ApplicationError, $"Nexus Mods answered {result.Status} when asked to {doing}.", "MIT-NET-ERROR");
        }

        JsonNode answer;
        try
        {
            answer = JsonNode.Parse(result.Text) ?? throw new JsonException();
        }
        catch (JsonException)
        {
            throw new RpcErrorException(RpcErrorCodes.ApplicationError, "Nexus Mods sent an answer ModIt couldn't read.", "MIT-NET-ERROR");
        }

        if (!premiumOnly) // download links expire, so they're never reused
        {
            lock (_cache)
            {
                if (_cache.Count > 200)
                {
                    _cache.Clear();
                }

                _cache[url] = (DateTimeOffset.UtcNow, result.Text);
            }
        }

        return answer;
    }

    public const string V1 = "https://api.nexusmods.com/v1/";

    /// <summary>The rate-limit headers of the last v1 answer (X-RL-Hourly-Remaining and so on), for diagnostics.</summary>
    public IReadOnlyDictionary<string, string>? LastLimits { get; private set; }

    /// <summary>
    /// Which of Nexus' limits was reached and when it resets: 2,500 requests a day, then 100 an hour (both per user),
    /// or more than 30 requests a second.
    /// </summary>
    public static string RateLimitMessage(IReadOnlyDictionary<string, string>? headers)
    {
        string? Get(string name) => headers?.FirstOrDefault(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value;
        static string When(string? reset) =>
            DateTimeOffset.TryParse(reset, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at)
                ? $" It resets at {at.ToLocalTime():HH:mm} ({at.ToLocalTime():d MMM})."
                : "";

        if (Get("X-RL-Hourly-Remaining") == "0" && Get("X-RL-Daily-Remaining") == "0")
        {
            return "You've used your Nexus Mods requests for today and this hour (2,500 a day, then 100 an hour)." + When(Get("X-RL-Hourly-Reset"));
        }

        if (Get("X-RL-Daily-Remaining") == "0")
        {
            return "You've used your 2,500 Nexus Mods requests for today." + When(Get("X-RL-Daily-Reset"));
        }

        if (Get("X-RL-Hourly-Remaining") == "0")
        {
            return "You've used your Nexus Mods requests for this hour." + When(Get("X-RL-Hourly-Reset"));
        }

        return "Nexus Mods is limiting requests right now; try again in a minute.";
    }

    /// <summary>A plain file name from Nexus (no folders), at most 150 characters.</summary>
    private static string? FileName(JsonNode? node)
    {
        if (node is not JsonValue v || !v.TryGetValue<string>(out var name))
        {
            return null;
        }

        name = Path.GetFileName(name.Replace('\\', '/').Split('/')[^1]);
        return name.Length is > 0 and <= 150 && !name.Any(char.IsControl) ? name : null;
    }

    /// <summary>Text from Nexus with HTML entities and line-break tags turned into plain text.</summary>
    private static string? Text(JsonNode? node)
    {
        if (node is not JsonValue value || !value.TryGetValue<string>(out var raw) || raw.Length == 0)
        {
            return null;
        }

        var text = WebUtility.HtmlDecode(BreakTag().Replace(raw, " "));
        text = WhitespaceRun().Replace(new string(text.Where(c => !char.IsControl(c)).ToArray()), " ").Trim();
        return text.Length == 0 ? null : text.Length > 500 ? text[..500] : text;
    }

    /// <summary>
    /// A mod's pictures: its main picture, then those its description shows from Nexus Mods' own image servers ([img] and
    /// &lt;img&gt;; the API has no gallery). Pictures from other sites are left out: ModIt only fetches from Nexus Mods.
    /// </summary>
    public static IReadOnlyList<string> PicturesOf(JsonNode node)
    {
        var pictures = new List<string>();
        if (Https(node["pictureUrl"]) is { } main)
        {
            pictures.Add(main);
        }

        if (node["description"] is JsonValue d && d.TryGetValue<string>(out var description) && description.Length <= 200_000)
        {
            foreach (Match m in DescriptionImage().Matches(description))
            {
                var url = System.Net.WebUtility.HtmlDecode(m.Groups["url"].Value).Trim();
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
                    && (uri.Host.EndsWith(".nexusmods.com", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith(".nexus-cdn.com", StringComparison.OrdinalIgnoreCase))
                    && !pictures.Contains(uri.AbsoluteUri, StringComparer.OrdinalIgnoreCase))
                {
                    pictures.Add(uri.AbsoluteUri);
                }
            }
        }

        return pictures.Take(20).ToList();
    }

    [GeneratedRegex(@"\[img(?:=[^\]]*)?\]\s*(?<url>https://[^\s\[\]""<>]+?)\s*\[/img\]|<img[^>]+src\s*=\s*[""'](?<url>https://[^""'<>\s]+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex DescriptionImage();

    private static string? Https(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var url) && url.StartsWith("https://", StringComparison.Ordinal) && Uri.TryCreate(url, UriKind.Absolute, out _) ? url : null;

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex BreakTag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRun();
}
