using System.Collections.Concurrent;
using System.Net;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using ModIt.Core;
using ModIt.Platform;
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

    private readonly InMemorySecretStore _secrets = new();

    private (ModItApp Core, PluginModSources Sources) Start(string? apiKey = null)
    {
        if (apiKey is not null)
        {
            _secrets.Set($"plugins/{Source}/apikey", apiKey);
        }

        var home = Path.Combine(_root, "home");
        _manager = new PluginManager(new PluginHostOptions
        {
            PluginsRoot = Path.Combine(home, "plugins"),
            DataRoot = Path.Combine(home, "plugin-data"),
            LogsRoot = Path.Combine(home, "logs"),
            BundledDirectories = [Path.Combine(AppContext.BaseDirectory, "plugins")],
            Sandbox = new AppContainerSandbox(),
            HttpHandler = _web,
            Secrets = _secrets,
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
        Assert.Equal("Armour", (string?)variables["postFilter"]!["filter"]![0]!["categoryName"]![0]!["value"]);
        Assert.Equal("DESC", (string?)variables["sort"]![0]!["downloads"]!["direction"]);
        Assert.Equal(80, (int)variables["count"]!); // the most Nexus returns at once

        Assert.Equal(["Immersive Armors", "Wind Ruler Armor SE"], page.Packages.Select(p => p.Name)); // the adult mod is dropped
        var first = page.Packages[0];
        Assert.Equal("Immersive-Armors-3479", first.PackageId); // readable in modlists; the trailing id reaches Nexus
        Assert.Equal("https://www.nexusmods.com/skyrimspecialedition/mods/3479", first.WebsiteUrl);
        Assert.Equal("hothtrooper44", first.Owner);
        Assert.Equal("Adds 55 new armor sets & that's it.", first.Summary); // HTML entities and <br> turned into text
        Assert.Equal(98_765, first.Endorsements);
        Assert.Equal(4_500_000, first.Downloads);
        Assert.Equal(new DateTimeOffset(2024, 5, 1, 12, 0, 0, TimeSpan.Zero), first.Updated);
        Assert.Equal(["Armour"], first.Categories);
        Assert.Equal("https://staticdelivery.nexusmods.com/mods/1704/images/thumbnails/3479-1.jpg", first.IconUrl);
        Assert.Equal("Wind Ruler", page.Packages[1].Owner); // no author name: the uploader's
        Assert.Equal(["Armour", "Gameplay", "Weapons"], page.Categories.Select(c => c.Id)); // alphabetical, not by size
        Assert.Equal(4326, page.Total);

        // The same search again within a few minutes comes from the plugin's cache.
        sources.SearchPage(Source, Skyrim, "armor", 100, CancellationToken.None, new Dictionary<string, string> { ["sort"] = "downloads", ["category"] = "Armour" });
        Assert.Single(_web.Requests);

        // Refresh asks Nexus Mods again; the refresh flag itself isn't a search setting sent to the site.
        sources.SearchPage(Source, Skyrim, "armor", 100, CancellationToken.None,
            ModSourcesExtensions.Fresh(new Dictionary<string, string> { ["sort"] = "downloads", ["category"] = "Armour" }));
        Assert.Equal(2, _web.Requests.Count);
        Assert.DoesNotContain(ModSourcesExtensions.FreshKey, _web.Requests.Last().Body, StringComparison.Ordinal);
        Assert.Equal(request.Body, _web.Requests.Last().Body);
    }

    /// <summary>
    /// Of several main files, the one made for the user's game version is installed, not the one Nexus marks primary; an old
    /// version is taken when the main file is for another version. Without a known game version, Nexus' order stays.
    /// </summary>
    [Theory]
    [InlineData("1.6.1170", "4.6+f2")]
    [InlineData("1.5.97", "3.9+f1")]
    [InlineData("1.7.104", "4.8+f4")]
    [InlineData("1.6.1179", "4.6+f3")]
    [InlineData("1.6.640", "4.3+f5")]
    [InlineData(null, "4.8+f4")]
    public void TheFileForTheGameVersion_IsChosen(string? game, string expected)
    {
        var (_, sources) = Start("my-secret-key");
        static string F(int id, string category, string name, string version, string about, bool primary = false) =>
            $$"""{"file_id":{{id}},"name":"{{name}}","version":"{{version}}","category_name":"{{category}}","is_primary":{{(primary ? "true" : "false")}},"size_in_bytes":5,"file_name":"f{{id}}.7z","uploaded_timestamp":{{1600000000 + id}},"description":"{{about}}"}""";
        _web.V1Answer = (HttpStatusCode.OK, $$"""{"files":[{{string.Join(",",
            F(1, "MAIN", "Util SE", "3.9", "Version 3.9 for SKSE64 2.0.20 &amp; Skyrim 1.5.97"),
            F(2, "MAIN", "Util AE SE", "4.6", "Version 4.6 for SKSE 2.2.6, Skyrim 1.6.1170, &amp; Address Library AE<br />"),
            F(3, "MAIN", "Util GOG", "4.6", "Skyrim 1.6.1179(GOG)"),
            F(4, "MAIN", "Util AE SE", "4.8", "Version 4.8 for SKSE 2.3.1, Skyrim 1.7.104.<br />Get the 1.6.640 one here: https://example.test/", primary: true),
            F(5, "OLD_VERSION", "Util AE", "4.3", "From 1.6.317 to 1.6.640"),
            F(6, "OLD_VERSION", "Util", "4.0", "Not for 1.6.640"))}}]}""", null);
        var context = game is null ? null : new Dictionary<string, string> { [ModSourcesExtensions.GameFileVersionKey] = game };
        Assert.Equal(expected, sources.Resolve(Source, Skyrim, "13048", null, CancellationToken.None, context).Version);
        var versions = sources.Versions(Source, Skyrim, "13048", CancellationToken.None, context);
        Assert.Equal(expected, versions[0].Version);
        Assert.Equal(game is not null, versions[0].Label!.EndsWith(" · for your game version", StringComparison.Ordinal));
    }

    /// <summary>A mod whose file is only for 1.5.97 lists the mod with the build for other versions, which goes over it.</summary>
    [Fact]
    public void ABuildInAnotherMod_IsRequired_OverTheMod()
    {
        var (_, sources) = Start();
        _web.Answer = (HttpStatusCode.OK, """
            {"data":{"legacyModsByDomain":{"nodes":[{"modId":78146,"name":"Behavior Data Injector","category":"x","version":"v0.13","adultContent":false,"game":{"id":1704,"domainName":"skyrimspecialedition"},
             "modRequirements":{"nexusRequirements":{"nodes":[{"modId":"32444","modName":"Address Library","notes":"","url":"","gameId":"1704","externalRequirement":false}]}}}]}}}
            """);
        var needs = Assert.Single(sources.Packages(Source, Skyrim, ["Behavior-Data-Injector-78146"], CancellationToken.None)).Requirements!;
        Assert.Equal([("Behavior-Data-Injector-Universal-Support-78159", true), ("Address-Library-32444", false)], needs.Select(n => (n.PackageId!, n.Over)));
    }

    /// <summary>Every filter reaches Nexus the way its API wants it, and adult mods only come when the user allows them.</summary>
    [Fact]
    public void Filters_BecomeNexusFilters_AndAdultModsNeedTheSetting()
    {
        var (_, sources) = Start();
        var filters = sources.SourcesFor(Skyrim).Single(s => s.PluginId == Source).BrowseOptions["mod"].Filters;
        Assert.Equal(["category", "tag", "language", "description", "author", "uploader", "size", "downloads", "endorsements", "updated", "vortex", "adult-only"], filters.Select(f => f.Id));
        Assert.True(filters.Single(f => f.Id == "adult-only").Adult);

        JsonNode Ask(Dictionary<string, string> context, out SourceSearchPage page)
        {
            page = sources.SearchPage(Source, Skyrim, "", 20, CancellationToken.None, context);
            return JsonNode.Parse(_web.Requests.Last().Body)!["variables"]!;
        }

        var sent = Ask(new Dictionary<string, string>
        {
            ["filter.category"] = "Armour\nWeapons", ["filter.tag"] = "Lore-Friendly", ["filter.tag.not"] = "Translation", ["filter.language"] = "English",
            ["filter.author"] = "meh*", ["filter.size.min"] = "2", ["filter.size.max"] = "10", ["filter.downloads.min"] = "1000", ["filter.endorsements.max"] = "50",
            ["filter.updated"] = "1", ["filter.adult-only"] = "1", // not without the setting
        }, out var page);
        Assert.False((bool)sent["filter"]!["adultContent"]![0]!["value"]!);
        Assert.Equal("""{"value":"meh","op":"WILDCARD"}""", sent["filter"]!["author"]![0]!.ToJsonString());
        Assert.True((bool)sent["filter"]!["hasUpdated"]![0]!["value"]!);
        Assert.Equal("""[{"fileSize":[{"value":2048,"op":"GTE"},{"value":10240,"op":"LTE"}],"downloads":[{"value":1000,"op":"GTE"}],"endorsements":[{"value":50,"op":"LTE"}],"op":"AND"}]""", sent["filter"]!["filter"]!.ToJsonString());
        Assert.Equal("""[{"op":"OR","categoryName":[{"value":"Armour","op":"EQUALS"},{"value":"Weapons","op":"EQUALS"}]},{"op":"OR","languageName":[{"value":"English","op":"EQUALS"}]},{"op":"AND","tag":[{"value":"Lore-Friendly","op":"EQUALS"},{"value":"Translation","op":"NOT_EQUALS"}]}]""",
            sent["postFilter"]!["filter"]!.ToJsonString());
        Assert.Equal(["Armour", "Gameplay", "Weapons"], page.FilterChoices["category"].Select(c => c.Id));
        Assert.DoesNotContain(page.Packages, p => p.Nsfw);

        sent = Ask(new Dictionary<string, string> { [ModSourcesExtensions.AdultKey] = "1" }, out page);
        Assert.Null(sent["filter"]!["adultContent"]);
        Assert.Null(sent["postFilter"]);
        Assert.Contains(page.Packages, p => p is { Name: "Not For Work", Nsfw: true });
        sent = Ask(new Dictionary<string, string> { [ModSourcesExtensions.AdultKey] = "1", ["filter.adult-only"] = "1" }, out _);
        Assert.True((bool)sent["filter"]!["adultContent"]![0]!["value"]!);
    }

    [Fact]
    public void InstalledMods_AreLookedUpById_WithWhatTheirPagesSayTheyNeed_WithoutAKey()
    {
        var (_, sources) = Start();
        var found = sources.Packages(Source, Morrowind, ["Project-Cyrodiil-44922", "Adult-Thing-777"], CancellationToken.None);

        var request = Assert.Single(_web.Requests);
        Assert.Contains("legacyModsByDomain", request.Body, StringComparison.Ordinal);
        Assert.Contains("\"gameDomain\":\"morrowind\"", request.Body, StringComparison.Ordinal);
        Assert.False(request.Headers.ContainsKey("apikey"));

        Assert.Equal([false, true], found.Select(p => p.Nsfw)); // an installed adult mod is marked, so ModIt can hide its details
        var mod = found[0];
        Assert.Equal("Project-Cyrodiil-44922", mod.PackageId); // as asked, so ModIt can match it
        Assert.Equal("26.09a", mod.LatestVersion);
        Assert.NotNull(mod.IconUrl);

        // The main picture, then the description's pictures from Nexus Mods' servers (https only, no repeats, no other sites).
        Assert.Equal(
        [
            "https://staticdelivery.nexusmods.com/mods/100/images/44922/1.png",
            "https://staticdelivery.nexusmods.com/mods/100/images/44922/2.png",
            "https://staticdelivery.nexusmods.com/mods/100/images/44922/3.jpg",
        ], mod.Images);
        var needs = mod.Requirements!;
        Assert.Equal(["Tamriel_Data", "UI Expansion", "Other Game Mod", "OpenMW", "Sketchy"], needs.Select(r => r.Name));
        Assert.Equal("Tamriel-Data-44537", needs[0].PackageId);
        Assert.Equal("https://www.nexusmods.com/morrowind/mods/44537", needs[0].Url);
        Assert.Equal("MWSE only. Optional.", needs[1].Notes);
        Assert.Null(needs[2].PackageId); // another game's mod: by name only
        Assert.Null(needs[3].PackageId);
        Assert.Equal("https://openmw.org/downloads/", needs[3].Url);
        Assert.Null(needs[4].Url); // only https links are passed on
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
    public void WithoutAnApiKey_NothingCanBeInstalledOrDownloadedFromNexus()
    {
        var (_, sources) = Start();
        var info = Assert.Single(sources.SourcesFor(Skyrim), s => s.PluginId == Source);
        Assert.True(info.BrowseOnly);
        Assert.Equal("Personal API key", info.MissingSetting); // the page says which setting to save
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

    [Fact]
    public void WithAnApiKey_TheMainFileIsInstalled_TheKeyGoesOnlyToTheApi_InItsOwnHeader()
    {
        var (_, sources) = Start("my-secret-key");
        var info = Assert.Single(sources.SourcesFor(Skyrim), s => s.PluginId == Source);
        Assert.False(info.BrowseOnly);
        Assert.Null(info.MissingSetting);

        // Files, newest main file first; archived files left out; each version names its Nexus file.
        var versions = sources.Versions(Source, Skyrim, "3479", CancellationToken.None);
        Assert.Equal(["8.1+f300", "8.0+f200", "7.0+f100"], versions.Select(v => v.Version)); // optional and other extra files are listed with Files
        Assert.Equal("Immersive Armors 8.1 · Main file", versions[0].Label);
        Assert.Equal("Immersive Armors 7.0 · Old version", versions[2].Label);

        var release = sources.Resolve(Source, Skyrim, "3479", null, CancellationToken.None);
        Assert.Equal("8.1+f300", release.Version); // the file Nexus marks primary
        Assert.Equal(34, release.FileSize);

        var folder = Path.Combine(_root, "downloads");
        Directory.CreateDirectory(folder);
        var path = sources.Download(Source, Skyrim, release, folder, null, CancellationToken.None);
        Assert.Equal("Immersive Armors 8.1", File.ReadAllText(path)[..20]);
        Assert.Equal("Immersive_Armors-3479-8-1.7z", Path.GetFileName(path));

        var requests = _web.Requests.ToList();
        var files = Assert.Single(requests, r => r.Url.EndsWith("/files.json", StringComparison.Ordinal)); // asked once, then cached
        Assert.Equal("https://api.nexusmods.com/v1/games/skyrimspecialedition/mods/3479/files.json", files.Url);
        Assert.Equal("my-secret-key", files.Headers["apikey"]);
        Assert.False(files.Headers.ContainsKey("Authorization"));
        Assert.Equal("ModIt", files.Headers["Application-Name"]);
        var link = Assert.Single(requests, r => r.Url.Contains("/download_link.json", StringComparison.Ordinal));
        Assert.Equal("https://api.nexusmods.com/v1/games/skyrimspecialedition/mods/3479/files/300/download_link.json", link.Url);
        var cdn = Assert.Single(requests, r => r.Url.StartsWith("https://cf-files.nexus-cdn.com/", StringComparison.Ordinal));
        Assert.False(cdn.Headers.ContainsKey("apikey")); // never sent to the download server
        Assert.False(cdn.Headers.ContainsKey("Authorization"));
        Assert.DoesNotContain(requests, r => r.Body.Contains("my-secret-key", StringComparison.Ordinal));
    }

    /// <summary>Files lists everything on the Files tab but archived files, without a key; extra files get an id of their own.</summary>
    [Fact]
    public void Files_ListsMainOptionalMiscAndOldFiles_WithoutAKey()
    {
        var (_, sources) = Start();
        Assert.True(Assert.Single(sources.SourcesFor(Skyrim), s => s.PluginId == Source).ListsFiles);
        var files = sources.Files(Source, Skyrim, "Immersive-Armors-3479", CancellationToken.None);

        var request = Assert.Single(_web.Requests);
        Assert.Equal("https://api.nexusmods.com/v2/graphql", request.Url);
        Assert.False(request.Headers.ContainsKey("apikey"));
        Assert.Contains("\"game\":\"1704\"", request.Body, StringComparison.Ordinal);
        Assert.Contains("\"mod\":\"3479\"", request.Body, StringComparison.Ordinal);

        Assert.Equal(
        [
            ("Main files", "Immersive Armors", "8.1+f300"), ("Main files", "Immersive Armors", "8.0+f200"), ("Optional files", "Patch Pack", "1.2-hotfix+f400"),
            ("Miscellaneous files", "Fix & tweaks", "8.1+f310"), ("Old versions", "Immersive Armors", "7.0+f100"),
        ], files.Select(f => (f.Category, f.Name, f.Version)));
        Assert.All(files, f => Assert.Equal("Immersive-Armors-3479", f.PackageId));
        Assert.Equal([false, false, true, true, false], files.Select(f => f.Separate));

        var patch = files[2];
        Assert.Equal("Patch-Pack-extrafile-3479", patch.SeparateId);
        Assert.Equal(("1.2 hotfix", 900L), (patch.DisplayVersion, patch.Size));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000), patch.Uploaded);
        Assert.Equal("Patches [Skyrim] for more armors.", patch.Description); // the site's markup is left out, other brackets stay
        Assert.Equal("https://www.nexusmods.com/skyrimspecialedition/mods/3479?tab=files&file_id=400", patch.PageUrl);

        // A hidden or removed mod has none.
        _web.Answer = (HttpStatusCode.OK, """{"data":{"legacyModsByDomain":{"nodes":[]},"modFiles":[]}}""");
        Assert.Throws<ModItException>(() => sources.Files(Source, Skyrim, "Other-777", CancellationToken.None));
    }

    /// <summary>An extra file's id stands for that file only: never for the mod's main file, whose id and version stay its own.</summary>
    [Fact]
    public void ExtraFiles_AreModsOfTheirOwn_NextToTheMainFile()
    {
        const string Patch = "Patch-Pack-extrafile-3479";
        var (_, sources) = Start("my-secret-key");
        var release = sources.Resolve(Source, Skyrim, Patch, null, CancellationToken.None);
        Assert.Equal((Patch, "1.2-hotfix+f400"), (release.PackageId, release.Version));
        Assert.Equal(["1.2-hotfix+f400"], sources.Versions(Source, Skyrim, Patch, CancellationToken.None).Select(v => v.Version));
        Assert.Throws<ModItException>(() => sources.Resolve(Source, Skyrim, "Gone-extrafile-3479", null, CancellationToken.None));

        // The site's button for an optional file adds it next to the main file too.
        var expires = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds();
        Assert.Equal(Patch, sources.OpenLink($"nxm://skyrimspecialedition/mods/3479/files/400?key=abc&expires={expires}", CancellationToken.None).PackageId);

        // Both are looked up: the extra file is named after itself, needs its mod, and isn't "updated" to the mod's version.
        var found = sources.Packages(Source, Morrowind, ["Project-Cyrodiil-44922", "Extra-Music-extrafile-44922"], CancellationToken.None);
        Assert.Equal(["Project-Cyrodiil-44922", "Extra-Music-extrafile-44922"], found.Select(p => p.PackageId));
        Assert.Equal(("Project Cyrodiil: Extra Music", ""), (found[1].Name, found[1].LatestVersion));
        Assert.Equal("Project-Cyrodiil-44922", Assert.Single(found[1].Requirements!).PackageId);
    }

    [Fact]
    public void FreeAccounts_AreToldToDownloadFromTheSite_AndAOneTimeLinkKeyIsPassedOn()
    {
        var (_, sources) = Start("free-key");
        _web.Premium = false;
        var release = sources.Resolve(Source, Skyrim, "3479", "8.0+f200", CancellationToken.None);
        var folder = Path.Combine(_root, "downloads");
        Directory.CreateDirectory(folder);
        var refused = Assert.Throws<ModItException>(() => sources.Download(Source, Skyrim, release, folder, null, CancellationToken.None));
        Assert.Contains("Premium", refused.Message, StringComparison.Ordinal);
        Assert.Contains("Install from file", refused.Message, StringComparison.Ordinal);

        var path = sources.Download(Source, Skyrim, release, folder, null, CancellationToken.None,
            new Dictionary<string, string> { ["nxmKey"] = "abcDEF123_-", ["nxmExpires"] = "1767225600" });
        Assert.True(File.Exists(path));
        Assert.Contains(_web.Requests, r => r.Url == "https://api.nexusmods.com/v1/games/skyrimspecialedition/mods/3479/files/200/download_link.json?key=abcDEF123_-&expires=1767225600");

        var bad = Assert.Throws<ModItException>(() => sources.Download(Source, Skyrim, release, folder, null, CancellationToken.None,
            new Dictionary<string, string> { ["nxmKey"] = "a&b=c", ["nxmExpires"] = "1" }));
        Assert.Contains("isn't valid", bad.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ABadKey_AndUsedUpLimits_AreExplained()
    {
        var (_, sources) = Start("wrong-key");
        _web.V1Answer = (HttpStatusCode.Unauthorized, """{"message":"Please provide a valid API Key"}""", null);
        Assert.Contains("didn't accept your API key", Assert.Throws<ModItException>(() => sources.Versions(Source, Skyrim, "3479", CancellationToken.None)).Message, StringComparison.Ordinal);

        _web.V1Answer = (HttpStatusCode.TooManyRequests, "{}", new Dictionary<string, string>
        {
            ["X-RL-Daily-Limit"] = "2500", ["X-RL-Daily-Remaining"] = "0", ["X-RL-Daily-Reset"] = "2026-12-04 00:00:00 +0000",
            ["X-RL-Hourly-Limit"] = "100", ["X-RL-Hourly-Remaining"] = "12", ["X-Secret-Other"] = "not passed on",
        });
        var limited = Assert.Throws<ModItException>(() => sources.Versions(Source, Skyrim, "3480", CancellationToken.None));
        Assert.Contains("2,500 Nexus Mods requests for today", limited.Message, StringComparison.Ordinal);
        Assert.Contains("resets at", limited.Message, StringComparison.Ordinal);

        Assert.Contains("isn't a Nexus Mods mod", Assert.Throws<ModItException>(() => sources.Versions(Source, Skyrim, "../x", CancellationToken.None)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ModManagerDownloadLinks_AreRead_WithTheirOneTimeKey_AndBadOrExpiredLinksAreRefused()
    {
        var (_, sources) = Start("free-key");
        var info = Assert.Single(sources.SourcesFor(Skyrim), s => s.PluginId == Source);
        Assert.Equal(["nxm"], info.LinkSchemes);

        var expires = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds();
        var link = sources.OpenLink($"nxm://skyrimspecialedition/mods/3479/files/200?key=abcDEF123_-&expires={expires}&user_id=12345", CancellationToken.None);
        Assert.Equal(Source, link.SourcePluginId);
        Assert.Equal(Skyrim, link.GameKey);
        Assert.Equal("Immersive-Armors-3479", link.PackageId);
        Assert.Equal("8.0+f200", link.Version);
        Assert.Equal("Immersive Armors", link.Name);
        Assert.Equal("Immersive Armors 8.0 · Main file", link.Label);
        Assert.Equal("abcDEF123_-", link.Context["nxmKey"]);
        Assert.Equal(expires.ToString(System.Globalization.CultureInfo.InvariantCulture), link.Context["nxmExpires"]);
        Assert.DoesNotContain("12345", string.Join(",", link.Context.Values), StringComparison.Ordinal); // the user id isn't kept

        // The one-time key reaches the download link request, with the readable package id.
        var folder = Path.Combine(_root, "downloads");
        Directory.CreateDirectory(folder);
        _web.Premium = false;
        var release = sources.Resolve(Source, Skyrim, link.PackageId, link.Version, CancellationToken.None);
        sources.Download(Source, Skyrim, release, folder, null, CancellationToken.None, link.Context);
        Assert.Contains(_web.Requests, r => r.Url.EndsWith($"/files/200/download_link.json?key=abcDEF123_-&expires={expires}", StringComparison.Ordinal));

        string Refused(string url) => Assert.Throws<ModItException>(() => sources.OpenLink(url, CancellationToken.None)).Message;
        Assert.Contains("expired", Refused($"nxm://skyrimspecialedition/mods/3479/files/200?key=abc&expires={DateTimeOffset.UtcNow.AddMinutes(-1).ToUnixTimeSeconds()}"), StringComparison.Ordinal);
        Assert.Contains("doesn't support that game", Refused("nxm://fallout4/mods/1/files/2?key=a&expires=" + expires), StringComparison.Ordinal);
        Assert.Contains("isn't a Nexus Mods download link", Refused("nxm://skyrimspecialedition/collections/abc"), StringComparison.Ordinal);
        Assert.Contains("isn't a Nexus Mods download link", Refused("nxm://skyrimspecialedition/mods/3479/files/200?key=a%26b%3Dc&expires=1"), StringComparison.Ordinal);
        Assert.Contains("No mod source", Refused("other://skyrimspecialedition/mods/3479/files/200"), StringComparison.Ordinal);
        Assert.Contains("isn't one ModIt can open", Refused("nxm://bad link with spaces"), StringComparison.Ordinal);
    }

    [Fact]
    public void WithoutAKey_ALinkSaysToSaveTheKeyFirst()
    {
        var (_, sources) = Start();
        var message = Assert.Throws<ModItException>(() => sources.OpenLink("nxm://skyrimspecialedition/mods/3479/files/200?key=a&expires=9999999999", CancellationToken.None)).Message;
        Assert.Contains("save your Personal API key", message, StringComparison.Ordinal);
        Assert.Empty(_web.Requests);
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
              "facetsData":{"categoryName":{"Weapons":9409,"Gameplay":2193,"Armour":4326}},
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
            var url = request.RequestUri!.ToString();
            if (url.StartsWith("https://cf-files.nexus-cdn.com/", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(url.Contains("/200/", StringComparison.Ordinal) ? "Immersive Armors 8.0 archive bytes" : "Immersive Armors 8.1 archive bytes") };
            }

            if (url.StartsWith(V1, StringComparison.Ordinal))
            {
                if (V1Answer is { } forced)
                {
                    var answer = new HttpResponseMessage(forced.Status) { Content = new StringContent(forced.Body, Encoding.UTF8, "application/json") };
                    foreach (var (name, value) in forced.Headers ?? [])
                    {
                        answer.Headers.TryAddWithoutValidation(name, value);
                    }

                    return answer;
                }

                if (url.Contains("/download_link.json", StringComparison.Ordinal))
                {
                    if (!Premium && !url.Contains("?key=", StringComparison.Ordinal))
                    {
                        return new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("""{"code":403,"message":"You don't have permission to get download links from the API without visting nexusmods.com - this is for premium users only."}""") };
                    }

                    var fileId = url.Split("/files/")[1].Split('/')[0];
                    return Json($$"""[{"name":"Nexus CDN","short_name":"Nexus CDN","URI":"https://cf-files.nexus-cdn.com/1704/3479/{{fileId}}/archive.7z?md5=x&expires=1"}]""");
                }

                if (url.EndsWith("/mods/3479.json", StringComparison.Ordinal))
                {
                    return Json("""{"mod_id":3479,"name":"Immersive Armors","summary":"x","version":"8.1","domain_name":"skyrimspecialedition"}""");
                }

                return Json(Files);
            }

            if (body.Contains("modFiles(", StringComparison.Ordinal) && Answer is null)
            {
                return Json(PublicFiles);
            }

            if (body.Contains("legacyModsByDomain", StringComparison.Ordinal) && Answer is null)
            {
                return Json(ById);
            }

            var (status, text) = Answer ?? (HttpStatusCode.OK, Mods);
            return new HttpResponseMessage(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
        }

        /// <summary>legacyModsByDomain's shape: a mod with requirements on Nexus (same game, another game) and outside it, and an adult mod.</summary>
        private const string ById = """
            {"data":{"legacyModsByDomain":{"nodes":[
              {"modId":44922,"name":"Project Cyrodiil","summary":"New lands.","description":"[center][img]https://staticdelivery.nexusmods.com/mods/100/images/44922/2.png[/img] [img]https://i.imgur.com/x.png[/img] <img src=\"https://staticdelivery.nexusmods.com/mods/100/images/44922/3.jpg\" /> [img]http://staticdelivery.nexusmods.com/insecure.png[/img] [img]https://staticdelivery.nexusmods.com/mods/100/images/44922/1.png[/img]","author":"Project Tamriel Team","uploader":{"name":"ProjectTamriel"},"category":"New Lands","version":"26.09a",
               "endorsements":4414,"downloads":275673,"updatedAt":"2026-09-14T08:28:24Z","adultContent":false,
               "thumbnailUrl":"https://staticdelivery.nexusmods.com/mods/100/images/thumbnails/44922/1.png","pictureUrl":"https://staticdelivery.nexusmods.com/mods/100/images/44922/1.png",
               "game":{"id":100,"domainName":"morrowind"},
               "modRequirements":{"nexusRequirements":{"nodes":[
                 {"modId":"44537","modName":"Tamriel_Data","notes":"","url":"","gameId":"100","externalRequirement":false},
                 {"modId":"46071","modName":"UI Expansion","notes":"MWSE only. Optional.","url":"","gameId":"100","externalRequirement":false},
                 {"modId":"1","modName":"Other Game Mod","notes":"","url":"","gameId":"1704","externalRequirement":false},
                 {"modId":"0","modName":"OpenMW","notes":"0.49 or newer","url":"https://openmw.org/downloads/","gameId":"100","externalRequirement":true},
                 {"modId":"0","modName":"Sketchy","notes":"","url":"http://insecure.example/","gameId":"100","externalRequirement":true}]}}},
              {"modId":777,"name":"Adult Thing","summary":"x","author":"a","uploader":{"name":"a"},"category":"x","version":"1","endorsements":1,"downloads":1,
               "updatedAt":"2024-01-01T00:00:00Z","adultContent":true,"thumbnailUrl":null,"pictureUrl":null,"game":{"id":100,"domainName":"morrowind"},"modRequirements":null}
            ]}}}
            """;

        private const string V1 = "https://api.nexusmods.com/v1/";

        public bool Premium { get; set; } = true;

        public (HttpStatusCode Status, string Body, Dictionary<string, string>? Headers)? V1Answer { get; set; }

        private static HttpResponseMessage Json(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };

        /// <summary>The public API's shape for the same files (oldest first, sizes as text).</summary>
        private const string PublicFiles = """
            {"data":{"legacyModsByDomain":{"nodes":[{"name":"Immersive Armors","adultContent":false}]},"modFiles":[
              {"fileId":500,"name":"Very old","version":"1.0","category":"ARCHIVED","sizeInBytes":"5","description":"","primary":0,"date":1400000000},
              {"fileId":100,"name":"Immersive Armors","version":"7.0","category":"OLD_VERSION","sizeInBytes":"5000","description":"","primary":0,"date":1500000000},
              {"fileId":200,"name":"Immersive Armors","version":"8.0","category":"MAIN","sizeInBytes":"34","description":"","primary":0,"date":1600000000},
              {"fileId":300,"name":"Immersive Armors","version":"8.1","category":"MAIN","sizeInBytes":"34","description":"","primary":1,"date":1590000000},
              {"fileId":310,"name":"Fix &amp; tweaks","version":"8.1","category":"MISCELLANEOUS","sizeInBytes":null,"description":"","primary":0,"date":1590000001},
              {"fileId":400,"name":"Patch Pack","version":"1.2 hotfix","category":"OPTIONAL","sizeInBytes":"900","description":"[b]Patches[/b] [Skyrim]<br />for [url=https://x.test]more[/url] armors.","primary":0,"date":1700000000}
            ]}}
            """;

        /// <summary>The v1 files.json shape: main files (one primary), an optional file, an update, an old version, an archived file.</summary>
        private const string Files = """
            {"files":[
              {"id":[100,1704],"file_id":100,"name":"Immersive Armors","version":"7.0","category_id":4,"category_name":"OLD_VERSION","is_primary":false,"size":5,"size_kb":5,"size_in_bytes":5000,"file_name":"Immersive_Armors-3479-7-0.7z","uploaded_timestamp":1500000000,"mod_version":"7.0"},
              {"id":[200,1704],"file_id":200,"name":"Immersive Armors","version":"8.0","category_id":1,"category_name":"MAIN","is_primary":false,"size":1,"size_kb":1,"size_in_bytes":34,"file_name":"Immersive_Armors-3479-8-0.7z","uploaded_timestamp":1600000000,"mod_version":"8.0"},
              {"id":[300,1704],"file_id":300,"name":"Immersive Armors","version":"8.1","category_id":1,"category_name":"MAIN","is_primary":true,"size":1,"size_kb":1,"size_in_bytes":34,"file_name":"Immersive_Armors-3479-8-1.7z","uploaded_timestamp":1590000000,"mod_version":"8.1"},
              {"id":[310,1704],"file_id":310,"name":"Fix &amp; tweaks","version":"8.1","category_id":6,"category_name":"MISCELLANEOUS","is_primary":false,"size":1,"size_kb":1,"size_in_bytes":null,"file_name":"..\\..\\evil.7z","uploaded_timestamp":1590000001,"mod_version":"8.1"},
              {"id":[400,1704],"file_id":400,"name":"Patch Pack","version":"1.2 hotfix","category_id":3,"category_name":"OPTIONAL","is_primary":false,"size":1,"size_kb":1,"size_in_bytes":900,"file_name":"Patch Pack.zip","uploaded_timestamp":1700000000,"mod_version":"8.1"},
              {"id":[500,1704],"file_id":500,"name":"Very old","version":"1.0","category_id":7,"category_name":"ARCHIVED","is_primary":false,"size":1,"size_kb":1,"size_in_bytes":5,"file_name":"old.7z","uploaded_timestamp":1400000000,"mod_version":"1.0"}
            ],"file_updates":[]}
            """;

    }
}
