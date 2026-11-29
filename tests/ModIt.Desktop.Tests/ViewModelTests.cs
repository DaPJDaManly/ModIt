using ModIt.Desktop.Services;
using ModIt.Desktop.ViewModels;
using ModIt.Installation;

namespace ModIt.Desktop.Tests;

public sealed class ViewModelTests : IDisposable
{
    private readonly DesktopTestEnv _env = new();

    public void Dispose() => _env.Dispose();

    private async Task<string> AddGameViaUi(string name = "Demo Game")
    {
        var games = new GamesViewModel(_env.Services);
        _env.Dialogs.Folders.Enqueue(_env.GameDir);
        _env.Dialogs.Prompts.Enqueue(name);
        await games.AddFolderGameCommand.ExecuteAsync(null);
        return Assert.Single(games.Games).GameId;
    }

    [Fact]
    public async Task AddFolderGame_RegistersGameWithUniqueId()
    {
        var id = await AddGameViaUi("Demo Game");
        Assert.Equal("demo-game", id);
        Assert.Equal("demo-game-2", GamesViewModel.UniqueGameId(_env.Core, "Demo Game"));
        Assert.Equal("game", GamesViewModel.UniqueGameId(_env.Core, "!!!"));
    }

    [Fact]
    public async Task AddFolderGame_CancelledPicker_DoesNothing()
    {
        var games = new GamesViewModel(_env.Services);
        _env.Dialogs.Folders.Enqueue(null);
        await games.AddFolderGameCommand.ExecuteAsync(null);
        Assert.Empty(_env.Core.Library.ListGames());
    }

    [Fact]
    public async Task Workspace_FullLifecycle_ThroughViewModel()
    {
        File.WriteAllText(Path.Combine(_env.GameDir, "config.txt"), "ORIGINAL");
        var id = await AddGameViaUi();
        var ws = new GameWorkspaceViewModel(_env.Services, id);
        await ws.LoadAsync();
        Assert.False(ws.HasProfile);
        Assert.False(ws.DeployCommand.CanExecute(null));

        _env.Dialogs.Prompts.Enqueue("Main");
        await ws.NewProfileCommand.ExecuteAsync(null);
        Assert.Equal("Main", ws.SelectedProfile?.Name);

        _env.Dialogs.Archives.Enqueue(_env.MakeZip("ModA", ("config.txt", "A"), ("a/file.txt", "a")));
        await ws.InstallFromFileCommand.ExecuteAsync(null);
        _env.Dialogs.Archives.Enqueue(_env.MakeZip("ModB", ("config.txt", "B")));
        await ws.InstallFromFileCommand.ExecuteAsync(null);

        Assert.Equal(["ModA", "ModB"], ws.Mods.Select(m => m.Name));
        Assert.True(ws.HasPendingChanges);
        Assert.Single(ws.Conflicts);
        Assert.Equal("ModB", ws.Conflicts[0].Winner);

        await ws.DeployCommand.ExecuteAsync(null);
        Assert.Equal("B", File.ReadAllText(Path.Combine(_env.GameDir, "config.txt")));
        Assert.False(ws.HasPendingChanges);
        Assert.True(ws.SelectedProfileIsDeployed);
        Assert.Equal(1, ws.OriginalsBackedUp);

        // Reorder: ModB to the top (lowest priority) → ModA wins after deploy.
        await ws.MoveUpCommand.ExecuteAsync(ws.Mods.Single(m => m.Name == "ModB"));
        Assert.Equal(["ModB", "ModA"], ws.Mods.Select(m => m.Name));
        Assert.True(ws.HasPendingChanges);
        await ws.DeployCommand.ExecuteAsync(null);
        Assert.Equal("A", File.ReadAllText(Path.Combine(_env.GameDir, "config.txt")));

        // Disable via the checkbox binding.
        ws.Mods.Single(m => m.Name == "ModA").Enabled = false;
        await WaitUntil(() => ws.HasPendingChanges);
        await ws.DeployCommand.ExecuteAsync(null);
        Assert.Equal("B", File.ReadAllText(Path.Combine(_env.GameDir, "config.txt")));
        Assert.False(File.Exists(Path.Combine(_env.GameDir, "a", "file.txt")));

        // Purge asks first; declining changes nothing.
        _env.Dialogs.Confirms.Enqueue(false);
        await ws.PurgeCommand.ExecuteAsync(null);
        Assert.Equal("B", File.ReadAllText(Path.Combine(_env.GameDir, "config.txt")));

        _env.Dialogs.Confirms.Enqueue(true);
        await ws.PurgeCommand.ExecuteAsync(null);
        Assert.Equal("ORIGINAL", File.ReadAllText(Path.Combine(_env.GameDir, "config.txt")));
        Assert.False(ws.HasDeployment);
        Assert.All(_env.Services.Jobs.History, j => Assert.Equal(JobState.Succeeded, j.State));
    }

    [Fact]
    public async Task Workspace_RemoveAndReAdd_UsesInstalledList()
    {
        var id = await AddGameViaUi();
        var ws = new GameWorkspaceViewModel(_env.Services, id);
        await ws.LoadAsync();
        _env.Dialogs.Prompts.Enqueue("P");
        await ws.NewProfileCommand.ExecuteAsync(null);
        _env.Dialogs.Archives.Enqueue(_env.MakeZip("ModA", ("x.txt", "x")));
        await ws.InstallFromFileCommand.ExecuteAsync(null);

        await ws.RemoveFromProfileCommand.ExecuteAsync(ws.Mods[0]);
        Assert.Empty(ws.Mods);
        var available = Assert.Single(ws.AvailableMods);

        await ws.AddToProfileCommand.ExecuteAsync(available);
        Assert.Single(ws.Mods);
        Assert.Empty(ws.AvailableMods);
    }

    [Fact]
    public async Task FailedJob_ShowsErrorNotification_AndIsRecorded()
    {
        var id = await AddGameViaUi();
        var ws = new GameWorkspaceViewModel(_env.Services, id);
        await ws.LoadAsync();
        _env.Dialogs.Prompts.Enqueue("P");
        await ws.NewProfileCommand.ExecuteAsync(null);

        var bogus = Path.Combine(_env.Root, "archives", "not-an-archive.zip");
        File.WriteAllText(bogus, "nope");
        _env.Dialogs.Archives.Enqueue(bogus);
        await ws.InstallFromFileCommand.ExecuteAsync(null);

        Assert.Contains(_env.Services.Notifications.History, n => n.Level == NotificationLevel.Error);
        Assert.Contains(_env.Services.Jobs.History, j => j.State == JobState.Failed);
        Assert.Empty(ws.Mods);
    }

    [Fact]
    public async Task InterruptedOperation_PromptsRecovery_AndRollBackClearsIt()
    {
        var id = await AddGameViaUi();
        _env.Core.CreateProfile(id, "P");
        _env.Core.InstallMod(id, _env.MakeZip("ModA", ("x.txt", "x"), ("y.txt", "y")), "ModA");
        _env.Core.AddModToProfile(id, "P", "ModA");

        var crashing = ModIt.Core.ModItApp.Open(_env.Core.Paths.Home, ModIt.Platform.Windows.PlatformFactory.CreateForCurrentOs(), new ThrowingCrashInjector("op-performed", 0));
        Assert.Throws<SimulatedCrashException>(() => crashing.Deploy(id, "P"));

        var shell = new MainWindowViewModel(_env.Services, new DialogHost());
        await shell.CheckRecoveryAsync();
        Assert.NotNull(shell.Recovery);
        Assert.Single(shell.Recovery!.Items);

        await shell.Recovery.RollBackCommand.ExecuteAsync(null);
        Assert.Null(shell.Recovery);
        Assert.Empty(_env.Core.FindInterrupted());
        Assert.False(File.Exists(Path.Combine(_env.GameDir, "x.txt")));
    }

    [Fact]
    public void Shell_NavigatesBetweenPages_AndOpensGames()
    {
        var shell = new MainWindowViewModel(_env.Services, new DialogHost());
        Assert.IsType<HomeViewModel>(shell.CurrentPage);

        foreach (var item in shell.NavItems)
        {
            shell.SelectedNav = item;
            Assert.Equal(item.Title, shell.CurrentPage!.Title);
        }

        shell.OpenGame("anything");
        Assert.IsType<GameWorkspaceViewModel>(shell.CurrentPage);
        Assert.Equal("games", shell.SelectedNav!.Key);

        shell.GoToGames();
        Assert.IsType<GamesViewModel>(shell.CurrentPage);
    }

    [Fact]
    public void Settings_ThemeSelection_AppliesTheme()
    {
        var settings = new SettingsViewModel(_env.Services);
        settings.SelectedTheme = ThemeChoice.Light;
        Assert.Equal(ThemeChoice.Light, _env.Services.Theme.Current);
    }

    [Fact]
    public async Task Notifications_InfoAutoDismisses_ErrorsStay()
    {
        var n = _env.Services.Notifications;
        n.Show(NotificationLevel.Success, "ok", "done");
        n.Show(NotificationLevel.Error, "bad", "broken");
        await WaitUntil(() => n.Toasts.Count == 1);
        Assert.Equal("bad", n.Toasts[0].Title);
        Assert.Equal(2, n.History.Count);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(25);
        }

        Assert.True(condition(), "condition not reached in time");
    }
}
