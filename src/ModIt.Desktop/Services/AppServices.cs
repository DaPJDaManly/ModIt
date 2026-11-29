using ModIt.Core;

namespace ModIt.Desktop.Services;

public interface INavigator
{
    void OpenGame(string gameId);

    void GoHome();

    void GoToGames();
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
}

/// <summary>Shared services handed to every page view model.</summary>
public sealed class AppServices(ModItApp core, IDialogService dialogs, IThemeService theme, NotificationsViewModel? notifications = null)
{
    public ModItApp Core { get; } = core;

    public IDialogService Dialogs { get; } = dialogs;

    public IThemeService Theme { get; } = theme;

    public NotificationsViewModel Notifications { get; } = notifications ?? new NotificationsViewModel();

    private JobsViewModel? _jobs;

    public JobsViewModel Jobs => _jobs ??= new JobsViewModel(Core, Notifications);

    /// <summary>Set by the shell once it exists.</summary>
    public INavigator Navigator { get; set; } = NullNavigator.Instance;

    private sealed class NullNavigator : INavigator
    {
        public static NullNavigator Instance { get; } = new();

        public void OpenGame(string gameId)
        {
        }

        public void GoHome()
        {
        }

        public void GoToGames()
        {
        }
    }
}
