using System.IO.Compression;
using ModIt.Core;
using ModIt.Desktop.ViewModels;
using ModIt.Installation;
using ModIt.Platform;
using ModIt.Platform.Windows;
using ModIt.Storage;

namespace ModIt.Desktop.Tests;

/// <summary>Mods whose page says they need the game's script extender, in a modlist without it: the page warns, and so does Play.</summary>
public sealed class LaunchProgramNeedsTests : IDisposable
{
    private static readonly GameTypeDescriptor Type = new("test.game", "tg", "Test Game", null, new Dictionary<string, string> { ["game"] = "" }, "detect")
    {
        LaunchUri = "steam://rungameid/123",
        LaunchPrograms = [new LaunchProgram("game", "extender_loader.exe", "Extender") { RequiredAs = ["Extender"] }],
    };

    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "needs-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly Launcher _launcher = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly ModItApp _core;
    private readonly Services.AppServices _services;
    private readonly string _game;

    public LaunchProgramNeedsTests()
    {
        _game = Path.Combine(_root, "game");
        Directory.CreateDirectory(_game);
        _core = ModItApp.Open(Path.Combine(_root, "home"), PlatformFactory.CreateForCurrentOs(), integrations: new Types(),
            services: new ModItServices { Sources = new Pages(), Launcher = _launcher });
        _services = new Services.AppServices(_core, _dialogs, new FakeTheme(), new Services.NotificationsViewModel(TimeSpan.FromMilliseconds(50)));
        _core.AddGame(Type, "Test Game", _game, "tg");
        _core.CreateProfile("tg", "Main");
        _core.InstallMod("tg", Zip("extender", "extender_loader.exe"), "Script Extender", "2.2.6"); // in the library only
        _core.InstallFromSource("tg", "test.source", "Menus", null, "Main");
        _core.InstallFromSource("tg", "test.source", "Sounds", null, "Main");
    }

    public void Dispose()
    {
        SqliteDatabase.ClearAllPools();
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
            // the page may still be reading the library in the background
        }
    }

    [Fact]
    public Task ThePageAndPlay_Warn_AndPlayCanAddItFirst() => OnUiThread(async () =>
    {
        var ws = await Loaded();
        var warning = Assert.Single(ws.Diagnostics);
        Assert.True(warning.IsWarning);
        Assert.StartsWith("Menus needs Extender, which isn't in this modlist", warning.Message, StringComparison.Ordinal); // Sounds' page calls it optional
        Assert.Equal("Add Extender", Assert.Single(warning.Actions).Label);

        _core.Deploy("tg", "Main");
        await ws.LoadAsync();
        _dialogs.Choices.Enqueue(null); // closed: nothing starts
        await ws.PlayCommand.ExecuteAsync(null);
        Assert.Empty(_launcher.Started);

        _dialogs.Choices.Enqueue(1); // "Play anyway"
        await ws.PlayCommand.ExecuteAsync(null);
        Assert.Equal("steam://rungameid/123", Assert.Single(_launcher.Started));

        _dialogs.Choices.Enqueue(0); // "Add Extender, deploy, then play"
        await ws.PlayCommand.ExecuteAsync(null);
        Assert.Equal(Path.Combine(_game, "extender_loader.exe"), _launcher.Started[^1]);
        Assert.Contains(ws.Mods, m => m.Name == "Script Extender");
        Assert.Empty(ws.Diagnostics);

        await ws.PlayCommand.ExecuteAsync(null); // nothing left to ask
        Assert.Equal(3, _launcher.Started.Count);
    });

    [Fact]
    public Task TurnedOff_IsOfferedBack_AndADismissedWarning_StaysAway() => OnUiThread(async () =>
    {
        _core.AddModToProfile("tg", "Main", "Script Extender", enabled: false);
        var ws = await Loaded();
        Assert.Equal("Turn on Extender", Assert.Single(Assert.Single(ws.Diagnostics).Actions).Label);

        _core.Deploy("tg", "Main");
        await ws.LoadAsync();
        await ws.DismissProblemCommand.ExecuteAsync(ws.Diagnostics.Single());
        await ws.PlayCommand.ExecuteAsync(null); // no question
        Assert.Single(_launcher.Started);
        await ws.LoadAsync();
        Assert.Empty(ws.Diagnostics);
    });

    [Fact]
    public void WithoutAModThatNeedsIt_OrWithItPutThereByHand_NothingIsSaid()
    {
        _core.InstalledPackages("tg", "Main");
        Assert.NotNull(_core.LaunchProgramProblem("tg", "Main", null));
        File.WriteAllText(Path.Combine(_game, "extender_loader.exe"), "by hand");
        Assert.Null(_core.LaunchProgramProblem("tg", "Main", null));
        File.Delete(Path.Combine(_game, "extender_loader.exe"));

        // Updated since its page was read: what the page said still counts.
        _core.InstallMod("tg", Zip("menus2", "menus2.txt"), "Menus", "2.0");
        _core.RemoveModFromProfile("tg", "Main", "Menus");
        _core.AddModToProfile("tg", "Main", "Menus", "2.0");
        Assert.NotNull(_core.LaunchProgramProblem("tg", "Main", null));
        _core.SetModEnabled("tg", "Main", "Menus", false);
        Assert.Null(_core.LaunchProgramProblem("tg", "Main", null));
    }

    /// <summary>As in the app: what the page does in the background takes turns on the UI thread, so two loads never fill it at once.</summary>
    private static Task OnUiThread(Func<Task> test) => Ui.Run(() => Ui.Wait(test()));

    private async Task<GameWorkspaceViewModel> Loaded()
    {
        var ws = new GameWorkspaceViewModel(_services, "tg");
        await ws.LoadAsync();
        for (var i = 0; i < 200 && ws.Diagnostics.Count == 0; i++)
        {
            await Task.Delay(25); // the mods' pages are read after the modlist shows
        }

        return ws;
    }

    private string Zip(string name, string file)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, name + ".zip");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using var w = new StreamWriter(zip.CreateEntry(file).Open());
        w.Write(name);
        return path;
    }

    private sealed class Launcher : IUriLauncher
    {
        public List<string> Started { get; } = [];

        public void Open(Uri uri) => Started.Add(uri.AbsoluteUri);

        public void Start(string program, IReadOnlyList<string> args, string? workingDirectory) => Started.Add(program);
    }

    private sealed class Pages : IModSources
    {
        private static SourcePackage Page(string id, string? notes) => new(id, id, "Test", null, "1.0", 1, [], false, false, null)
        {
            Requirements = [new ModRequirement("Script Extender 64", null, "https://example.test", notes)],
        };

        private static readonly SourcePackage[] All = [Page("Menus", null), Page("Sounds", "Optional, for the volume menu")];

        public IReadOnlyList<ModSourceInfo> SourcesFor(string gameKey) => [new ModSourceInfo("test.source", "Fake Source", gameKey)];

        public IReadOnlyList<SourcePackage> Search(string sourcePluginId, string gameKey, string query, int limit, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) => All;

        public PackageRelease Resolve(string sourcePluginId, string gameKey, string packageId, string? version, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) => new(packageId, "1.0", [], null);

        public IReadOnlyList<SourceVersion> Versions(string sourcePluginId, string gameKey, string packageId, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null) => [new("1.0", null)];

        public IReadOnlyList<SourcePackage> Packages(string sourcePluginId, string gameKey, IReadOnlyList<string> packageIds, CancellationToken cancellationToken) => All.Where(p => packageIds.Contains(p.PackageId)).ToList();

        public ForeignProfile ReadForeignProfile(string sourcePluginId, string gameKey, string folder, CancellationToken cancellationToken) => throw new NotSupportedException();

        public string Download(string sourcePluginId, string gameKey, PackageRelease release, string targetDirectory, IProgress<JobProgress>? progress, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? context = null)
        {
            var path = Path.Combine(targetDirectory, release.PackageId + ".zip");
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            using var w = new StreamWriter(zip.CreateEntry(release.PackageId + ".txt").Open());
            w.Write(release.PackageId);
            return path;
        }
    }

    private sealed class Types : IGameIntegrations
    {
        public IReadOnlyList<GameTypeDescriptor> GameTypes => [Type];

        public bool IsAvailable(string pluginId) => false; // mods install as they are

        public InstallPlanProposal PlanInstall(string pluginId, string gameType, string extractedRoot, IReadOnlyList<string> files, string archiveFileName, string? packageHint,
            IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
