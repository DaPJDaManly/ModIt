using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModIt.Plugins.Protocol;
using ModIt.Plugins.Sdk;

namespace ModIt.Source.Nexus;

/// <summary>
/// Nexus Mods, browse only, through its public GraphQL API (no sign-in, no downloads; Nexus says its GraphQL endpoint
/// can be used for metadata without registering an application). Each mod links to its page on nexusmods.com. The host
/// identifies every request with Application-Name and Application-Version, as Nexus' API policy asks. Results are
/// fetched only for the page the user looks at and cached briefly here; nothing is collected in bulk.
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
          mods(filter: $filter, postFilter: $postFilter, sort: $sort, count: $count, offset: $offset, facets: { categoryName: [] }) {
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
            BrowseOnly = true,
            BrowseOptions = new Dictionary<string, BrowseOptionsDto> { ["mod"] = new(Sorts, []) },
        });

    public override async Task<SourceSearchResult> SearchAsync(SourceSearchParams request, CancellationToken cancellationToken)
    {
        if (!Games.TryGetValue(request.GameKey, out var domain))
        {
            throw new RpcErrorException(RpcErrorCodes.InvalidParams, $"Nexus Mods browsing isn't set up for '{request.GameKey}'.", "MIT-SOURCE-UNSUPPORTED");
        }

        var variables = Variables(domain, request.Query, request.Context, Math.Clamp(request.Limit, 1, PageSize));
        var body = JsonSerializer.Serialize(new JsonObject { ["query"] = Query, ["variables"] = variables });
        var mods = (await PostAsync(body, cancellationToken))["data"]?["mods"]
                   ?? throw new RpcErrorException(RpcErrorCodes.ApplicationError, "Nexus Mods sent an answer ModIt couldn't read.", "MIT-NET-ERROR");

        var packages = new List<SourcePackageDto>();
        foreach (var node in mods["nodes"]?.AsArray() ?? [])
        {
            if (node is null || node["adultContent"]?.GetValue<bool>() == true || node["modId"]?.GetValue<int>() is not int modId)
            {
                continue; // adult content is filtered out by the request too; never show it
            }

            var name = Text(node["name"]) ?? $"Mod {modId}";
            packages.Add(new SourcePackageDto
            {
                PackageId = modId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Name = name,
                Owner = Text(node["author"]) ?? Text(node["uploader"]?["name"]) ?? "",
                Summary = Text(node["summary"]),
                LatestVersion = Text(node["version"]) ?? "",
                Downloads = node["downloads"]?.GetValue<long>() ?? 0,
                Endorsements = node["endorsements"]?.GetValue<long>(),
                Updated = DateTimeOffset.TryParse(node["updatedAt"]?.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var updated) ? updated : null,
                Categories = Text(node["category"]) is { } category ? [category] : [],
                WebsiteUrl = $"https://www.nexusmods.com/{domain}/mods/{modId}",
                IconUrl = Https(node["thumbnailUrl"]),
                Images = Https(node["pictureUrl"]) is { } picture ? [picture] : [],
            });
        }

        // Categories with their counts for the whole game (or search), largest first; the chosen one stays listed.
        var categories = (mods["facetsData"]?["categoryName"] as JsonObject ?? [])
            .Select(c => (Name: c.Key, Count: c.Value?.GetValue<long>() ?? 0))
            .Where(c => c.Name.Length is > 0 and <= 80)
            .OrderByDescending(c => c.Count).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c => new BrowseChoiceDto(c.Name, c.Name.Length > 60 ? c.Name[..60] : c.Name))
            .ToList();

        return new SourceSearchResult(packages) { Categories = categories, Total = mods["totalCount"]?.GetValue<long>() };
    }

    /// <summary>The GraphQL variables: always this game and no adult content; search text, sort and category as chosen.</summary>
    public static JsonObject Variables(string domain, string query, IReadOnlyDictionary<string, string>? context, int count)
    {
        var filter = new JsonObject
        {
            ["gameDomainName"] = new JsonArray(Op(domain, "EQUALS")),
            ["adultContent"] = new JsonArray(new JsonObject { ["value"] = false, ["op"] = "EQUALS" }),
        };
        var text = Clean(query);
        if (text.Length > 0)
        {
            filter["nameStemmed"] = new JsonArray(Op(text, "MATCHES"));
        }

        // The category narrows the results after the category counts are made, so every category stays listed.
        JsonObject? postFilter = null;
        if (context?.GetValueOrDefault("category") is { Length: > 0 and <= 80 } category && !category.Any(char.IsControl))
        {
            postFilter = new JsonObject { ["categoryName"] = new JsonArray(Op(category, "EQUALS")) };
        }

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

        // Left out when there's no category: Nexus refuses an explicit null postFilter ("A name [] was not found").
        if (postFilter is not null)
        {
            variables["postFilter"] = postFilter;
        }

        return variables;
    }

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
            throw new RpcErrorException(RpcErrorCodes.ApplicationError, "Nexus Mods is limiting requests right now; try again in a minute.", "MIT-SOURCE-RATE-LIMITED");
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

    public override Task<SourceReleaseDto> ResolveAsync(SourceResolveParams request, CancellationToken cancellationToken) => throw BrowseOnly();

    public override Task<DownloadTicket> DownloadAsync(SourceDownloadParams request, CancellationToken cancellationToken) => throw BrowseOnly();

    private static RpcErrorException BrowseOnly() =>
        new(RpcErrorCodes.ApplicationError, "ModIt only browses Nexus Mods for now: open the mod's page to download it from Nexus Mods.", "MIT-SOURCE-BROWSE-ONLY");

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

    private static string? Https(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var url) && url.StartsWith("https://", StringComparison.Ordinal) && Uri.TryCreate(url, UriKind.Absolute, out _) ? url : null;

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex BreakTag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRun();
}
