using System.Runtime.Versioning;
using ModIt.Core;
using ModIt.Platform.Windows;
using ModIt.Plugins.Host;

namespace ModIt.Plugins.Tests;

/// <summary>Chernobylite through the real sandboxed plugin: where paks, game folders and ReShade files go, and each modlist's own game copy.</summary>
[SupportedOSPlatform("windows")]
public sealed class ChernobyliteTests : IAsyncDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "chernobylite-" + Guid.NewGuid().ToString("N")[..10]);
    private PluginManager? _manager;
    private readonly RecordingLauncher _launcher = new();

    private sealed class RecordingLauncher : ModIt.Platform.IUriLauncher
    {
        public List<string> Started { get; } = [];

        public void Open(Uri uri) => throw new InvalidOperationException("Steam would start its own copy, without the mods.");

        public void Start(string program, IReadOnlyList<string> args, string? workingDirectory) => Started.Add(program);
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

    [Fact]
    public async Task Mods_GoWhereTheGameReadsThem_InTheModlistsOwnCopy()
    {
        var game = Path.Combine(_root, "Chernobylite");
        var paks = Path.Combine(game, "ChernobylGame", "Content", "Paks");
        Directory.CreateDirectory(paks);
        File.WriteAllText(Path.Combine(game, "ChernobylGame.exe"), "exe");
        File.WriteAllText(Path.Combine(paks, "ChernobylGame-WindowsNoEditor.pak"), "game");
        Directory.CreateDirectory(Path.Combine(game, "ChernobylGame", "Binaries", "Win64"));
        File.WriteAllText(Path.Combine(game, "ChernobylGame", "Binaries", "Win64", "ChernobylGame-Win64-Shipping.exe"), "exe");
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
        await games.RefreshAsync();
        var core = ModItApp.Open(home, PlatformFactory.CreateForCurrentOs(), integrations: games, services: new ModItServices { Launcher = _launcher });
        var type = games.GameTypes.Single(t => t.PluginId == "modit.game.chernobylite");
        Assert.Equal("1016800", type.SteamAppId);
        core.AddGame(type, "Chernobylite", game, "chernobylite");
        core.CreateProfile("chernobylite", "Main");

        void Add(string name, params string[] files)
        {
            var zip = Path.Combine(_root, name + ".zip");
            using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            {
                foreach (var f in files)
                {
                    using var w = new StreamWriter(z.CreateEntry(f).Open());
                    w.Write(f);
                }
            }

            core.InstallMod("chernobylite", zip, name, "1");
            core.AddModToProfile("chernobylite", "Main", name);
        }

        Add("Loose", "Loose_P.pak", "readme.txt");
        Add("Wrapped", "Wrapped v1/Wrapped_P.pak");
        Add("Full", "Full mod/ChernobylGame/Content/Paks/~mods/Full_P.pak", "Full mod/ChernobylGame/Binaries/Win64/x.ini", "Full mod/readme.txt");
        Add("Paks", "Paks/InPaks_P.pak");
        Add("ReShade", "Preset.ini", "dxgi.dll", "reshade-shaders/Shaders/a.fx");
        var table = Assert.Throws<ModItException>(() => Add("Table", "Chernobylite.CT"));
        Assert.Contains("Cheat Engine table", table.Message, StringComparison.Ordinal);
        Assert.ThrowsAny<ModItException>(() => Add("Variants", "Low/Same_P.pak", "High/Same_P.pak"));

        core.DeployAndSettle("chernobylite", "Main");
        Assert.Single(Directory.GetFiles(paks)); // the store's folder is untouched
        var copy = Path.Combine(core.ModlistDirectoryOf("chernobylite", "Main"), "root");
        string[] Files(string folder) => Directory.GetFiles(Path.Combine(copy, folder), "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(copy, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(new[]
        {
            "ChernobylGame/Content/Paks/ChernobylGame-WindowsNoEditor.pak", "ChernobylGame/Content/Paks/InPaks_P.pak", "ChernobylGame/Content/Paks/Loose_P.pak",
            "ChernobylGame/Content/Paks/Wrapped_P.pak", "ChernobylGame/Content/Paks/~mods/Full_P.pak",
        }, Files("ChernobylGame/Content/Paks"));
        Assert.Equal(new[]
        {
            "ChernobylGame/Binaries/Win64/ChernobylGame-Win64-Shipping.exe", "ChernobylGame/Binaries/Win64/Preset.ini", "ChernobylGame/Binaries/Win64/dxgi.dll", "ChernobylGame/Binaries/Win64/reshade-shaders/Shaders/a.fx", "ChernobylGame/Binaries/Win64/steam_appid.txt", "ChernobylGame/Binaries/Win64/x.ini",
        }, Files("ChernobylGame/Binaries/Win64"));

        // The game reads its Steam app id next to its real program; Play adds it to folders made without it.
        var appId = Path.Combine(copy, "ChernobylGame", "Binaries", "Win64", "steam_appid.txt");
        Assert.Equal("1016800", File.ReadAllText(appId));
        File.Delete(appId);
        core.Launch("chernobylite");
        Assert.Equal("1016800", File.ReadAllText(appId));
        Assert.Equal(Path.Combine(copy, "ChernobylGame.exe"), Assert.Single(_launcher.Started));
    }
}
