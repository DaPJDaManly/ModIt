using System.Collections.Concurrent;
using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ModIt.Core;
using ModIt.Platform.Windows;
using ModIt.Plugins.Host;

namespace ModIt.Plugins.Tests;

/// <summary>
/// A game's tools through the real sandboxed plugins: the Skyrim plugin lists its tools, the Tool downloads plugin finds
/// the newest stable release file on (a fake) GitHub, ModIt downloads it, checks GitHub's SHA-256, unpacks it into its
/// tools folder, finds the program and fills the game's folders into its arguments. A file that fails the check is refused.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ToolDownloadsTests : IAsyncDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "tools-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly FakeGitHubReleases _web = new();
    private PluginManager? _manager;

    [Fact]
    public async Task SkyrimTools_AreListed_Downloaded_Checked_AndStartedWithTheGamesFolders()
    {
        var game = Path.Combine(_root, "Skyrim Special Edition");
        Directory.CreateDirectory(Path.Combine(game, "Data"));
        File.WriteAllText(Path.Combine(game, "SkyrimSE.exe"), "exe");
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
        await games.RefreshAsync();
        await sources.RefreshAsync();
        var core = ModItApp.Open(home, PlatformFactory.CreateForCurrentOs(), integrations: games, services: new ModItServices { Sources = sources });
        var type = games.GameTypes.Single(t => t.PluginId == "modit.game.skyrimse");
        core.AddGame(type, "Skyrim Special Edition", game, "skyrimse");

        // The tools the Skyrim plugin lists: four downloadable, three only on their pages.
        Assert.Equal(["loot", "xedit", "pandora", "synthesis", "nemesis", "bodyslide", "dyndolod"], type.Tools.Select(t => t.Id));
        Assert.Equal(["loot", "xedit", "pandora", "synthesis"], type.Tools.Where(t => t.CanDownload).Select(t => t.Id));
        Assert.All(type.Tools.Where(t => !t.CanDownload), t => Assert.StartsWith("https://www.nexusmods.com/", t.PageUrl, StringComparison.Ordinal));
        Assert.Equal(["nemesis", "bodyslide"], type.Tools.Where(t => t.Mod is { Source: "modit.source.nexus" }).Select(t => t.Id)); // installed as a mod
        Assert.Equal(["--tesv:${root:game}", "-o", "${root:data}"], type.Tools.Single(t => t.Id == "pandora").Arguments); // never the registry's (Steam's) folder
        Assert.Equal(["load-order", "behaviours", "behaviours"], type.Tools.Where(t => t.Rerun is not null).Select(t => t.Rerun!.Group));
        var source = core.Tools.SourceFor(type);
        Assert.Equal("modit.source.tools", source?.PluginId);

        // LOOT: the newest stable release (not the newer beta), its 64-bit archive, checked and unpacked.
        var loot = type.Tools.Single(t => t.Id == "loot");
        _web.Add("loot/loot", "0.30.0-beta", prerelease: true, ("loot_0.30.0-win64.7z", Zip(("loot/LOOT.exe", "new"))));
        _web.Add("loot/loot", "0.29.2", prerelease: false, ("loot_0.29.2-win64.exe", Encoding.UTF8.GetBytes("installer")), ("loot_0.29.2-win64.7z", Zip(("loot_0.29.2/LOOT.exe", "exe"), ("loot_0.29.2/resources/x.txt", "x"))));
        Assert.Null(core.Tools.Installed(type, loot));
        Assert.Equal("0.29.2", core.Tools.Latest(type, loot));
        var installed = core.Tools.Install(type, loot);
        Assert.Equal("0.29.2", installed.Version);
        Assert.Equal("exe", File.ReadAllText(installed.ExePath));
        Assert.StartsWith(Path.Combine(home, "tools"), installed.ExePath, StringComparison.OrdinalIgnoreCase);
        Assert.False(installed.Trusted);
        Assert.Equal(installed, core.Tools.Installed(type, loot));

        var command = core.Tools.CommandFor("skyrimse", loot);
        Assert.Equal(installed.ExePath, command.ExePath);
        Assert.Equal(["--game=Skyrim Special Edition", $"--game-path={game}"], command.Arguments);
        core.Tools.Trust(type, loot);
        Assert.True(core.Tools.Installed(type, loot)!.Trusted);

        // Downloading again (an update) replaces the copy kept before, and stays trusted.
        var updated = core.Tools.Install(type, loot);
        Assert.Equal(("0.29.2", true), (updated.Version, updated.Trusted));
        Assert.NotEqual(installed.ExePath, updated.ExePath);
        Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(Path.GetDirectoryName(updated.ExePath)!)!));

        // A file that doesn't match GitHub's SHA-256 is refused, and nothing is kept.
        var synthesis = type.Tools.Single(t => t.Id == "synthesis");
        _web.Add("Mutagen-Modding/Synthesis", "0.36.6", prerelease: false, ("Synthesis.zip", Zip(("Synthesis.exe", "s"))));
        _web.WrongDigest = true;
        Assert.ThrowsAny<ModItException>(() => core.Tools.Install(type, synthesis));
        Assert.Null(core.Tools.Installed(type, synthesis));

        // A tool only on its page can't be downloaded.
        Assert.Throws<ModItException>(() => core.Tools.Install(type, type.Tools.Single(t => t.Id == "dyndolod")));
        Assert.DoesNotContain(_web.Requests, r => r.Contains("nexusmods", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// A tool that comes as a setup program (OpenMW for Morrowind): ModIt runs it only after the person agrees, into its
    /// own tools folder, then finds the program there; Play starts the game through it, and explains what to do before.
    /// </summary>
    [Fact]
    public async Task OpenMw_IsInstalledWithItsSetupProgram_OnlyOnceAgreed_AndPlayStartsIt()
    {
        var game = Path.Combine(_root, "Morrowind");
        Directory.CreateDirectory(Path.Combine(game, "Data Files"));
        File.WriteAllText(Path.Combine(game, "Morrowind.exe"), "exe");
        File.WriteAllText(Path.Combine(game, "Data Files", "Morrowind.esm"), "esm");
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
        await games.RefreshAsync();
        await sources.RefreshAsync();
        var launcher = new FakeSetupLauncher();
        var core = ModItApp.Open(home, PlatformFactory.CreateForCurrentOs(), integrations: games, services: new ModItServices { Sources = sources, Launcher = launcher });
        var type = games.GameTypes.Single(t => t.PluginId == "modit.game.morrowind");
        core.AddGame(type, "Morrowind", game, "morrowind");

        var openmw = Assert.Single(type.Tools);
        Assert.True(openmw.IsInstaller);
        _web.Add("OpenMW/openmw", "openmw-0.51.0", prerelease: false, ("OpenMW-0.51.0-Windows-x64.exe", Encoding.UTF8.GetBytes("setup")), ("openmw-0.51.0-Linux-64Bit.tar.gz", [1]));
        _web.Add("OpenMW/openmw", "openmw-52-rc1", prerelease: true, ("OpenMW-0.52.0-RC1-Windows-x64.exe", Encoding.UTF8.GetBytes("rc")));

        // Before OpenMW is there, Play says what to do (it never starts the original engine).
        Assert.True(core.CanLaunch("morrowind"));
        Assert.Null(core.LaunchProgramFor("morrowind"));
        Assert.Contains("Tools page", Assert.Throws<ModItException>(() => core.Launch("morrowind")).Message, StringComparison.Ordinal);

        // Its setup program never runs before the person agrees.
        Assert.Throws<ModItException>(() => core.Tools.Install(type, openmw));
        Assert.Empty(launcher.Ran);

        core.Tools.Trust(type, openmw);
        var installed = core.Tools.Install(type, openmw);
        Assert.Equal("openmw-0.51.0", installed.Version);
        Assert.True(installed.Trusted);
        var (setup, commandLine) = Assert.Single(launcher.Ran);
        Assert.Equal("setup", launcher.SetupContent);
        Assert.EndsWith("OpenMW-0.51.0-Windows-x64.exe", setup, StringComparison.Ordinal);
        var folder = Path.GetDirectoryName(installed.ExePath)!;
        Assert.Equal($"/S /D={folder}", commandLine);
        Assert.StartsWith(Path.Combine(home, "tools"), folder, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("openmw-launcher.exe", Path.GetFileName(installed.ExePath));

        // Play now starts openmw.exe from there.
        Assert.Equal(("OpenMW", Path.Combine(folder, "openmw.exe")), core.LaunchProgramFor("morrowind"));
        core.Launch("morrowind");
        Assert.Equal([Path.Combine(folder, "openmw.exe")], launcher.Started);

        // A setup program that fails leaves nothing behind, and the working copy stays.
        launcher.ExitCode = 2;
        Assert.Contains("code 2", Assert.Throws<ModItException>(() => core.Tools.Install(type, openmw)).Message, StringComparison.Ordinal);
        Assert.Equal(installed.ExePath, core.Tools.Installed(type, openmw)?.ExePath);
    }

    /// <summary>Plays a setup program: copies in the files an install would, into the folder named by /D=.</summary>
    private sealed class FakeSetupLauncher : ModIt.Platform.IUriLauncher
    {
        public List<(string Program, string CommandLine)> Ran { get; } = [];

        public List<string> Started { get; } = [];

        public string? SetupContent { get; private set; }

        public int ExitCode { get; set; }

        public void Open(Uri uri) => Started.Add(uri.AbsoluteUri);

        public void Start(string program, IReadOnlyList<string> args, string? workingDirectory) => Started.Add(program);

        public int RunAndWait(string program, string commandLine, CancellationToken cancellationToken)
        {
            Ran.Add((program, commandLine));
            SetupContent = File.ReadAllText(program);
            if (ExitCode == 0)
            {
                var folder = commandLine[(commandLine.IndexOf("/D=", StringComparison.Ordinal) + 3)..];
                File.WriteAllText(Path.Combine(folder, "openmw-launcher.exe"), "launcher");
                File.WriteAllText(Path.Combine(folder, "openmw.exe"), "engine");
            }

            return ExitCode;
        }
    }

    private static byte[] Zip(params (string Path, string Content)[] files) => FakeThunderstore.Zip(files);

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

    /// <summary>GitHub's releases API and release downloads, with the real shapes (newest release first, sha256 digests).</summary>
    private sealed class FakeGitHubReleases : HttpMessageHandler
    {
        private readonly Dictionary<string, List<(string Tag, bool Pre, (string Name, byte[] Bytes)[] Assets)>> _releases = new(StringComparer.OrdinalIgnoreCase);

        public ConcurrentQueue<string> Requests { get; } = new();

        public bool WrongDigest { get; set; }

        public void Add(string project, string tag, bool prerelease, params (string Name, byte[] Bytes)[] assets)
        {
            if (!_releases.TryGetValue(project, out var list))
            {
                _releases[project] = list = [];
            }

            list.Insert(0, (tag, prerelease, assets)); // newest first
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Enqueue(uri.AbsoluteUri);
            if (uri.Host == "api.github.com" && uri.AbsolutePath.StartsWith("/repos/", StringComparison.Ordinal) && uri.AbsolutePath.EndsWith("/releases", StringComparison.Ordinal))
            {
                var project = uri.AbsolutePath["/repos/".Length..^"/releases".Length];
                var body = (_releases.GetValueOrDefault(project) ?? []).Select(r => new
                {
                    tag_name = r.Tag, draft = false, prerelease = r.Pre,
                    assets = r.Assets.Select(a => new
                    {
                        name = a.Name, size = a.Bytes.Length,
                        digest = "sha256:" + (WrongDigest ? new string('0', 64) : Convert.ToHexStringLower(SHA256.HashData(a.Bytes))),
                        browser_download_url = $"https://github.com/{project}/releases/download/{r.Tag}/{a.Name}",
                    }),
                });
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") });
            }

            if (uri.Host == "github.com")
            {
                foreach (var (project, list) in _releases)
                {
                    foreach (var r in list)
                    {
                        foreach (var a in r.Assets)
                        {
                            if (uri.AbsolutePath == $"/{project}/releases/download/{r.Tag}/{a.Name}")
                            {
                                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(a.Bytes) });
                            }
                        }
                    }
                }
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
