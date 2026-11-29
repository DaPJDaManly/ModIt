using System.Runtime.Versioning;
using ModIt.Core;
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
        Assert.Equal(["loader", "gameVersion"], type.Settings.Select(s => s.Key));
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

        core.Deploy("mc", "Main");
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

        core.UpdateGameSettings("mc", new Dictionary<string, string> { ["loader"] = "neoforge", ["gameVersion"] = "1.21.1" });
        var ex = Assert.Throws<ModItException>(() => core.InstallFromSource("mc", Source, "lithium"));
        Assert.Contains("neoforge 1.21.1", ex.Message, StringComparison.Ordinal);

        Assert.Throws<ModItException>(() => core.UpdateGameSettings("mc", new Dictionary<string, string> { ["loader"] = "rift" }));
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

        core.Deploy("mc", "Main");
        Assert.Equal(File.ReadAllBytes(pack), File.ReadAllBytes(Path.Combine(instance, "resourcepacks", "Faithful_32x.zip")));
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
        File.WriteAllBytes(mrpack, FakeThunderstore.Zip(("modrinth.index.json", index), ("overrides/config/sodium-options.json", "{}")));

        var importer = Assert.Single(core.Modlists.ForeignImporters("mc"));
        Assert.Contains("*.mrpack", importer.ProfileImportPatterns);
        var profile = core.Modlists.ReadForeignProfile("mc", Source, mrpack);
        Assert.Equal("Speedy Pack", profile.Name);
        Assert.Equal("AANobbMI SODFAB01", Assert.Single(profile.Mods).PackageId + " " + profile.Mods[0].Version);
        Assert.Contains(profile.Notes, n => n.Contains("elsewhere.jar", StringComparison.Ordinal));
        Assert.Contains(profile.Notes, n => n.Contains("overrides", StringComparison.Ordinal));
        Assert.Contains(profile.Notes, n => n.Contains("fabric-loader 0.16.9", StringComparison.Ordinal));

        var result = core.Modlists.ImportForeignProfile("mc", Source, profile, "Speedy");
        Assert.True(result.Complete, string.Join("; ", result.Items.Select(i => $"{i.Key} {i.Outcome} {i.Detail}")));
        var mods = core.Library.ListProfileMods(core.ResolveProfile("mc", "Speedy").Id).Select(m => m.ModName).ToList();
        Assert.Equal(["fabric-api", "sodium"], mods); // named by slug, dependency pulled in

        core.Deploy("mc", "Speedy");
        Assert.True(File.Exists(Path.Combine(instance, "mods", "sodium-fabric-0.6.0.jar")));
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
