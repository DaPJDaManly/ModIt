using ModIt.Core;
using ModIt.Desktop.ViewModels;
using ModIt.Platform;
using ModIt.Platform.Windows;
using ModIt.Storage;

namespace ModIt.Desktop.Tests;

/// <summary>Game settings declared by a game plugin: asked when adding the game, shown and changeable on the Overview.</summary>
public sealed class GameSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modit-tests", "settings-" + Guid.NewGuid().ToString("N")[..10]);
    private readonly FakeDialogs _dialogs = new();
    private readonly ModItApp _core;
    private readonly Services.AppServices _services;

    private static readonly GameTypeDescriptor Type = new("test.blocks", "instance", "Block Game", null, new Dictionary<string, string> { ["instance"] = "" }, "folder")
    {
        Settings =
        [
            new GameSetting("loader", "Mod loader", ["fabric", "quilt", "neoforge"], "fabric", null),
            new GameSetting("gameVersion", "Game version", [], "1.21.1", null),
        ],
    };

    public GameSettingsTests()
    {
        _core = ModItApp.Open(Path.Combine(_root, "home"), PlatformFactory.CreateForCurrentOs(), integrations: new TypesOnly());
        _services = new Services.AppServices(_core, _dialogs, new FakeTheme(), new Services.NotificationsViewModel(TimeSpan.FromMilliseconds(50)));
    }

    [Fact]
    public async Task AddGame_AsksForSettings_AndTheOverviewShowsAndChangesThem()
    {
        var folder = Path.Combine(_root, "instance");
        Directory.CreateDirectory(folder);
        _dialogs.Folders.Enqueue(folder);
        _dialogs.Prompts.Enqueue("My Pack");     // name
        _dialogs.Choices.Enqueue(1);             // loader: quilt
        _dialogs.Prompts.Enqueue(" 1.20.1 ");    // game version

        var games = new GamesViewModel(_services);
        await games.AddGameCommand.ExecuteAsync(null);
        var id = Assert.Single(_core.Library.ListGames()).GameId;
        Assert.Equal(new Dictionary<string, string> { ["loader"] = "quilt", ["gameVersion"] = "1.20.1" }, _core.SettingsOf(id));

        var ws = new GameWorkspaceViewModel(_services, id);
        await ws.LoadAsync();
        Assert.True(ws.HasSettings);
        Assert.Equal("Mod loader: quilt · Game version: 1.20.1", ws.SettingsSummary);

        _dialogs.Choices.Enqueue(2);
        _dialogs.Prompts.Enqueue("1.21.1");
        await ws.ChangeSettingsCommand.ExecuteAsync(null);
        Assert.Equal("Mod loader: neoforge · Game version: 1.21.1", ws.SettingsSummary);
        Assert.Equal("neoforge", _core.SettingsOf(id)["loader"]);
    }

    public void Dispose()
    {
        SqliteDatabase.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class TypesOnly : IGameIntegrations
    {
        public IReadOnlyList<GameTypeDescriptor> GameTypes => [Type];

        public bool IsAvailable(string pluginId) => false;

        public InstallPlanProposal PlanInstall(string pluginId, string gameType, string extractedRoot, IReadOnlyList<string> files, string archiveFileName, string? packageHint,
            IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
