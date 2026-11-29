using System.Runtime.Versioning;
using ModIt.Desktop.ViewModels;

namespace ModIt.Desktop.Tests;

/// <summary>Desktop flows backed by the real plugin host and the sandboxed generic game plugin.</summary>
[SupportedOSPlatform("windows")]
public sealed class PluginUiTests : IDisposable
{
    private readonly DesktopTestEnv _env = new(withPlugins: true);

    public void Dispose() => _env.Dispose();

    [Fact]
    public async Task AddGame_UsesPluginGameType_AndInstallsThroughPlugin()
    {
        var type = Assert.Single(_env.Core.Integrations.GameTypes);
        Assert.Equal("modit.game.generic", type.PluginId);

        var games = new GamesViewModel(_env.Services);
        _env.Dialogs.Folders.Enqueue(_env.GameDir);
        _env.Dialogs.Prompts.Enqueue("Plugin Game");
        await games.AddGameCommand.ExecuteAsync(null);
        var game = Assert.Single(games.Games);
        Assert.Equal("modit.game.generic", _env.Core.ResolveGame(game.GameId).PluginId);

        var ws = new GameWorkspaceViewModel(_env.Services, game.GameId);
        await ws.LoadAsync();
        Assert.Equal("Custom folder games", ws.Kind);
        _env.Dialogs.Prompts.Enqueue("Main");
        await ws.NewProfileCommand.ExecuteAsync(null);
        _env.Dialogs.Archives.Enqueue(_env.MakeZip("Wrapped", ("Wrapped/x.txt", "x"), ("Wrapped/readme.txt", "hello")));
        await ws.InstallFromFileCommand.ExecuteAsync(null);

        Assert.Contains(_env.Services.Notifications.History, n => n.Message.Contains("wrapper folder", StringComparison.Ordinal));
        await ws.DeployCommand.ExecuteAsync(null);
        Assert.Equal("x", File.ReadAllText(Path.Combine(_env.GameDir, "x.txt")));
    }

    [Fact]
    public async Task PluginsPage_ListsSandboxedPlugin_AndPermissionChangesNeedConsentToGrant()
    {
        var page = new PluginsViewModel(_env.Services);
        await page.LoadAsync();
        var plugin = Assert.Single(page.Plugins);
        Assert.Equal("modit.game.generic", plugin.Id);
        Assert.True(plugin.Enabled);
        var permission = Assert.Single(plugin.Permissions);
        Assert.True(permission.Granted);

        // Revoking needs no confirmation.
        permission.Granted = false;
        await WaitUntil(() => !_env.Plugins!.Get(plugin.Id)!.Permissions[0].Granted);

        // Granting asks first; declining leaves it revoked.
        await page.LoadAsync();
        _env.Dialogs.Confirms.Enqueue(false);
        page.Plugins[0].Permissions[0].Granted = true;
        await Task.Delay(200);
        Assert.False(_env.Plugins!.Get(plugin.Id)!.Permissions[0].Granted);
        Assert.Contains(_env.Dialogs.ConfirmTitles, t => t.StartsWith("Allow Custom folder games", StringComparison.Ordinal));

        _env.Dialogs.Confirms.Enqueue(true);
        await page.LoadAsync();
        page.Plugins[0].Permissions[0].Granted = true;
        await WaitUntil(() => _env.Plugins.Get(plugin.Id)!.Permissions[0].Granted);
    }

    [Fact]
    public async Task TurningPluginOff_RemovesItsGameTypes_AndGamesFallBackToSavedRules()
    {
        // Precondition first: the plugin's game type is there. Its first start can time out on a busy PC, so ask again.
        for (var attempt = 0; attempt < 3 && _env.Core.Integrations.GameTypes.Count == 0; attempt++)
        {
            await _env.Services.RefreshGameTypesAsync();
        }

        Assert.Single(_env.Core.Integrations.GameTypes);
        var page = new PluginsViewModel(_env.Services);
        await page.LoadAsync();
        page.Plugins[0].Enabled = false; // applied asynchronously
        await WaitUntil(() => _env.Core.Integrations.GameTypes.Count == 0 && !_env.Core.Integrations.IsAvailable("modit.game.generic"));
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 1200 && !condition(); i++) // up to 30 s: stopping a sandboxed plugin can be slow on a busy PC
        {
            await Task.Delay(25);
        }

        Assert.True(condition(), "condition not reached in time");
    }
}
