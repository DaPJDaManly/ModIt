using System.Runtime.Versioning;
using ModIt.Core;
using ModIt.Modlists;
using ModIt.Platform.Windows;
using ModIt.Plugins.Host;

namespace ModIt.Plugins.Tests;

/// <summary>
/// Minecraft instances and Modrinth end to end through the real sandboxed plugins, against a fake Modrinth with the
/// real API's shapes: loader/version-filtered search and resolve, dependencies, jars deployed whole, SHA-512 checks,
/// local jars/resource packs/data packs, and .mrpack import.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MinecraftModrinthTests : IAsyncDisposable
{
    private const string Source = "modit.source.modrinth";
    private readonly FakeModrinth _web = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "mc-" + Guid.NewGuid().ToString("N")[..10]);
    private PluginManager? _manager;

    public MinecraftModrinthTests()
    {
        _web.Projects.Add(new("AANobbMI", "sodium", "Sodium", "jellysquid3"));
        _web.Projects.Add(new("P7dR8mSH", "fabric-api", "Fabric API", "modmuss50"));
        _web.Projects.Add(new("gvQqBUqZ", "lithium", "Lithium", "jellysquid3"));
        _web.Versions.Add(new("FAPI0001", "P7dR8mSH", "0.110.0+1.21.1", ["fabric"], ["1.21.1"], "fabric-api-0.110.0+1.21.1.jar", FakeModrinth.Jar("fabric", "fabric-api", "0.110.0"), []));
        _web.Versions.Add(new("SODNEO01", "AANobbMI", "mc1.21.1-0.6.0-neoforge", ["neoforge"], ["1.21.1"], "sodium-neoforge-0.6.0.jar", FakeModrinth.Jar("neoforge", "sodium", "0.6.0"), []));
        _web.Versions.Add(new("SODFAB01", "AANobbMI", "mc1.21.1-0.6.0-fabric", ["fabric", "quilt"], ["1.21.1"], "sodium-fabric-0.6.0.jar", FakeModrinth.Jar("fabric", "sodium", "0.6.0"),
            [("P7dR8mSH", null)]));
        _web.Versions.Add(new("SODFAB20", "AANobbMI", "mc1.20.1-0.5.0-fabric", ["fabric"], ["1.20.1"], "sodium-fabric-0.5.0.jar", FakeModrinth.Jar("fabric", "sodium", "0.5.0"), []));
        _web.Versions.Add(new("LITHFAB1", "gvQqBUqZ", "mc1.21.1-0.14.0", ["fabric"], ["1.21.1"], "lithium-fabric-0.14.0.jar", FakeModrinth.Jar("fabric", "lithium", "0.14.0"), []));
    }

    private (ModItApp Core, GameTypeDescriptor Type, string Instance) Start(string loader = "fabric", string gameVersion = "1.21.1")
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
        var games = new PluginGameIntegrations(_manager);
        var sources = new PluginModSources(_manager);
        games.RefreshAsync().GetAwaiter().GetResult();
        sources.RefreshAsync().GetAwaiter().GetResult();

        var instance = Path.Combine(_root, "instances", "Fabric 1.21.1");
        Directory.CreateDirectory(instance);
        var core = ModItApp.Open(home, PlatformFactory.CreateForCurrentOs(), integrations: games, services: new ModItServices { Sources = sources });
        var type = games.GameTypes.Single(t => t.PluginId == "modit.game.minecraft");
        Assert.EndsWith(Path.Combine("art", "game.png"), type.ArtworkHeader); // pictures shipped in the plugin's own folder
        Assert.True(File.Exists(type.InstanceArtwork));
        Assert.Equal(["loader", "gameVersion", "loaderVersion", "memory"], type.Settings.Select(s => s.Key));
        Assert.Single(sources.SourcesFor(type.Key), s => s.PluginId == "modit.source.modrinth");
        core.AddGame(type, "Fabric 1.21.1", instance, "mc", new Dictionary<string, string> { ["loader"] = loader, ["gameVersion"] = gameVersion });
        core.CreateProfile("mc", "Main");
        return (core, type, instance);
    }

    [Fact]
    public void Search_And_Install_AreFilteredToTheInstance_JarsDeployWhole_AndPurgeEmptiesTheInstance()
    {
        var (core, type, instance) = Start();
        Assert.Equal("fabric", core.SettingsOf("mc")["loader"]);

        var found = core.Sources.Search(Source, type.Key, "sodium", 20, CancellationToken.None, core.SettingsOf("mc"));
        var sodium = Assert.Single(found);
        Assert.Equal("sodium", sodium.PackageId);
        Assert.Contains(_web.Requests, r => r.Contains("search", StringComparison.Ordinal) && Uri.UnescapeDataString(r).Contains("categories:fabric", StringComparison.Ordinal)
                                            && Uri.UnescapeDataString(r).Contains("versions:1.21.1", StringComparison.Ordinal));

        var result = core.InstallFromSource("mc", Source, "sodium", addToProfile: "Main");
        Assert.Equal(["fabric-api 0.110.0+1.21.1", "sodium mc1.21.1-0.6.0-fabric"], result.Steps.Select(s => $"{s.PackageId} {s.Version}"));
        Assert.DoesNotContain(_web.Requests, r => r.Contains("sodium-neoforge", StringComparison.Ordinal) || r.Contains("0.5.0", StringComparison.Ordinal));

        core.DeployAndSettle("mc", "Main");
        var jar = Path.Combine(instance, "mods", "sodium-fabric-0.6.0.jar");
        Assert.Equal(_web.Versions.Single(v => v.Id == "SODFAB01").File, File.ReadAllBytes(jar)); // the jar itself, not its contents
        Assert.True(File.Exists(Path.Combine(instance, "mods", "fabric-api-0.110.0+1.21.1.jar")));
        Assert.False(File.Exists(Path.Combine(instance, "mods", "fabric.mod.json")));
        Assert.Equal(2, PlatformFactory.CreateForCurrentOs().GetHardLinkCount(jar));

        // Installing again reuses what is there.
        Assert.All(core.InstallFromSource("mc", Source, "sodium", addToProfile: "Main").Steps, s => Assert.True(s.AlreadyInstalled));

        core.Purge("mc");
        Assert.Empty(Directory.EnumerateFiles(instance, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void Quilt_Instances_GetFabricBuilds_And_MissingVersions_AreExplained()
    {
        var (core, _, _) = Start("quilt", "1.21.1");
        var result = core.InstallFromSource("mc", Source, "lithium", addToProfile: "Main");
        Assert.Equal("mc1.21.1-0.14.0", Assert.Single(result.Steps).Version);

        // The loader and game version are chosen when the modlist is made; changing them later is ignored.
        core.UpdateGameSettings("mc", new Dictionary<string, string> { ["loader"] = "neoforge", ["gameVersion"] = "1.20.1" });
        Assert.Equal(("quilt", "1.21.1"), (core.SettingsOf("mc")["loader"], core.SettingsOf("mc")["gameVersion"]));
    }

    [Fact]
    public void A_Mod_WithNoBuildForTheInstance_IsExplained()
    {
        var (core, _, _) = Start("neoforge", "1.21.1");
        var ex = Assert.Throws<ModItException>(() => core.InstallFromSource("mc", Source, "lithium"));
        Assert.Contains("neoforge 1.21.1", ex.Message, StringComparison.Ordinal);

        Assert.Throws<ModItException>(() => core.UpdateGameSettings("mc", new Dictionary<string, string> { ["memory"] = "3000" })); // not one of the choices
        Assert.Throws<ModItException>(() => core.UpdateGameSettings("mc", new Dictionary<string, string> { ["javaPath"] = "x" }));
    }

    [Fact]
    public void A_File_ThatDoesntMatchModrinthsSha512_IsDiscarded()
    {
        var (core, _, _) = Start();
        _web.CorruptHashes = true;
        var ex = Assert.Throws<ModItException>(() => core.InstallFromSource("mc", Source, "lithium"));
        Assert.Contains("SHA-512", ex.Message, StringComparison.Ordinal);
        Assert.Empty(core.Library.ListMods(core.ResolveGame("mc").Id));
    }

    /// <summary>
    /// Check dependencies reads each jar's own description through the sandboxed plugin: a requirement only listed in
    /// the jar is found (and fetched from Modrinth by its id), and mods for another Minecraft version or loader are named.
    /// </summary>
    [Fact]
    public void CheckDependencies_ReadsTheJars_FindsMissingWrongVersionAndWrongLoader()
    {
        _web.Projects.Add(new("REESE001", "reeses-sodium-options", "Reese's Sodium Options", "FlashyReese"));
        _web.Versions.Add(new("REESEV01", "REESE001", "1.8.0", ["fabric"], ["1.21.1"], "reeses-sodium-options-1.8.0.jar", FakeModrinth.Jar("fabric", "reeses_sodium_options", "1.8.0"), []));
        var (core, _, _) = Start();
        var dir = Path.Combine(_root, "downloads");
        Directory.CreateDirectory(dir);
        void Add(string file, byte[] bytes)
        {
            var path = Path.Combine(dir, file);
            File.WriteAllBytes(path, bytes);
            var installed = core.InstallMod("mc", path);
            core.AddModToProfile("mc", "Main", installed.Mod.Name);
        }

        Add("sodiumoptionsapi-1.0.10.jar", FakeThunderstore.Zip(("fabric.mod.json",
            """{ "schemaVersion": 1, "id": "sodiumoptionsapi", "name": "Sodium Options API", "version": "1.0.10", "depends": { "reeses_sodium_options": "*", "minecraft": "~1.21.1" } }""")));
        Add("oldmod-1.20.jar", FakeThunderstore.Zip(("fabric.mod.json",
            """{ "schemaVersion": 1, "id": "oldmod", "name": "Old Mod", "version": "2.0", "depends": { "minecraft": "1.20.x" } }""")));
        Add("create-neoforge-6.0.jar", FakeModrinth.Jar("neoforge", "create", "6.0"));

        var report = core.CheckDependencies("mc", "Main");
        Assert.Equal(3, report.Unchecked.Count); // added from files, so no site to ask; their own descriptions were read
        var missing = Assert.Single(report.Missing);
        Assert.Equal(("reeses-sodium-options", "modit.source.modrinth"), (missing.PackageId, missing.Source));
        Assert.Contains("Sodium Options API", missing.Detail, StringComparison.Ordinal);
        Assert.Contains(report.Problems, p => p.Code == "wrong-minecraft" && p.Message.Contains("Old Mod", StringComparison.Ordinal));
        Assert.Contains(report.Problems, p => p.Code == "wrong-loader" && p.Message.Contains("NeoForge", StringComparison.Ordinal));
        Assert.Contains(core.PreviewDeploy("mc", "Main").Generated!.Diagnostics, d => d.Code == "wrong-minecraft"); // shown before deploying too

        core.AddMissingDependencies("mc", "Main", report.Missing);
        var after = core.CheckDependencies("mc", "Main");
        Assert.Empty(after.Missing);
        Assert.DoesNotContain(after.Problems, p => p.Code == "missing-mod");
    }

    /// <summary>The Overview's fix buttons: keep one of two copies, download a missing mod, and change a mod's version.</summary>
    [Fact]
    public void Fixes_KeepOneCopy_DownloadMissing_AndChangeVersion()
    {
        _web.Projects.Add(new("REESE001", "reeses-sodium-options", "Reese's Sodium Options", "FlashyReese"));
        _web.Versions.Add(new("REESEV01", "REESE001", "1.8.0", ["fabric"], ["1.21.1"], "reeses-sodium-options-1.8.0.jar", FakeModrinth.Jar("fabric", "reeses_sodium_options", "1.8.0"), []));
        _web.Versions.Add(new("SODFAB02", "AANobbMI", "mc1.21.1-0.6.1-fabric", ["fabric"], ["1.21.1"], "sodium-fabric-0.6.1.jar", FakeModrinth.Jar("fabric", "sodium", "0.6.1"), [("P7dR8mSH", null)]));
        _web.Versions.Add(new("LITHFAB2", "gvQqBUqZ", "latest-build", ["fabric"], ["1.21.1"], "lithium-fabric-latest.jar", FakeModrinth.Jar("fabric", "lithium", "0.15.0"), [])); // a misleading name
        var (core, _, instance) = Start();
        var dir = Path.Combine(_root, "downloads");
        Directory.CreateDirectory(dir);
        void Add(string file, byte[] bytes, string? name = null)
        {
            var path = Path.Combine(dir, file);
            File.WriteAllBytes(path, bytes);
            core.AddModToProfile("mc", "Main", core.InstallMod("mc", path, name).Mod.Name);
        }

        Add("helper-1.0.jar", FakeModrinth.Jar("fabric", "helper", "1.0"), "helper-old");
        Add("helper-1.1.jar", FakeModrinth.Jar("fabric", "helper", "1.1"), "helper");
        Add("optionsapi.jar", FakeThunderstore.Zip(("fabric.mod.json", """{ "schemaVersion": 1, "id": "sodiumoptionsapi", "name": "Sodium Options API", "version": "1.0", "depends": { "reeses_sodium_options": "*" } }""")));
        core.InstallFromSource("mc", "modit.source.modrinth", "sodium", null, "Main");
        IReadOnlyList<GameDiagnostic> Problems() => core.PreviewDeploy("mc", "Main").Generated!.Diagnostics;

        // Two copies: "Keep 1.1" takes the other out of the profile.
        var dup = Assert.Single(Problems(), d => d.Code == "duplicate-mod");
        var keep = Assert.Single(dup.Actions, a => a.Label == "Keep 1.1");
        Assert.True(core.CanApply("mc", "Main", keep));
        core.ApplyDiagnosticAction("mc", "Main", keep);
        Assert.DoesNotContain(Problems(), d => d.Code == "duplicate-mod");
        Assert.DoesNotContain(core.Library.ListProfileMods(core.ResolveProfile("mc", "Main").Id), m => m.ModName == "helper-old");
        Assert.False(core.CanApply("mc", "Main", keep)); // done: no longer applies

        // Missing: "Download reeses_sodium_options" finds it on Modrinth under its page name.
        var download = Problems().Single(d => d.Code == "missing-mod").Actions[0];
        Assert.Equal("install", download.Kind);
        core.ApplyDiagnosticAction("mc", "Main", download);
        Assert.DoesNotContain(Problems(), d => d.Code == "missing-mod");

        // Change version: the versions Modrinth has for this instance; a mod added from a file can't be changed.
        var change = new GameDiagnosticAction("change-version", "Change Sodium version", ["sodium"], null, "[0.6.0]");
        Assert.True(core.CanApply("mc", "Main", change));
        Assert.Equal(["mc1.21.1-0.6.1-fabric", "mc1.21.1-0.6.0-fabric"], core.VersionChoices("mc", "Main", change).Choices);

        // Recommended version: judged from the version inside each candidate's jar, read with range requests (a few
        // small parts of each file, never the whole of it).
        _web.RangeRequests.Clear();
        _web.Requests.Clear();
        var fits = core.VersionChoices("mc", "Main", change with { Range = "<0.6.1", ModId = "sodium" });
        Assert.Equal(("mc1.21.1-0.6.0-fabric", true), (fits.Recommended, fits.Exact));
        Assert.NotEmpty(_web.RangeRequests);
        Assert.DoesNotContain(_web.Requests, r => r.Contains("cdn.modrinth.com", StringComparison.Ordinal) && !_web.RangeRequests.Contains(r));
        Assert.Equal("mc1.21.1-0.6.1-fabric", core.VersionChoices("mc", "Main", change with { Range = null }).Recommended);
        Assert.Null(core.VersionChoices("mc", "Main", change with { Range = ">=2.0", ModId = "sodium" }).Recommended);

        // A misleading name on the site doesn't matter: Lithium's newest is called "latest-build", but its jar says
        // 0.15.0, which doesn't fit "<0.15".
        core.InstallFromSource("mc", "modit.source.modrinth", "lithium", "mc1.21.1-0.14.0", "Main");
        var lithium = new GameDiagnosticAction("change-version", "Change Lithium version", ["lithium"], "lithium", "<0.15");
        var misleading = core.VersionChoices("mc", "Main", lithium);
        Assert.Equal("latest-build", misleading.Choices[0]);
        Assert.Equal(("mc1.21.1-0.14.0", true), (misleading.Recommended, misleading.Exact));

        // A site that ignores range requests sends small files whole; still exact.
        _web.SupportRanges = false;
        var whole = core.VersionChoices("mc", "Main", lithium);
        Assert.Equal(("mc1.21.1-0.14.0", true), (whole.Recommended, whole.Exact));
        _web.SupportRanges = true;
        Assert.Equal("mc1.21.1-0.6.1-fabric", core.Library.ListProfileMods(core.ResolveProfile("mc", "Main").Id).Single(m => m.ModName == "sodium").Version);
        core.ApplyDiagnosticAction("mc", "Main", change, "mc1.21.1-0.6.0-fabric");
        Assert.Equal("mc1.21.1-0.6.0-fabric", core.Library.ListProfileMods(core.ResolveProfile("mc", "Main").Id).Single(m => m.ModName == "sodium").Version);
        Assert.False(core.CanApply("mc", "Main", change with { Mods = ["helper"] }));
        core.DeployAndSettle("mc", "Main");
        Assert.True(File.Exists(Path.Combine(instance, "mods", "sodium-fabric-0.6.0.jar")));
        Assert.False(File.Exists(Path.Combine(instance, "mods", "helper-1.0.jar")));
    }

    /// <summary>
    /// The instance's server list and options.txt are editable through the plugin; a saved server with a stray space
    /// (Minecraft: "Unknown host") is flagged, and saving removes the space.
    /// </summary>
    [Fact]
    public void ServersAndOptions_AreEditable_AndASpacedAddressIsFlagged()
    {
        var (core, _, instance) = Start();
        File.WriteAllBytes(Path.Combine(instance, "servers.dat"), ServersDat(("Friends", "tj-habits.tun.ply.gg ")));
        File.WriteAllText(Path.Combine(instance, "options.txt"), "version:3955\nfov:0.0\n");
        Directory.CreateDirectory(Path.Combine(instance, "mods"));

        Assert.Equal(["servers", "options"], core.Documents("mc").Select(d => d.Id));
        var servers = core.ReadDocument("mc", "servers");
        Assert.Equal(("Friends", "tj-habits.tun.ply.gg "), (servers[0].A, servers[0].B));
        var warning = Assert.Single(core.PreviewDeploy("mc", "Main").Generated!.Diagnostics, d => d.Code == "server-address");
        Assert.Contains("Friends", warning.Message, StringComparison.Ordinal);

        core.WriteDocument("mc", "servers", [.. servers, new DocumentRow("New", "play.example.com")]);
        Assert.Equal([("Friends", "tj-habits.tun.ply.gg"), ("New", "play.example.com")], core.ReadDocument("mc", "servers").Select(r => (r.A, r.B)));
        Assert.DoesNotContain(core.PreviewDeploy("mc", "Main").Generated!.Diagnostics, d => d.Code == "server-address");

        var options = core.ReadDocument("mc", "options").ToList();
        options[1] = new DocumentRow("fov", "0.5");
        core.WriteDocument("mc", "options", options);
        Assert.Equal("version:3955\nfov:0.5\n", File.ReadAllText(Path.Combine(instance, "options.txt")));
    }

    /// <summary>A servers.dat as Minecraft writes it (uncompressed NBT): a "servers" list of {ip, name}.</summary>
    private static byte[] ServersDat(params (string Name, string Ip)[] servers)
    {
        using var ms = new MemoryStream();
        void Str(string s)
        {
            var b = System.Text.Encoding.UTF8.GetBytes(s);
            ms.WriteByte((byte)(b.Length >> 8));
            ms.WriteByte((byte)b.Length);
            ms.Write(b);
        }

        ms.WriteByte(10);
        Str("");
        ms.WriteByte(9);
        Str("servers");
        ms.WriteByte(10);
        ms.Write([0, 0, 0, (byte)servers.Length]);
        foreach (var (name, ip) in servers)
        {
            ms.WriteByte(8);
            Str("ip");
            Str(ip);
            ms.WriteByte(8);
            Str("name");
            Str(name);
            ms.WriteByte(0);
        }

        ms.WriteByte(0);
        return ms.ToArray();
    }

    /// <summary>
    /// The kinds of file an uploader can choose (Upload Files) put each file where it belongs, even when it couldn't be
    /// told from its contents; and an instance made before the loader version was recorded gets it from the game's log.
    /// </summary>
    [Fact]
    public void FileTypes_PutFilesWhereTheUploaderSaid_AndTheLoaderVersionIsFoundInTheLog()
    {
        var (core, type, instance) = Start();
        Assert.Equal(["mod", "resourcepack", "shader", "config", "bundle"], type.FileTypes.Select(t => t.Id));
        var loaderVersion = type.Settings.Single(s => s.Key == "loaderVersion");
        Assert.False(loaderVersion.Locked); // can be changed later…
        Assert.True(loaderVersion.NeedsSetup); // …which installs that version

        var dir = Path.Combine(_root, "uploads");
        Directory.CreateDirectory(dir);
        // A shader pack inside a wrapper folder: not recognisable from its files, but the uploader said what it is.
        var shader = Path.Combine(dir, "Soft Shadows.zip");
        File.WriteAllBytes(shader, FakeThunderstore.Zip(("Soft Shadows/shaders/final.fsh", "void main() {}")));
        Assert.Throws<ModItException>(() => core.InstallMod("mc", shader));
        core.InstallMod("mc", shader, "Soft Shadows", "1.0", fileType: "shader");
        // Config files: the zip's files are the config folder's.
        var config = Path.Combine(dir, "our-settings.zip");
        File.WriteAllBytes(config, FakeThunderstore.Zip(("sodium-options.json", "{\"quality\":\"fast\"}")));
        core.InstallMod("mc", config, "Our settings", "1.0", fileType: "config");
        core.AddModToProfile("mc", "Main", "Soft Shadows");
        core.AddModToProfile("mc", "Main", "Our settings");
        core.DeployAndSettle("mc", "Main");
        Assert.Equal(File.ReadAllBytes(shader), File.ReadAllBytes(Path.Combine(instance, "shaderpacks", "Soft_Shadows.zip")));
        Assert.Equal("{\"quality\":\"fast\"}", File.ReadAllText(Path.Combine(instance, "config", "sodium-options.json")));

        // Not recorded yet: once the game has run, its log says which loader version it started with.
        Assert.False(core.SettingsOf("mc").ContainsKey("loaderVersion"));
        Directory.CreateDirectory(Path.Combine(instance, "logs"));
        File.WriteAllText(Path.Combine(instance, "logs", "latest.log"), "[12:00:01] [main/INFO]: Loading Minecraft 1.21.1 with Fabric Loader 0.16.9\n");
        core.PreviewDeploy("mc", "Main");
        Assert.Equal("0.16.9", core.SettingsOf("mc")["loaderVersion"]);

        // A value someone chose is never replaced by what the log says.
        core.UpdateGameSettings("mc", new Dictionary<string, string>(core.SettingsOf("mc")) { ["loaderVersion"] = "0.16.10" });
        core.PreviewDeploy("mc", "Main");
        Assert.Equal("0.16.10", core.SettingsOf("mc")["loaderVersion"]);
    }

    /// <summary>
    /// After importing a modlist: a mod built for another loader is swapped for the build made for this one when the site
    /// has it (no asking); a missing mod is found even when its id drops the spaces of its name ("kotlinforforge");
    /// and a shared modlist carries the small files and recommended memory chosen when it was shared.
    /// </summary>
    [Fact]
    public void WrongLoaderMods_AreSwapped_MissingModsFoundByName_AndSharedFilesTravel()
    {
        var (core, type, instance) = Start("neoforge");
        _web.Projects.Add(new("NOISIUM1", "noisium", "Noisium", "Steveplays"));
        _web.Versions.Add(new("NOISNEO1", "NOISIUM1", "2.3.0+mc1.21.1-neoforge", ["neoforge"], ["1.21.1"], "noisium-neoforge-2.3.0.jar", FakeModrinth.Jar("neoforge", "noisium", "2.3.0"), []));
        _web.Versions.Add(new("NOISFAB1", "NOISIUM1", "2.3.0+mc1.21.1-fabric", ["fabric"], ["1.21.1"], "noisium-fabric-2.3.0.jar", FakeModrinth.Jar("fabric", "noisium", "2.3.0"), []));
        core.InstallFromSource("mc", "modit.source.modrinth", "noisium", "2.3.0+mc1.21.1-fabric", "Main"); // the Fabric build, as a list might name it
        var fitted = core.FitModVersions("mc", "Main");
        Assert.Equal(["noisium → 2.3.0+mc1.21.1-neoforge"], fitted);
        Assert.Equal("2.3.0+mc1.21.1-neoforge", core.Library.ListProfileMods(core.ResolveProfile("mc", "Main").Id).Single(m => m.ModName == "noisium").Version);

        _web.Projects.Add(new("ordsPcFz", "kotlin-for-forge", "Kotlin for Forge", "thedarkcolour"));
        _web.Versions.Add(new("KFFNEO01", "ordsPcFz", "5.13.0", ["forge", "neoforge"], ["1.21.1"], "kotlinforforge-5.13.0-all.jar", FakeModrinth.Jar("neoforge", "kotlinforforge", "5.13.0"), []));
        core.ApplyDiagnosticAction("mc", "Main", new GameDiagnosticAction("install", "Download it", [], "kotlinforforge", null));
        Assert.Contains(core.Library.ListProfileMods(core.ResolveProfile("mc", "Main").Id), m => m.ModName == "kotlin-for-forge");

        // Sharing with game options and a recommended memory; importing elsewhere recreates the options.
        File.WriteAllText(Path.Combine(instance, "options.txt"), "fov:0.5\n");
        Directory.CreateDirectory(Path.Combine(instance, "config"));
        File.WriteAllText(Path.Combine(instance, "config", "sodium.json"), "{}");
        var choices = core.Modlists.ShareableFiles("mc");
        Assert.True(choices.Single(c => c.Entry.Path == "options.txt").Exists);
        Assert.False(choices.Single(c => c.Entry.Path == "servers.dat").Exists);
        var file = Path.Combine(_root, "shared.mwlist");
        var list = core.Modlists.Export("mc", "Main", file, "Shared", files: [choices.Single(c => c.Entry.Path == "options.txt").Entry],
            recommended: new Dictionary<string, string> { ["memory"] = "8" });
        Assert.Equal(["instance/options.txt"], ModlistFile.ReadFiles(file).Select(f => f.Name));
        var settings = ModlistService.SettingsIn(ModlistFile.Read(file));
        Assert.Equal(("neoforge", "1.21.1", "8"), (settings["loader"], settings["gameVersion"], settings["memory"]));

        var other = Path.Combine(_root, "instances", "Copy");
        Directory.CreateDirectory(other);
        core.AddGame(type, "Copy", other, "copy", new Dictionary<string, string> { ["loader"] = "neoforge", ["gameVersion"] = "1.21.1" });
        Assert.Equal(1, core.Modlists.ApplySharedFiles("copy", file));
        Assert.Equal("fov:0.5\n", File.ReadAllText(Path.Combine(other, "options.txt")));
        Assert.False(File.Exists(Path.Combine(other, "config", "sodium.json"))); // not chosen, not shared
        Assert.Equal(list.Mods.Count, ModlistFile.Read(file).Mods.Count);
    }

    /// <summary>
    /// Importing a modlist on the PC that shared it reuses the library's files: they keep their real file names (a
    /// bootstrapper like Sinytra Connector is only recognised by its name), every mod is installed, and the Fabric mods
    /// Connector runs aren't reported as needing their NeoForge versions.
    /// </summary>
    [Fact]
    public void ImportReusingLibraryFiles_KeepsFileNames_AndConnectorStillRunsFabricMods()
    {
        var (core, type, _) = Start("neoforge");
        var bundledOnly = FakeThunderstore.Zip(("META-INF/MANIFEST.MF", "Manifest-Version: 1.0\n"), ("META-INF/jarjar/metadata.json", "{}"));
        _web.Projects.Add(new("CONNECT1", "connector", "Sinytra Connector", "Su5eD"));
        _web.Versions.Add(new("CONNV001", "CONNECT1", "2.0.0-beta.17+1.21.1", ["neoforge"], ["1.21.1"], "connector-2.0.0-beta.17+1.21.1-full.jar", bundledOnly, []));
        _web.Projects.Add(new("FABONLY1", "fabriconly", "Fabric Only", "someone"));
        _web.Versions.Add(new("FABONLV1", "FABONLY1", "1.0.0", ["fabric"], ["1.21.1"], "fabriconly-1.0.0.jar", FakeModrinth.Jar("fabric", "fabriconly", "1.0.0"), []));
        core.InstallFromSource("mc", "modit.source.modrinth", "connector", null, "Main");
        core.InstallFromSource("mc", "modit.source.modrinth", "fabriconly", "1.0.0", "Main");
        var file = Path.Combine(_root, "connector.mwlist");
        core.Modlists.Export("mc", "Main", file, "Connector");

        var other = Path.Combine(_root, "instances", "Imported");
        Directory.CreateDirectory(other);
        core.AddGame(type, "Imported", other, "imported", new Dictionary<string, string> { ["loader"] = "neoforge", ["gameVersion"] = "1.21.1" });
        var preview = core.Modlists.Preview(ModlistFile.Read(file));
        Assert.All(preview.Items, i => Assert.Equal(ImportAvailability.InLibrary, i.Availability));
        var result = core.Modlists.Import(preview with { TargetGameId = "imported", GameProblem = null }, "Main");
        Assert.All(result.Items, i => Assert.Equal(ImportOutcome.Installed, i.Outcome));
        Assert.Empty(core.FitModVersions("imported", "Main"));

        core.DeployAndSettle("imported", "Main");
        Assert.Equal(["connector-2.0.0-beta.17+1.21.1-full.jar", "fabriconly-1.0.0.jar"],
            Directory.GetFiles(Path.Combine(other, "mods")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(core.PreviewDeploy("imported", "Main").Generated?.Diagnostics ?? [], d => d.Severity == "error");
    }

    [Fact]
    public void LocalFiles_ModsResourcePacksAndDataPacks()
    {
        var (core, _, instance) = Start();
        var dir = Path.Combine(_root, "downloads");
        Directory.CreateDirectory(dir);

        var neo = Path.Combine(dir, "create-neoforge-6.0.jar");
        File.WriteAllBytes(neo, FakeModrinth.Jar("neoforge", "create", "6.0"));
        var installed = core.InstallMod("mc", neo);
        Assert.Equal("create", installed.Mod.Name);
        Assert.Equal("6.0", installed.Version.Version);
        Assert.Contains(installed.Notes, n => n.Contains("NeoForge mod", StringComparison.Ordinal) && n.Contains("Fabric", StringComparison.Ordinal));

        var pack = Path.Combine(dir, "Faithful 32x.zip");
        File.WriteAllBytes(pack, FakeThunderstore.Zip(("pack.mcmeta", "{\"pack\":{\"pack_format\":34}}"), ("assets/minecraft/textures/block/stone.png", "png")));
        core.InstallMod("mc", pack, "Faithful");
        core.AddModToProfile("mc", "Main", "Faithful");

        var dataPack = Path.Combine(dir, "terralith-datapack.zip");
        File.WriteAllBytes(dataPack, FakeThunderstore.Zip(("pack.mcmeta", "{}"), ("data/terralith/worldgen/x.json", "{}")));
        Assert.Contains("data pack", Assert.Throws<ModItException>(() => core.InstallMod("mc", dataPack)).Message, StringComparison.Ordinal);

        core.DeployAndSettle("mc", "Main");
        Assert.Equal(File.ReadAllBytes(pack), File.ReadAllBytes(Path.Combine(instance, "resourcepacks", "Faithful_32x.zip")));
    }

    /// <summary>
    /// Shader packs and resource packs are browsed and installed like mods (no mod-loader filter), land in their folders,
    /// and results carry pictures the host downloads only from the source's sites and only if they're real images.
    /// </summary>
    [Fact]
    public void ShaderAndResourcePacks_AreBrowsedInstalled_AndPicturesAreChecked()
    {
        _web.Projects.Add(new("SHADER01", "complementary", "Complementary Shaders", "EminGT", "shader"));
        _web.Versions.Add(new("SHADV001", "SHADER01", "r5.2", ["iris", "optifine"], ["1.21.1"], "Complementary_r5.2.zip",
            FakeThunderstore.Zip(("shaders/composite.fsh", "void main(){}"), ("shaders/lang/en_us.lang", "x")), []));
        _web.Projects.Add(new("PACK0001", "faithful", "Faithful 32x", "xMrVizzy", "resourcepack"));
        _web.Versions.Add(new("PACKV001", "PACK0001", "1.21", ["minecraft"], ["1.21.1"], "Faithful-32x.zip",
            FakeThunderstore.Zip(("pack.mcmeta", "{}"), ("assets/minecraft/textures/block/stone.png", "x")), []));
        var (core, _, instance) = Start();
        var source = Assert.Single(core.Sources.SourcesFor("modit.game.minecraft:instance"), s => s.PluginId == Source);
        Assert.Equal(["mod", "shader", "resourcepack", "modpack"], source.ContentTypes);

        var shaders = core.Sources.Search(Source, "modit.game.minecraft:instance", "", 20, CancellationToken.None, core.SourceContext("mc", "shader"));
        var shader = Assert.Single(shaders); // only shader packs, and not filtered by the instance's loader (fabric)
        Assert.Equal("complementary", shader.PackageId);
        Assert.Equal("https://modrinth.com/shader/complementary", shader.WebsiteUrl);
        Assert.Equal(["https://cdn.modrinth.com/data/SHADER01/images/shot.png"], shader.Images);
        Assert.DoesNotContain(core.Sources.Search(Source, "modit.game.minecraft:instance", "", 20, CancellationToken.None, core.SourceContext("mc")), p => p.PackageId == "complementary");

        core.InstallFromSource("mc", Source, "complementary", null, "Main", contentType: "shader");
        core.InstallFromSource("mc", Source, "faithful", null, "Main", contentType: "resourcepack");
        core.DeployAndSettle("mc", "Main");
        Assert.True(File.Exists(Path.Combine(instance, "shaderpacks", "Complementary_r5.2.zip")));
        Assert.True(File.Exists(Path.Combine(instance, "resourcepacks", "Faithful-32x.zip")));

        // Pictures: downloaded once, cached, and only real images from the source's own sites.
        var icon = core.Sources.Image(Source, shader.IconUrl!, CancellationToken.None);
        Assert.NotNull(icon);
        Assert.Equal(FakeModrinth.Png, File.ReadAllBytes(icon));
        var downloads = _web.Count("/icon.png");
        Assert.Equal(icon, core.Sources.Image(Source, shader.IconUrl!, CancellationToken.None));
        Assert.Equal(downloads, _web.Count("/icon.png"));
        _web.NotAnImageUrl = "https://cdn.modrinth.com/data/SHADER01/images/fake.png";
        Assert.Null(core.Sources.Image(Source, _web.NotAnImageUrl, CancellationToken.None));
        Assert.Null(core.Sources.Image(Source, "https://example.com/icon.png", CancellationToken.None)); // not Modrinth's site
        Assert.Null(core.Sources.Image(Source, "http://cdn.modrinth.com/data/SHADER01/icon.png", CancellationToken.None)); // not https
    }

    /// <summary>A zip holding only separate mods and packs installs as one mod each; a zip with configs stays one bundle.</summary>
    [Fact]
    public void ZipOfMods_InstallsEachModSeparately()
    {
        var (core, _, instance) = Start();
        var sodium = FakeModrinth.Jar("fabric", "sodium", "0.6.0");
        var lithium = FakeModrinth.Jar("fabric", "lithium", "0.14.0");
        var pack = FakeThunderstore.Zip(("pack.mcmeta", "{}"), ("assets/minecraft/textures/a.png", "x"));
        var collection = Path.Combine(_root, "My mods.zip");
        Directory.CreateDirectory(_root);
        File.WriteAllBytes(collection, FakeThunderstore.Zip(
            ("My mods/mods/sodium-fabric-0.6.0.jar", sodium), ("My mods/lithium-fabric-0.14.0.jar", lithium), ("My mods/resourcepacks/Cozy.zip", pack)));

        var result = core.InstallMods("mc", collection);
        Assert.Empty(result.Failed);
        Assert.Equal(["Cozy", "lithium", "sodium"], result.Installed.Select(r => r.Mod.Name).Order(StringComparer.Ordinal));
        foreach (var r in result.Installed)
        {
            core.AddModToProfile("mc", "Main", r.Mod.Name);
        }

        core.DeployAndSettle("mc", "Main");
        Assert.True(File.Exists(Path.Combine(instance, "mods", "sodium-fabric-0.6.0.jar")));
        Assert.True(File.Exists(Path.Combine(instance, "mods", "lithium-fabric-0.14.0.jar")));
        Assert.True(File.Exists(Path.Combine(instance, "resourcepacks", "Cozy.zip")));

        // Mods together with their configs belong together: one bundle, as before.
        var bundle = Path.Combine(_root, "With configs.zip");
        File.WriteAllBytes(bundle, FakeThunderstore.Zip(("mods/sodium-fabric-0.6.0.jar", sodium), ("config/sodium-options.json", "{}"u8.ToArray())));
        Assert.Single(core.InstallMods("mc", bundle).Installed);

        // A zip holding only a mods/ folder: its jars land in mods/ (not mods/mods/, not skipped).
        var modsOnly = Path.Combine(_root, "Only mods.zip");
        File.WriteAllBytes(modsOnly, FakeThunderstore.Zip(("mods/sodium-fabric-0.6.0.jar", sodium), ("mods/lithium-fabric-0.14.0.jar", lithium)));
        var bundled = core.InstallMod("mc", modsOnly);
        Assert.Empty(bundled.UnmappedFiles);
        Assert.Equal(["mods/lithium-fabric-0.14.0.jar", "mods/sodium-fabric-0.6.0.jar"],
            core.Library.GetStagingFiles(bundled.Staging.Id).Select(f => f.RelPath).Order(StringComparer.Ordinal));

        // Code that installs one archive as one mod (e.g. modlist imports) is unchanged.
        Assert.Equal("My mods", core.InstallMod("mc", collection).Mod.Name);
    }

    [Fact]
    public void Mrpack_IsReadByThePlugin_AndImported()
    {
        var (core, _, instance) = Start();
        var index = """
            {
              "formatVersion": 1, "game": "minecraft", "versionId": "1.0.0", "name": "Speedy Pack",
              "files": [
                { "path": "mods/sodium-fabric-0.6.0.jar", "hashes": {}, "env": { "client": "required", "server": "unsupported" },
                  "downloads": ["https://cdn.modrinth.com/data/AANobbMI/versions/SODFAB01/sodium-fabric-0.6.0.jar"], "fileSize": 10 },
                { "path": "mods/server-only.jar", "hashes": {}, "env": { "client": "unsupported", "server": "required" },
                  "downloads": ["https://cdn.modrinth.com/data/gvQqBUqZ/versions/LITHFAB1/x.jar"], "fileSize": 10 },
                { "path": "mods/elsewhere.jar", "hashes": {}, "downloads": ["https://github.com/someone/elsewhere/releases/download/1/elsewhere.jar"], "fileSize": 10 }
              ],
              "dependencies": { "minecraft": "1.21.1", "fabric-loader": "0.16.9" }
            }
            """;
        var mrpack = Path.Combine(_root, "Speedy Pack.mrpack");
        // The pack's own files: configs (written into the instance; client-overrides win), an extra mod jar (installed as a mod),
        // and a file the game doesn't use (left out).
        static (string, byte[]) Text(string path, string text) => (path, System.Text.Encoding.UTF8.GetBytes(text));
        File.WriteAllBytes(mrpack, FakeThunderstore.Zip(Text("modrinth.index.json", index), Text("overrides/config/sodium-options.json", "{\"a\":1}"),
            Text("client-overrides/config/sodium-options.json", "{\"a\":2}"), ("overrides/mods/extra-1.0.jar", FakeModrinth.Jar("fabric", "extra", "1.0")),
            Text("overrides/notes/readme.txt", "hello")));

        var importer = Assert.Single(core.Modlists.ForeignImporters("mc"));
        Assert.Contains("*.mrpack", importer.ProfileImportPatterns);
        var profile = core.Modlists.ReadForeignProfile("mc", Source, mrpack);
        Assert.Equal("Speedy Pack", profile.Name);
        Assert.Equal("AANobbMI SODFAB01", Assert.Single(profile.Mods).PackageId + " " + profile.Mods[0].Version);
        Assert.Contains(profile.Notes, n => n.Contains("elsewhere.jar", StringComparison.Ordinal));
        Assert.Equal(["overrides", "client-overrides"], profile.FileFolders);
        Assert.Equal(("fabric", "1.21.1", "0.16.9"), (profile.Settings["loader"], profile.Settings["gameVersion"], profile.Settings["loaderVersion"]));
        Assert.Contains(profile.Notes, n => n.Contains("fabric-loader 0.16.9", StringComparison.Ordinal));

        Assert.Equal(("elsewhere.jar", "https://github.com/someone/elsewhere/releases/download/1/elsewhere.jar"),
            Assert.Single(profile.Unavailable) is var u ? (u.Name, u.Url) : default);
        var result = core.Modlists.ImportForeignProfile("mc", Source, profile, "Speedy");
        Assert.Equal(ModIt.Core.ImportOutcome.Installed, Assert.Single(result.Items, i => i.Key != "elsewhere.jar").Outcome);
        Assert.Equal(ModIt.Core.ImportOutcome.Skipped, Assert.Single(result.Items, i => i.Key == "elsewhere.jar").Outcome);
        var files = Assert.IsType<ModIt.Core.PackFilesResult>(result.PackFiles);
        Assert.Equal((1, 1), (files.Written, files.LeftOut)); // the config written, the readme left out
        Assert.Empty(files.Problems);
        var extra = Assert.Single(files.Mods);
        Assert.Equal("{\"a\":2}", File.ReadAllText(Path.Combine(instance, "config", "sodium-options.json"))); // client-overrides won
        var mods = core.Library.ListProfileMods(core.ResolveProfile("mc", "Speedy").Id).Select(m => m.ModName).ToList();
        Assert.Equal(["fabric-api", "sodium", extra], mods); // named by slug, dependency pulled in; then the pack's own files

        core.DeployAndSettle("mc", "Speedy");
        Assert.True(File.Exists(Path.Combine(instance, "mods", "sodium-fabric-0.6.0.jar")));
        Assert.True(File.Exists(Path.Combine(instance, "mods", "extra-1.0.jar"))); // deployed by ModIt like any mod
        Assert.False(File.Exists(Path.Combine(instance, "notes", "readme.txt")));
    }

    /// <summary>
    /// Get modpacks through the plugin: modpacks are searched (filtered by loader and game version), each build is
    /// listed with what it's made for (newest release first), and the chosen .mrpack is downloaded (the host checks
    /// it against Modrinth's SHA-512, as for any file) and read with its settings and file folders.
    /// </summary>
    [Fact]
    public void Modpacks_AreSearched_ListedWithLabels_AndDownloaded()
    {
        var (core, type, _) = Start();
        var index = """
            {"formatVersion":1,"game":"minecraft","versionId":"2.0","name":"Cozy Pack",
             "files":[{"path":"mods/lithium.jar","hashes":{},"downloads":["https://cdn.modrinth.com/data/gvQqBUqZ/versions/LITHFAB1/lithium-fabric-0.14.0.jar"],"fileSize":10}],
             "dependencies":{"minecraft":"1.21.1","fabric-loader":"0.16.9"}}
            """;
        var pack = FakeThunderstore.Zip(("modrinth.index.json", index), ("overrides/options.txt", "fov:0.5"));
        _web.Projects.Add(new("COZYPAK1", "cozy-pack", "Cozy Pack", "pat", Type: "modpack", Tags: ["adventure", "magic"]));
        _web.Projects.Add(new("QUESTPK1", "quest-pack", "Quest Pack", "sam", Type: "modpack", Tags: ["adventure", "quests"]));
        _web.Versions.Add(new("QUEST001", "QUESTPK1", "1.0", ["fabric"], ["1.21.1"], "quest-pack-1.0.mrpack", pack, []));
        _web.Versions.Add(new("COZY0001", "COZYPAK1", "1.0", ["fabric"], ["1.20.1"], "cozy-pack-1.0.mrpack", pack, []));
        _web.Versions.Add(new("COZY0002", "COZYPAK1", "2.0", ["fabric"], ["1.21.1"], "cozy-pack-2.0.mrpack", pack, []));
        _web.Versions.Add(new("COZY0003", "COZYPAK1", "2.1-beta", ["fabric"], ["1.21.1"], "cozy-pack-2.1.mrpack", pack, [], Type: "beta"));
        var packs = new Dictionary<string, string> { ["contentType"] = "modpack" };
        var source = Assert.Single(core.Sources.SourcesFor(type.Key), s => s.PluginId == Source);
        Assert.Contains("modpack", source.ContentTypes);

        // Search: only modpacks, and only those with a build for the filters.
        Assert.Equal(["Cozy Pack", "Quest Pack"], core.Sources.Search(Source, type.Key, "", 20, default, packs).Select(p => p.Name).Order());
        Assert.Empty(core.Sources.Search(Source, type.Key, "", 20, default, new Dictionary<string, string>(packs) { ["loader"] = "neoforge" }));
        Assert.DoesNotContain(core.Sources.Search(Source, type.Key, "", 20, default), p => p.Name == "Cozy Pack"); // not among mods

        // Modrinth's sort orders and modpack tags are offered; every chosen tag must be on a result, and the sort is passed on.
        var options = source.BrowseOptions["modpack"];
        Assert.Equal(["Relevance", "Downloads", "Follows", "Date published", "Date updated"], options.Sorts.Select(s => s.Label));
        Assert.Equal(["Adventure", "Challenging", "Combat", "Kitchen Sink", "Lightweight", "Magic", "Multiplayer", "Optimization", "Quests", "Technology"],
            options.Tags.Select(t => t.Label));
        List<string> Found(string tags, string sort = "relevance") =>
            core.Sources.Search(Source, type.Key, "", 20, default, new Dictionary<string, string>(packs) { ["tags"] = tags, ["sort"] = sort }).Select(p => p.Name).Order().ToList();
        Assert.Equal(["Cozy Pack", "Quest Pack"], Found("adventure"));
        Assert.Equal(["Cozy Pack"], Found("adventure,magic"));
        Assert.Empty(Found("magic,quests"));
        Assert.Equal(["Cozy Pack", "Quest Pack"], Found("not-a-tag")); // only the site's own tags are used
        Found("adventure", "downloads");
        Assert.Contains(_web.Requests, r => r.Contains("index=downloads", StringComparison.Ordinal));

        // Versions: by id, release first, each saying what it's for.
        var versions = core.Sources.Versions(Source, type.Key, "cozy-pack", default, packs);
        Assert.Equal(["COZY0002", "COZY0001", "COZY0003"], versions.Select(v => v.Version));
        Assert.Equal(["2.0 · Fabric · Minecraft 1.21.1", "1.0 · Fabric · Minecraft 1.20.1", "2.1-beta · Fabric · Minecraft 1.21.1 (beta)"], versions.Select(v => v.Label));

        // Download the chosen build (checked against its SHA-512), then read it as a pack with its settings.
        var folder = Path.Combine(_root, "download");
        Directory.CreateDirectory(folder);
        var release = core.Sources.Resolve(Source, type.Key, "cozy-pack", "COZY0002", default, packs);
        var file = core.Sources.Download(Source, type.Key, release, folder, null, default, packs);
        Assert.EndsWith(".mrpack", file, StringComparison.Ordinal);
        var read = core.Modlists.ReadForeignProfileFor(type.Key, Source, file);
        Assert.Equal(("Cozy Pack", "0.16.9"), (read.Name, read.Settings["loaderVersion"]));
        Assert.Equal(["overrides"], read.FileFolders);
        Assert.Equal(Path.GetFullPath(file), read.SourceArchive);
    }

    /// <summary>
    /// A CurseForge app export: mods are found on Modrinth by slug (confirmed by title) or exact title, only when built
    /// for the pack's loader and version; the rest are named in notes. CurseForge is never contacted.
    /// </summary>
    [Fact]
    public void CurseForgeExport_IsMatchedOnModrinth_AndImported()
    {
        _web.Projects.Add(new("NEOONLY1", "neo-only", "Neo Only", "someone"));
        _web.Versions.Add(new("NEOONLV1", "NEOONLY1", "1.0", ["neoforge"], ["1.21.1"], "neo-only-1.0.jar", FakeModrinth.Jar("neoforge", "neo_only", "1.0"), []));
        _web.Projects.Add(new("IMPOSTR1", "jei", "Totally Different Mod", "someone")); // same slug as a CurseForge mod, different mod
        _web.Versions.Add(new("IMPOSTV1", "IMPOSTR1", "1.0", ["fabric"], ["1.21.1"], "impostor.jar", FakeModrinth.Jar("fabric", "impostor", "1.0"), []));
        // Names the plain title match missed: nested loader tags, and loaders named after the title.
        _web.Projects.Add(new("FERRITE1", "ferrite-core", "FerriteCore", "malte0811"));
        _web.Versions.Add(new("FERRITV1", "FERRITE1", "7.0.2", ["fabric", "neoforge"], ["1.21.1"], "ferritecore-7.0.2.jar", FakeModrinth.Jar("fabric", "ferritecore", "7.0.2"), []));
        _web.Projects.Add(new("CULLING1", "entityculling", "Entity Culling", "tr7zw"));
        _web.Versions.Add(new("CULLINV1", "CULLING1", "1.7.2", ["fabric"], ["1.21.1"], "entityculling-1.7.2.jar", FakeModrinth.Jar("fabric", "entityculling", "1.7.2"), []));
        var (core, _, instance) = Start();

        var manifest = """
            {"minecraft":{"version":"1.21.1","modLoaders":[{"id":"fabric-0.16.9","primary":true}]},
             "manifestType":"minecraftModpack","manifestVersion":1,"name":"Friday Pack","version":"2.0","author":"pat",
             "files":[{"projectID":1,"fileID":11,"required":true},{"projectID":2,"fileID":22,"required":true},
                      {"projectID":3,"fileID":33,"required":true},{"projectID":4,"fileID":44,"required":true},
                      {"projectID":5,"fileID":55,"required":true},{"projectID":6,"fileID":66,"required":true},
                      {"projectID":7,"fileID":77,"required":true},{"projectID":8,"fileID":88,"required":true}],
             "overrides":"overrides"}
            """;
        var modlist = """
            <ul>
            <li><a href="https://www.curseforge.com/minecraft/mc-mods/sodium">Sodium (by jellysquid3)</a></li>
            <li><a href="https://www.curseforge.com/minecraft/mc-mods/lithium-cf">Lithium (by CaffeineMC)</a></li>
            <li><a href="https://www.curseforge.com/minecraft/mc-mods/jei">Just Enough Items (JEI) (by mezz)</a></li>
            <li><a href="https://www.curseforge.com/minecraft/mc-mods/neo-only">Neo Only (by someone)</a></li>
            <li><a href="https://www.curseforge.com/minecraft/mc-mods/ferritecore">FerriteCore ((Neo)Forge) (by malte0811)</a></li>
            <li><a href="https://www.curseforge.com/minecraft/mc-mods/entityculling">Entity Culling Fabric/Forge (by tr7zw)</a></li>
            <li><a href="https://www.curseforge.com/minecraft/texture-packs/faithful-32x">Faithful 32x (by xMrVizzy)</a></li>
            </ul>
            """;
        var zip = Path.Combine(_root, "Friday Pack-2.0.zip");
        File.WriteAllBytes(zip, FakeThunderstore.Zip(("manifest.json", manifest), ("modlist.html", modlist), ("overrides/config/sodium-options.json", "{}")));

        var importer = Assert.Single(core.Modlists.ForeignImporters("mc"));
        Assert.Contains("*.zip", importer.ProfileImportPatterns);
        var profile = core.Modlists.ReadForeignProfile("mc", Source, zip);
        Assert.Equal("Friday Pack", profile.Name);
        Assert.Equal("CurseForge modpack (.zip)", profile.Format);
        Assert.Equal(["sodium", "lithium", "ferrite-core", "entityculling"], profile.Mods.Select(m => m.PackageId)); // jei's Modrinth namesake is a different mod
        Assert.All(profile.Mods, m => Assert.Equal("", m.Version));
        Assert.Contains(profile.Notes, n => n.Contains("found 4 of 6", StringComparison.Ordinal));
        Assert.Equal(
            [
                ("Just Enough Items (JEI)", "Not on Modrinth; download it from CurseForge", "https://www.curseforge.com/minecraft/mc-mods/jei"),
                ("Neo Only", "On Modrinth, but not for fabric 1.21.1", "https://www.curseforge.com/minecraft/mc-mods/neo-only"),
                ("Faithful 32x", "Resource packs, shaders and other extras aren't imported", "https://www.curseforge.com/minecraft/texture-packs/faithful-32x"),
            ],
            profile.Unavailable.Select(u => (u.Name, u.Reason, u.Url)));
        Assert.Contains(profile.Notes, n => n.Contains("3 can't be downloaded automatically", StringComparison.Ordinal));
        Assert.Contains(profile.Notes, n => n.Contains("8 files but modlist.html names only 7", StringComparison.Ordinal));
        Assert.Equal(["overrides"], profile.FileFolders); // its configs are copied when importing
        Assert.Equal(1, core.Modlists.ImportForeignProfile("mc", Source, profile, "Friday files").PackFiles?.Written);
        Assert.True(File.Exists(Path.Combine(instance, "config", "sodium-options.json")));
        Assert.DoesNotContain(_web.Requests, r => r.Contains("curseforge", StringComparison.OrdinalIgnoreCase));

        var result = core.Modlists.ImportForeignProfile("mc", Source, profile, "Friday");
        Assert.Equal(4, result.Items.Count(i => i.Outcome == ModIt.Core.ImportOutcome.Installed));
        Assert.Equal(["Just Enough Items (JEI)", "Neo Only", "Faithful 32x"],
            result.Items.Where(i => i.Outcome == ModIt.Core.ImportOutcome.Skipped).Select(i => i.Key)); // the results list them too
        Assert.False(result.Complete);
        var mods = core.Library.ListProfileMods(core.ResolveProfile("mc", "Friday").Id).Select(m => m.ModName).Order().ToList();
        Assert.Equal(["entityculling", "fabric-api", "ferrite-core", "lithium", "sodium"], mods);
        core.DeployAndSettle("mc", "Friday");
        Assert.True(File.Exists(Path.Combine(instance, "mods", "lithium-fabric-0.14.0.jar")));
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
}
