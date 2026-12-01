using System.Collections.Concurrent;
using System.Net;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using ModIt.Core;
using ModIt.Platform.Windows;
using ModIt.Plugins.Host;

namespace ModIt.Plugins.Tests;

/// <summary>
/// Nexus Mods, browse only, through the real sandboxed plugin against a fake GraphQL endpoint with the real API's shapes:
/// every request identifies ModIt, adult content is never asked for or shown, categories and sorts are passed as Nexus
/// expects, mods link to their pages, and nothing can be installed or downloaded.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class NexusBrowseTests : IAsyncDisposable
{
    private const string Source = "modit.source.nexus";
    private const string Skyrim = "modit.game.skyrimse:skyrimse";
    private const string Morrowind = "modit.game.morrowind:morrowind";
    private readonly FakeNexus _web = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "nexus-" + Guid.NewGuid().ToString("N")[..10]);
    private PluginManager? _manager;

    private (ModItApp Core, PluginModSources Sources) Start()
    {
        var home = Path.Combine(_root, "home");
        _manager = new PluginManager(new PluginHostOptions
        {
            PluginsRoot = Path.Combine(home, "plugins"),
            DataRoot = Path.Combine(home, "plugin-data"),
            LogsRoot = Path.Combine(home, "logs"),
            BundledDirectories = [Path.Combine(AppContext.BaseDirectory, "plugins")],
            Sandbox = new AppContainerSandbox(),
            HttpHandler = _web,
        });
        _manager.InstallBundledAndDiscover();
        var sources = new PluginModSources(_manager);
        sources.RefreshAsync().GetAwaiter().GetResult();
        var core = ModItApp.Open(home, PlatformFactory.CreateForCurrentOs(), services: new ModItServices { Sources = sources });
        return (core, sources);
    }

    [Fact]
    public void Search_IsAnIdentifiedGraphQLQuery_ForThisGame_WithoutAdultContent_AndModsLinkToTheirPages()
    {
        var (_, sources) = Start();
        var info = Assert.Single(sources.SourcesFor(Skyrim), s => s.PluginId == Source);
        Assert.True(info.BrowseOnly);
        Assert.Equal("Nexus Mods", info.DisplayName);
        Assert.Equal(["endorsements", "downloads", "unique-downloads", "updated", "newest", "relevance", "name", "last-comment"],
            info.BrowseOptions["mod"].Sorts.Select(s => s.Id));
        Assert.Single(sources.SourcesFor(Morrowind), s => s.PluginId == Source);

        var page = sources.SearchPage(Source, Skyrim, "  armor  ", 100, CancellationToken.None,
            new Dictionary<string, string> { ["sort"] = "downloads", ["category"] = "Armour" });

        var request = Assert.Single(_web.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal("https://api.nexusmods.com/v2/graphql", request.Url);
        Assert.Equal("ModIt", request.Headers["Application-Name"]);
        Assert.Equal(ModItApp.AppVersion, request.Headers["Application-Version"]);
        Assert.False(request.Headers.ContainsKey("Authorization")); // no sign-in, no API key
        Assert.StartsWith("ModIt/", request.Headers["User-Agent"], StringComparison.Ordinal);

        var variables = JsonNode.Parse(request.Body)!["variables"]!;
        Assert.Equal("skyrimspecialedition", (string?)variables["filter"]!["gameDomainName"]![0]!["value"]);
        Assert.False((bool)variables["filter"]!["adultContent"]![0]!["value"]!);
        Assert.Equal("armor", (string?)variables["filter"]!["nameStemmed"]![0]!["value"]);
        Assert.Equal("Armour", (string?)variables["postFilter"]!["categoryName"]![0]!["value"]);
        Assert.Equal("DESC", (string?)variables["sort"]![0]!["downloads"]!["direction"]);
        Assert.Equal(80, (int)variables["count"]!); // the most Nexus returns at once

        Assert.Equal(["Immersive Armors", "Wind Ruler Armor SE"], page.Packages.Select(p => p.Name)); // the adult mod is dropped
        var first = page.Packages[0];
        Assert.Equal("3479", first.PackageId);
        Assert.Equal("https://www.nexusmods.com/skyrimspecialedition/mods/3479", first.WebsiteUrl);
        Assert.Equal("hothtrooper44", first.Owner);
        Assert.Equal("Adds 55 new armor sets & that's it.", first.Summary); // HTML entities and <br> turned into text
        Assert.Equal(98_765, first.Endorsements);
        Assert.Equal(4_500_000, first.Downloads);
        Assert.Equal(new DateTimeOffset(2024, 5, 1, 12, 0, 0, TimeSpan.Zero), first.Updated);
        Assert.Equal(["Armour"], first.Categories);
        Assert.Equal("https://staticdelivery.nexusmods.com/mods/1704/images/thumbnails/3479-1.jpg", first.IconUrl);
        Assert.Equal("Wind Ruler", page.Packages[1].Owner); // no author name: the uploader's
        Assert.Equal(["Armour", "Gameplay", "Weapons"], page.Categories.Select(c => c.Id)); // largest first
        Assert.Equal(4326, page.Total);

        // The same search again within a few minutes comes from the plugin's cache.
        sources.SearchPage(Source, Skyrim, "armor", 100, CancellationToken.None, new Dictionary<string, string> { ["sort"] = "downloads", ["category"] = "Armour" });
        Assert.Single(_web.Requests);
    }

    [Fact]
    public void Morrowind_UsesItsDomain_AndBestMatchWithoutSearchTextFallsBackToMostEndorsed()
    {
        var (_, sources) = Start();
        sources.SearchPage(Source, Morrowind, "", 30, CancellationToken.None, new Dictionary<string, string> { ["sort"] = "relevance", ["category"] = "Bad\u0001Name" });

        var variables = JsonNode.Parse(Assert.Single(_web.Requests).Body)!["variables"]!;
        Assert.Equal("morrowind", (string?)variables["filter"]!["gameDomainName"]![0]!["value"]);
        Assert.Null(variables["filter"]!["nameStemmed"]);
        Assert.False(variables.AsObject().ContainsKey("postFilter")); // a bad category is ignored, and no category is left out (Nexus refuses null)
        Assert.Equal("DESC", (string?)variables["sort"]![0]!["endorsements"]!["direction"]);
        Assert.Equal(30, (int)variables["count"]!);
    }

    [Fact]
    public void NothingCanBeInstalledOrDownloadedFromNexus()
    {
        var (_, sources) = Start();
        var release = new PackageRelease("3479", "1.0", [], null);
        Assert.Contains("browse-only", Assert.Throws<ModItException>(() => sources.Resolve(Source, Skyrim, "3479", null, CancellationToken.None)).Message, StringComparison.Ordinal);
        Assert.Throws<ModItException>(() => sources.Versions(Source, Skyrim, "3479", CancellationToken.None));
        Assert.Throws<ModItException>(() => sources.Download(Source, Skyrim, release, _root, null, CancellationToken.None));
        Assert.Empty(_web.Requests); // refused before the plugin or the network is asked
    }

    [Fact]
    public void NexusErrors_AndRateLimits_AreShownPlainly()
    {
        var (_, sources) = Start();
        _web.Answer = (HttpStatusCode.OK, """{"errors":[{"message":"Field 'nope' doesn't exist"}]}""");
        var error = Assert.Throws<ModItException>(() => sources.SearchPage(Source, Skyrim, "x", 10, CancellationToken.None));
        Assert.Contains("Field 'nope' doesn't exist", error.Message, StringComparison.Ordinal);

        _web.Answer = (HttpStatusCode.TooManyRequests, "{}");
        var limited = Assert.Throws<ModItException>(() => sources.SearchPage(Source, Skyrim, "y", 10, CancellationToken.None));
        Assert.Contains("limiting requests", limited.Message, StringComparison.Ordinal);
    }

    public async ValueTask DisposeAsync()
    {
        if (_manager is not null)
        {
            await _manager.DisposeAsync();
        }

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Nexus' GraphQL endpoint with the real response shape (as returned for a Skyrim armour search).</summary>
    private sealed class FakeNexus : HttpMessageHandler
    {
        public sealed record Request(string Method, string Url, Dictionary<string, string> Headers, string Body);

        public ConcurrentQueue<Request> Requests { get; } = new();

        public (HttpStatusCode Status, string Body)? Answer { get; set; }

        private const string Mods = """
            {"data":{"mods":{"totalCount":4326,
              "facetsData":{"categoryName":{"Gameplay":2193,"Armour":4326,"Weapons":409}},
              "nodes":[
                {"modId":3479,"name":"Immersive Armors","summary":"Adds 55 new armor sets &amp; that&#39;s<br />it.","author":"hothtrooper44","uploader":{"name":"hothtrooper44"},
                 "category":"Armour","version":"8.1","endorsements":98765,"downloads":4500000,"updatedAt":"2024-05-01T12:00:00Z","adultContent":false,
                 "thumbnailUrl":"https://staticdelivery.nexusmods.com/mods/1704/images/thumbnails/3479-1.jpg","pictureUrl":"https://staticdelivery.nexusmods.com/mods/1704/images/3479-1.jpg",
                 "game":{"domainName":"skyrimspecialedition"}},
                {"modId":999,"name":"Not For Work","summary":"x","author":"a","uploader":{"name":"a"},"category":"Armour","version":"1","endorsements":1,"downloads":1,
                 "updatedAt":"2024-01-01T00:00:00Z","adultContent":true,"thumbnailUrl":null,"pictureUrl":null,"game":{"domainName":"skyrimspecialedition"}},
                {"modId":5000,"name":"Wind Ruler Armor SE","summary":"","author":null,"uploader":{"name":"Wind Ruler"},"category":"Armour","version":"1.0",
                 "endorsements":20,"downloads":3000,"updatedAt":"2023-02-03T04:05:06Z","adultContent":false,"thumbnailUrl":"http://insecure.example/x.jpg","pictureUrl":null,
                 "game":{"domainName":"skyrimspecialedition"}}
              ]}}}
            """;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, values) in request.Headers)
            {
                headers[name] = string.Join(" ", values);
            }

            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Enqueue(new Request(request.Method.Method, request.RequestUri!.ToString(), headers, body));
            var (status, text) = Answer ?? (HttpStatusCode.OK, Mods);
            return new HttpResponseMessage(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
        }
    }
}
