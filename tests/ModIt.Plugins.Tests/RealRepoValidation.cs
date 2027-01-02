using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using ModIt.Core;
using ModIt.Platform.Windows;
using ModIt.Plugins.Host;

namespace ModIt.Plugins.Tests;

/// <summary>
/// Opt-in alpha validation against the REAL R.E.P.O. install (MODIT_REAL_REPO=1): the whole user journey with real
/// services. Steam detection, Thunderstore download of REPOLib (and BepInExPack as its dependency), deploy, launch
/// through Steam, then proof from BepInEx's own log that the mod loaded. The game is then asked to close (like
/// clicking its X), and the folder is restored. Only run it with the owner's approval: it writes to the real game
/// folder and starts the game.
///
/// The data folder (%LOCALAPPDATA%\ModIt-build\real-repo-home) persists until the restore succeeds, so if the game
/// can't be closed, running the test again finishes the restore.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RealRepoValidation : IAsyncDisposable
{
    private const string AppId = "3241660";
    private static readonly string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModIt-build", "real-repo-home");
    private static readonly string LogFile = Path.Combine(Path.GetTempPath(), "modit-real-repo-validation.log");
    private readonly StringBuilder _log = new();
    private PluginManager? _manager;

    private void Note(string line)
    {
        _log.AppendLine($"{DateTime.Now:HH:mm:ss}  {line}");
        File.WriteAllText(LogFile, _log.ToString()); // live progress for whoever is watching
    }

    private (ModItApp Core, PluginGameIntegrations Games) Open()
    {
        _manager = new PluginManager(new PluginHostOptions
        {
            PluginsRoot = Path.Combine(Home, "plugins"),
            DataRoot = Path.Combine(Home, "plugin-data"),
            LogsRoot = Path.Combine(Home, "logs", "plugins"),
            BundledDirectories = [Path.Combine(AppContext.BaseDirectory, "plugins")],
            Sandbox = new AppContainerSandbox(),
        });
        _manager.InstallBundledAndDiscover();
        var games = new PluginGameIntegrations(_manager);
        var sources = new PluginModSources(_manager);
        games.RefreshAsync().GetAwaiter().GetResult();
        sources.RefreshAsync().GetAwaiter().GetResult();
        var core = ModItApp.Open(Home, PlatformFactory.CreateForCurrentOs(), integrations: games,
            services: new ModItServices { Sources = sources, Stores = new WindowsGameStores(), Launcher = new WindowsUriLauncher() });
        return (core, games);
    }

    [Fact]
    public async Task RealInstall_ModdedClientRuns_AndFolderIsRestored()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("MODIT_REAL_REPO") == "1",
            "Set MODIT_REAL_REPO=1 to validate against the real R.E.P.O. install (downloads 2 mods, starts the game, then restores the folder).");

        var game = new WindowsGameStores().FindSteamApp(AppId);
        Assert.NotNull(game);
        Note($"Game: {game}");

        // Resume: a previous run that couldn't restore (game still open) finishes now.
        if (Directory.Exists(Home))
        {
            var (old, _) = Open();
            if (old.Library.FindGame("repo") is not null && old.Library.FindDeployment(old.ResolveInstallation("repo").Id) is not null)
            {
                await WaitForExitAsync(TimeSpan.FromMinutes(10));
                old.Purge("repo");
                Note("Restored the game folder left deployed by a previous run.");
            }

            await _manager!.DisposeAsync();
            _manager = null;
            ModIt.Storage.SqliteDatabase.ClearAllPools();
            DeleteHome();
        }

        Assert.Empty(Process.GetProcessesByName("REPO"));
        var before = Snapshot(game!);
        Note($"Snapshot: {before.Count} files");

        var (core, games) = Open();
        core.AddGame(games.GameTypes.Single(t => t.PluginId == "modit.game.repo"), "R.E.P.O.", game!, "repo");
        core.CreateProfile("repo", "Alpha");
        var installed = core.InstallFromSource("repo", "modit.source.thunderstore", "Zehs-REPOLib", addToProfile: "Alpha");
        Note("Installed: " + string.Join(", ", installed.Steps.Select(s => $"{s.PackageId} {s.Version}{(s.Dependency ? " (dependency)" : "")}")));

        var report = core.DeployAndSettle("repo", "Alpha");
        Note($"Deployed: {report.Linked} linked, {report.Copied} copied, {report.BackedUp} original file(s) backed up");
        Assert.True(File.Exists(Path.Combine(game!, "BepInEx", "core", "BepInEx.Preloader.dll")), "BepInEx deployed");
        var repoLibDll = Directory.EnumerateFiles(Path.Combine(game!, "BepInEx", "plugins"), "REPOLib.dll", SearchOption.AllDirectories).FirstOrDefault();
        Assert.NotNull(repoLibDll);

        var restored = false;
        try
        {
            // Launch exactly like the Play button: through Steam.
            var launchedAt = DateTime.Now;
            core.Launch("repo");
            Note("Launched through Steam (steam://rungameid/" + AppId + ").");

            var bepinexLog = Path.Combine(game!, "BepInEx", "LogOutput.log");
            var (loaded, logText) = await WaitForLogAsync(bepinexLog, launchedAt, TimeSpan.FromMinutes(4));
            Note("BepInEx log excerpt:\n" + string.Join("\n", logText.Split('\n').Where(l =>
                l.Contains("BepInEx", StringComparison.Ordinal) && (l.Contains("Loading", StringComparison.Ordinal) || l.Contains("Chainloader", StringComparison.Ordinal) || l.Contains("REPOLib", StringComparison.Ordinal))).Take(15)));
            Assert.True(loaded, "BepInEx should report REPOLib loaded and the chainloader finished");

            // Close the game we started, the polite way (same as its window's X button).
            foreach (var p in Process.GetProcessesByName("REPO"))
            {
                p.CloseMainWindow();
            }

            Note("Asked the game to close; waiting for it to exit (close it yourself if it doesn't).");
            await WaitForExitAsync(TimeSpan.FromMinutes(10));
            Note("Game exited.");

            core.Purge("repo");
            restored = true;
            Note("Restored the game folder.");
        }
        finally
        {
            if (!restored)
            {
                Note("NOT restored yet. Close the game and run the test again to finish restoring.");
            }
        }

        var after = Snapshot(game!);
        var changed = before.Where(kv => !after.TryGetValue(kv.Key, out var v) || v != kv.Value).Select(kv => kv.Key).ToList();
        var created = after.Keys.Except(before.Keys, StringComparer.OrdinalIgnoreCase).ToList();
        Note($"After restore: {changed.Count} original file(s) differ; {created.Count} file(s) created by the game while it ran: {string.Join(", ", created.Take(20))}");
        Assert.Empty(changed);
        Assert.All(created, f => Assert.StartsWith("BepInEx", f, StringComparison.OrdinalIgnoreCase)); // only BepInEx's own runtime files

        await _manager!.DisposeAsync();
        _manager = null;
        ModIt.Storage.SqliteDatabase.ClearAllPools();
        DeleteHome();
    }

    private static async Task<(bool Loaded, string Text)> WaitForLogAsync(string path, DateTime after, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        var text = "";
        while (sw.Elapsed < timeout)
        {
            if (File.Exists(path) && File.GetLastWriteTime(path) >= after.AddSeconds(-5))
            {
                try
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream);
                    text = await reader.ReadToEndAsync();
                }
                catch (IOException)
                {
                }

                if (text.Contains("REPOLib", StringComparison.Ordinal) && text.Contains("Chainloader startup complete", StringComparison.Ordinal))
                {
                    return (true, text);
                }
            }

            await Task.Delay(2000);
        }

        return (false, text);
    }

    private static async Task WaitForExitAsync(TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (Process.GetProcessesByName("REPO").Length > 0)
        {
            if (sw.Elapsed > timeout)
            {
                throw new TimeoutException("R.E.P.O. is still running; close it and run the test again to finish restoring.");
            }

            await Task.Delay(2000);
        }

        await Task.Delay(3000); // let Windows release the loader DLL
    }

    /// <summary>Hashes files up to 32 MiB; larger ones are compared by size and write time.</summary>
    private static SortedDictionary<string, string> Snapshot(string dir) =>
        new(Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).ToDictionary(
            f => Path.GetRelativePath(dir, f),
            f =>
            {
                var info = new FileInfo(f);
                return info.Length > 32 * 1024 * 1024
                    ? $"{info.Length}:{info.LastWriteTimeUtc.Ticks}"
                    : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)));
            }), StringComparer.OrdinalIgnoreCase);

    private static void DeleteHome()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(Home, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(f, FileAttributes.Normal);
            }

            Directory.Delete(Home, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_manager is not null)
        {
            await _manager.DisposeAsync();
        }
    }
}
