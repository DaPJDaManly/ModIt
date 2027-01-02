using System.Runtime.Versioning;
using System.Text;
using ModIt.Core;
using ModIt.Platform.Windows;
using ModIt.Plugins.Host;

namespace ModIt.Plugins.Tests;

/// <summary>
/// Opt-in validation against a REAL Skyrim SE installation (MODIT_REAL_SKYRIM=1). It writes to the real Data
/// folder and the real %LOCALAPPDATA%\Skyrim Special Edition\Plugins.txt, so only run it with the owner's
/// approval and with the game closed. It deploys a small generated test mod (no downloads), checks layout,
/// load order and Plugins.txt, then purges and requires the game folder and Plugins.txt to be exactly as before.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class RealSkyrimValidation : IAsyncDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "real-skyrim-" + Guid.NewGuid().ToString("N")[..10]);
    private PluginManager? _manager;

    [Fact]
    public async Task RealInstall_DeployAndPurge_RestoresEverything()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("MODIT_REAL_SKYRIM") == "1",
            "Set MODIT_REAL_SKYRIM=1 to validate against the real Skyrim SE install (writes to it, then restores it).");
        Assert.Empty(System.Diagnostics.Process.GetProcessesByName("SkyrimSE"));

        var game = new WindowsGameStores().FindSteamApp("489830");
        Assert.NotNull(game);
        var pluginsTxt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Skyrim Special Edition", "Plugins.txt");
        var pluginsTxtBefore = File.Exists(pluginsTxt) ? File.ReadAllBytes(pluginsTxt) : null;
        var before = Snapshot(game!);
        var log = new StringBuilder();
        log.AppendLine($"Game: {game} ({before.Count} files)");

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
        var core = ModItApp.Open(home, PlatformFactory.CreateForCurrentOs(), integrations: games);
        var type = games.GameTypes.Single(t => t.PluginId == "modit.game.skyrimse");
        core.AddGame(type, "Skyrim Special Edition", game!, "skyrimse");
        core.CreateProfile("skyrimse", "Validation");

        var zip = Path.Combine(_root, "modit-validation.zip");
        Directory.CreateDirectory(_root);
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        {
            void Add(string name, byte[] bytes)
            {
                using var s = z.CreateEntry(name).Open();
                s.Write(bytes);
            }

            Add("ModIt Validation/Data/ModItValidation.esp", SkyrimTests.Plugin(0, "Skyrim.esm", "Dawnguard.esm"));
            Add("ModIt Validation/Data/ModItValidationLight.esl", SkyrimTests.Plugin(0x200, "Skyrim.esm"));
            Add("ModIt Validation/Data/textures/modit-validation/readme.txt", Encoding.UTF8.GetBytes("ModIt validation file"));
        }

        core.InstallMod("skyrimse", zip, "ModIt Validation", "1");
        core.AddModToProfile("skyrimse", "Validation", "ModIt Validation");

        try
        {
            var preview = core.PreviewDeploy("skyrimse", "Validation");
            var order = preview.Generated!.Order.ToList();
            log.AppendLine("Order: " + string.Join(", ", order));
            foreach (var d in preview.Generated.Diagnostics)
            {
                log.AppendLine($"Diagnostic [{d.Severity}] {d.Code}: {d.Message}");
            }

            Assert.Equal(["Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm"], order.Take(5));
            Assert.DoesNotContain(preview.Generated.Diagnostics, d => d.Code is "SKY-MISSING-MASTER" or "SKY-MASTER-ORDER" or "SKY-BAD-PLUGIN");
            Assert.True(order.IndexOf("ModItValidationLight.esl") < order.IndexOf("ModItValidation.esp"), "light master before the regular plugin");

            var report = core.DeployAndSettle("skyrimse", "Validation");
            log.AppendLine($"Deploy: {report.Linked} linked, {report.Copied} copied, {report.BackedUp} backed up, fallbacks {report.HardlinkFallbacks.Count}; warnings: {string.Join(" | ", report.Warnings)}");

            var esp = Path.Combine(game!, "Data", "ModItValidation.esp");
            Assert.True(File.Exists(esp));
            Assert.True(File.Exists(Path.Combine(game!, "Data", "textures", "modit-validation", "readme.txt")));
            log.AppendLine($"Hard link count of the deployed .esp: {PlatformFactory.CreateForCurrentOs().GetHardLinkCount(esp)}");

            var written = File.ReadAllText(pluginsTxt);
            log.AppendLine("Plugins.txt after deploy:\n" + written);
            var active = written.Split("\r\n").Where(l => l.StartsWith('*')).Select(l => l[1..]).ToList();
            Assert.Equal(order.Where(p => !IsImplicit(p, order)).ToList(), active);
            Assert.Contains("ModItValidation.esp", active);
            Assert.Contains("ModItValidationLight.esl", active);

            Assert.True(core.DeployAndSettle("skyrimse", "Validation").NoChanges, "redeploy should be a no-op");
        }
        finally
        {
            core.Purge("skyrimse");
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "modit-real-skyrim-validation.log"), log.ToString());
        }

        Assert.Equal(before, Snapshot(game!));
        Assert.Equal(pluginsTxtBefore, File.Exists(pluginsTxt) ? File.ReadAllBytes(pluginsTxt) : null);
    }

    // Everything listed before the first non-official plugin is implicit (official masters + present ccc entries).
    private static bool IsImplicit(string plugin, List<string> order) =>
        order.IndexOf(plugin) < order.FindIndex(p => p.StartsWith("ModItValidation", StringComparison.OrdinalIgnoreCase));

    /// <summary>Hashes files up to 32 MiB; larger ones (BSAs, the executable) are compared by size and write time.</summary>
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

    public async ValueTask DisposeAsync()
    {
        if (_manager is not null)
        {
            await _manager.DisposeAsync();
        }

        ModIt.Storage.SqliteDatabase.ClearAllPools();
        try
        {
            if (Directory.Exists(_root))
            {
                foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(f, FileAttributes.Normal);
                }

                Directory.Delete(_root, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
