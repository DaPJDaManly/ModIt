using System.Runtime.Versioning;
using System.Text;
using ModIt.Core;
using ModIt.Platform.Windows;
using ModIt.Plugins.Host;

namespace ModIt.Plugins.Tests;

/// <summary>
/// Morrowind (played through OpenMW) end to end through the real sandboxed game plugin: install mapping (Data Files,
/// loose, wrapper, numbered option folders), header-based load order, openmw.cfg rewritten from the person's own copy
/// (their settings and other data folders kept, plugins they had off left off), diagnostics, and purge back to the
/// original game folder and openmw.cfg. Uses a fake game folder and a fake Documents folder, never the real ones.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MorrowindTests : IAsyncDisposable
{
    private const string OriginalCfg =
        "# OpenMW user settings\r\n" +
        "data=\"C:/Games/Morrowind/Data Files\"\r\n" +
        "data=\"C:/Mods/Elsewhere\"\r\n" +
        "fallback-archive=Morrowind.bsa\r\n" +
        "fallback-archive=Tribunal.bsa\r\n" +
        "fallback-archive=Bloodmoon.bsa\r\n" +
        "content=Morrowind.esm\r\n" +
        "content=Tribunal.esm\r\n" +
        "content=Bloodmoon.esm\r\n" +
        "content=UserAdded.esp\r\n" +
        "content=OtherFolder.esp\r\n" +
        "encoding=win1252\r\n" +
        "fallback=LightAttenuation_UseConstant,0\r\n";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "morrowind-" + Guid.NewGuid().ToString("N")[..10]);
    private PluginManager? _manager;

    /// <summary>Writes a minimal plugin with a real TES3 header (HEDR, then MAST/DATA per master).</summary>
    public static byte[] Plugin(params string[] masters)
    {
        using var body = new MemoryStream();
        void Sub(string type, byte[] data)
        {
            body.Write(Encoding.ASCII.GetBytes(type));
            body.Write(BitConverter.GetBytes((uint)data.Length));
            body.Write(data);
        }

        Sub("HEDR", new byte[300]);
        foreach (var m in masters)
        {
            Sub("MAST", Encoding.ASCII.GetBytes(m + "\0"));
            Sub("DATA", new byte[8]);
        }

        using var file = new MemoryStream();
        file.Write("TES3"u8);
        file.Write(BitConverter.GetBytes((uint)body.Length));
        file.Write(new byte[8]);
        body.Position = 0;
        body.CopyTo(file);
        file.Write("GMST"u8); // records follow in a real plugin
        file.Write(new byte[40]);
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

    /// <param name="modlistFolders">Each modlist plays from its own copy of the game folder (Morrowind's default); off: mods go into the game folder.</param>
    private (ModItApp Core, string Game, string Config) Start(bool withConfig = true, bool modlistFolders = false)
    {
        var game = Path.Combine(_root, "Morrowind");
        var data = Path.Combine(game, "Data Files");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(game, "Morrowind.exe"), "exe");
        File.WriteAllBytes(Path.Combine(data, "Morrowind.esm"), Plugin());
        File.WriteAllBytes(Path.Combine(data, "Tribunal.esm"), Plugin("Morrowind.esm"));
        File.WriteAllBytes(Path.Combine(data, "Bloodmoon.esm"), Plugin("Morrowind.esm", "Tribunal.esm"));
        File.WriteAllText(Path.Combine(data, "Morrowind.bsa"), "bsa");
        File.WriteAllBytes(Path.Combine(data, "UserAdded.esp"), Plugin("Morrowind.esm"));
        File.WriteAllBytes(Path.Combine(data, "TurnedOff.esp"), Plugin("Morrowind.esm"));
        var documents = Path.Combine(_root, "Documents");
        var config = Path.Combine(documents, "My Games", "OpenMW");
        Directory.CreateDirectory(config);
        if (withConfig)
        {
            File.WriteAllText(Path.Combine(config, "openmw.cfg"), OriginalCfg);
        }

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
            services: new ModItServices { KnownFolderOverrides = new Dictionary<string, string> { ["Documents"] = documents } });
        var type = games.GameTypes.Single(t => t.PluginId == "modit.game.morrowind");
        Assert.Equal("22320", type.SteamAppId);
        Assert.True(type.GeneratesFiles);
        Assert.Null(type.LaunchUri); // Play goes through OpenMW, not the original engine
        core.AddGame(type, "Morrowind", game, "morrowind");
        core.CreateProfile("morrowind", "Main");
        Assert.Equal("Morrowind.exe", type.ModlistFolder?.Executable);
        core.SetModlistFolders("morrowind", modlistFolders);
        return (core, game, config);
    }

    private void Add(ModItApp core, string name, string zip)
    {
        core.InstallMod("morrowind", zip, name, "1");
        core.AddModToProfile("morrowind", "Main", name);
    }

    private static List<string> Lines(string cfg, string key) =>
        File.ReadAllText(cfg).Split("\r\n").Where(l => l.StartsWith(key + "=", StringComparison.Ordinal)).Select(l => l[(key.Length + 1)..]).ToList();

    [Fact]
    public void Deploy_LaysOutMods_OrdersPlugins_RewritesOpenMwCfg_AndPurgeRestoresEverything()
    {
        var (core, game, config) = Start();
        var cfg = Path.Combine(config, "openmw.cfg");
        var before = Snapshot(game);
        var a = Path.Combine(_root, "a");
        Directory.CreateDirectory(a);

        // Mod priority (lowest first): Patch (depends on Base.esp) < Base < MasterMod < Lua < Broken
        Add(core, "Patch", ZipTo(Path.Combine(a, "patch.zip"), ("Data Files/Patch.esp", Plugin("Morrowind.esm", "Base.esp"))));
        Add(core, "Base", ZipTo(Path.Combine(a, "base.zip"), ("Base_1.2/Base.esp", Plugin("Morrowind.esm")), ("Base_1.2/Base.bsa", Text("bsa")), ("Base_1.2/meshes/b.nif", Text("nif"))));
        Add(core, "MasterMod", ZipTo(Path.Combine(a, "master.zip"), ("00 Core/MasterMod.esm", Plugin("Morrowind.esm", "Tribunal.esm")),
            ("00 Core/textures/m.dds", Text("dds")), ("01 Optional Darker/textures/m.dds", Text("dark"))));
        Add(core, "Lua", ZipTo(Path.Combine(a, "lua.zip"), ("LuaMod.omwscripts", Text("PLAYER: scripts/luamod/player.lua")), ("scripts/luamod/player.lua", Text("return {}"))));
        Add(core, "Broken", ZipTo(Path.Combine(a, "broken.zip"), ("Broken.esp", Plugin("Morrowind.esm", "NotInstalled.esm"))));

        var preview = core.PreviewDeploy("morrowind", "Main");
        Assert.NotNull(preview.Generated);
        var order = preview.Generated!.Order.ToList();
        Assert.Equal(["Morrowind.esm", "Tribunal.esm", "Bloodmoon.esm", "OtherFolder.esp"], order.Take(4));
        Assert.True(order.IndexOf("MasterMod.esm") < order.IndexOf("Base.esp"), "masters load before regular plugins");
        Assert.True(order.IndexOf("Base.esp") < order.IndexOf("Patch.esp"), "a plugin's master loads before it even with lower mod priority");
        Assert.Contains("LuaMod.omwscripts", order);
        Assert.Contains("UserAdded.esp", order); // on in OpenMW before: stays on
        Assert.DoesNotContain("TurnedOff.esp", order); // off in OpenMW before: stays off
        Assert.Contains(preview.Generated.Diagnostics, d => d.Code == "MW-MISSING-MASTER" && d.Message.Contains("NotInstalled.esm", StringComparison.Ordinal));
        Assert.Contains(preview.Generated.Diagnostics, d => d.Code == "MW-UNMANAGED");

        var report = core.DeployAndSettle("morrowind", "Main");
        Assert.Contains(report.Warnings, w => w.Contains("NotInstalled.esm", StringComparison.Ordinal));

        var data = Path.Combine(game, "Data Files");
        Assert.True(File.Exists(Path.Combine(data, "Patch.esp")), "a Data Files folder in the archive maps to Data Files");
        Assert.True(File.Exists(Path.Combine(data, "meshes", "b.nif")), "wrapper folder removed");
        Assert.Equal("dds", File.ReadAllText(Path.Combine(data, "textures", "m.dds"))); // the 00 Core option, not the optional one
        Assert.True(File.Exists(Path.Combine(data, "scripts", "luamod", "player.lua")));

        // openmw.cfg: the load order and the new archive, every other line as it was.
        Assert.Equal(order, Lines(cfg, "content"));
        Assert.Equal(["Morrowind.bsa", "Tribunal.bsa", "Bloodmoon.bsa", "Base.bsa"], Lines(cfg, "fallback-archive"));
        // Morrowind's Data Files line names where ModIt deploys (here the game folder); other data folders stay.
        Assert.Equal([$"\"{data}\"", "\"C:/Mods/Elsewhere\""], Lines(cfg, "data"));
        Assert.Contains("fallback=LightAttenuation_UseConstant,0", File.ReadAllText(cfg), StringComparison.Ordinal);
        Assert.StartsWith("# OpenMW user settings\r\n", File.ReadAllText(cfg), StringComparison.Ordinal);
        Assert.Equal(1, PlatformFactory.CreateForCurrentOs().GetHardLinkCount(cfg)); // copied, not linked

        // Redeploying the same setup changes nothing (generated content is deterministic).
        Assert.True(core.DeployAndSettle("morrowind", "Main").NoChanges, "second deploy should be a no-op");

        // Turning a mod off: openmw.cfg is rebuilt from the person's original, not from ModIt's last copy.
        core.SetModEnabled("morrowind", "Main", "Base", false);
        core.DeployAndSettle("morrowind", "Main");
        var content = Lines(cfg, "content");
        Assert.DoesNotContain("Base.esp", content);
        Assert.Equal(content.Count, content.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains("OtherFolder.esp", content);
        Assert.DoesNotContain("Base.bsa", Lines(cfg, "fallback-archive"));

        core.Purge("morrowind");
        Assert.Equal(before, Snapshot(game));
        Assert.Equal(OriginalCfg, File.ReadAllText(cfg));
    }

    [Fact]
    public void ModsThatNeedAChoice_AreRefusedWithAnExplanation()
    {
        var (core, _, _) = Start();
        var options = ZipTo(Path.Combine(_root, "options.zip"), ("Textures A/textures/a.dds", Text("a")), ("Textures B/textures/a.dds", Text("b")));
        Assert.Contains("several folders", Assert.Throws<ModItException>(() => core.InstallMod("morrowind", options)).Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Modlist folders: each modlist's mods go into its own copy of the game folder, Steam's stays as it was, and
    /// openmw.cfg's Data Files line points OpenMW at the deployed modlist's copy (switching when another is deployed).
    /// </summary>
    [Fact]
    public void ModlistFolders_KeepSteamsFolderClean_AndPointOpenMwAtTheModlistsCopy()
    {
        var (core, game, config) = Start(modlistFolders: true);
        var cfg = Path.Combine(config, "openmw.cfg");
        var before = Snapshot(game);
        var a = Path.Combine(_root, "a");
        Directory.CreateDirectory(a);
        Add(core, "Base", ZipTo(Path.Combine(a, "base.zip"), ("Base.esp", Plugin("Morrowind.esm")), ("meshes/b.nif", Text("nif"))));
        core.CreateProfile("morrowind", "Other");

        core.DeployAndSettle("morrowind", "Main");
        Assert.Equal(before, Snapshot(game)); // Steam's folder untouched
        var main = core.ModlistFolderOf("morrowind", "Main").Path;
        var mainData = Path.Combine(main, "Data Files");
        Assert.True(File.Exists(Path.Combine(mainData, "Base.esp")));
        Assert.True(File.Exists(Path.Combine(mainData, "meshes", "b.nif")));
        Assert.Equal([$"\"{mainData}\"", "\"C:/Mods/Elsewhere\""], Lines(cfg, "data")); // OpenMW reads Main's copy
        Assert.Equal(File.ReadAllText(cfg), File.ReadAllText(Path.Combine(core.ModlistDirectoryOf("morrowind", "Main"), "profiles", "openmw.cfg"))); // its own copy
        Assert.Contains("Base.esp", Lines(cfg, "content"));
        var platform = PlatformFactory.CreateForCurrentOs();
        Assert.True(platform.GetHardLinkCount(Path.Combine(mainData, "Morrowind.bsa")) >= 2); // archives shared with Steam's
        Assert.Equal(1, platform.GetHardLinkCount(Path.Combine(mainData, "Morrowind.esm"))); // masters copied

        core.DeployAndSettle("morrowind", "Other");
        var otherData = Path.Combine(core.ModlistFolderOf("morrowind", "Other").Path, "Data Files");
        Assert.Equal([$"\"{otherData}\"", "\"C:/Mods/Elsewhere\""], Lines(cfg, "data")); // now Other's
        Assert.DoesNotContain("Base.esp", Lines(cfg, "content"));
        Assert.False(File.Exists(Path.Combine(mainData, "Base.esp"))); // Main's copy back to the game's own files

        core.Purge("morrowind");
        Assert.Equal(OriginalCfg, File.ReadAllText(cfg)); // the person's openmw.cfg, exactly
        Assert.Equal(before, Snapshot(game));
    }

    [Fact]
    public void FomodInstallers_WithoutOptions_InstallTheirFilesIntoDataFiles_WithoutAsking()
    {
        var (core, game, _) = Start();
        var config = """<config><moduleName>Simple</moduleName><requiredInstallFiles><folder source="00 Core" destination="" /></requiredInstallFiles></config>""";
        var fomod = ZipTo(Path.Combine(_root, "fomod.zip"), ("fomod/ModuleConfig.xml", Text(config)), ("00 Core/x.esp", Plugin()), ("01 Optional/y.esp", Plugin()));
        Add(core, "Simple", fomod);
        core.DeployAndSettle("morrowind", "Main");
        var data = Path.Combine(game, "Data Files");
        Assert.True(File.Exists(Path.Combine(data, "x.esp")));
        Assert.False(File.Exists(Path.Combine(data, "y.esp")));
    }

    /// <summary>The plugin list: what's on follows the mods and OpenMW until it's switched here, and only that goes into openmw.cfg.</summary>
    [Fact]
    public void PluginList_ShowsStates_AndSwitchesPlugins()
    {
        var (core, _, config) = Start();
        Add(core, "Mod", ZipTo(Path.Combine(_root, "mod.zip"), ("Lib.esp", Plugin("Morrowind.esm")), ("Quest.esp", Plugin("Morrowind.esm", "Lib.esp"))));
        Dictionary<string, LoadOrderPlugin> List() => core.PreviewDeploy("morrowind", "Main").Generated!.Plugins.ToDictionary(p => p.Name);
        var list = List();
        Assert.True(list["Morrowind.esm"] is { IsActive: true, Required: true, Index: "00", Kind: "Master" });
        Assert.True(list["Lib.esp"] is { IsActive: true, Mod: "Mod" });
        Assert.True(list["TurnedOff.esp"] is { State: LoadOrderPlugin.Inactive, Required: false, Mod: null });

        core.SetPluginEnabled("morrowind", "Main", "Lib.esp", false);
        core.SetPluginEnabled("morrowind", "Main", "TurnedOff.esp", true);
        Assert.Equal("It needs Lib.esp, which is turned off. The game won't start with it.", Assert.Single(List()["Quest.esp"].Notes).Text);
        core.DeployAndSettle("morrowind", "Main");
        var content = Lines(Path.Combine(config, "openmw.cfg"), "content");
        Assert.Contains("TurnedOff.esp", content);
        Assert.Contains("Quest.esp", content);
        Assert.DoesNotContain("Lib.esp", content);

        // Moved here: the user's order is written, with the game's own files first and what a plugin needs before it.
        core.SetPluginEnabled("morrowind", "Main", "Lib.esp", true);
        core.SetPluginOrder("morrowind", "Main", ["TurnedOff.esp", "Quest.esp", "Lib.esp"]);
        Assert.True(List() is var moved && moved["Lib.esp"].Movable && !moved["Morrowind.esm"].Movable);
        core.DeployAndSettle("morrowind", "Main");
        content = Lines(Path.Combine(config, "openmw.cfg"), "content");
        Assert.Equal("Morrowind.esm", content[0]);
        Assert.Equal(["TurnedOff.esp", "Lib.esp", "Quest.esp"], content.Where(c => c is "TurnedOff.esp" or "Lib.esp" or "Quest.esp"));
    }

    [Fact]
    public void WithoutOpenMwSetUp_TheLoadOrderIsWorkedOut_ButNothingIsWritten()
    {
        var (core, _, config) = Start(withConfig: false);
        Add(core, "Mod", ZipTo(Path.Combine(_root, "mod.zip"), ("Mod.esp", Plugin("Morrowind.esm"))));
        var preview = core.PreviewDeploy("morrowind", "Main");
        Assert.Contains("Mod.esp", preview.Generated!.Order);
        Assert.Contains(preview.Generated.Diagnostics, d => d.Code == "MW-NO-CONFIG");
        core.DeployAndSettle("morrowind", "Main");
        Assert.False(File.Exists(Path.Combine(config, "openmw.cfg")));

        // Play explains what's needed rather than starting the original engine.
        Assert.True(core.CanLaunch("morrowind"));
        Assert.Equal("openmw", core.ToolLaunchFor("morrowind")?.Id);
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
