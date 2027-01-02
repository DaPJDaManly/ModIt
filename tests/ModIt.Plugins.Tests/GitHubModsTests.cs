using System.Collections.Concurrent;
using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using ModIt.Core;
using ModIt.Platform;
using ModIt.Platform.Windows;
using ModIt.Plugins.Host;
using ModIt.Plugins.Protocol;

namespace ModIt.Plugins.Tests;

/// <summary>
/// Group mods through a GitHub repository, end to end through the real sandboxed plugin against a fake GitHub with
/// the real API's shapes: settings, posting (token added by the host, never given to the plugin), browsing,
/// installing with GitHub's SHA-256 digest, no token leaking across redirects, and clean-up of failed uploads.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class GitHubModsTests : IAsyncDisposable
{
    private const string Source = "modit.source.github";
    private const string Token = "github_pat_TEST_7f3a9c";
    private readonly FakeGitHub _web = new();
    private readonly InMemorySecretStore _secrets = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "gh-" + Guid.NewGuid().ToString("N")[..10]);
    private PluginManager? _manager;

    private readonly FakeThunderstore _thunderstore = new();

    /// <summary>Routes Thunderstore hosts to the fake Thunderstore and everything else to the fake GitHub.</summary>
    private sealed class Both(FakeThunderstore thunderstore, HttpMessageHandler github) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _ts = new(thunderstore);
        private readonly HttpMessageInvoker _gh = new(github);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            request.RequestUri!.Host.EndsWith("thunderstore.io", StringComparison.Ordinal) ? _ts.SendAsync(request, cancellationToken) : _gh.SendAsync(request, cancellationToken);
    }

    private (ModItApp Core, PluginManager Manager, PluginModSources Sources, string GameDir) Start(bool repo = false)
    {
        var home = Path.Combine(_root, "home");
        _manager = new PluginManager(new PluginHostOptions
        {
            PluginsRoot = Path.Combine(home, "plugins"),
            DataRoot = Path.Combine(home, "plugin-data"),
            LogsRoot = Path.Combine(home, "logs"),
            BundledDirectories = [Path.Combine(AppContext.BaseDirectory, "plugins")],
            Sandbox = new AppContainerSandbox(),
            HttpHandler = new Both(_thunderstore, _web),
            Secrets = _secrets,
        });
        _manager.InstallBundledAndDiscover();
        var games = new PluginGameIntegrations(_manager);
        var sources = new PluginModSources(_manager);
        games.RefreshAsync().GetAwaiter().GetResult();
        sources.RefreshAsync().GetAwaiter().GetResult();
        var gameDir = Path.Combine(_root, "game");
        Directory.CreateDirectory(gameDir);
        var core = ModItApp.Open(home, PlatformFactory.CreateForCurrentOs(), integrations: games, services: new ModItServices { Sources = sources });
        if (repo)
        {
            File.WriteAllText(Path.Combine(gameDir, "REPO.exe"), "game");
        }

        core.AddGame(games.GameTypes.Single(t => t.PluginId == (repo ? "modit.game.repo" : "modit.game.generic")), "My Game", gameDir, "mygame");
        core.CreateProfile("mygame", "Main");
        return (core, _manager, sources, gameDir);
    }

    private string ModZip(string name, string content)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, FakeThunderstore.Zip(("plugins/" + Path.GetFileNameWithoutExtension(name) + ".dll", content)));
        return path;
    }

    [Fact]
    public async Task PostBrowseInstall_WithTheTokenAddedByTheHostOnly()
    {
        var (core, manager, sources, gameDir) = Start();
        var key = core.GameKey("mygame")!;
        var source = Assert.Single(sources.SourcesFor(key), s => s.PluginId == Source);
        Assert.True(source.CanPublish);

        // Not configured yet: clear message.
        var unset = Assert.Throws<ModItException>(() => core.Sources.Search(Source, key, "", 10, CancellationToken.None));
        Assert.Contains("Repositories page", unset.Message, StringComparison.Ordinal);

        await manager.SetSettingsAsync(Source, new Dictionary<string, string> { ["repository"] = "https://github.com/alex/our-mods" });
        Assert.Empty(core.Sources.Search(Source, key, "", 10, CancellationToken.None));

        // Posting without a saved token is refused by the host.
        var mod = ModZip("CoolMod.zip", "cool v1");
        var noToken = Assert.Throws<ModItException>(() => core.Sources.Publish(Source, key, new ModToPublish(mod, "Cool Mod", "1.0.0", "First version"), null, CancellationToken.None));
        Assert.Contains("credential", noToken.Message, StringComparison.Ordinal);

        manager.SetSecret(Source, "token", Token);
        var info = manager.Get(Source)!;
        Assert.Contains(info.Settings, s => s.Key == "token" && s.Secret && s.HasSecret && s.Value is null); // never shown
        Assert.Contains(info.Settings, s => s.Key == "repository" && s.Value == "https://github.com/alex/our-mods");

        var posted = core.Sources.Publish(Source, key, new ModToPublish(mod, "Cool Mod", "1.0.0", "First version\nMore notes"), null, CancellationToken.None);
        Assert.Equal("cool-mod", posted.PackageId);
        Assert.Equal("https://github.com/alex/our-mods/releases/tag/cool-mod-v1.0.0", posted.Url);
        var release = Assert.Single(_web.Releases);
        Assert.Equal("cool-mod-v1.0.0", release["tag_name"]!.GetValue<string>());
        Assert.Equal(File.ReadAllBytes(mod), _web.Assets[release["id"]!.GetValue<long>()].Bytes);

        // The token went only to GitHub's API and upload hosts, and only on the posting requests.
        Assert.All(_web.Requests.Where(r => r.Auth is not null), r => Assert.True(r.Host is "api.github.com" or "uploads.github.com", r.ToString()));
        Assert.All(_web.Requests.Where(r => r.Auth is not null), r => Assert.Equal("Bearer " + Token, r.Auth));
        Assert.Contains(_web.Requests, r => r.Method == "POST" && r.Host == "uploads.github.com" && r.Auth is not null);

        // The same version can't be posted twice.
        Assert.Contains("is already in alex/our-mods", Assert.Throws<ModItException>(() =>
            core.Sources.Publish(Source, key, new ModToPublish(mod, "Cool Mod", "1.0.0", null), null, CancellationToken.None)).Message, StringComparison.Ordinal);

        // A second version, then a friend browses and installs the latest.
        core.Sources.Publish(Source, key, new ModToPublish(ModZip("CoolMod-2.zip", "cool v2"), "Cool Mod", "1.1.0", "Fixes"), null, CancellationToken.None);
        var found = Assert.Single(core.Sources.Search(Source, key, "cool", 10, CancellationToken.None));
        Assert.Equal(("cool-mod", "Cool Mod", "1.1.0", "Fixes"), (found.PackageId, found.Name, found.LatestVersion, found.Summary));

        var result = core.InstallFromSource("mygame", Source, "cool-mod", addToProfile: "Main");
        Assert.Equal("cool-mod 1.1.0", $"{result.Steps[0].PackageId} {result.Steps[0].Version}");
        core.DeployAndSettle("mygame", "Main");
        Assert.Equal("cool v2", File.ReadAllText(Path.Combine(gameDir, "CoolMod-2.dll"))); // the custom-folder game strips the single top folder

        // Downloads went to GitHub's file host anonymously (no token after the redirect).
        Assert.Contains(_web.Requests, r => r.Host == "release-assets.githubusercontent.com" && r.Auth is null);
        Assert.DoesNotContain(_web.Requests, r => r.Host.EndsWith("githubusercontent.com", StringComparison.Ordinal) && r.Auth is not null);

        // A file uploaded as another kind (Upload Files → File type) shows on that kind's browse tab, not with the mods,
        // and keeps its kind, so a friend's install puts it in the right folder.
        core.Sources.Publish(Source, key, new ModToPublish(ModZip("Glow.zip", "glow"), "Glow Pack", "1.0.0", null) { FileType = "resourcepack" }, null, CancellationToken.None);
        Assert.DoesNotContain(core.Sources.Search(Source, key, "", 10, CancellationToken.None), p => p.PackageId == "glow-pack");
        var packs = core.Sources.Search(Source, key, "", 10, CancellationToken.None, new Dictionary<string, string> { ["contentType"] = "resourcepack" });
        Assert.Equal("glow-pack", Assert.Single(packs).PackageId);
        Assert.Equal("resourcepack", core.Sources.Resolve(Source, key, "glow-pack", null, CancellationToken.None).FileType);
        Assert.Null(core.Sources.Resolve(Source, key, "cool-mod", null, CancellationToken.None).FileType);

        // A shared modlist (Share Modlist on a game's page) is listed only as a modlist, for the game's Shared modlists.
        core.Sources.Publish(Source, key, new ModToPublish(ModZip("Our pack.mwlist", "{}"), "Our pack", "2026.11.30-1200", null) { FileType = "modlist" }, null, CancellationToken.None);
        Assert.DoesNotContain(core.Sources.Search(Source, key, "", 10, CancellationToken.None), p => p.PackageId == "our-pack");
        Assert.Equal("our-pack", Assert.Single(core.Sources.Search(Source, key, "", 10, CancellationToken.None, new Dictionary<string, string> { ["contentType"] = "modlist" })).PackageId);

        // Updating it (Update Modlist) replaces the shared version: the new one is posted, then the old release and tag go.
        var updated = core.Sources.Publish(Source, key, new ModToPublish(ModZip("Our pack v2.mwlist", "{\"v\":2}"), "Our pack", "2026.12.1-0900", null)
        {
            FileType = "modlist",
            Replaces = "our-pack",
        }, null, CancellationToken.None);
        var listed = Assert.Single(core.Sources.Search(Source, key, "", 10, CancellationToken.None, new Dictionary<string, string> { ["contentType"] = "modlist" }));
        Assert.Equal(("our-pack", "2026.12.1-0900"), (listed.PackageId, listed.LatestVersion));
        Assert.Equal("2026.12.1-0900", updated.Version);
        Assert.Single(_web.Releases, r => r["tag_name"]!.GetValue<string>().StartsWith("our-pack-v", StringComparison.Ordinal));
        Assert.Contains(_web.Requests, r => r.Method == "DELETE" && r.Path.EndsWith("/git/refs/tags/our-pack-v2026.11.30-1200", StringComparison.Ordinal));
        Assert.Contains(_web.Releases, r => r["tag_name"]!.GetValue<string>() == "cool-mod-v1.1.0"); // other packages untouched

        // Other games don't see it.
        Assert.Empty(core.Sources.Search(Source, "modit.game.repo:repo", "", 10, CancellationToken.None));

        // The token never appears in anything the plugin or ModIt wrote.
        foreach (var file in Directory.EnumerateFiles(Path.Combine(_root, "home"), "*", SearchOption.AllDirectories).Where(f => !Path.GetExtension(f).StartsWith(".db", StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            Assert.DoesNotContain(Token, reader.ReadToEnd(), StringComparison.Ordinal);
        }

        // ...nor in the databases (settings there are non-secret only).
        core.Library.ListGames(); // touch
        Assert.DoesNotContain(Token, string.Join("\n", core.Library.ListModlistRevisions().Select(r => r.Document)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFriendsUpdate_IsSeenOnTheModsPage_AndInstallsInPlace()
    {
        var (core, manager, _, gameDir) = Start();
        var key = core.GameKey("mygame")!;
        await manager.SetSettingsAsync(Source, new Dictionary<string, string> { ["repository"] = "alex/our-mods" });
        manager.SetSecret(Source, "token", Token);
        core.Sources.Publish(Source, key, new ModToPublish(ModZip("Flayed.zip", "v1"), "The Flayed", "1.1.0", "First"), null, CancellationToken.None);
        core.InstallFromSource("mygame", Source, "the-flayed", addToProfile: "Main");

        var before = core.InstalledPackages("mygame", "Main")["the-flayed"];
        Assert.Equal(("The Flayed", "1.1.0"), (before.Package.Name, before.Package.LatestVersion)); // details by id, for the Mods page
        Assert.Null(LooseVersion.Newer("1.1.0", before.Package.LatestVersion));

        // The friend uploads 1.2.0; checking for updates (fresh) sees it.
        core.Sources.Publish(Source, key, new ModToPublish(ModZip("Flayed-2.zip", "v2"), "The Flayed", "1.2.0", "fixed multi spawn"), null, CancellationToken.None);
        // Uploading another one: the last version under that name, however it's written, and only that name's.
        string? Last(string name, string? type = null) => core.Sources.LastUploaded(Source, key, name, type, false, CancellationToken.None);
        Assert.Equal(("1.2.0", "1.2.0"), (Last("The Flayed"), Last(" the_flayed", "config")));
        Assert.Null(Last("Flayed") ?? Last("The Flayed", "resourcepack") ?? Last("!"));

        var after = core.InstalledPackages("mygame", "Main", CancellationToken.None, fresh: true)["the-flayed"];
        Assert.Equal("1.2.0", LooseVersion.Newer("1.1.0", after.Package.LatestVersion));
        Assert.True(core.CanChangeVersion("mygame", "Main", "the-flayed"));
        Assert.Equal(["1.2.0", "1.1.0"], core.ModVersions("mygame", "Main", "the-flayed").Choices);

        core.ChangeModVersion("mygame", "Main", "the-flayed", "1.2.0");
        Assert.Equal("1.2.0", core.Library.ListProfileMods(core.ResolveProfile("mygame", "Main").Id).Single().Version);
        core.DeployAndSettle("mygame", "Main");
        Assert.Equal("v2", File.ReadAllText(Path.Combine(gameDir, "Flayed-2.dll")));
    }

    [Fact]
    public async Task AnUpdate_RemovesOnlyItsEarlierVersions_AndSaysWhatItCouldnt()
    {
        var (core, manager, _, _) = Start();
        var key = core.GameKey("mygame")!;
        await manager.SetSettingsAsync(Source, new Dictionary<string, string> { ["repository"] = "alex/our-mods" });
        manager.SetSecret(Source, "token", Token);
        PublishedMod Post(string version, string? type = null, string? replaces = null, string? game = null) => core.Sources.Publish(Source, game ?? key,
            new ModToPublish(ModZip($"p-{version}-{type}.zip", version), "Patpack", version, null) { FileType = type, Replaces = replaces }, null, CancellationToken.None);
        List<string> Tags() => _web.Releases.Select(r => r["tag_name"]!.GetValue<string>()).Order(StringComparer.Ordinal).ToList();

        Post("1.0.0");
        Post("1.1.0");
        Post("2.0-beta.1");
        Post("3.0");
        Post("0.5", type: "resourcepack");
        Post("0.6", game: "modit.game.other:other");
        Assert.Empty(Post("1.2.0").Removed); // not asked to

        // Lower versions go, with their tags; a higher one, another kind of file and another game's file stay.
        var posted = Post("2.0", replaces: "patpack");
        Assert.Equal(["1.0.0", "1.1.0", "1.2.0", "2.0-beta.1"], posted.Removed.Order(StringComparer.Ordinal));
        Assert.Empty(posted.NotRemoved);
        Assert.Equal(["patpack-v0.5", "patpack-v0.6", "patpack-v2.0", "patpack-v3.0"], Tags());
        Assert.Contains(_web.Requests, r => r.Method == "DELETE" && r.Path.EndsWith("/git/refs/tags/patpack-v1.0.0", StringComparison.Ordinal));

        // An upload that fails removes nothing.
        _web.FailUploads = true;
        Assert.Throws<ModItException>(() => Post("4.0", replaces: "patpack"));
        Assert.Equal(4, _web.Releases.Count);
        _web.FailUploads = false;

        // GitHub refuses to remove them: the new version is up all the same.
        _web.FailDeletes = true;
        posted = Post("4.0", replaces: "patpack");
        Assert.Equal((0, "2.0, 3.0"), (posted.Removed.Count, string.Join(", ", posted.NotRemoved.Order(StringComparer.Ordinal))));
        Assert.Contains("patpack-v4.0", Tags());
    }

    [Fact]
    public async Task AFollowedSharedModlist_IsOfferedWhenUpdated_AndUpdatesItsCopyInPlace()
    {
        var (core, manager, _, _) = Start();
        var key = core.GameKey("mygame")!;
        await manager.SetSettingsAsync(Source, new Dictionary<string, string> { ["repository"] = "alex/our-mods" });
        manager.SetSecret(Source, "token", Token);
        void Post(string name, string version, string content) =>
            core.Sources.Publish(Source, key, new ModToPublish(ModZip($"{name}-{version}.zip", content), name, version, null), null, CancellationToken.None);
        Post("Cool Mod", "1.0.0", "cool v1");
        Post("Old Mod", "1.0.0", "old");

        // The friend's modlist, version 1: Cool Mod 1.0.0 and Old Mod.
        core.CreateProfile("mygame", "Friend");
        core.InstallFromSource("mygame", Source, "cool-mod", addToProfile: "Friend");
        core.InstallFromSource("mygame", Source, "old-mod", addToProfile: "Friend");
        string Share(string version, bool replaces)
        {
            var path = Path.Combine(_root, $"party-{version}.mwlist");
            core.Modlists.Export("mygame", "Friend", path, "Party");
            core.Sources.Publish(Source, key, new ModToPublish(path, "Party", version, null) { FileType = "modlist", Replaces = replaces ? "party" : null }, null, CancellationToken.None);
            return path;
        }

        var v1 = Share("2026.12.20-1000", replaces: false);

        // Imported (as Community Modlists does) and followed.
        core.Modlists.Import(core.Modlists.Preview(ModIt.Modlists.ModlistFile.Read(v1)), "Mine");
        core.Follow("mygame", "Mine", new FollowedModlist(Source, "party", "Party", "2026.12.20-1000"));
        Assert.Empty(core.ModlistUpdates());

        // The friend updates Cool Mod, adds New Mod first, drops Old Mod, and shares version 2.
        Post("Cool Mod", "1.1.0", "cool v2");
        Post("New Mod", "1.0.0", "new");
        core.ChangeModVersion("mygame", "Friend", "cool-mod", "1.1.0");
        core.RemoveModFromProfile("mygame", "Friend", "old-mod");
        core.InstallFromSource("mygame", Source, "new-mod", addToProfile: "Friend");
        core.MoveMod("mygame", "Friend", "new-mod", 0);
        Share("2026.12.21-0900", replaces: true);

        var update = Assert.Single(core.ModlistUpdates(fresh: true));
        Assert.Equal(("mygame", "Mine", "2026.12.21-0900"), (update.GameId, update.ProfileName, update.NewVersion));

        var result = core.UpdateFollowedModlist(update);
        Assert.True(result.Complete, string.Join("; ", result.Items.Select(i => $"{i.Key}: {i.Outcome} {i.Detail}")));
        var mine = core.Library.ListProfileMods(core.ResolveProfile("mygame", "Mine").Id).Select(m => $"{m.ModName} {m.Version}");
        var friend = core.Library.ListProfileMods(core.ResolveProfile("mygame", "Friend").Id).Select(m => $"{m.ModName} {m.Version}");
        Assert.Equal(friend, mine); // same mods, versions and order; Old Mod is out
        Assert.Equal("2026.12.21-0900", core.FollowedBy("mygame", "Mine")!.Version);
        Assert.Empty(core.ModlistUpdates(fresh: true));

        // Its version is the shared one, until mods are changed here.
        Assert.Equal("Version 2026.12.21-0900", core.ModlistVersionOf("mygame", "Mine")!.Text);
        core.SetModEnabled("mygame", "Mine", "cool-mod", false);
        Assert.Equal("Version 2026.12.21-0900 · changed", core.ModlistVersionOf("mygame", "Mine")!.Text);

        // Shared from here as the next version: whoever shared the earlier one is asked to update too, and is then the same.
        Assert.Null(core.ModlistVersionOf("mygame", "Friend")); // shared above without ModIt's page
        core.RecordShared("mygame", "Friend", new SharedModlist(Source, "alex/our-mods", "party", "Party", "2026.12.21-0900"));
        Assert.False(core.ModlistVersionOf("mygame", "Friend")!.Changed);
        Assert.Empty(core.ModlistUpdates(fresh: true));
        var v3 = Path.Combine(_root, "party-3.mwlist");
        core.Modlists.Export("mygame", "Mine", v3, "Party");
        core.Sources.Publish(Source, key, new ModToPublish(v3, "Party", "2026.12.22-0900", null) { FileType = "modlist", Replaces = "party" }, null, CancellationToken.None);
        core.RecordShared("mygame", "Mine", new SharedModlist(Source, "alex/our-mods", "party", "Party", "2026.12.22-0900"));
        Assert.Equal("Version 2026.12.22-0900", core.ModlistVersionOf("mygame", "Mine")!.Text);
        update = Assert.Single(core.ModlistUpdates(fresh: true));
        Assert.Equal(("Friend", "2026.12.21-0900", "2026.12.22-0900"), (update.ProfileName, update.Followed.Version, update.NewVersion));
        Assert.True(core.UpdateFollowedModlist(update).Complete);
        Assert.Equal("Version 2026.12.22-0900", core.ModlistVersionOf("mygame", "Friend")!.Text);
        Assert.False(core.Library.ListProfileMods(core.ResolveProfile("mygame", "Friend").Id).Single(m => m.ModName == "cool-mod").Enabled);
        Assert.Empty(core.ModlistUpdates(fresh: true));
    }

    [Theory]
    [InlineData(null, "1.0.0")]
    [InlineData("1.0.0", "1.0.1")]
    [InlineData("1.9", "1.10")]
    [InlineData("first", "first.1")]
    [InlineData("2026.12.21-0900", "2026.12.31-1405")] // dates go on: 1.0.0 would be lower
    [InlineData("2026.12.31-1405", "2026.12.31-1405.1")] // again in the same minute
    public void TheNextVersionOfASharedModlist_IsAlwaysHigher(string? last, string expected)
    {
        var next = UploadVersions.NextForModlist(last, new DateTime(2026, 12, 31, 14, 5, 0));
        Assert.Equal(expected, next);
        Assert.True(last is null || LooseVersion.Newer(last, next) == next);
    }

    [Fact]
    public async Task TokenIsNotForwardedOnRedirects_AndFailedUploadsAreRolledBack()
    {
        var (core, manager, _, _) = Start();
        var key = core.GameKey("mygame")!;
        await manager.SetSettingsAsync(Source, new Dictionary<string, string> { ["repository"] = "alex/our-mods" });
        manager.SetSecret(Source, "token", Token);

        // GitHub's API redirects the listing to another (in-scope) host: the token must not follow.
        _web.RedirectListing = true;
        Assert.Empty(core.Sources.Search(Source, key, "", 10, CancellationToken.None));
        Assert.Contains(_web.Requests, r => r.Host == "api.github.com" && r.Path.EndsWith("/releases", StringComparison.Ordinal) && r.Auth is not null);
        Assert.Contains(_web.Requests, r => r.Host == "cache.githubusercontent.com" && r.Auth is null);

        // The upload fails: the release and its tag are deleted again.
        _web.RedirectListing = false;
        _web.FailUploads = true;
        var ex = Assert.Throws<ModItException>(() => core.Sources.Publish(Source, key, new ModToPublish(ModZip("Broken.zip", "x"), "Broken", "1.0.0", null), null, CancellationToken.None));
        Assert.Contains("nothing was posted", ex.Message, StringComparison.Ordinal);
        Assert.Empty(_web.Releases);
        Assert.Contains(_web.Requests, r => r.Method == "DELETE" && r.Path.Contains("/git/refs/tags/broken-v1.0.0", StringComparison.Ordinal));
    }

    /// <summary>Like the owner's Patpack: a group mod whose manifest.json needs Thunderstore libraries.</summary>
    [Fact]
    public async Task PostedModsRequirements_ComeFromThunderstore_WhenAFriendInstalls()
    {
        _thunderstore.AddPackage("BepInEx", "BepInExPack", "5.4.2305", [], FakeThunderstore.Zip(
            ("BepInExPack/BepInEx/core/BepInEx.dll", "bepinex"), ("BepInExPack/winhttp.dll", "doorstop"), ("manifest.json", "{}")));
        _thunderstore.AddPackage("Zehs", "REPOLib", "4.5.1", ["BepInEx-BepInExPack-5.4.2305"], FakeThunderstore.Zip(("plugins/REPOLib.dll", "repolib"), ("manifest.json", "{}")));
        _thunderstore.Publish();

        var (core, manager, _, gameDir) = Start(repo: true);
        var key = core.GameKey("mygame")!;
        await manager.SetSettingsAsync(Source, new Dictionary<string, string> { ["repository"] = "alex/our-mods" });
        manager.SetSecret(Source, "token", Token);

        var zip = Path.Combine(_root, "Patpack-1.3.3.zip");
        File.WriteAllBytes(zip, FakeThunderstore.Zip(
            ("manifest.json", """{"name":"Patpack","version_number":"1.3.3","dependencies":["BepInEx-BepInExPack-5.4.2305","Zehs-REPOLib-4.5.1"]}"""),
            ("Patpack.dll", "patpack"), ("README.md", "readme")));
        core.Sources.Publish(Source, key, new ModToPublish(zip, "Patpack", "1.3.3", "Big update"), null, CancellationToken.None);
        Assert.Contains("Requires: BepInEx-BepInExPack 5.4.2305, Zehs-REPOLib 4.5.1", Assert.Single(_web.Releases)["body"]!.GetValue<string>(), StringComparison.Ordinal);

        var result = core.InstallFromSource("mygame", Source, "patpack", addToProfile: "Main");
        Assert.Equal(["BepInEx-BepInExPack", "Zehs-REPOLib", "patpack"], result.Steps.Select(s => s.PackageId));
        core.DeployAndSettle("mygame", "Main");
        gameDir = core.ModlistFolderOf("mygame", "Main").Path; // the modlist's root directory: R.E.P.O. plays from its own copy
        Assert.True(File.Exists(Path.Combine(gameDir, "BepInEx", "core", "BepInEx.dll")), "BepInEx from Thunderstore");
        Assert.True(File.Exists(Path.Combine(gameDir, "BepInEx", "plugins", "Zehs-REPOLib", "REPOLib.dll")), "REPOLib from Thunderstore");
        Assert.Equal("patpack", File.ReadAllText(Path.Combine(gameDir, "BepInEx", "plugins", "Patpack", "Patpack.dll"))); // laid out from its manifest
    }

    /// <summary>Several repositories: browse them together, upload to a chosen one, each with its own token or the general one.</summary>
    [Fact]
    public async Task SeveralRepositories_BrowseTogether_UploadToTheChosenOne_WithItsOwnToken()
    {
        _web.KnownRepos.Add("sam/sam-mods");
        var (core, manager, _, _) = Start();
        var key = core.GameKey("mygame")!;

        // The older single-repository setting keeps working alongside the list (an unknown repository doesn't hide the others).
        await manager.SetSettingsAsync(Source, new Dictionary<string, string>
        {
            ["repository"] = "alex/our-mods",
            ["repositories"] = "https://github.com/sam/sam-mods\ngone/missing-repo",
        });
        manager.SetSecret(Source, "token", Token);                                   // general token
        manager.SetSecret(Source, "token:sam/sam-mods", "github_pat_SAMS_REPO_TOKEN"); // a friend's repo with its own token
        Assert.True(manager.HasSecret(Source, "token:sam/sam-mods"));
        Assert.False(manager.HasSecret(Source, "token:alex/our-mods"));

        core.Sources.Publish(Source, key, new ModToPublish(ModZip("Alpha.zip", "a"), "Alpha", "1.0.0", null) { Target = "alex/our-mods" }, null, CancellationToken.None);
        core.Sources.Publish(Source, key, new ModToPublish(ModZip("Beta.zip", "b"), "Beta", "2.0.0", null) { Target = "https://github.com/sam/sam-mods" }, null, CancellationToken.None);

        Assert.Contains(_web.Requests, r => r.Method == "POST" && r.Path == "/repos/alex/our-mods/releases" && r.Auth == "Bearer " + Token);
        Assert.Contains(_web.Requests, r => r.Method == "POST" && r.Path == "/repos/sam/sam-mods/releases" && r.Auth == "Bearer github_pat_SAMS_REPO_TOKEN");

        var found = core.Sources.Search(Source, key, "", 10, CancellationToken.None);
        Assert.Equal(["Alpha alex/our-mods", "Beta sam/sam-mods"], found.Select(p => $"{p.Name} {p.Categories[0]}").Order());
        Assert.Equal("beta 2.0.0", $"{core.InstallFromSource("mygame", Source, "beta").Steps[0].PackageId} {core.InstallFromSource("mygame", Source, "beta").Steps[0].Version}");

        // A destination that isn't in the list is refused.
        var ex = Assert.Throws<ModItException>(() =>
            core.Sources.Publish(Source, key, new ModToPublish(ModZip("Gamma.zip", "g"), "Gamma", "1.0.0", null) { Target = "someone/else" }, null, CancellationToken.None));
        Assert.Contains("isn't one of your repositories", ex.Message, StringComparison.Ordinal);

        // A keyed secret for an arbitrary name is only accepted for keyed settings.
        Assert.Throws<ArgumentException>(() => manager.SetSecret(Source, "repositories:x", "nope"));
    }

    [Fact]
    public void Manifests_UsingNetAuth_MustDeclareASecret()
    {
        var bad = PluginManifest.Parse("""
            {"id":"sample.auth","kind":"source","name":"A","version":"1.0.0","api":{"version":"^1.0"},"entry":{"runtime":"dotnet","path":"a.dll"},
             "permissions":[{"name":"net.http","scope":["api.example.com"]},{"name":"net.auth"}]}
            """);
        Assert.Contains(ManifestValidator.Validate(bad), p => p.Contains("net.auth", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("apikey", true, true)]
    [InlineData("X-Api-Key", true, true)]
    [InlineData("Authorization", true, false)]
    [InlineData("Cookie", true, false)]
    [InlineData("Application-Name", true, false)]
    [InlineData("User-Agent", true, false)]
    [InlineData("Proxy-Token", true, false)]
    [InlineData("Sec-Fetch", true, false)]
    [InlineData("bad header", true, false)]
    [InlineData("apikey", false, false)]
    public void ACredentialHeader_IsOnlyForSecrets_AndNeverAStandardOrModItHeader(string header, bool secret, bool allowed)
    {
        var manifest = PluginManifest.Parse($$"""
            {"id":"sample.auth","kind":"source","name":"A","version":"1.0.0","api":{"version":"^1.0"},"entry":{"runtime":"dotnet","path":"a.dll"},
             "permissions":[{"name":"net.http","scope":["api.example.com"]},{"name":"net.auth"}],
             "settings":[{"key":"key","label":"Key","secret":{{(secret ? "true" : "false")}},"header":"{{header}}"},{"key":"other","label":"Other","secret":true}]}
            """);
        Assert.Equal(allowed, !ManifestValidator.Validate(manifest).Any(p => p.Contains("header", StringComparison.Ordinal)));
    }

    public async ValueTask DisposeAsync()
    {
        if (_manager is not null)
        {
            await _manager.DisposeAsync();
        }

        ModIt.Storage.SqliteDatabase.ClearAllPools();
        try
        {
            foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(f, FileAttributes.Normal);
            }

            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>GitHub's releases API, uploads host and file host, as far as ModIt uses them.</summary>
    private sealed class FakeGitHub : HttpMessageHandler
    {
        public sealed record Seen(string Method, string Host, string Path, string? Auth);

        public ConcurrentQueue<Seen> Requests { get; } = new();

        public List<JsonObject> Releases { get; } = [];

        public Dictionary<long, (string Name, byte[] Bytes)> Assets { get; } = [];

        public bool RedirectListing { get; set; }

        public bool FailUploads { get; set; }

        public bool FailDeletes { get; set; }

        /// <summary>Repositories that exist (others answer 404).</summary>
        public HashSet<string> KnownRepos { get; } = new(StringComparer.OrdinalIgnoreCase) { "alex/our-mods" };

        private long _nextId = 100;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var auth = request.Headers.Authorization?.ToString();
            Requests.Enqueue(new Seen(request.Method.Method, uri.Host, uri.AbsolutePath, auth));
            var body = request.Content is null ? null : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var repoName = uri.Host is "api.github.com" or "uploads.github.com" && segments.Length >= 3 && segments[0] == "repos" ? $"{segments[1]}/{segments[2]}"
                : uri.Host == "github.com" && segments.Length >= 2 ? $"{segments[0]}/{segments[1]}" : "";
            if (repoName.Length > 0 && !KnownRepos.Contains(repoName))
            {
                return Json(HttpStatusCode.NotFound, new JsonObject { ["message"] = "Not Found" });
            }

            var repo = "/repos/" + repoName;

            if (uri.Host == "api.github.com" && uri.AbsolutePath == repo + "/releases" && request.Method == HttpMethod.Get)
            {
                if (RedirectListing)
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                    redirect.Headers.Location = new Uri("https://cache.githubusercontent.com/releases.json");
                    return redirect;
                }

                return Json(HttpStatusCode.OK, new JsonArray([.. Releases.Where(r => r["_repo"]!.GetValue<string>() == repoName).Select(r => r.DeepClone())]));
            }

            if (uri.Host == "cache.githubusercontent.com")
            {
                return Json(HttpStatusCode.OK, new JsonArray());
            }

            if (uri.Host == "api.github.com" && uri.AbsolutePath == repo + "/releases" && request.Method == HttpMethod.Post)
            {
                if (auth is null)
                {
                    return Json(HttpStatusCode.Unauthorized, new JsonObject { ["message"] = "Requires authentication" });
                }

                var input = JsonNode.Parse(body!)!;
                var id = _nextId++;
                var tag = input["tag_name"]!.GetValue<string>();
                var release = new JsonObject
                {
                    ["id"] = id,
                    ["tag_name"] = tag,
                    ["name"] = input["name"]!.GetValue<string>(),
                    ["body"] = input["body"]!.GetValue<string>(),
                    ["draft"] = false,
                    ["html_url"] = $"https://github.com/{repoName}/releases/tag/{tag}",
                    ["_repo"] = repoName,
                    ["upload_url"] = $"https://uploads.github.com{repo}/releases/{id}/assets{{?name,label}}",
                    ["published_at"] = DateTimeOffset.UtcNow.AddSeconds(id).ToString("o"),
                    ["author"] = new JsonObject { ["login"] = "alex" },
                    ["assets"] = new JsonArray(),
                };
                Releases.Add(release);
                return Json(HttpStatusCode.Created, release.DeepClone());
            }

            if (uri.Host == "uploads.github.com" && request.Method == HttpMethod.Post)
            {
                var id = long.Parse(uri.AbsolutePath.Split('/')[^2], System.Globalization.CultureInfo.InvariantCulture);
                var name = System.Web.HttpUtility.ParseQueryString(uri.Query)["name"]!;
                if (FailUploads || auth is null)
                {
                    return Json(HttpStatusCode.InternalServerError, new JsonObject { ["message"] = "upload failed" });
                }

                var release = Releases.Single(r => r["id"]!.GetValue<long>() == id);
                Assets[id] = (name, body!);
                ((JsonArray)release["assets"]!).Add(new JsonObject
                {
                    ["name"] = name,
                    ["size"] = body!.Length,
                    ["download_count"] = 3,
                    ["digest"] = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(body)),
                    ["browser_download_url"] = $"https://github.com/{repoName}/releases/download/{release["tag_name"]}/{name}",
                });
                return Json(HttpStatusCode.Created, new JsonObject { ["name"] = name });
            }

            if (FailDeletes && request.Method == HttpMethod.Delete)
            {
                return Json(HttpStatusCode.Forbidden, new JsonObject { ["message"] = "no" });
            }

            if (request.Method == HttpMethod.Delete && uri.Host == "api.github.com")
            {
                Releases.RemoveAll(r => uri.AbsolutePath.EndsWith("/releases/" + r["id"], StringComparison.Ordinal));
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            if (uri.Host == "github.com" && uri.AbsolutePath.Contains("/releases/download/", StringComparison.Ordinal))
            {
                var tag = uri.AbsolutePath.Split('/')[^2];
                var release = Releases.Single(r => r["tag_name"]!.GetValue<string>() == tag && r["_repo"]!.GetValue<string>() == repoName);
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri($"https://release-assets.githubusercontent.com/{release["id"]}");
                return redirect;
            }

            if (uri.Host == "release-assets.githubusercontent.com")
            {
                var id = long.Parse(uri.AbsolutePath.Trim('/'), System.Globalization.CultureInfo.InvariantCulture);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Assets[id].Bytes) };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage Json(HttpStatusCode status, JsonNode node) =>
            new(status) { Content = new StringContent(node.ToJsonString(), Encoding.UTF8, "application/json") };
    }
}
