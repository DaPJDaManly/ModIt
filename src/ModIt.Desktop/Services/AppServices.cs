using ModIt.Core;

namespace ModIt.Desktop.Services;

public interface INavigator
{
    /// <summary>Opens a game's workspace; <paramref name="profile"/>: the modlist to show (a game with one folder).</summary>
    void OpenGame(string gameId, string? profile = null);

    /// <summary>Opens the page listing every setup of a grouped game type ("pluginId:gameType").</summary>
    void OpenGameGroup(string typeKey);

    /// <summary>Opens Supported Games (inside My Games): every game ModIt can add.</summary>
    void OpenSupportedGames();

    /// <summary>Opens Get modpacks for a grouped game type ("pluginId:gameType").</summary>
    void OpenModpacks(string typeKey);

    /// <summary>Opens a game's Tools page, for one of its modlists when given.</summary>
    void OpenTools(string gameId, string? modlist = null);

    void GoHome();

    void GoToGames();

    /// <summary>Opens a sidebar destination by key ("games", "plugins", "upload", …).</summary>
    void Navigate(string key);
}

public enum ThemeChoice
{
    Dark,
    Light,
    System,
}

public interface IThemeService
{
    ThemeChoice Current { get; }

    void Apply(ThemeChoice theme);

    /// <summary>The skin in use (ModIt.UI.Skins.SkinCatalog id); "default" is ModIt's own look, which follows the Theme.</summary>
    string Skin => ModIt.UI.Skins.SkinCatalog.DefaultId;

    /// <summary>Switches the whole application to a skin at once (no restart), and remembers it.</summary>
    void ApplySkin(string skinId)
    {
    }
}

/// <summary>Shared services handed to every page view model.</summary>
public sealed class AppServices(ModItApp core, IDialogService dialogs, IThemeService theme, NotificationsViewModel? notifications = null,
    ModIt.Plugins.Host.PluginManager? plugins = null, ModIt.Plugins.Host.PluginGameIntegrations? gameIntegrations = null,
    ModIt.Plugins.Host.PluginModSources? modSources = null)
{
    public ModItApp Core { get; } = core;

    /// <summary>The plugin host, when plugins are enabled for this session.</summary>
    public ModIt.Plugins.Host.PluginManager? Plugins { get; } = plugins;

    /// <summary>Mod sources provided by plugins, when plugins are enabled for this session.</summary>
    public ModIt.Plugins.Host.PluginModSources? ModSources { get; } = modSources;

    /// <summary>Re-asks plugins which games and mod sources they provide (after plugins are enabled/disabled).</summary>
    public async Task RefreshGameTypesAsync()
    {
        if (gameIntegrations is not null)
        {
            await gameIntegrations.RefreshAsync();
        }

        if (ModSources is not null)
        {
            await ModSources.RefreshAsync();
        }
    }

    public IDialogService Dialogs { get; } = dialogs;

    /// <summary>Which download-link schemes Windows opens with ModIt (null where that isn't available).</summary>
    public ILinkHandlers? LinkHandlers { get; init; }

    /// <summary>The interface sounds (silent unless the app sets the real player, so tests never make a sound).</summary>
    public IUiSounds Sounds { get; init; } = SilentUiSounds.Instance;

    private DownloadLinkOpener? _links;

    /// <summary>Opens download links sites send to ModIt (after the user confirms).</summary>
    public DownloadLinkOpener Links => _links ??= new DownloadLinkOpener(this);

    public IThemeService Theme { get; } = theme;

    public NotificationsViewModel Notifications { get; } = notifications ?? new NotificationsViewModel();

    private JobsViewModel? _jobs;

    public JobsViewModel Jobs => _jobs ??= new JobsViewModel(Core, Notifications);

    /// <summary>Set by the shell once it exists.</summary>
    public INavigator Navigator { get; set; } = NullNavigator.Instance;

    private sealed class NullNavigator : INavigator
    {
        public static NullNavigator Instance { get; } = new();

        public void OpenGame(string gameId, string? profile = null)
        {
        }

        public void OpenGameGroup(string typeKey)
        {
        }

        public void OpenSupportedGames()
        {
        }

        public void OpenTools(string gameId, string? modlist = null)
        {
        }

        public void OpenModpacks(string typeKey)
        {
        }

        public void GoHome()
        {
        }

        public void Navigate(string key)
        {
        }

        public void GoToGames()
        {
        }
    }
}
