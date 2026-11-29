using System.Runtime.Versioning;
using System.Text;
using ModIt.Core;
using ModIt.Platform.Windows;
using ModIt.Plugins.Host;

namespace ModIt.Plugins.Tests;

/// <summary>
/// Skyrim SE end to end through the real sandboxed game plugin: install mapping (Data, loose, wrapper, SKSE),
/// FOMOD refusal, header-based load order, Plugins.txt generation (copied, never linked), diagnostics,
/// and purge back to the original game folder and Plugins.txt. Uses a fake game folder and a fake
/// LocalAppData, never the user's real ones.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SkyrimTests : IAsyncDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "skyrim-" + Guid.NewGuid().ToString("N")[..10]);
    private PluginManager? _manager;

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

    private (ModItApp Core, string Game, string Local) Start()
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
            services: new ModItServices { KnownFolderOverrides = new Dictionary<string, string> { ["LocalAppData"] = localAppData } });
        var type = games.GameTypes.Single(t => t.PluginId == "modit.game.skyrimse");
        Assert.Equal("489830", type.SteamAppId);
        Assert.True(type.GeneratesFiles);
        core.AddGame(type, "Skyrim Special Edition", game, "skyrimse");
        core.CreateProfile("skyrimse", "Main");
        return (core, game, local);
    }

    private void Add(ModItApp core, string name, string zip)
    {
        core.InstallMod("skyrimse", zip, name, "1");
        core.AddModToProfile("skyrimse", "Main", name);
    }

    [Fact]
    public void Deploy_LaysOutMods_OrdersPlugins_WritesPluginsTxt_AndPurgeRestoresEverything()
    {
        var (core, game, local) = Start();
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

        var report = core.Deploy("skyrimse", "Main");
        Assert.Contains(report.Warnings, w => w.Contains("NotInstalled.esm", StringComparison.Ordinal));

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
        var again = core.Deploy("skyrimse", "Main");
        Assert.True(again.NoChanges, "second deploy should be a no-op");

        core.Purge("skyrimse");
        Assert.Equal(before, Snapshot(game));
        Assert.Equal("# original\r\n*UserAdded.esp\r\n", File.ReadAllText(Path.Combine(local, "Plugins.txt")));
    }

    [Fact]
    public void FomodArchives_AreRefusedWithAnExplanation()
    {
        var (core, _, _) = Start();
        var zip = ZipTo(Path.Combine(_root, "fomod.zip"), ("fomod/ModuleConfig.xml", Text("<config/>")), ("00 Core/Data/x.esp", Plugin(0)));
        var ex = Assert.Throws<ModItException>(() => core.InstallMod("skyrimse", zip));
        Assert.Contains("FOMOD", ex.Message, StringComparison.Ordinal);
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
