using System.Runtime.Versioning;
using System.Text;
using ModIt.Core;
using ModIt.Platform.Windows;
using ModIt.Plugins.Host;

namespace ModIt.Plugins.Tests;

/// <summary>
/// Skyrim SE end to end through the real sandboxed game plugin: install mapping (Data, loose, wrapper, SKSE),
/// FOMOD installers, header-based load order, Plugins.txt generation (copied, never linked), diagnostics,
/// and purge back to the original game folder and Plugins.txt. Uses a fake game folder and a fake
/// LocalAppData, never the user's real ones.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SkyrimTests : IAsyncDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "skyrim-" + Guid.NewGuid().ToString("N")[..10]);
    private PluginManager? _manager;
    private readonly RecordingLauncher _launcher = new();

    /// <summary>Records what Play would start (nothing runs).</summary>
    private sealed class RecordingLauncher : ModIt.Platform.IUriLauncher
    {
        public List<string> Started { get; } = [];

        public void Open(Uri uri) => Started.Add(uri.AbsoluteUri);

        public void Start(string program, IReadOnlyList<string> args, string? workingDirectory) => Started.Add(program);
    }

    /// <summary>Writes a minimal plugin with a real TES4 header (flags + MAST subrecords).</summary>
    public static byte[] Plugin(uint flags, params string[] masters)
    {
        using var body = new MemoryStream();
        void Sub(string type, byte[] data)
        {
            body.Write(Encoding.ASCII.GetBytes(type));
            body.Write(BitConverter.GetBytes((ushort)data.Length));
            body.Write(data);
        }

        Sub("HEDR", new byte[12]);
        Sub("CNAM", Encoding.ASCII.GetBytes("test\0"));
        foreach (var m in masters)
        {
            Sub("MAST", Encoding.ASCII.GetBytes(m + "\0"));
            Sub("DATA", new byte[8]);
        }

        using var file = new MemoryStream();
        file.Write("TES4"u8);
        file.Write(BitConverter.GetBytes((uint)body.Length));
        file.Write(BitConverter.GetBytes(flags));
        file.Write(new byte[12]);
        body.Position = 0;
        body.CopyTo(file);
        file.Write("GRUP"u8); // some records follow in a real plugin
        return file.ToArray();
    }

    private static string ZipTo(string path, params (string Name, byte[] Bytes)[] entries)
    {
        using var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create);
        foreach (var (name, bytes) in entries)
        {
            using var s = zip.CreateEntry(name).Open();
            s.Write(bytes);
        }

        return path;
    }

    private static byte[] Text(string s) => Encoding.UTF8.GetBytes(s);

    /// <param name="modlistFolders">Each modlist plays from its own copy of the game folder (Skyrim's default); off: mods go into the game folder.</param>
    private (ModItApp Core, string Game, string Local) Start(bool modlistFolders = false)
    {
        var game = Path.Combine(_root, "Skyrim Special Edition");
        var data = Path.Combine(game, "Data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(game, "SkyrimSE.exe"), "exe");
        File.WriteAllText(Path.Combine(game, "Skyrim.ccc"), "ccBGSSSE001-Fish.esm\r\nccQDRSSE001-SurvivalMode.esl\r\nccNotInstalled.esl\r\n");
        File.WriteAllBytes(Path.Combine(data, "Skyrim.esm"), Plugin(0x81));
        File.WriteAllBytes(Path.Combine(data, "Update.esm"), Plugin(0x81, "Skyrim.esm"));
        File.WriteAllBytes(Path.Combine(data, "ccBGSSSE001-Fish.esm"), Plugin(0x81, "Skyrim.esm"));
        File.WriteAllBytes(Path.Combine(data, "ccQDRSSE001-SurvivalMode.esl"), Plugin(0x281, "Skyrim.esm"));
        File.WriteAllBytes(Path.Combine(data, "UserAdded.esp"), Plugin(0x0, "Skyrim.esm"));
        var localAppData = Path.Combine(_root, "LocalAppData");
        var local = Path.Combine(localAppData, "Skyrim Special Edition");
        Directory.CreateDirectory(local);
        File.WriteAllText(Path.Combine(local, "Plugins.txt"), "# original\r\n*UserAdded.esp\r\n");

        var home = Path.Combine(_root, "home");
        _manager = new PluginManager(new PluginHostOptions
        {
            PluginsRoot = Path.Combine(home, "plugins"),
            DataRoot = Path.Combine(home, "plugin-data"),
            LogsRoot = Path.Combine(home, "logs"),
            BundledDirectories = [Path.Combine(AppContext.BaseDirectory, "plugins")],
            Sandbox = new AppContainerSandbox(),
        });
        _manager.InstallBundledAndDiscover();
        var games = new PluginGameIntegrations(_manager);
        games.RefreshAsync().GetAwaiter().GetResult();
        var core = ModItApp.Open(home, PlatformFactory.CreateForCurrentOs(), integrations: games,
            services: new ModItServices { KnownFolderOverrides = new Dictionary<string, string> { ["LocalAppData"] = localAppData, ["Documents"] = Path.Combine(_root, "Documents") }, Launcher = _launcher });
        var type = games.GameTypes.Single(t => t.PluginId == "modit.game.skyrimse");
        Assert.Equal("489830", type.SteamAppId);
        Assert.True(type.GeneratesFiles);
        Assert.Equal("SkyrimSE.exe", type.ModlistFolder?.Executable);
        Assert.Equal(["Data/*.bsa", "Data/Video/*"], type.ModlistFolder!.Link);
        core.AddGame(type, "Skyrim Special Edition", game, "skyrimse");
        core.CreateProfile("skyrimse", "Main");
        core.SetModlistFolders("skyrimse", modlistFolders);
        return (core, game, local);
    }

    private void Add(ModItApp core, string name, string zip)
    {
        core.InstallMod("skyrimse", zip, name, "1");
        core.AddModToProfile("skyrimse", "Main", name);
    }

    /// <summary>
    /// Found in use: an antivirus removed a mod's library and its stored folder was deleted, and the modlist's page couldn't
    /// load ("Could not find a part of the path …\store\staging…").
    /// </summary>
    [Fact]
    public void AModWhoseStoredFilesAreGone_IsNamed_AndTheModlistStillOpens()
    {
        var (core, _, _) = Start(modlistFolders: true);
        Add(core, "Hair", ZipTo(Path.Combine(_root, "hair.zip"), ("Hair.esp", Plugin(0, "Skyrim.esm")), ("SKSE/Plugins/Hair.dll", Text("library")), ("SKSE/Plugins/Hair.ini", Text("a=1"))));
        Add(core, "Trees", ZipTo(Path.Combine(_root, "trees.zip"), ("Trees.esp", Plugin(0, "Skyrim.esm"))));
        core.DeployAndSettle("skyrimse", "Main");
        var deployed = core.Library.GetDeployedFiles(core.ResolveInstallation("skyrimse").Id).Count;
        var mod = core.Library.ListMods(core.ResolveGame("skyrimse").Id).Single(m => m.Name == "Hair");
        var stored = core.Paths.StagingPath(core.Library.ListStagingsForMod(mod.Id).Single().Uid);
        ModIt.Installation.ContentStore.DeleteDirectoryPublic(stored);

        // The page's checks still work, for the other mods too, and name the mod.
        var preview = core.PreviewDeploy("skyrimse", "Main");
        Assert.Contains(preview.Generated!.Plugins, p => p.Name == "Trees.esp" && p.IsActive);
        Assert.NotEmpty(core.ModInis("skyrimse", "Main"));
        var problem = Assert.Single(core.ModlistAdvice("skyrimse", "Main"), d => d.Code == ModItApp.StoredFilesMissing);
        Assert.Equal(("error", "Hair"), (problem.Severity, problem.ModId));
        Assert.Contains("SKSE/Plugins/Hair.dll", problem.Details, StringComparison.Ordinal);
        var remove = Assert.Single(problem.Actions);
        Assert.True(core.CanApply("skyrimse", "Main", remove));

        // A deploy says why it can't, before it changes anything.
        var refused = Assert.Throws<ModItException>(() => core.DeployAndSettle("skyrimse", "Main"));
        Assert.Contains("files are missing from Hair", refused.Message, StringComparison.Ordinal);
        Assert.Empty(core.FindInterrupted("skyrimse"));
        Assert.Equal(deployed, core.Library.GetDeployedFiles(core.ResolveInstallation("skyrimse").Id).Count);

        // Turned off, or removed with the button: the rest plays, and nothing of the mod stays in the game.
        core.SetModEnabled("skyrimse", "Main", "Hair", false);
        Assert.DoesNotContain(core.ModlistAdvice("skyrimse", "Main"), d => d.Code == ModItApp.StoredFilesMissing);
        core.SetModEnabled("skyrimse", "Main", "Hair", true);
        core.ApplyDiagnosticAction("skyrimse", "Main", remove);
        core.DeployAndSettle("skyrimse", "Main");
        var data = ModItApp.RootsOf(core.ResolveInstallation("skyrimse"))["data"];
        Assert.False(File.Exists(Path.Combine(data, "SKSE", "Plugins", "Hair.dll")));
        Assert.True(File.Exists(Path.Combine(data, "Trees.esp")));
        Assert.False(Directory.Exists(stored)); // never unpacked again on its own
    }

    [Fact]
    public void BehaviourEngines_CanReplaceTheirFiles_AndAFailedRunIsNoticed()
    {
        var (core, _, _) = Start(modlistFolders: true);
        const string Engine = "Nemesis_Engine/Nemesis Unlimited Behavior Engine.exe";
        Add(core, "Engine", ZipTo(Path.Combine(_root, "n.zip"), (Engine, Text("exe")), ("Nemesis_Engine/alternate animation/FNBE.pex", Text("template")),
            ("Nemesis_Engine/Papyrus Compiler/scripts/Actor.psc", Text("s")), ("scripts/Nemesis_AA.pex", Text("s")), ("scripts/Other.pex", Text("s"))));
        Add(core, "Dodge", ZipTo(Path.Combine(_root, "d.zip"), ("Nemesis_Engine/mod/dodge/info.ini", Text("i")),
            ("meshes/actors/character/_1stperson/behaviors/dodge.hkx", Text("b")), ("meshes/actors/character/character assets/skeleton.hkx", Text("k")), ("meshes/actors/character/character assets/skeleton.xml", Text("x")),
            ("meshes/actors/character/character assets/skeleton.nif", Text("n")), ("meshes/actors/character/animations/dodge.hkx", Text("a"))));
        core.DeployAndSettle("skyrimse", "Main");
        var data = Path.Combine(core.ModlistFolderOf("skyrimse", "Main").Path, "Data");
        bool ReadOnly(string file) => File.GetAttributes(Path.Combine(data, file)).HasFlag(FileAttributes.ReadOnly);
        Assert.All(new[] { Engine, "Nemesis_Engine/alternate animation/FNBE.pex", "Nemesis_Engine/Papyrus Compiler/scripts/Actor.psc", "scripts/Nemesis_AA.pex",
            "meshes/actors/character/_1stperson/behaviors/dodge.hkx", "meshes/actors/character/character assets/skeleton.hkx",
            "meshes/actors/character/character assets/skeleton.xml" }, f => Assert.False(ReadOnly(f), f));
        Assert.True(ReadOnly("meshes/actors/character/animations/dodge.hkx")); // the rest stay links to the stored copy
        Assert.True(ReadOnly("scripts/Other.pex"));
        Assert.True(ReadOnly("meshes/actors/character/character assets/skeleton.nif"));

        // What earlier runs left read-only is freed: in the game folder only the engine's kinds of files, and its work folder.
        var work = Path.Combine(_root, "LocalAppData", "Nemesis", "Nemesis_AA_Core.psc");
        Directory.CreateDirectory(Path.GetDirectoryName(work)!);
        foreach (var left in new[] { work, Path.Combine(data, "scripts", "FNIS.pex"), Path.Combine(data, "scripts", "Mine.pex") })
        {
            File.WriteAllText(left, "left");
            File.SetAttributes(left, FileAttributes.ReadOnly);
        }

        var tool = core.Integrations.GameTypes.Single(t => t.PluginId == "modit.game.skyrimse").Tools.Single(t => t.Id == "nemesis");
        core.PrepareForTool("skyrimse", tool);
        Assert.False(File.GetAttributes(work).HasFlag(FileAttributes.ReadOnly));
        Assert.False(ReadOnly("scripts/FNIS.pex"));
        Assert.True(ReadOnly("scripts/Mine.pex"));
        Assert.True(ReadOnly("scripts/Other.pex"));
        File.SetAttributes(Path.Combine(data, "scripts", "Mine.pex"), FileAttributes.Normal);

        // Started, but it made nothing: said until it does.
        List<string> Said() => core.ModlistAdvice("skyrimse", "Main").Select(d => d.Message).ToList();
        core.MarkToolRun("skyrimse", "Main", tool);
        Assert.Equal(["Nemesis Unlimited Behavior Engine was started but didn't make its files. Run it again before you play and check that it ends without an error."], Said());
        File.WriteAllText(Path.Combine(data, "meshes", "animationdatasinglefile.txt"), "made");
        Assert.Empty(Said());

        // Play's check: the skeleton's .xml the engine deleted isn't missed, and putting back another file keeps the engine's work.
        var behaviour = Path.Combine(data, "meshes", "actors", "character", "_1stperson", "behaviors", "dodge.hkx");
        File.WriteAllText(behaviour, "generated");
        File.Delete(Path.Combine(data, "meshes", "actors", "character", "character assets", "skeleton.xml"));
        Assert.Empty(core.MissingDeployedFiles("skyrimse"));
        File.SetAttributes(Path.Combine(data, "scripts", "Other.pex"), FileAttributes.Normal);
        File.Delete(Path.Combine(data, "scripts", "Other.pex"));
        Assert.Equal(["scripts/Other.pex"], core.MissingDeployedFiles("skyrimse"));
        core.Verify("skyrimse", repair: true, keepChanged: true);
        Assert.Empty(core.MissingDeployedFiles("skyrimse"));
        Assert.Equal("generated", File.ReadAllText(behaviour));

        // A run remembered by an older ModIt, without its time, counts when there are files no mod brought.
        var runs = Path.Combine(core.Paths.Home, "tool-runs.json");
        File.WriteAllText(runs, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(runs), @",\s*""behaviours"":\s*\d+", ""));
        Assert.Empty(Said());
        File.Delete(Path.Combine(data, "meshes", "animationdatasinglefile.txt"));
        Assert.Single(Said());
    }

    /// <summary>A .dll with the exports SKSE looks for; versions: what its version data says it's for (null: none).</summary>
    private static byte[] SkseDll(bool query, uint[]? versions, uint independence = 0)
    {
        var file = new byte[0x200 + 0x600];
        void U32(int at, uint v) => BitConverter.GetBytes(v).CopyTo(file, at);
        void U16(int at, ushort v) => BitConverter.GetBytes(v).CopyTo(file, at);
        U16(0, 0x5A4D);
        U32(0x3C, 0x80);
        U32(0x80, 0x4550);
        U16(0x86, 1); // one section
        U16(0x94, 240);
        U16(0x98, 0x20B);
        U32(0x98 + 112, 0x1000);
        U32(0x98 + 116, 0x200);
        const int Section = 0x98 + 240;
        U32(Section + 12, 0x1000);
        U32(Section + 16, 0x600);
        U32(Section + 20, 0x200);
        var names = new List<(string Name, uint Rva)> { ("Other", 0x1300) };
        if (query)
        {
            names.Add(("SKSEPlugin_Query", 0x1300));
        }

        if (versions is not null)
        {
            names.Add(("SKSEPlugin_Version", 0x1200));
            U32(0x400, 1);
            U32(0x400 + 776, independence);
            for (var i = 0; i < versions.Length; i++)
            {
                U32(0x400 + 780 + i * 4, versions[i]);
            }
        }

        U32(0x200 + 24, (uint)names.Count);
        U32(0x200 + 28, 0x1040);
        U32(0x200 + 32, 0x1060);
        U32(0x200 + 36, 0x1080);
        for (var i = 0; i < names.Count; i++)
        {
            U32(0x240 + i * 4, names[i].Rva);
            U32(0x260 + i * 4, (uint)(0x1100 + i * 32));
            U16(0x280 + i * 2, (ushort)i);
            Encoding.ASCII.GetBytes(names[i].Name).CopyTo(file, 0x300 + i * 32);
        }

        return file;
    }

    /// <summary>SKSE plugins for another game version are named before the game is started, from the files themselves.</summary>
    [Fact]
    public void SksePlugins_ForAnotherGameVersion_AreNamedBeforePlaying()
    {
        var (core, _, _) = Start(modlistFolders: true);
        const uint V1170 = 1u << 24 | 6u << 16 | 1170u << 4, V640 = 1u << 24 | 6u << 16 | 640u << 4;
        var a = Path.Combine(_root, "a");
        Directory.CreateDirectory(a);
        Add(core, "Mods", ZipTo(Path.Combine(a, "m.zip"),
            ("SKSE/Plugins/Old.dll", SkseDll(query: true, null)), ("SKSE/Plugins/Exact.dll", SkseDll(false, [V640, V1170])), ("SKSE/Plugins/Other.dll", SkseDll(true, [V640])),
            ("SKSE/Plugins/AnyVersion.dll", SkseDll(true, [], independence: 5)), ("SKSE/Plugins/NotAPlugin.dll", Text("MZ")), ("SKSE/Plugins/sub/Old.dll", SkseDll(true, null))));
        List<string> Wrong() => core.PreviewDeploy("skyrimse", "Main").Generated!.Diagnostics.Where(d => d.Code == "SKY-DLL").Select(d => d.Message).Order(StringComparer.Ordinal).ToList();
        Assert.Empty(Wrong()); // the test's SkyrimSE.exe has no version: nothing is claimed

        core.ReadFileVersion = _ => "1.6.1170";
        Assert.Equal(["Old.dll from Mods isn't made for Skyrim 1.6.1170, so it won't load.", "Other.dll from Mods isn't made for Skyrim 1.6.1170, so it won't load."], Wrong());
        core.ReadFileVersion = _ => "1.5.97";
        Assert.Equal(["Exact.dll from Mods isn't made for Skyrim 1.5.97, so it won't load."], Wrong());
    }

    /// <summary>
    /// SKSE's log and crash logs, through the sandboxed plugin: each .dll that didn't load is matched to its mod with why
    /// and what to do; helper libraries and mods installed since are left alone; the crash names the mod it happened in.
    /// </summary>
    [Fact]
    public void Logs_ExplainDllsThatDidntLoad_AndCrashes()
    {
        var (core, _, _) = Start(modlistFolders: true);
        var a = Path.Combine(_root, "a");
        Directory.CreateDirectory(a);
        Add(core, "Crash Logger", ZipTo(Path.Combine(a, "cl.zip"), ("SKSE/Plugins/CrashLogger.dll", Text("d")), ("SKSE/Plugins/msdia140.dll", Text("d"))));
        Add(core, "JContainers", ZipTo(Path.Combine(a, "jc.zip"), ("SKSE/Plugins/JContainers64.dll", Text("d"))));
        Add(core, "Old Mod", ZipTo(Path.Combine(a, "old.zip"), ("SKSE/Plugins/OldMod.dll", Text("d")), ("SKSE/Plugins/Needs.dll", Text("d")), ("SKSE/Plugins/Runtime.dll", Text("d"))));
        Assert.Equal(GameLogs.None, core.ReadGameLogs("skyrimse", "Main")); // no logs yet
        core.DeployAndSettle("skyrimse", "Main");
        var game = core.ModlistFolderOf("skyrimse", "Main").Path;

        var logs = Path.Combine(_root, "Documents", "My Games", "Skyrim Special Edition", "SKSE");
        Directory.CreateDirectory(logs);
        void Log(string plugins) => File.WriteAllText(Path.Combine(logs, "skse64.log"),
            "SKSE64 runtime: initialize (version = 2.2.6 01064920 01DD9782B556B194, os = 6.2 (9200))\r\n" +
            $"plugin directory = {plugins}\r\n" +
            "checking plugin JContainers64.dll\r\n" +
            "plugin JContainers64.dll (00000001 JContainers64 00000004) disabled, incompatible with current version of the game 0 (handle 0)\r\n" +
            "plugin msdia140.dll (00000000  00000000) no version data 0 (handle 0)\r\n" +
            "plugin OldMod.dll (00000000  00000000) no version data 0 (handle 0)\r\n" +
            "plugin Needs.dll (00000001 Needs 00000001) disabled, address library needs to be updated 0 (handle 0)\r\n" +
            "couldn't load plugin Runtime.dll (Error code 126)\r\n" +
            "plugin NotInThisModlist.dll (00000000  00000000) no version data 0 (handle 0)\r\n" +
            "plugin CrashLogger.dll (00000001 CrashLogger 00000001) loaded correctly (handle 3)\r\n");
        Log(Path.Combine(game, "Data", "SKSE", "Plugins") + "\\");
        File.SetLastWriteTimeUtc(Path.Combine(logs, "skse64.log"), DateTime.UtcNow.AddMinutes(1));

        var read = core.ReadGameLogs("skyrimse", "Main");
        Assert.Equal("Crash Logger", read.CrashLogger);
        Assert.Empty(read.Reports);
        Assert.Equal(
        [
            "Needs.dll needs Address Library for Skyrim 1.6.1170.",
            "JContainers64.dll from JContainers isn't made for Skyrim 1.6.1170, so it won't load.",
            "OldMod.dll from Old Mod isn't made for Skyrim 1.6.1170, so it won't load.",
            "Runtime.dll from Old Mod didn't load: a file it needs is missing.",
        ], read.Diagnostics.Select(d => d.Message));
        Assert.Equal(["install", "open-page"], read.Diagnostics[0].Actions.Select(x => x.Kind));
        Assert.Equal(["change-version", "open-page", "remove"], read.Diagnostics[1].Actions.Select(x => x.Kind));
        Assert.Equal("https://www.nexusmods.com/skyrimspecialedition/mods/16495", read.Diagnostics[1].Actions[1].Url);

        // A crash inside a mod's plugin, after that start.
        const string Crash = "crash-2026-12-28-06-51-20.log";
        File.WriteAllText(Path.Combine(logs, Crash), "CRASH TIME: 2026-12-28 06:51:20\nSkyrim SSE v1.6.1170\n\n" +
            "Unhandled exception \"EXCEPTION_ACCESS_VIOLATION\" at 0x7FFBA6522D2D OldMod.dll+0012D2D\tcmp byte ptr [rax], 0x00\n\n" +
            "POSSIBLE RELEVANT OBJECTS:\n\tRSP+18: (hkbBehaviorGraph*) \"0_Master.hkb\"\n\tRSP+20: (TESNPC*) [0x01] (\"Foo.esp\")\n\tRSP+28: (X*) (\"Skyrim.esm\")\n\n" +
            "CALL STACK ([P]robable / [S]tack scan):\n\t[ 0][P] 0x7FFBA6522D2D OldMod.dll+0012D2D\n\t[ 1][P] 0x7FF716DF4038              SkyrimSE.exe+02F4038 -> 20036+0x188\n\t[ 2][P] 0x7FF716DF4038 JContainers64.dll+02F4038\n\nREGISTERS:\n\tRAX 0x0\n");
        File.SetLastWriteTimeUtc(Path.Combine(logs, Crash), DateTime.UtcNow.AddMinutes(2));
        read = core.ReadGameLogs("skyrimse", "Main");
        var report = Assert.Single(read.Reports);
        Assert.Equal((Crash, "Crash in OldMod.dll (Old Mod)"), (report.File, report.Title));
        Assert.Contains("Also involved: JContainers64.dll (JContainers).", report.Summary, StringComparison.Ordinal);
        Assert.Contains("working with: Foo.esp.", report.Summary, StringComparison.Ordinal);
        Assert.Contains(read.Diagnostics, d => d.Message == "Skyrim's last crash happened in OldMod.dll from Old Mod.");
        Assert.Contains("CRASH TIME", core.ReadGameLog("skyrimse", Crash), StringComparison.Ordinal);
        Assert.Throws<ModItException>(() => core.ReadGameLog("skyrimse", "..\\" + Crash));

        // Started again since without crashing; and a log from another modlist's folder says nothing about this one.
        Log(Path.Combine(_root, "elsewhere", "Data", "SKSE", "Plugins") + "\\");
        File.SetLastWriteTimeUtc(Path.Combine(logs, "skse64.log"), DateTime.UtcNow.AddMinutes(3));
        read = core.ReadGameLogs("skyrimse", "Main");
        Assert.Empty(read.Diagnostics);
        Assert.Single(read.Reports);
    }

    /// <summary>The plugin list: states, places, kinds and problems; turning one off leaves it in Plugins.txt without its *.</summary>
    [Fact]
    public void PluginList_ShowsStates_AndTurnsPluginsOff()
    {
        var (core, _, local) = Start(modlistFolders: true);
        var old = Plugin(0, "Skyrim.esm");
        old[20] = 43;
        Add(core, "Library", ZipTo(Path.Combine(_root, "lib.zip"), ("Library.esm", Plugin(1, "Skyrim.esm"))));
        Add(core, "Quest", ZipTo(Path.Combine(_root, "quest.zip"), ("Quest.esp", Plugin(0, "Skyrim.esm", "Library.esm")), ("Small.esp", Plugin(0x200, "Skyrim.esm"))));
        Add(core, "Classic", ZipTo(Path.Combine(_root, "classic.zip"), ("Classic.esp", old), ("Broken.esp", Text("not a plugin"))));
        Dictionary<string, LoadOrderPlugin> List() => core.PreviewDeploy("skyrimse", "Main").Generated!.Plugins.ToDictionary(p => p.Name);

        var list = List();
        Assert.True(list["Skyrim.esm"] is { IsActive: true, Required: true, Index: "00", Mod: null });
        Assert.True(list["Library.esm"] is { IsActive: true, Required: false, Kind: "Master", Mod: "Library" });
        Assert.True(list["Small.esp"] is { Index: "FE:001", Kind: "Light" }); // after the Creation Club one
        Assert.Equal(["Skyrim.esm", "Library.esm"], list["Quest.esp"].Masters);
        Assert.Empty(list["Quest.esp"].Notes);
        Assert.Equal("warning", Assert.Single(list["Classic.esp"].Notes).Severity);
        Assert.Equal(LoadOrderPlugin.Failed, list["Broken.esp"].State);

        core.SetPluginEnabled("skyrimse", "Main", "library.esm", false);
        core.SetPluginEnabled("skyrimse", "Main", "Skyrim.esm", false); // the game loads it anyway
        list = List();
        Assert.True(list["Library.esm"] is { State: LoadOrderPlugin.Inactive, Index: null });
        Assert.True(list["Skyrim.esm"].IsActive);
        Assert.Equal(("error", "It needs Library.esm, which is turned off. The game will crash on start."), Assert.Single(list["Quest.esp"].Notes));
        Assert.Contains(core.PreviewDeploy("skyrimse", "Main").Generated!.Diagnostics, d => d.Code == "SKY-MISSING-MASTER" && d.Message.Contains("is turned off", StringComparison.Ordinal));
        core.DeployAndSettle("skyrimse", "Main");
        var lines = File.ReadAllLines(Path.Combine(local, "Plugins.txt"));
        Assert.Contains("Library.esm", lines);
        Assert.Contains("*Quest.esp", lines);

        core.SetPluginEnabled("skyrimse", "Main", "Library.esm", true);
        core.DeployAndSettle("skyrimse", "Main");
        Assert.Contains("*Library.esm", File.ReadAllLines(Path.Combine(local, "Plugins.txt")));
    }

    /// <summary>An order LOOT wrote stays through deploys and through another modlist's turn, with new plugins after it.</summary>
    [Fact]
    public void SortedOrder_IsKept_PerModlist_WithNewPluginsLast()
    {
        var (core, _, local) = Start(modlistFolders: true);
        var a = Path.Combine(_root, "a");
        Directory.CreateDirectory(a);
        foreach (var name in new[] { "Aa", "Bb", "Cc" })
        {
            Add(core, name, ZipTo(Path.Combine(a, name + ".zip"), (name + ".esp", Plugin(0, "Skyrim.esm"))));
        }

        core.DeployAndSettle("skyrimse", "Main");
        List<string> Order(string modlist) => core.PreviewDeploy("skyrimse", modlist).Generated!.Order.Where(p => p.Length == 6).Select(p => p[..2]).ToList();
        Assert.Equal(["Aa", "Bb", "Cc"], Order("Main"));

        File.WriteAllText(Path.Combine(local, "Plugins.txt"), "*Cc.esp\n*UserAdded.esp\n*Aa.esp\n*Bb.esp\n"); // as LOOT writes it
        Assert.Equal(["Cc", "Aa", "Bb"], Order("Main"));

        core.CreateProfile("skyrimse", "Other");
        core.AddModToProfile("skyrimse", "Other", "Aa");
        core.AddModToProfile("skyrimse", "Other", "Cc");
        core.DeployAndSettle("skyrimse", "Other");
        Assert.Equal(["Aa", "Cc"], Order("Other"));
        core.InstallMod("skyrimse", ZipTo(Path.Combine(a, "Ab.zip"), ("Ab.esp", Plugin(0, "Skyrim.esm"))), "Ab", "1");
        core.AddModToProfile("skyrimse", "Main", "Ab");
        core.DeployAndSettle("skyrimse", "Main");
        Assert.Equal(["Cc", "Aa", "Bb", "Ab"], Order("Main"));
        Assert.StartsWith("*Cc.esp\n", File.ReadAllText(Path.Combine(local, "Plugins.txt")), StringComparison.Ordinal);

        // Moved in ModIt after that: the user's order counts, before and after the deploy, until the tool sorts again.
        core.SetPluginOrder("skyrimse", "Main", ["Bb.esp", "Ab.esp", "Cc.esp", "Aa.esp"]);
        Assert.Equal(["Bb", "Ab", "Cc", "Aa"], Order("Main"));
        core.DeployAndSettle("skyrimse", "Main");
        Assert.Equal(["Bb", "Ab", "Cc", "Aa"], Order("Main"));
        Assert.Equal(["*Bb.esp", "*Ab.esp", "*Cc.esp", "*Aa.esp"], File.ReadAllLines(Path.Combine(local, "Plugins.txt")).Where(l => l.Length == 7));
        File.WriteAllText(Path.Combine(local, "Plugins.txt"), "*Aa.esp\n*Ab.esp\n*Bb.esp\n*Cc.esp\n");
        Assert.Equal(["Aa", "Ab", "Bb", "Cc"], Order("Main"));
        core.SetPluginOrder("skyrimse", "Main", ["Cc.esp"]); // the others weren't placed
        Assert.Equal("Cc", Order("Main")[0]);
        core.SetPluginOrder("skyrimse", "Main", []);
        Assert.Equal(["Aa", "Ab", "Bb", "Cc"], Order("Main"));
    }

    /// <summary>The user's order never breaks the game's rules: masters first, and a plugin after the ones it needs.</summary>
    [Fact]
    public void PluginOrder_KeepsMastersFirst_AndGameFilesInPlace()
    {
        var (core, _, _) = Start(modlistFolders: true);
        Add(core, "All", ZipTo(Path.Combine(_root, "all.zip"), ("Lib.esm", Plugin(1, "Skyrim.esm")), ("Base.esp", Plugin(0, "Skyrim.esm")),
            ("Patch.esp", Plugin(0, "Skyrim.esm", "Base.esp")), ("Solo.esp", Plugin(0, "Skyrim.esm"))));
        core.SetPluginOrder("skyrimse", "Main", ["Solo.esp", "Patch.esp", "Base.esp", "Lib.esm", "Skyrim.esm"]);
        var plugins = core.PreviewDeploy("skyrimse", "Main").Generated!.Plugins;
        Assert.Equal(["Lib.esm", "Solo.esp", "Base.esp", "Patch.esp"], plugins.Where(p => p.Mod == "All").Select(p => p.Name));
        Assert.True(plugins[0] is { Name: "Skyrim.esm", Movable: false });
        Assert.All(plugins.Where(p => p.Mod == "All"), p => Assert.True(p.Movable));
    }

    [Fact]
    public void Deploy_LaysOutMods_OrdersPlugins_WritesPluginsTxt_AndPurgeRestoresEverything()
    {
        var (core, game, local) = Start(modlistFolders: true);
        var before = Snapshot(game);
        var a = Path.Combine(_root, "a");
        Directory.CreateDirectory(a);

        // Mod priority (lowest first): Patch (depends on Base.esp) < Base < MasterMod < Loose < Broken < SKSE
        Add(core, "Patch", ZipTo(Path.Combine(a, "patch.zip"), ("Data/Patch.esp", Plugin(0, "Skyrim.esm", "Base.esp"))));
        Add(core, "Base", ZipTo(Path.Combine(a, "base.zip"), ("Data/Base.esp", Plugin(0, "Skyrim.esm")), ("readme.txt", Text("hi"))));
        Add(core, "MasterMod", ZipTo(Path.Combine(a, "master.zip"), ("MasterMod_v2/Data/MasterMod.esm", Plugin(0x1, "Skyrim.esm")), ("MasterMod_v2/Data/textures/m.dds", Text("dds"))));
        Add(core, "Loose", ZipTo(Path.Combine(a, "loose.zip"), ("Loose.esl", Plugin(0x200, "Skyrim.esm")), ("meshes/loose.nif", Text("nif"))));
        Add(core, "Broken", ZipTo(Path.Combine(a, "broken.zip"), ("Broken.esp", Plugin(0, "Skyrim.esm", "NotInstalled.esm"))));
        Add(core, "SKSE", ZipTo(Path.Combine(a, "skse.zip"), ("skse64_2_02_06/skse64_loader.exe", Text("loader")),
            ("skse64_2_02_06/skse64_1_6_1170.dll", Text("dll")), ("skse64_2_02_06/Data/Scripts/Actor.pex", Text("pex"))));

        // Install mapping
        var preview = core.PreviewDeploy("skyrimse", "Main");
        Assert.NotNull(preview.Generated);
        var order = preview.Generated!.Order.ToList();
        Assert.Equal(["Skyrim.esm", "Update.esm", "ccBGSSSE001-Fish.esm", "ccQDRSSE001-SurvivalMode.esl"], order.Take(4));
        Assert.True(order.IndexOf("MasterMod.esm") < order.IndexOf("Base.esp"), "masters load before regular plugins");
        Assert.True(order.IndexOf("Base.esp") < order.IndexOf("Patch.esp"), "a plugin's master loads before it even with lower mod priority");
        Assert.Contains(preview.Generated.Diagnostics, d => d.Code == "SKY-MISSING-MASTER" && d.Message.Contains("NotInstalled.esm", StringComparison.Ordinal));
        Assert.Contains(preview.Generated.Diagnostics, d => d.Code == "SKY-UNMANAGED");
        Assert.Contains(preview.Generated.Diagnostics, d => d.Code == "SKY-SKSE-LAUNCH");

        var report = core.DeployAndSettle("skyrimse", "Main");
        Assert.Contains(report.Warnings, w => w.Contains("NotInstalled.esm", StringComparison.Ordinal));

        // Into Main's own copy of the game folder: Steam's folder is untouched, SKSE included.
        Assert.Equal(before, Snapshot(game));
        var steamFolder = game;
        game = core.ModlistFolderOf("skyrimse", "Main").Path;
        Assert.True(File.Exists(Path.Combine(game, "SkyrimSE.exe")));
        var modlistFolder = core.ModlistDirectoryOf("skyrimse", "Main"); // Games\Skyrim Special Edition\Main
        Assert.Equal(Path.Combine(modlistFolder, "root"), game); // its root directory inside it
        Assert.True(Directory.Exists(Path.Combine(modlistFolder, "mods", "SKSE")) && Directory.Exists(Path.Combine(modlistFolder, "overwrite")));
        Assert.Equal(File.ReadAllText(Path.Combine(local, "Plugins.txt")), File.ReadAllText(Path.Combine(modlistFolder, "profiles", "plugins.txt"))); // its own load order

        Assert.True(File.Exists(Path.Combine(game, "Data", "MasterMod.esm")), "wrapper folder + Data folder mapped into Data");
        Assert.True(File.Exists(Path.Combine(game, "Data", "textures", "m.dds")));
        Assert.True(File.Exists(Path.Combine(game, "Data", "meshes", "loose.nif")), "loose archive root maps to Data");
        Assert.True(File.Exists(Path.Combine(game, "skse64_loader.exe")), "SKSE loader goes next to the game executable");
        Assert.True(File.Exists(Path.Combine(game, "Data", "Scripts", "Actor.pex")));
        Assert.False(File.Exists(Path.Combine(game, "Data", "readme.txt")));

        var pluginsTxt = File.ReadAllText(Path.Combine(local, "Plugins.txt"));
        var active = pluginsTxt.Split("\r\n").Where(l => l.StartsWith('*')).Select(l => l[1..]).ToList();
        Assert.DoesNotContain("Skyrim.esm", active); // implicit plugins aren't listed
        Assert.Equal(order.Skip(4), active);
        Assert.Contains("UserAdded.esp", active);
        Assert.Equal(1, PlatformFactory.CreateForCurrentOs().GetHardLinkCount(Path.Combine(local, "Plugins.txt"))); // copied, not linked

        // Redeploying the same setup changes nothing (generated content is deterministic).
        var again = core.DeployAndSettle("skyrimse", "Main");
        Assert.True(again.NoChanges, "second deploy should be a no-op");

        core.Purge("skyrimse");
        Assert.Equal(before, Snapshot(steamFolder));
        Assert.False(File.Exists(Path.Combine(game, "skse64_loader.exe"))); // Main's folder is back to the game's own files
        Assert.Equal("# original\r\n*UserAdded.esp\r\n", File.ReadAllText(Path.Combine(local, "Plugins.txt")));
    }

    /// <summary>A FOMOD installer: required files, a pick-one group, a patch recommended when a file is in the game, a conditional file by flag.</summary>
    private const string FomodConfig = """
        <?xml version="1.0" encoding="utf-8"?>
        <config xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
          <moduleName>Better Things</moduleName>
          <requiredInstallFiles><folder source="Core" destination="" /></requiredInstallFiles>
          <installSteps order="Explicit">
            <installStep name="Choose">
              <optionalFileGroups order="Explicit">
                <group name="Textures" type="SelectExactlyOne">
                  <plugins order="Explicit">
                    <plugin name="Style A">
                      <description>Bright.</description>
                      <image path="fomod\images\a.png" />
                      <conditionFlags><flag name="style">A</flag></conditionFlags>
                      <files><folder source="Textures A" destination="textures" /></files>
                      <typeDescriptor><type name="Optional" /></typeDescriptor>
                    </plugin>
                    <plugin name="Style B">
                      <description>Dark.</description>
                      <files><folder source="Textures B" destination="textures" /></files>
                      <typeDescriptor><type name="Recommended" /></typeDescriptor>
                    </plugin>
                  </plugins>
                </group>
                <group name="Patches" type="SelectAny">
                  <plugins order="Explicit">
                    <plugin name="Fish patch">
                      <description>For the fishing add-on.</description>
                      <files><file source="Patches\fish.esp" destination="FishPatch.esp" /></files>
                      <typeDescriptor><dependencyType><defaultType name="NotUsable" />
                        <patterns><pattern><dependencies operator="And"><fileDependency file="ccBGSSSE001-Fish.esm" state="Active" /></dependencies><type name="Recommended" /></pattern></patterns>
                      </dependencyType></typeDescriptor>
                    </plugin>
                  </plugins>
                </group>
              </optionalFileGroups>
            </installStep>
          </installSteps>
          <conditionalFileInstalls><patterns>
            <pattern><dependencies><flagDependency flag="style" value="A" /></dependencies><files><file source="Extras\a.ini" destination="BetterThings.ini" /></files></pattern>
          </patterns></conditionalFileInstalls>
        </config>
        """;

    private sealed class ScriptedChoices(Func<ModIt.Installation.Fomod.FomodSession, Func<string, string?>, bool> choose) : IFomodPrompt
    {
        public bool Choose(ModIt.Installation.Fomod.FomodSession session, Func<string, string?> imagePath, CancellationToken cancellationToken) =>
            choose(session, imagePath);
    }

    [Fact]
    public void FomodInstallers_AskTheirOptions_AndInstallTheChosenFilesIntoData()
    {
        var (core, game, _) = Start();
        var zip = ZipTo(Path.Combine(_root, "fomod.zip"),
            ("Better Things/fomod/ModuleConfig.xml", Text(FomodConfig)),
            ("Better Things/fomod/images/a.png", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0]),
            ("Better Things/Core/BetterThings.esp", Plugin(0, "Skyrim.esm")),
            ("Better Things/Textures A/a.dds", Text("bright")),
            ("Better Things/Textures B/a.dds", Text("dark")),
            ("Better Things/Patches/fish.esp", Plugin(0, "Skyrim.esm")),
            ("Better Things/Extras/a.ini", Text("[A]")));

        // Nobody to ask: it says where it can be installed.
        Assert.Contains("ModIt's window", Assert.Throws<ModItException>(() => core.InstallMod("skyrimse", zip, "Better Things", "1")).Message, StringComparison.Ordinal);

        // Cancelled: nothing is installed.
        core.FomodPrompt = new ScriptedChoices((_, _) => false);
        Assert.ThrowsAny<OperationCanceledException>(() => core.InstallMod("skyrimse", zip, "Better Things", "1"));

        string? image = null;
        core.FomodPrompt = new ScriptedChoices((session, imagePath) =>
        {
            Assert.Equal("Better Things", session.Config.ModuleName);
            var step = Assert.Single(session.VisibleSteps());
            session.UseDefaults(step);
            Assert.Equal([1], session.Chosen(step, 0)); // Style B is recommended
            Assert.Equal([0], session.Chosen(step, 1)); // the fishing add-on is in the game, so its patch is recommended
            session.Choose(step, 0, 0, true); // Style A instead
            Assert.Null(session.Problem(step));
            image = imagePath(session.Config.Steps[0].Groups[0].Options[0].Image!);
            Assert.True(image is not null && File.Exists(image), "the option's picture is a file in the archive, while the installer is open");
            return true;
        });
        var installed = core.InstallMod("skyrimse", zip, "Better Things", "1");
        Assert.Contains(installed.Notes, n => n.Contains("FOMOD installer", StringComparison.Ordinal));

        core.AddModToProfile("skyrimse", "Main", "Better Things");
        core.DeployAndSettle("skyrimse", "Main");
        var data = Path.Combine(game, "Data");
        Assert.True(File.Exists(Path.Combine(data, "BetterThings.esp")));
        Assert.Equal("bright", File.ReadAllText(Path.Combine(data, "textures", "a.dds")));
        Assert.True(File.Exists(Path.Combine(data, "FishPatch.esp")));
        Assert.Equal("[A]", File.ReadAllText(Path.Combine(data, "BetterThings.ini")));
        Assert.False(Directory.Exists(Path.Combine(data, "fomod")));
        Assert.False(File.Exists(Path.Combine(data, "Patches", "fish.esp")));

        // The choices are recorded and travel in an exported modlist (install.choices.fomod).
        var listPath = Path.Combine(_root, "things.mwlist");
        core.Modlists.Export("skyrimse", "Main", listPath, "Things");
        var list = ModIt.Modlists.ModlistFile.Read(listPath);
        var entry = list.Mods.Single(m => m.Name == "Better Things").Files[0];
        Assert.Contains("Style A", entry.Install!.Choices!["fomod"]!.ToJsonString(), StringComparison.Ordinal);

        // Importing it replays them without asking, installing the very same files.
        core.FomodPrompt = new ScriptedChoices((_, _) => throw new InvalidOperationException("the installer asked again"));
        var imported = core.Modlists.Import(core.Modlists.Preview(list), "Imported");
        Assert.True(imported.Complete, string.Join("; ", imported.Items.Select(i => $"{i.Key}: {i.Outcome} {i.Detail}")));
        int StagingOf(string profile) => (int)core.Library.ListProfileMods(core.ResolveProfile("skyrimse", profile).Id).Single(m => m.ModName == "Better Things").StagingId;
        Assert.Equal(StagingOf("Main"), StagingOf("Imported"));

        // Choices that no longer fit the installer (an option renamed) open the wizard again, with the rest filled in.
        var stale = ModIt.Modlists.ModlistFile.Parse(Encoding.UTF8.GetBytes(File.ReadAllText(listPath).Replace("Style A", "Style Gone", StringComparison.Ordinal)));
        var asked = 0;
        core.FomodPrompt = new ScriptedChoices((session, _) =>
        {
            asked++;
            Assert.Equal([0], session.Chosen(0, 1)); // the recorded patch choice is kept
            return true;
        });
        Assert.True(core.Modlists.Import(core.Modlists.Preview(stale), "Stale").Complete);
        Assert.Equal(1, asked);
    }

    /// <summary>Every kind of mod that needs SKSE by its own files is found, and only those; adding SKSE settles it.</summary>
    [Fact]
    public void ModsThatNeedSkse_AreNamed_UntilItIsInTheModlist()
    {
        var (core, _, _) = Start();
        Add(core, "Plain", ZipTo(Path.Combine(_root, "n1.zip"), ("Plain.esp", Plugin(0, "Skyrim.esm"))));
        GeneratedFiles Generated() => core.PreviewDeploy("skyrimse", "Main").Generated!;
        Assert.Null(core.LaunchProgramProblem("skyrimse", "Main", Generated()));

        Add(core, "Menus", ZipTo(Path.Combine(_root, "n2.zip"), ("SkyUI_SE.esp", Plugin(0, "Skyrim.esm")), ("SkyUI_SE.bsa", Text("bsa"))));
        Assert.StartsWith("Menus needs SKSE, which isn't in this modlist", core.LaunchProgramProblem("skyrimse", "Main", Generated())!.Message, StringComparison.Ordinal);

        Add(core, "Engine", ZipTo(Path.Combine(_root, "n3.zip"), ("SKSE/Plugins/Engine.dll", Text("dll"))));
        Add(core, "Menu Patch", ZipTo(Path.Combine(_root, "n4.zip"), ("Patch.esp", Plugin(0, "Skyrim.esm", "SkyUI_SE.esp"))));
        var generated = Generated();
        var problem = core.LaunchProgramProblem("skyrimse", "Main", generated)!;
        Assert.StartsWith("3 mods need SKSE", problem.Message, StringComparison.Ordinal);
        Assert.Equal("These need it: Menus, Engine, Menu Patch.", problem.Details);
        Assert.DoesNotContain(generated.Diagnostics, d => d.Code == "SKY-SKSE-MISSING"); // said once

        Add(core, "Skyrim Script Extender", ZipTo(Path.Combine(_root, "n5.zip"), ("skse64_2_02_06/skse64_loader.exe", Text("loader")), ("skse64_2_02_06/skse64_1_6_1170.dll", Text("dll"))));
        Assert.Null(core.LaunchProgramProblem("skyrimse", "Main", Generated()));
    }

    [Fact]
    public void TooManyFullPlugins_IsReported()
    {
        var (core, _, _) = Start();
        var entries = Enumerable.Range(0, 255).Select(i => ($"P{i:D3}.esp", Plugin(0, "Skyrim.esm"))).ToArray();
        Add(core, "Many", ZipTo(Path.Combine(_root, "many.zip"), entries));
        var preview = core.PreviewDeploy("skyrimse", "Main");
        Assert.Contains(preview.Generated!.Diagnostics, d => d.Code == "SKY-TOO-MANY");
    }


    /// <summary>
    /// A Mod Organizer 2 instance becomes a modlist: each profile's mods in their order and enabled state (separators,
    /// DLC and missing folders left out, meta.ini kept out of the mod, its version used), the overwrite folder last; the
    /// checks find a missing master and a file two mods both replace. Nothing in the instance is changed. A Vortex mods
    /// folder imports every mod, enabled.
    /// </summary>
    [Fact]
    public void ManagerFolders_Mo2AndVortex_BecomeModlists_AndAreChecked()
    {
        var (core, game, _) = Start();
        var type = core.Integrations.GameTypes.Single(t => t.PluginId == "modit.game.skyrimse");
        Assert.Equal("Mod Organizer 2 or Vortex", type.ManagerImportLabel);

        var mo2 = Path.Combine(_root, "MO2");
        void Write(string rel, byte[] bytes)
        {
            var path = Path.Combine(mo2, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
        }

        Write("ModOrganizer.ini", Text("[General]\ngameName=Skyrim Special Edition\nselected_profile=@ByteArray(Survival)\n[Settings]\n"));
        Write("mods/Base Mod/Base.esp", Plugin(0, "Skyrim.esm"));
        Write("mods/Base Mod/textures/rock.dds", Text("base rock"));
        Write("mods/Base Mod/meta.ini", Text("[General]\nversion=2.1.0\nmodid=123\n"));
        Write("mods/Better Rocks/textures/rock.dds", Text("better rock"));
        Write("mods/Needs Missing/NeedsMissing.esp", Plugin(0, "Skyrim.esm", "NotHere.esm"));
        Write("mods/Off Mod/Off.esp", Plugin(0, "Skyrim.esm"));
        // Files for the game folder itself, in a Root folder (Mod Organizer's Root Builder): SKSE with its scripts, and a mod that is only Root.
        Write("mods/SKSE/Root/skse64_loader.exe", Text("loader"));
        Write("mods/SKSE/Root/skse64_1_6_1170.dll", Text("dll"));
        Write("mods/SKSE/Scripts/actor.pex", Text("pex"));
        Write("mods/ENB/Root/d3d11.dll", Text("enb"));
        Write("overwrite/meshes/actors/character/behaviors/out.hkx", Text("generated"));
        // Highest priority first, as Mod Organizer writes it.
        Write("profiles/Default/modlist.txt", Text("# This file was automatically generated by Mod Organizer.\r\n+ENB\r\n+SKSE\r\n-Off Mod\r\n+Needs Missing\r\n+Better Rocks\r\n+Gone Mod\r\n+Visuals_separator\r\n+Base Mod\r\n*DLC: Dawnguard\r\n"));
        Write("profiles/Survival/modlist.txt", Text("+Base Mod\r\n"));
        var before = Snapshot(mo2);

        var found = core.Modlists.ReadManagerFolder("skyrimse", mo2);
        Assert.Equal("Mod Organizer 2", found.Format);
        Assert.Equal(["Survival", "Default"], found.Profiles.Select(p => p.Name)); // the one Mod Organizer had open first
        var profile = found.Profiles[1];
        Assert.Equal(["Base Mod", "Better Rocks", "Needs Missing", "Off Mod", "SKSE", "ENB", "Overwrite (Mod Organizer)"], profile.Mods.Select(m => m.Name)); // lowest priority first
        Assert.Equal([true, true, true, false, true, true, true], profile.Mods.Select(m => m.Enabled));
        Assert.Equal("2.1.0", profile.Mods[0].Version);
        Assert.Contains(profile.Notes, n => n.Contains("1 mod(s) in its list have no folder", StringComparison.Ordinal));

        var result = core.Modlists.ImportManagerProfile("skyrimse", mo2, found, profile, "Default");
        Assert.All(result.Import.Items, i => Assert.Equal(ModIt.Core.ImportOutcome.Installed, i.Outcome));
        var mods = core.Library.ListProfileMods(core.ResolveProfile("skyrimse", "Default").Id);
        Assert.Equal(["Base Mod", "Better Rocks", "Needs Missing", "Off Mod", "SKSE", "ENB", "Overwrite (Mod Organizer)"], mods.Select(m => m.ModName));
        Assert.False(mods.Single(m => m.ModName == "Off Mod").Enabled);
        Assert.Contains(result.Problems, p => p.Code == "SKY-MISSING-MASTER" && p.Message.Contains("NotHere.esm", StringComparison.Ordinal));
        Assert.Equal(1, result.Conflicts); // textures/rock.dds: Better Rocks wins over Base Mod
        Assert.Equal(before, Snapshot(mo2)); // read only

        core.DeployAndSettle("skyrimse", "Default");
        Assert.Equal("better rock", File.ReadAllText(Path.Combine(game, "Data", "textures", "rock.dds")));
        Assert.True(File.Exists(Path.Combine(game, "Data", "meshes", "actors", "character", "behaviors", "out.hkx")));
        Assert.False(File.Exists(Path.Combine(game, "Data", "meta.ini")));
        Assert.False(File.Exists(Path.Combine(game, "Data", "Off.esp"))); // disabled
        Assert.Equal(("loader", "dll", "enb"), (File.ReadAllText(Path.Combine(game, "skse64_loader.exe")), File.ReadAllText(Path.Combine(game, "skse64_1_6_1170.dll")), File.ReadAllText(Path.Combine(game, "d3d11.dll"))));
        Assert.True(File.Exists(Path.Combine(game, "Data", "Scripts", "actor.pex")));
        Assert.False(Directory.Exists(Path.Combine(game, "Data", "Root")));
        Assert.False(Directory.Exists(Path.Combine(game, "Root")));
        Assert.DoesNotContain(core.PreviewDeploy("skyrimse", "Default").Generated!.Diagnostics, d => d.Code == "SKY-SKSE-MISSING"); // the loader counts as installed

        // Play starts the game through SKSE while its loader is deployed, and through Steam without it.
        Assert.Equal(("SKSE", Path.Combine(game, "skse64_loader.exe")), core.LaunchProgramFor("skyrimse"));
        core.Launch("skyrimse");
        Assert.Equal(Path.Combine(game, "skse64_loader.exe"), _launcher.Started[^1]);
        core.Purge("skyrimse"); // undo takes the game folder files out too
        Assert.Null(core.LaunchProgramFor("skyrimse"));
        core.Launch("skyrimse");
        Assert.Equal("steam://rungameid/489830", _launcher.Started[^1]);
        Assert.False(File.Exists(Path.Combine(game, "skse64_loader.exe")));
        Assert.False(File.Exists(Path.Combine(game, "d3d11.dll")));

        // Vortex: every mod folder, enabled; its marker files left out.
        var vortex = Path.Combine(_root, "Vortex", "skyrimse");
        Directory.CreateDirectory(Path.Combine(vortex, "SkyUI-12604-5-2SE", "interface"));
        File.WriteAllText(Path.Combine(vortex, "__vortex_staging_folder"), "{}");
        File.WriteAllText(Path.Combine(vortex, "SkyUI-12604-5-2SE", "interface", "skyui.swf"), "swf");
        File.WriteAllText(Path.Combine(vortex, "SkyUI-12604-5-2SE", "__folder_managed_by_vortex"), "");
        var fromVortex = core.Modlists.ReadManagerFolder("skyrimse", vortex);
        Assert.Equal("Vortex", fromVortex.Format);
        var vortexMods = Assert.Single(fromVortex.Profiles).Mods;
        Assert.Equal(("SkyUI-12604-5-2SE", true), (Assert.Single(vortexMods).Name, vortexMods[0].Enabled));
        Assert.Contains(fromVortex.Notes, n => n.Contains("own database", StringComparison.Ordinal));
        var imported = core.Modlists.ImportManagerProfile("skyrimse", vortex, fromVortex, fromVortex.Profiles[0], "From Vortex");
        Assert.Equal(ModIt.Core.ImportOutcome.Installed, Assert.Single(imported.Import.Items).Outcome);

        // Not another manager's folder, or another game's instance: refused with why.
        Assert.Contains("isn't a Mod Organizer 2 instance", Assert.Throws<ModItException>(() => core.Modlists.ReadManagerFolder("skyrimse", game)).Message, StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(mo2, "ModOrganizer.ini"), "[General]\ngameName=Fallout 4\n");
        Assert.Contains("for Fallout 4", Assert.Throws<ModItException>(() => core.Modlists.ReadManagerFolder("skyrimse", mo2)).Message, StringComparison.Ordinal);
    }

    private static SortedDictionary<string, string> Snapshot(string dir) =>
        new(Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(dir, f), f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))),
            StringComparer.OrdinalIgnoreCase);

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
