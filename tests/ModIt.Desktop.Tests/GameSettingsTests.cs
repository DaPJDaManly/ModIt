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
        GeneratesFiles = true,
        Settings =
        [
            new GameSetting("loader", "Mod loader", ["fabric", "quilt", "neoforge"], "fabric", null) { Locked = true },
            new GameSetting("gameVersion", "Game version", [], "1.21.1", null) { Locked = true },
            new GameSetting("loaderVersion", "Mod loader version", [], "", null) { OptionsFrom = ["loader", "gameVersion"], NeedsSetup = true },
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
            Assert.Equal(["loader", "gameVersion", "loaderVersion", "memory"], fields.Select(f => f.Key));
            Assert.All(fields, f => Assert.False(f.IsLocked)); // everything can be chosen when the game is added
            var builds = fields[2];
            Assert.True(SpinWait.SpinUntil(() => builds.Choices.Contains("0.16.9"), 5000)); // fabric's builds, listed straight away

            // Changing the loader lists that loader's builds instead (stable first, then betas).
            fields[0].SelectedIndex = 1; // quilt
            Assert.True(SpinWait.SpinUntil(() => builds.Choices.SequenceEqual(["0.27.1", "0.28.0-beta.2 (beta)"]), 5000));
            builds.SelectedIndex = 1;
            fields[1].Text = " 1.20.1 ";
            Assert.True(SpinWait.SpinUntil(() => builds.Choices.Count == 2 && builds.Status is null, 5000));
            builds.SelectedIndex = 1; // reloaded for the new version, so pick again
            Assert.Contains("4 GB", fields[3].Choices); // memory shown in GB
        });

        var games = new GamesViewModel(_services);
        await games.AddGameCommand.ExecuteAsync(null);
        Assert.Single(_dialogs.ShownForms); // one form, not one question per setting
        var id = Assert.Single(_core.Library.ListGames()).GameId;
        Assert.Equal(new Dictionary<string, string> { ["loader"] = "quilt", ["gameVersion"] = "1.20.1", ["loaderVersion"] = "0.28.0-beta.2", ["memory"] = "4" }, _core.SettingsOf(id));

        _core.CreateProfile(id, "Main");
        var ws = new GameWorkspaceViewModel(_services, id);
        await ws.LoadAsync();
        Assert.Equal("Mod loader: quilt · Game version: 1.20.1 · Mod loader version: 0.28.0-beta.2 · Memory (GB): 4 GB", ws.SettingsSummary);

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

        // The mod loader version can change later: its builds are listed with the current one selected, and changing it
        // says first which problems it would bring with this profile's mods.
        var builds2 = ws.SettingsFields.Single(f => f.Key == "loaderVersion");
        Assert.False(builds2.IsLocked);
        Assert.True(SpinWait.SpinUntil(() => builds2.Status is null && builds2.Choices.Count == 2, 5000));
        Assert.Equal("0.28.0-beta.2", builds2.Value);
        builds2.SelectedIndex = 0; // 0.27.1
        _dialogs.Confirms.Enqueue(false);
        await ws.SaveSettingsCommand.ExecuteAsync(null);
        Assert.Equal("Some mods won't work with this", _dialogs.ConfirmTitles[^1]);
        Assert.Equal("0.28.0-beta.2", _core.SettingsOf(id)["loaderVersion"]); // cancelled: nothing changed
        _dialogs.Confirms.Enqueue(true);
        await ws.SaveSettingsCommand.ExecuteAsync(null);
        Assert.Equal("0.27.1", _core.SettingsOf(id)["loaderVersion"]);

        // A shared modlist carries the settings that make the setup (not the memory, which is each PC's own), so a friend's
        // import can make a matching one.
        var shared = _core.Modlists.Build(id, "Main");
        Assert.Equal(new Dictionary<string, string> { ["loader"] = "quilt", ["gameVersion"] = "1.20.1", ["loaderVersion"] = "0.27.1" }, ModlistService.SettingsIn(shared));
        var roundTrip = ModIt.Modlists.ModlistFile.Parse(ModIt.Modlists.ModlistFile.ToBytes(shared));
        Assert.Equal(ModlistService.SettingsIn(shared), ModlistService.SettingsIn(roundTrip));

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

        public bool IsAvailable(string pluginId) => true;

        /// <summary>A mod that needs loader 0.28 or newer: a problem with anything older.</summary>
        public GeneratedFiles? GenerateFiles(string pluginId, string gameType, GenerationContext context, CancellationToken cancellationToken) =>
            new([], context.Settings.GetValueOrDefault("loaderVersion") == "0.27.1"
                ? [new GameDiagnostic("error", "wrong-loader-version", "Shiny Mod needs Quilt Loader 0.28 or newer, but this modlist has Quilt Loader 0.27.1.")]
                : [], []);

        /// <summary>Loader builds per loader: what the plugin would list for the chosen loader and version.</summary>
        public IReadOnlyList<(string Value, string Label)> SettingOptions(string pluginId, string gameType, string key, IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken) =>
            settings.GetValueOrDefault("loader") switch
            {
                "quilt" => [("0.27.1", "0.27.1"), ("0.28.0-beta.2", "0.28.0-beta.2 (beta)")],
                "fabric" => [("0.16.9", "0.16.9")],
                _ => [],
            };

        public InstallPlanProposal PlanInstall(string pluginId, string gameType, string extractedRoot, IReadOnlyList<string> files, string archiveFileName, string? packageHint,
            IReadOnlyDictionary<string, string> settings, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
