using ModIt.Core;
using ModIt.Desktop.ViewModels;
using ModIt.Platform;
using ModIt.Platform.Windows;
using ModIt.Storage;

namespace ModIt.Desktop.Tests;

/// <summary>
/// Game settings declared by a game plugin: all asked at once when adding the game; afterwards a Settings tab shows them
/// all, settings chosen at creation (locked) can't change, and memory is picked from a list in GB.
/// </summary>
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
            new GameSetting("loader", "Mod loader", ["fabric", "quilt", "neoforge"], "fabric", null) { Locked = true },
            new GameSetting("gameVersion", "Game version", [], "1.21.1", null) { Locked = true },
            new GameSetting("memory", "Memory (GB)", ["2", "4", "6", "8"], "4", null) { Kind = "memory" },
        ],
    };

    public GameSettingsTests()
    {
        _core = ModItApp.Open(Path.Combine(_root, "home"), PlatformFactory.CreateForCurrentOs(), integrations: new TypesOnly());
        _services = new Services.AppServices(_core, _dialogs, new FakeTheme(), new Services.NotificationsViewModel(TimeSpan.FromMilliseconds(50)));
    }

    [Fact]
    public async Task AddGame_AsksAllSettingsAtOnce_ThenTheSettingsTabChangesOnlyWhatMayChange()
    {
        var folder = Path.Combine(_root, "instance");
        Directory.CreateDirectory(folder);
        _dialogs.Folders.Enqueue(folder);
        _dialogs.Prompts.Enqueue("My Pack"); // name
        _dialogs.SettingsForms.Enqueue(fields =>
        {
            Assert.Equal(["loader", "gameVersion", "memory"], fields.Select(f => f.Key));
            Assert.All(fields, f => Assert.False(f.IsLocked)); // everything can be chosen when the game is added
            fields[0].SelectedIndex = 1; // quilt
            fields[1].Text = " 1.20.1 ";
            Assert.Contains("4 GB", fields[2].Choices); // memory shown in GB
        });

        var games = new GamesViewModel(_services);
        await games.AddGameCommand.ExecuteAsync(null);
        Assert.Single(_dialogs.ShownForms); // one form, not one question per setting
        var id = Assert.Single(_core.Library.ListGames()).GameId;
        Assert.Equal(new Dictionary<string, string> { ["loader"] = "quilt", ["gameVersion"] = "1.20.1", ["memory"] = "4" }, _core.SettingsOf(id));

        var ws = new GameWorkspaceViewModel(_services, id);
        await ws.LoadAsync();
        Assert.Equal("Mod loader: quilt · Game version: 1.20.1 · Memory (GB): 4 GB", ws.SettingsSummary);

        // The Settings tab: the loader and version are shown but locked; memory is a list.
        ws.ChangeSettingsCommand.Execute(null);
        Assert.True(ws.IsGameSettings);
        var loader = ws.SettingsFields.Single(f => f.Key == "loader");
        Assert.True(loader.IsLocked);
        Assert.Equal("quilt", loader.ValueText);
        var memory = ws.SettingsFields.Single(f => f.Key == "memory");
        Assert.True(memory.IsChoice);
        memory.SelectedIndex = memory.Choices.ToList().IndexOf("2 GB");
        await ws.SaveSettingsCommand.ExecuteAsync(null);
        Assert.Equal("2", _core.SettingsOf(id)["memory"]);

        // Locked settings keep their value even if something tries to change them.
        _core.UpdateGameSettings(id, new Dictionary<string, string> { ["loader"] = "neoforge", ["gameVersion"] = "1.21.1", ["memory"] = "6" });
        Assert.Equal(("quilt", "1.20.1", "6"), (_core.SettingsOf(id)["loader"], _core.SettingsOf(id)["gameVersion"], _core.SettingsOf(id)["memory"]));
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
