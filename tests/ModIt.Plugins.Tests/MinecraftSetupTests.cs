using System.Runtime.Versioning;
using System.Text.Json.Nodes;
using ModIt.Core;
using ModIt.Platform;
using ModIt.Platform.Windows;
using ModIt.Plugins.Host;
using ModIt.Plugins.Protocol;

namespace ModIt.Plugins.Tests;

/// <summary>
/// Minecraft instances ModIt creates itself (Games\Minecraft\, one folder per modlist, sharing runtimes\Minecraft\Install), through the real
/// sandboxed plugin and the host's setup runner, against fake Mojang / Fabric / NeoForge / Modrinth sites.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MinecraftSetupTests : IAsyncDisposable
{
    private const string Plugin = "modit.game.minecraft";
    private readonly FakeModrinth _modrinth = new();
    private readonly FakeMinecraftWeb _web;
    private readonly FakeLauncher _launcher = new();
    private readonly FakeTime _time = new();
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "mcsetup-" + Guid.NewGuid().ToString("N")[..10]);
    private PluginManager? _manager;

    public MinecraftSetupTests()
    {
        _web = new FakeMinecraftWeb(_modrinth);
        _modrinth.Projects.Add(new("AANobbMI", "sodium", "Sodium", "jellysquid3"));
        _modrinth.Versions.Add(new("SODFAB01", "AANobbMI", "mc1.21.1-0.6.0-fabric", ["fabric"], ["1.21.1"], "sodium-fabric-0.6.0.jar", FakeModrinth.Jar("fabric", "sodium", "0.6.0"), []));
    }

    private string Home => Path.Combine(_root, "home");

    private (ModItApp Core, GameTypeDescriptor Type) Start(string? bundledOverride = null)
    {
        _manager = new PluginManager(new PluginHostOptions
        {
            PluginsRoot = Path.Combine(Home, "plugins"),
            DataRoot = Path.Combine(Home, "plugin-data"),
            LogsRoot = Path.Combine(Home, "logs"),
            BundledDirectories = [bundledOverride ?? Path.Combine(AppContext.BaseDirectory, "plugins")],
            Sandbox = new AppContainerSandbox(),
            HttpHandler = _web,
            FileSigner = FakeMinecraftWeb.Signer,
        });
        _manager.InstallBundledAndDiscover();
        var games = new PluginGameIntegrations(_manager);
        var sources = new PluginModSources(_manager);
        games.RefreshAsync().GetAwaiter().GetResult();
        sources.RefreshAsync().GetAwaiter().GetResult();
        var core = ModItApp.Open(Home, PlatformFactory.CreateForCurrentOs(), integrations: games, services: new ModItServices { Sources = sources, Launcher = _launcher, Time = _time });
        return (core, games.GameTypes.Single(t => t.PluginId == Plugin));
    }

    private string Install => Path.Combine(Home, "runtimes", "Minecraft", "Install");

    [Fact]
    public void FabricInstance_IsCreated_WithLauncherJavaLoaderAndProfile_ThenLaunches()
    {
        var (core, type) = Start();
        Assert.Equal("Minecraft", type.ManagedFolder);
        core.CreateManagedGame(type, "Speedy Fabric", "speedy", new Dictionary<string, string> { ["loader"] = "fabric", ["gameVersion"] = "1.21.1" });
        var outcome = core.SetUpManagedGame("speedy");

        var instance = Path.Combine(Home, "Games", "Minecraft", "Speedy Fabric");
        Assert.True(Directory.Exists(instance));
        Assert.Equal(FakeMinecraftWeb.LauncherBytes, File.ReadAllText(Path.Combine(Install, "minecraft.exe")));
        Assert.Equal("fake java", File.ReadAllText(Path.Combine(Install, "java", "java-runtime-delta", "bin", "java.exe")));
        Assert.True(File.Exists(Path.Combine(Install, "java", "java-runtime-delta", "lib", "modules")));
        var versionJson = JsonNode.Parse(File.ReadAllText(Path.Combine(Install, "versions", "fabric-loader-0.16.9-1.21.1", "fabric-loader-0.16.9-1.21.1.json")))!;
        Assert.Equal("1.21.1", (string?)versionJson["inheritsFrom"]); // the stable loader, not the beta listed first

        var id = ModItApp.ManagedInstanceId("speedy");
        var profile = JsonNode.Parse(File.ReadAllText(Path.Combine(Install, "launcher_profiles.json")))!["profiles"]![id]!;
        Assert.Equal("Speedy Fabric", (string?)profile["name"]);
        Assert.Equal("fabric-loader-0.16.9-1.21.1", (string?)profile["lastVersionId"]);
        Assert.Equal(instance, (string?)profile["gameDir"]);
        Assert.Equal(Path.GetFullPath(Path.Combine(Install, "java", "java-runtime-delta", "bin", "javaw.exe")), Path.GetFullPath((string)profile["javaDir"]!));
        Assert.StartsWith("-Xmx4G", (string?)profile["javaArgs"]);
        Assert.Contains(outcome.Notes, n => n.Contains("sign in", StringComparison.Ordinal));
        Assert.DoesNotContain(_web.Requests, r => r.Contains("minecraftforge", StringComparison.Ordinal));

        // The game's own files are already in place, where the launcher looks, so it doesn't fetch them one by one.
        Assert.Equal(FakeMinecraftWeb.ClientJar, File.ReadAllBytes(Path.Combine(Install, "versions", "1.21.1", "1.21.1.jar")));
        Assert.Equal(FakeMinecraftWeb.WindowsLibrary, File.ReadAllBytes(Path.Combine(Install, "libraries", "org", "lwjgl", "lwjgl", "3.3.3", "lwjgl-3.3.3.jar")));
        Assert.False(File.Exists(Path.Combine(Install, "libraries", "org", "mac", "only", "1.0", "only-1.0.jar")));
        Assert.Equal(FakeMinecraftWeb.LogConfig, File.ReadAllBytes(Path.Combine(Install, "assets", "log_configs", "client-1.21.2.xml")));
        Assert.Equal(FakeMinecraftWeb.AssetIndex, File.ReadAllText(Path.Combine(Install, "assets", "indexes", "17.json")));
        foreach (var asset in new[] { FakeMinecraftWeb.Asset1, FakeMinecraftWeb.Asset2 })
        {
            var hash = FakeMinecraftWeb.Sha1(asset);
            Assert.Equal(asset, File.ReadAllBytes(Path.Combine(Install, "assets", "objects", hash[..2], hash)));
        }

        Assert.Equal(2, _web.Count("resources.download.minecraft.net")); // the asset listed twice is fetched once

        // Setting up again downloads nothing that's already there and verified.
        var javaDownloads = _web.Count("piston-data.mojang.com");
        var launcherDownloads = _web.Count("/download/Minecraft.exe");
        core.SetUpManagedGame("speedy");
        Assert.Equal(javaDownloads, _web.Count("piston-data.mojang.com"));
        Assert.Equal(launcherDownloads, _web.Count("/download/Minecraft.exe"));
        Assert.Equal(2, _web.Count("resources.download.minecraft.net"));
        Assert.Equal(1, _web.Count("libraries.minecraft.net"));

        // Play: the launcher opens on ModIt's Install folder with this instance's profile marked most recent.
        File.WriteAllText(Path.Combine(Install, "launcher_profiles.json"),
            File.ReadAllText(Path.Combine(Install, "launcher_profiles.json")).Replace("\"lastUsed\"", "\"lastUsedOld\"", StringComparison.Ordinal));
        Assert.True(core.CanLaunch("speedy"));
        core.Launch("speedy");
        var (program, args) = Assert.Single(_launcher.Started);
        Assert.Equal(Path.Combine(Install, "minecraft.exe"), program);
        Assert.Equal(["--workDir", Install], args);
        var lastUsed = (string?)JsonNode.Parse(File.ReadAllText(Path.Combine(Install, "launcher_profiles.json")))!["profiles"]![id]!["lastUsed"];
        Assert.True(DateTimeOffset.TryParse(lastUsed, out var at) && DateTimeOffset.UtcNow - at < TimeSpan.FromMinutes(1), lastUsed);
    }

    /// <summary>The mod loader version: chosen from the loader's builds when the modlist is made, and recorded at setup.</summary>
    [Fact]
    public void LoaderVersion_IsListed_Chosen_AndRecorded()
    {
        var (core, type) = Start();
        var setting = Assert.Single(type.Settings, s => s.Key == "loaderVersion");
        Assert.False(setting.Locked); // can be changed later
        Assert.True(setting.NeedsSetup); // which installs that version
        Assert.Equal(["loader", "gameVersion"], setting.OptionsFrom);

        // Stable builds first (newest first), then test builds marked "(beta)".
        var options = core.SettingOptions(type, "loaderVersion", new Dictionary<string, string> { ["loader"] = "fabric", ["gameVersion"] = "1.21.1" });
        Assert.Equal([("0.16.9", "0.16.9"), ("0.17.0-beta.1", "0.17.0-beta.1 (beta)")], options);
        Assert.Empty(core.SettingOptions(type, "loaderVersion", new Dictionary<string, string> { ["loader"] = "vanilla", ["gameVersion"] = "1.21.1" }));

        // Chosen at creation; the setup installs that one and records it.
        core.CreateManagedGame(type, "Chosen", "chosen", new Dictionary<string, string> { ["loader"] = "fabric", ["gameVersion"] = "1.21.1", ["loaderVersion"] = "0.16.9" });
        core.SetUpManagedGame("chosen");
        Assert.Equal("0.16.9", core.SettingsOf("chosen")["loaderVersion"]);

        // Not chosen (or not available any more): the newest stable one, recorded so the Overview can show it.
        core.CreateManagedGame(type, "Default", "default", new Dictionary<string, string> { ["loader"] = "fabric", ["gameVersion"] = "1.21.1" });
        Assert.False(core.SettingsOf("default").ContainsKey("loaderVersion"));
        core.SetUpManagedGame("default");
        Assert.Equal("0.16.9", core.SettingsOf("default")["loaderVersion"]);
    }

    [Fact]
    public void Memory_IsSetAtCreation_AndAChangeAppliesAtTheNextPlay_WithoutSettingUpAgain()
    {
        var (core, type) = Start();
        core.CreateManagedGame(type, "Big Pack", "big", new Dictionary<string, string> { ["loader"] = "fabric", ["gameVersion"] = "1.21.1", ["memory"] = "8" });
        core.SetUpManagedGame("big");
        var id = ModItApp.ManagedInstanceId("big");
        string JavaArgs() => (string)JsonNode.Parse(File.ReadAllText(Path.Combine(Install, "launcher_profiles.json")))!["profiles"]![id]!["javaArgs"]!;
        Assert.StartsWith("-Xmx8G ", JavaArgs());

        Assert.True(core.AppliesWhenStarting("big", "memory"));
        Assert.False(core.AppliesWhenStarting("big", "loader"));
        core.UpdateGameSettings("big", new Dictionary<string, string>(core.SettingsOf("big")) { ["memory"] = "6" });
        core.Launch("big");
        Assert.StartsWith("-Xmx6G ", JavaArgs());
        Assert.Throws<ModItException>(() => core.UpdateGameSettings("big", new Dictionary<string, string>(core.SettingsOf("big")) { ["memory"] = "6G -XX:Evil" }));
    }

    [Fact]
    public void Running_LauncherBlocksPlay_UntilItCloses_AndAWindowlessIdleLeftoverIsEnded()
    {
        var (core, type) = Start();
        core.CreateManagedGame(type, "Run Test", "run", new Dictionary<string, string> { ["loader"] = "fabric", ["gameVersion"] = "1.21.1" });
        core.SetUpManagedGame("run");
        Assert.False(core.RunState("run").Running);

        // The launcher is open (it has a window): Play waits.
        var launcherPath = Path.Combine(Install, "game", "MinecraftLauncher.exe");
        _launcher.Running.Add(new RunningProgram(100, launcherPath, HasWindow: true, TimeSpan.FromSeconds(3)));
        _launcher.Running.Add(new RunningProgram(200, @"C:\Elsewhere\Other.exe", HasWindow: false, TimeSpan.Zero)); // not ours
        Assert.True(core.RunState("run").Running);
        Assert.Throws<ModItException>(() => core.Launch("run"));
        _time.Now += TimeSpan.FromMinutes(5);
        Assert.True(core.RunState("run").Running);
        Assert.Empty(_launcher.Ended);

        // The game is loading (no window yet, busy): never ended.
        _launcher.Running[0] = _launcher.Running[0] with { HasWindow = false };
        Assert.True(core.RunState("run").Running);
        _time.Now += TimeSpan.FromSeconds(25);
        _launcher.Running[0] = _launcher.Running[0] with { CpuTime = TimeSpan.FromSeconds(13) };
        Assert.True(core.RunState("run").Running);
        Assert.Empty(_launcher.Ended);

        // The person closed the window but it kept running, idle: ended after the grace period, then Play works.
        _time.Now += TimeSpan.FromSeconds(10);
        Assert.False(core.RunState("run").EndedLeftovers); // still inside the grace period
        _time.Now += TimeSpan.FromSeconds(15);
        var state = core.RunState("run");
        Assert.True(state.EndedLeftovers);
        Assert.False(state.Running);
        Assert.Equal(100, Assert.Single(_launcher.Ended).Id);
        core.Launch("run");
        Assert.Single(_launcher.Started);
    }

    [Fact]
    public void TamperedDownload_IsDiscarded_AndTheInstanceCanBeRepaired()
    {
        var (core, type) = Start();
        _web.CorruptJava = true;
        core.CreateManagedGame(type, "Broken", "broken", new Dictionary<string, string> { ["loader"] = "fabric", ["gameVersion"] = "1.21.1" });
        var ex = Assert.Throws<ModItException>(() => core.SetUpManagedGame("broken"));
        Assert.Contains("didn't match its published hash", ex.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(Install, "java", "java-runtime-delta", "bin", "java.exe")));
        Assert.False(core.CanLaunch("broken"));

        _web.CorruptJava = false;
        core.SetUpManagedGame("broken"); // Repair
        Assert.True(core.CanLaunch("broken"));
    }

    [Fact]
    public void NeoForge_RunsItsInstallerWithTheVerifiedJava_AndSkipsItOnceInstalled()
    {
        // The "Java" served is a real Windows program (where.exe), so the run step really runs; it rejects the
        // installer's arguments, which proves the installer was started and that a failing installer is reported.
        _web.JavaExe = File.ReadAllBytes(Path.Combine(Environment.SystemDirectory, "where.exe"));
        var (core, type) = Start();
        core.CreateManagedGame(type, "Neo", "neo", new Dictionary<string, string> { ["loader"] = "neoforge", ["gameVersion"] = "1.21.1" });
        var ex = Assert.Throws<ModItException>(() => core.SetUpManagedGame("neo"));
        Assert.Contains("Installing NeoForge failed (exit code", ex.Message, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(Install, "installers", "neoforge-21.1.77-installer.jar"))); // newest stable for 1.21.1, not 21.10 or the beta
        Assert.True(File.Exists(Path.Combine(Install, "launcher_profiles.json"))); // created before the installer, which needs it
        Assert.Contains("--installClient=", File.ReadAllText(Path.Combine(Install, "logs", "modit-setup.log")), StringComparison.Ordinal);

        // Once the loader's version exists, the installer isn't run again.
        var versionDir = Path.Combine(Install, "versions", "neoforge-21.1.77");
        Directory.CreateDirectory(versionDir);
        File.WriteAllText(Path.Combine(versionDir, "neoforge-21.1.77.json"), "{}");
        core.SetUpManagedGame("neo");
        var profile = JsonNode.Parse(File.ReadAllText(Path.Combine(Install, "launcher_profiles.json")))!["profiles"]![ModItApp.ManagedInstanceId("neo")]!;
        Assert.Equal("neoforge-21.1.77", (string?)profile["lastVersionId"]);
    }

    [Fact]
    public void Modpack_BecomesANewInstance_WithItsLoaderVersionAndMods()
    {
        var (core, type) = Start();
        var index = """
            {"formatVersion":1,"game":"minecraft","versionId":"1.0","name":"Speedy Pack",
             "files":[{"path":"mods/sodium.jar","hashes":{},"downloads":["https://cdn.modrinth.com/data/AANobbMI/versions/SODFAB01/sodium-fabric-0.6.0.jar"],"fileSize":1}],
             "dependencies":{"minecraft":"1.21.1","fabric-loader":"0.16.9"}}
            """;
        var mrpack = Path.Combine(_root, "Speedy Pack.mrpack");
        Directory.CreateDirectory(_root);
        File.WriteAllBytes(mrpack, FakeThunderstore.Zip(("modrinth.index.json", index)));

        var importer = Assert.Single(core.Modlists.ForeignImportersFor(type));
        var pack = core.Modlists.ReadForeignProfileFor(type.Key, importer.PluginId, mrpack);
        Assert.Equal("fabric", pack.Settings["loader"]);
        Assert.Equal("1.21.1", pack.Settings["gameVersion"]);

        core.CreateManagedGame(type, pack.Name!, "speedy-pack", pack.Settings);
        core.SetUpManagedGame("speedy-pack");
        var result = core.Modlists.ImportForeignProfile("speedy-pack", importer.PluginId, pack, "Main");
        Assert.True(result.Complete);
        core.DeployAndSettle("speedy-pack", "Main");
        Assert.True(File.Exists(Path.Combine(Home, "Games", "Minecraft", "Speedy Pack", "mods", "sodium-fabric-0.6.0.jar")));
        Assert.Equal("fabric", core.SettingsOf("speedy-pack")["loader"]);
    }

    /// <summary>
    /// Deleting a modlist: with its folder (and its launcher profile), or keeping the folder with ModIt's files taken out.
    /// A folder ModIt didn't create is never deleted.
    /// </summary>
    [Fact]
    public void Modlists_CanBeDeleted_WithOrWithoutTheirFolder()
    {
        var (core, type) = Start();
        var settings = new Dictionary<string, string> { ["loader"] = "fabric", ["gameVersion"] = "1.21.1" };
        core.CreateManagedGame(type, "Gone", "gone", settings);
        core.SetUpManagedGame("gone");
        core.CreateManagedGame(type, "Kept", "kept", settings);
        core.SetUpManagedGame("kept");
        core.CreateProfile("kept", "Main");
        var jar = Path.Combine(_root, "sodium-fabric-0.6.0.jar");
        File.WriteAllBytes(jar, FakeModrinth.Jar("fabric", "sodium", "0.6.0"));
        core.InstallMod("kept", jar);
        core.AddModToProfile("kept", "Main", "sodium");
        core.DeployAndSettle("kept", "Main");
        var instances = Path.Combine(Home, "Games", "Minecraft");
        File.WriteAllText(Path.Combine(instances, "Kept", "options.txt"), "the player's own file");
        Assert.True(File.Exists(Path.Combine(instances, "Kept", "mods", "sodium-fabric-0.6.0.jar")));

        core.RemoveGame("gone", deleteFolder: true);
        Assert.False(Directory.Exists(Path.Combine(instances, "Gone")));
        Assert.Null(core.Library.FindGame("gone"));
        var profiles = JsonNode.Parse(File.ReadAllText(Path.Combine(Install, "launcher_profiles.json")))!["profiles"]!.AsObject();
        Assert.False(profiles.ContainsKey(ModItApp.ManagedInstanceId("gone")));
        Assert.True(profiles.ContainsKey(ModItApp.ManagedInstanceId("kept")));
        Assert.True(File.Exists(Path.Combine(Install, "minecraft.exe"))); // shared by the other modlists

        core.RemoveGame("kept", deleteFolder: false);
        Assert.Null(core.Library.FindGame("kept"));
        Assert.False(File.Exists(Path.Combine(instances, "Kept", "mods", "sodium-fabric-0.6.0.jar"))); // ModIt's files taken out
        Assert.Equal("the player's own file", File.ReadAllText(Path.Combine(instances, "Kept", "options.txt")));

        var own = Path.Combine(_root, "my-own-instance");
        Directory.CreateDirectory(own);
        core.AddGame(type, "Mine", own, "mine", settings);
        Assert.Contains("wasn't created by ModIt", Assert.Throws<ModItException>(() => core.RemoveGame("mine", deleteFolder: true)).Message, StringComparison.Ordinal);
        Assert.True(Directory.Exists(own));
        Assert.NotNull(core.Library.FindGame("mine"));
    }

    /// <summary>
    /// The game's own title art comes from what the launcher downloaded: the panorama via the asset index and the logo
    /// from the newest game jar. Before that there's none (the plugin's own picture is shown); fakes are refused.
    /// </summary>
    [Fact]
    public async Task OfficialTitleArt_IsReadFromTheGamesOwnFiles()
    {
        var (core, type) = Start();
        Assert.True(type.ArtworkFromGameFiles);
        Directory.CreateDirectory(Install);
        File.WriteAllText(Path.Combine(Install, "launcher_msa_credentials.bin"), "secret"); // never shown to the plugin
        Assert.Null(core.OfficialArtwork(type)); // nothing downloaded yet

        static byte[] Png(byte tag) => [.. MinecraftSetupTests.PngHeader, tag];
        var panorama = Png(1);
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(panorama));
        Directory.CreateDirectory(Path.Combine(Install, "assets", "indexes"));
        File.WriteAllText(Path.Combine(Install, "assets", "indexes", "17.json"),
            new JsonObject { ["objects"] = new JsonObject { ["minecraft/textures/gui/title/background/panorama_0.png"] = new JsonObject { ["hash"] = hash, ["size"] = panorama.Length } } }.ToJsonString());
        Directory.CreateDirectory(Path.Combine(Install, "assets", "objects", hash[..2]));
        File.WriteAllBytes(Path.Combine(Install, "assets", "objects", hash[..2], hash), panorama);
        Directory.CreateDirectory(Path.Combine(Install, "versions", "1.21.1"));
        File.WriteAllBytes(Path.Combine(Install, "versions", "1.21.1", "1.21.1.jar"), FakeThunderstore.Zip(
            ("assets/minecraft/textures/gui/title/minecraft.png", Png(2)), ("assets/minecraft/textures/gui/title/edition.png", Png(3))));
        Directory.CreateDirectory(Path.Combine(Install, "versions", "fabric-loader-0.16.9-1.21.1")); // a loader version: no jar

        // A fresh look (the result is remembered for a couple of minutes).
        await _manager!.DisposeAsync();
        (core, type) = Start();
        var art = core.OfficialArtwork(type);
        Assert.NotNull(art);
        Assert.Equal(panorama, File.ReadAllBytes(art.Header!));
        Assert.Equal(Png(2), File.ReadAllBytes(art.Logo!));
        Assert.Equal(Png(3), File.ReadAllBytes(art.Subtitle!));
        Assert.StartsWith(Path.Combine(Home, "plugin-data"), art.Header); // cached copies, not the game's files
    }

    /// <summary>The 8-byte PNG signature plus a little more, enough for ModIt's image check.</summary>
    internal static readonly byte[] PngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13];

    /// <summary>The host refuses plans that leave its folders, use other sites, skip verification or run unverified programs.</summary>
    [Fact]
    public void HostRefusesUnsafeSetupPlans()
    {
        Start();
        var install = Path.Combine(_root, "install");
        var instance = Path.Combine(_root, "instance");
        Directory.CreateDirectory(install);
        Directory.CreateDirectory(instance);
        var runner = () => new GameSetupRunner(_manager!, Plugin, install, instance, null);
        static GameSetupResult Plan(params SetupStepDto[] steps) => new() { Steps = steps };
        var good = new SetupStepDto { Kind = "writeText", Target = new PathRefDto("install", "ok.txt"), Text = "ok" };

        foreach (var (bad, why) in new (GameSetupResult Plan, string Why)[]
                 {
                     (Plan(good, new SetupStepDto { Kind = "writeText", Target = new PathRefDto("install", "../escape.txt"), Text = "x" }), "isn't a plain relative path"),
                     (Plan(good, new SetupStepDto { Kind = "writeText", Target = new PathRefDto("install", "C:/Windows/x.txt"), Text = "x" }), "isn't a plain relative path"),
                     (Plan(good, new SetupStepDto { Kind = "writeText", Target = new PathRefDto("system", "x.txt"), Text = "x" }), "unknown folder"),
                     (Plan(good, new SetupStepDto { Kind = "download", Url = "https://evil.example/x.exe", Target = new PathRefDto("install", "x.exe"), Sha1 = new string('a', 40) }), "isn't allowed to use"),
                     (Plan(good, new SetupStepDto { Kind = "download", Url = "http://piston-data.mojang.com/x.exe", Target = new PathRefDto("install", "x.exe"), Sha1 = new string('a', 40) }), "isn't allowed to use"),
                     (Plan(good, new SetupStepDto { Kind = "download", Url = "https://piston-data.mojang.com/x.exe", Target = new PathRefDto("install", "x.exe") }), "published hash or the expected signer"),
                     (Plan(good, new SetupStepDto { Kind = "delete", Target = new PathRefDto("install", "x") }), "unknown step"),
                 })
        {
            var ex = Assert.Throws<ModItException>(() => runner().Run(bad, CancellationToken.None));
            Assert.Contains(why, ex.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(install, "ok.txt")), "nothing may run when any step is invalid");
        }

        // A program the plan didn't download and verify is never run, even if it exists in the folder.
        File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), Path.Combine(install, "tool.exe"));
        var run = Assert.Throws<ModItException>(() => runner().Run(Plan(new SetupStepDto { Kind = "run", Program = new PathRefDto("install", "tool.exe"), Args = [] }), CancellationToken.None));
        Assert.Contains("didn't download and verify", run.Message, StringComparison.Ordinal);

        // A verified file that a later step overwrites is no longer trusted as a program.
        var swap = Plan(
            new SetupStepDto { Kind = "download", Url = "https://launcher.mojang.com/download/Minecraft.exe", Target = new PathRefDto("install", "launcher.exe"), Signers = ["Mojang AB"] },
            new SetupStepDto { Kind = "writeText", Target = new PathRefDto("install", "launcher.exe"), Text = "replaced" },
            new SetupStepDto { Kind = "run", Program = new PathRefDto("install", "launcher.exe") });
        Assert.Contains("didn't download and verify", Assert.Throws<ModItException>(() => runner().Run(swap, CancellationToken.None)).Message, StringComparison.Ordinal);

        // A launch program must be one the plan verified.
        var launch = new GameSetupResult { Steps = [], Launch = new LaunchDto { Program = new PathRefDto("install", "tool.exe") } };
        Assert.Contains("didn't download and verify", Assert.Throws<ModItException>(() => runner().Run(launch, CancellationToken.None)).Message, StringComparison.Ordinal);
    }

    /// <summary>A newer ModIt-made plugin gets only the permissions its earlier version didn't ask for; ones the user turned off stay off.</summary>
    [Fact]
    public async Task PluginUpdate_GrantsOnlyNewlyRequestedPermissions()
    {
        var oldBundle = Path.Combine(_root, "old-bundle");
        var source = Path.Combine(AppContext.BaseDirectory, "plugins", "ModIt.Game.Minecraft");
        var target = Path.Combine(oldBundle, "ModIt.Game.Minecraft");
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest);
        }

        var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(target, "plugin.json")))!;
        manifest["version"] = "1.0.0";
        manifest["permissions"] = new JsonArray(new JsonObject { ["name"] = "fs.archive.read", ["reason"] = "read mods" });
        File.WriteAllText(Path.Combine(target, "plugin.json"), manifest.ToJsonString());

        Start(oldBundle);
        await _manager!.SetPermissionAsync(Plugin, "fs.archive.read", false); // the user turned this off
        await _manager.DisposeAsync();
        _manager = null;

        Start();
        var granted = _manager!.Get(Plugin)!.Permissions.Where(p => p.Granted).Select(p => p.Name).Order().ToList();
        Assert.Equal(["fs.game.read", "game.setup", "net.http"], granted);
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

    private sealed class FakeLauncher : IUriLauncher
    {
        public List<(string Program, IReadOnlyList<string> Args)> Started { get; } = [];

        /// <summary>What "is running" on this fake PC.</summary>
        public List<RunningProgram> Running { get; } = [];

        public List<RunningProgram> Ended { get; } = [];

        public void Open(Uri uri) => throw new InvalidOperationException("not used");

        public void Start(string program, IReadOnlyList<string> args, string? workingDirectory) => Started.Add((program, args));

        public IReadOnlyList<RunningProgram> ProgramsUnder(string folder) =>
            Running.Where(p => p.Path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList();

        public void End(RunningProgram program)
        {
            Ended.Add(program);
            Running.RemoveAll(p => p.Id == program.Id);
        }
    }

    private sealed class FakeTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
