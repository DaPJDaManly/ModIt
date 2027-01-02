using ModIt.Core;
using ModIt.Desktop.ViewModels;
using ModIt.Installation;
using ModIt.Platform;
using ModIt.Platform.Windows;
using ModIt.Storage;

namespace ModIt.Desktop.Tests;

/// <summary>A change that comes back after every deploy (here a game plugin that never writes the same file twice) is named, and doesn't stop the game.</summary>
public sealed class StuckChangeTests : IDisposable
{
    private static readonly GameTypeDescriptor Type = new("test.game", "tg", "Test Game", null, new Dictionary<string, string> { ["game"] = "" }, "detect")
    {
        LaunchUri = "steam://rungameid/123",
        GeneratesFiles = true,
    };

    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "stuck-" + Guid.NewGuid().ToString("N")[..10]);

    public void Dispose()
    {
        SqliteDatabase.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the page may still be reading the library in the background
        }
    }

    [Fact]
    public Task AChangeThatNeverSettles_IsNamed_AndTheGameStillStarts() => Ui.Run(() => Ui.Wait(Check()));

    private async Task Check()
    {
        var game = Path.Combine(_root, "game");
        Directory.CreateDirectory(game);
        var launcher = new Launcher();
        var dialogs = new FakeDialogs();
        var core = ModItApp.Open(Path.Combine(_root, "home"), PlatformFactory.CreateForCurrentOs(), integrations: new Types(), services: new ModItServices { Launcher = launcher });
        var services = new Services.AppServices(core, dialogs, new FakeTheme(), new Services.NotificationsViewModel(TimeSpan.FromMilliseconds(50)));
        core.AddGame(Type, "Test Game", game, "tg");
        core.CreateProfile("tg", "Main");

        var ws = new GameWorkspaceViewModel(services, "tg");
        await ws.LoadAsync();
        Assert.Contains("Copy: game/order.txt", ws.StatusText, StringComparison.Ordinal);

        dialogs.Choices.Enqueue(0); // "Deploy, then play"
        await ws.PlayCommand.ExecuteAsync(null);
        Assert.True(ws.HasPendingChanges);
        Assert.Single(launcher.Started);
        Assert.Contains(services.Notifications.History, n => n.Title == "Deployed, but something still differs" && n.Message.Contains("order.txt", StringComparison.Ordinal));
    }

    private sealed class Launcher : IUriLauncher
    {
        public List<string> Started { get; } = [];

        public void Open(Uri uri) => Started.Add(uri.AbsoluteUri);

        public void Start(string program, IReadOnlyList<string> args, string? workingDirectory) => Started.Add(program);
    }

    private sealed class Types : IGameIntegrations
    {
        private int _written;

        public IReadOnlyList<GameTypeDescriptor> GameTypes => [Type];

        public bool IsAvailable(string pluginId) => true;

        public InstallPlanProposal PlanInstall(string pluginId, string gameType, string extractedRoot, IReadOnlyList<string> files, string archiveFileName, string? packageHint,
            IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken) => new(InstallPlan.Everything("game"), null, null, []);

        public GeneratedFiles? GenerateFiles(string pluginId, string gameType, GenerationContext context, CancellationToken cancellationToken) =>
            new([new GeneratedFile("game", "order.txt", $"{Interlocked.Increment(ref _written)}")], [], []);
    }
}
