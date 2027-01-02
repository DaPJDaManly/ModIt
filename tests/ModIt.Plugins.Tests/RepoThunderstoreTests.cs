using System.Runtime.Versioning;
using ModIt.Core;
using ModIt.Platform;
using ModIt.Platform.Windows;
using ModIt.Plugins.Host;

namespace ModIt.Plugins.Tests;

/// <summary>
/// End to end through the real sandboxed R.E.P.O. and Thunderstore plugins, against a fake Thunderstore
/// with the real service's shapes. Covers detection metadata, search, dependency installation, BepInEx layout,
/// backup/restore of pre-existing loader files, chunk caching, and download host enforcement.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RepoThunderstoreTests : IAsyncDisposable
{
    private readonly FakeThunderstore _web = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "repo-" + Guid.NewGuid().ToString("N")[..10]);
    private PluginManager? _manager;

    public RepoThunderstoreTests()
    {
        _web.AddPackage("BepInEx", "BepInExPack", "5.4.2305", [], FakeThunderstore.Zip(
            ("BepInExPack/BepInEx/core/BepInEx.dll", "bepinex"),
            ("BepInExPack/BepInEx/config/BepInEx.cfg", "[Logging]"),
            ("BepInExPack/winhttp.dll", "doorstop-from-pack"),
            ("BepInExPack/doorstop_config.ini", "[General]"),
            ("manifest.json", "{}"), ("icon.png", "png"), ("README.md", "readme")), ["Libraries"]);
        _web.AddPackage("Zehs", "REPOLib", "4.3.0", ["BepInEx-BepInExPack-5.4.2305"], FakeThunderstore.Zip(
            ("plugins/REPOLib.dll", "repolib"), ("manifest.json", "{}"), ("README.md", "r")), ["Libraries"]);
        _web.AddPackage("Test", "CoolMod", "1.2.0", ["BepInEx-BepInExPack-5.4.2305", "Zehs-REPOLib-4.3.0"], FakeThunderstore.Zip(
            ("CoolMod.dll", "cool"), ("config/Test.CoolMod.cfg", "x=1"), ("manifest.json", "{}")), ["Client-side"], description: "A very cool mod");
        _web.AddPackage("Evil", "Redirector", "1.0.0", [], FakeThunderstore.Zip(("x.dll", "x")), downloadRedirectOverride: "https://evil.example.com/payload.zip");
        _web.Publish();
    }

    private (ModItApp Core, PluginGameIntegrations Games, PluginModSources Sources, string GameDir) Start(string home)
    {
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
        var games = new PluginGameIntegrations(_manager);
        var sources = new PluginModSources(_manager);
        games.RefreshAsync().GetAwaiter().GetResult();
        sources.RefreshAsync().GetAwaiter().GetResult();

        var gameDir = Path.Combine(_root, "steam", "steamapps", "common", "REPO");
        if (!Directory.Exists(gameDir))
        {
            Directory.CreateDirectory(gameDir);
            File.WriteAllText(Path.Combine(gameDir, "REPO.exe"), "game");
            File.WriteAllText(Path.Combine(gameDir, "winhttp.dll"), "ORIGINAL loader left by another mod manager");
        }

        var core = ModItApp.Open(home, PlatformFactory.CreateForCurrentOs(), integrations: games,
            services: new ModItServices { Sources = sources, Stores = new WindowsGameStores(Path.Combine(_root, "steam")) });
        return (core, games, sources, gameDir);
    }

    private void WriteFakeSteamManifest()
    {
        var apps = Path.Combine(_root, "steam", "steamapps");
        Directory.CreateDirectory(apps);
        File.WriteAllText(Path.Combine(apps, "appmanifest_3241660.acf"), "\"AppState\"\n{\n\t\"appid\"\t\t\"3241660\"\n\t\"installdir\"\t\t\"REPO\"\n}\n");
    }

    [Fact]
    public async Task InstallFromThunderstore_ResolvesDependencies_LaysOutBepInEx_AndRestoresOriginals()
    {
        var home = Path.Combine(_root, "home");
        var (core, games, sources, gameDir) = Start(home);
        WriteFakeSteamManifest();

        var repo = Assert.Single(games.GameTypes, t => t.PluginId == "modit.game.repo");
        Assert.Equal("3241660", repo.SteamAppId);
        Assert.Equal("steam://rungameid/3241660", repo.LaunchUri);
        Assert.Equal(gameDir, core.Stores.FindSteamApp("3241660"));
        Assert.Single(sources.SourcesFor(repo.Key), s => s.PluginId == "modit.source.thunderstore");

        var before = Snapshot(gameDir);
        core.AddGame(repo, "R.E.P.O.", gameDir, "repo");
        core.CreateProfile("repo", "Main");

        var results = core.Sources.Search("modit.source.thunderstore", repo.Key, "cool", 10, CancellationToken.None);
        var cool = Assert.Single(results);
        Assert.Equal("Test-CoolMod", cool.PackageId);
        Assert.Contains("Client-side", cool.Categories);
        Assert.Equal(4, core.Sources.Search("modit.source.thunderstore", repo.Key, "", 10, CancellationToken.None).Count);

        var result = core.InstallFromSource("repo", "modit.source.thunderstore", "Test-CoolMod", addToProfile: "Main");
        Assert.Equal(["BepInEx-BepInExPack", "Zehs-REPOLib", "Test-CoolMod"], result.Steps.Select(s => s.PackageId));
        Assert.True(result.Steps[0].Dependency && result.Steps[1].Dependency && !result.Steps[2].Dependency);
        Assert.Equal(3, _web.Count("gcdn.thunderstore.io/live/repository/"));

        // The Mods tab's cards: each installed mod's name, summary and icon, looked up by package.
        var cards = core.InstalledPackages("repo", "Main");
        Assert.Equal(["BepInEx-BepInExPack", "Test-CoolMod", "Zehs-REPOLib"], cards.Values.Select(p => p.Package.PackageId).Order(StringComparer.Ordinal));
        Assert.Equal(cool.IconUrl, cards.Values.Single(p => p.Package.PackageId == "Test-CoolMod").Package.IconUrl);

        core.DeployAndSettle("repo", "Main");
        // Into Main's root directory (Games\R.E.P.O.\Main\root): Steam's folder isn't touched.
        Assert.Equal(before, Snapshot(gameDir));
        var steamFolder = gameDir;
        gameDir = core.ModlistFolderOf("repo", "Main").Path;
        Assert.Equal("bepinex", File.ReadAllText(Path.Combine(gameDir, "BepInEx", "core", "BepInEx.dll")));
        Assert.Equal("doorstop-from-pack", File.ReadAllText(Path.Combine(gameDir, "winhttp.dll")));
        Assert.Equal("repolib", File.ReadAllText(Path.Combine(gameDir, "BepInEx", "plugins", "Zehs-REPOLib", "REPOLib.dll")));
        Assert.Equal("cool", File.ReadAllText(Path.Combine(gameDir, "BepInEx", "plugins", "Test-CoolMod", "CoolMod.dll")));
        Assert.Equal("x=1", File.ReadAllText(Path.Combine(gameDir, "BepInEx", "config", "Test.CoolMod.cfg")));
        Assert.False(File.Exists(Path.Combine(gameDir, "icon.png")), "package metadata outside BepInExPack/ must not land in the game root");

        // Installing a dependency that's already there downloads nothing.
        var again = core.InstallFromSource("repo", "modit.source.thunderstore", "Zehs-REPOLib", addToProfile: "Main");
        Assert.All(again.Steps, s => Assert.True(s.AlreadyInstalled));
        Assert.Equal(3, _web.Count("gcdn.thunderstore.io/live/repository/"));

        core.Purge("repo");
        Assert.Equal(before, Snapshot(steamFolder));
        Assert.Equal("ORIGINAL loader left by another mod manager", File.ReadAllText(Path.Combine(gameDir, "winhttp.dll"))); // the copy's own back too
        await Task.CompletedTask;
    }

    [Fact]
    public void AnUpdatedThunderstoreMod_ListsItsVersions_AndUpdatesInPlace()
    {
        var home = Path.Combine(_root, "home");
        var (core, games, _, gameDir) = Start(home);
        WriteFakeSteamManifest();
        var repo = Assert.Single(games.GameTypes, t => t.PluginId == "modit.game.repo");
        core.AddGame(repo, "R.E.P.O.", gameDir, "repo");
        core.CreateProfile("repo", "Main");
        core.InstallFromSource("repo", "modit.source.thunderstore", "Test-CoolMod", addToProfile: "Main");

        // The author uploads 1.3.0; checking for updates reads Thunderstore again and sees it.
        _web.AddNewerVersion("Test", "CoolMod", "1.3.0", ["BepInEx-BepInExPack-5.4.2305", "Zehs-REPOLib-4.3.0"],
            FakeThunderstore.Zip(("CoolMod.dll", "cool v2")));
        _web.Publish();
        var latest = core.InstalledPackages("repo", "Main", CancellationToken.None, fresh: true)["Test-CoolMod"].Package.LatestVersion;
        Assert.Equal("1.3.0", LooseVersion.Newer("1.2.0", latest));

        // Version… and Update list the versions, newest first (this used to be empty: "lists no version").
        Assert.Equal(["1.3.0", "1.2.0"], core.ModVersions("repo", "Main", "Test-CoolMod").Choices);
        core.ChangeModVersion("repo", "Main", "Test-CoolMod", "1.3.0");
        Assert.Equal("1.3.0", core.Library.ListProfileMods(core.ResolveProfile("repo", "Main").Id).Single(m => m.ModName == "Test-CoolMod").Version);
        core.DeployAndSettle("repo", "Main");
        Assert.Equal("cool v2", File.ReadAllText(Path.Combine(core.ModlistFolderOf("repo", "Main").Path, "BepInEx", "plugins", "Test-CoolMod", "CoolMod.dll")));
    }

    [Fact]
    public async Task IndexChunks_AreCachedAcrossRestarts()
    {
        var home = Path.Combine(_root, "home");
        var (core, games, _, _) = Start(home);
        var key = games.GameTypes.Single(t => t.PluginId == "modit.game.repo").Key;
        core.Sources.Search("modit.source.thunderstore", key, "", 5, CancellationToken.None);
        await _manager!.DisposeAsync();

        (core, _, _, _) = Start(home);
        core.Sources.Search("modit.source.thunderstore", key, "", 5, CancellationToken.None);
        Assert.Equal(2, _web.Count("package-listing-index"));
        Assert.Equal(1, _web.Count("blob-storage/sha256/")); // second run used the cached, hash-verified chunk
    }

    [Fact]
    public void RedirectToUnlistedHost_IsBlocked()
    {
        var (core, games, _, gameDir) = Start(Path.Combine(_root, "home"));
        var repo = games.GameTypes.Single(t => t.PluginId == "modit.game.repo");
        core.AddGame(repo, "R.E.P.O.", gameDir, "repo");

        var ex = Assert.Throws<ModItException>(() => core.InstallFromSource("repo", "modit.source.thunderstore", "Evil-Redirector"));
        Assert.Contains("evil.example.com", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, _web.Count("evil.example.com"));
        Assert.Contains(_manager!.Audit.Recent("modit.source.thunderstore"), a => a.Outcome == "denied");
    }

    [Fact]
    public void CorruptIndexChunk_IsRejected()
    {
        _web.CorruptChunk = true;
        var (core, games, _, _) = Start(Path.Combine(_root, "home"));
        var key = games.GameTypes.Single(t => t.PluginId == "modit.game.repo").Key;
        var ex = Assert.Throws<ModItException>(() => core.Sources.Search("modit.source.thunderstore", key, "", 5, CancellationToken.None));
        Assert.Contains("integrity", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LocalArchive_NamedLikeAPackage_IsLaidOutForBepInEx_AndUnknownArchivesAreRefused()
    {
        var (core, games, _, gameDir) = Start(Path.Combine(_root, "home"));
        var repo = games.GameTypes.Single(t => t.PluginId == "modit.game.repo");
        core.AddGame(repo, "R.E.P.O.", gameDir, "repo");

        var named = Path.Combine(_root, "SomeOwner-LocalMod-2.0.0.zip");
        File.WriteAllBytes(named, FakeThunderstore.Zip(("LocalMod.dll", "local"), ("manifest.json", "{\"name\":\"LocalMod\",\"version_number\":\"2.0.0\"}")));
        var result = core.InstallMod("repo", named);
        Assert.Equal("SomeOwner-LocalMod", result.Mod.Name);
        Assert.Equal("2.0.0", result.Version.Version);
        Assert.Contains(core.Library.GetStagingFiles(result.Staging.Id), f => f.RelPath == "BepInEx/plugins/SomeOwner-LocalMod/LocalMod.dll");

        var unknown = Path.Combine(_root, "random.zip");
        File.WriteAllBytes(unknown, FakeThunderstore.Zip(("whatever.dll", "?")));
        var ex = Assert.Throws<ModItException>(() => core.InstallMod("repo", unknown));
        Assert.Contains("Thunderstore package", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>A zip of Thunderstore package zips (several mods saved together) installs as one mod per package.</summary>
    [Fact]
    public void ZipOfPackages_InstallsEachPackageSeparately()
    {
        var (core, games, _, gameDir) = Start(Path.Combine(_root, "home"));
        core.AddGame(games.GameTypes.Single(t => t.PluginId == "modit.game.repo"), "R.E.P.O.", gameDir, "repo");
        var a = FakeThunderstore.Zip(("A.dll", "a"), ("manifest.json", "{\"name\":\"ModA\",\"version_number\":\"1.0.0\"}"));
        var b = FakeThunderstore.Zip(("B.dll", "b"), ("manifest.json", "{\"name\":\"ModB\",\"version_number\":\"2.1.0\"}"));
        var collection = Path.Combine(_root, "Friday mods.zip");
        File.WriteAllBytes(collection, FakeThunderstore.Zip(("Owner-ModA-1.0.0.zip", a), ("Owner-ModB-2.1.0.zip", b)));

        var result = core.InstallMods("repo", collection);
        Assert.Empty(result.Failed);
        Assert.Equal(["Owner-ModA 1.0.0", "Owner-ModB 2.1.0"], result.Installed.Select(r => $"{r.Mod.Name} {r.Version.Version}").Order(StringComparer.Ordinal));
        Assert.Contains(core.Library.GetStagingFiles(result.Installed.Single(r => r.Mod.Name == "Owner-ModB").Staging.Id),
            f => f.RelPath == "BepInEx/plugins/Owner-ModB/B.dll");
    }

    private const string ModsYml = """
        - manifestVersion: 1
          name: BepInEx-BepInExPack
          authorName: BepInEx
          dependencies: []
          versionNumber:
            major: 5
            minor: 4
            patch: 2305
          enabled: true
        - manifestVersion: 1
          name: Test-CoolMod
          authorName: Test
          dependencies:
            - BepInEx-BepInExPack-5.4.2305
            - Zehs-REPOLib-4.3.0
          versionNumber:
            major: 1
            minor: 2
            patch: 0
          enabled: false
        """;

    private const string ExportR2x = """
        profileName: Friday night
        mods:
          - name: Zehs-REPOLib
            version:
              major: 4
              minor: 3
              patch: 0
            enabled: true
        """;

    [Fact]
    public void R2modmanProfiles_AreReadByThePlugin_AndImported()
    {
        var (core, games, _, gameDir) = Start(Path.Combine(_root, "home"));
        core.AddGame(games.GameTypes.Single(t => t.PluginId == "modit.game.repo"), "R.E.P.O.", gameDir, "repo");
        Assert.Single(core.Modlists.ForeignImporters("repo"));

        var yml = Path.Combine(_root, "mods.yml");
        File.WriteAllText(yml, ModsYml);
        var profile = core.Modlists.ReadForeignProfile("repo", "modit.source.thunderstore", yml);
        Assert.Equal(["BepInEx-BepInExPack 5.4.2305 True", "Test-CoolMod 1.2.0 False"], profile.Mods.Select(m => $"{m.PackageId} {m.Version} {m.Enabled}"));

        var result = core.Modlists.ImportForeignProfile("repo", "modit.source.thunderstore", profile, "From r2modman");
        Assert.True(result.Complete, string.Join("; ", result.Items.Select(i => $"{i.Key} {i.Outcome} {i.Detail}")));
        var mods = core.Library.ListProfileMods(core.ResolveProfile("repo", "From r2modman").Id);
        Assert.Equal(["BepInEx-BepInExPack", "Zehs-REPOLib", "Test-CoolMod"], mods.Select(m => m.ModName)); // dependency pulled in
        Assert.False(mods.Single(m => m.ModName == "Test-CoolMod").Enabled);

        var r2z = Path.Combine(_root, "friday.r2z");
        File.WriteAllBytes(r2z, FakeThunderstore.Zip(("export.r2x", ExportR2x), ("config/some.cfg", "x=1")));
        var exported = core.Modlists.ReadForeignProfile("repo", "modit.source.thunderstore", r2z);
        Assert.Equal("Friday night", exported.Name);
        Assert.Equal("Zehs-REPOLib 4.3.0", Assert.Single(exported.Mods).PackageId + " " + exported.Mods[0].Version);
    }

    [Fact]
    public void SteamManifestParsing()
    {
        var vdf = "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"C:\\\\Program Files (x86)\\\\Steam\"\n\t}\n\t\"1\"\n\t{\n\t\t\"path\"\t\t\"D:\\\\Games\\\\SteamLibrary\"\n\t}\n}";
        Assert.Equal([@"C:\Program Files (x86)\Steam", @"D:\Games\SteamLibrary"], SteamLibraryParser.ParseLibraryFolders(vdf));
        Assert.Equal("REPO", SteamLibraryParser.ParseInstallDir("\"AppState\"\n{\n\t\"installdir\"\t\t\"REPO\"\n}"));
        Assert.Null(new WindowsGameStores(Path.Combine(_root, "no-steam")).FindSteamApp("3241660"));
        Assert.Null(new WindowsGameStores(Path.Combine(_root, "no-steam")).FindSteamApp("..\\evil"));
    }

    private static SortedDictionary<string, string> Snapshot(string dir) =>
        new(Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(dir, f), File.ReadAllText), StringComparer.OrdinalIgnoreCase);

    public async ValueTask DisposeAsync()
    {
        if (_manager is not null)
        {
            await _manager.DisposeAsync();
        }

        ModIt.Storage.SqliteDatabase.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
