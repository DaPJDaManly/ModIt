using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Desktop.Services;
using ModIt.Installation;
using ModIt.Storage;

namespace ModIt.Desktop.ViewModels;

public sealed record NavItem(string Key, string Title, string IconKey, Func<PageViewModel> Create);

/// <summary>Shown at startup when a previous operation was interrupted (crash, power loss).</summary>
public sealed partial class RecoveryViewModel(AppServices services, IReadOnlyList<TxnRow> interrupted, Action close) : ObservableObject
{
    public IReadOnlyList<string> Items { get; } = interrupted
        .Select(t => $"{(t.Kind == "purge" ? "Removing deployed files" : "Deploying a profile")} — started {DateTimeOffset.FromUnixTimeMilliseconds(t.CreatedAt).ToLocalTime():g}")
        .ToList();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RollBackCommand), nameof(ResumeCommand))]
    public partial bool IsWorking { get; set; }

    private bool CanAct => !IsWorking;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task RollBack() => Recover(RecoveryMode.Rollback, "Undo interrupted changes");

    [RelayCommand(CanExecute = nameof(CanAct))]
    private Task Resume() => Recover(RecoveryMode.Resume, "Finish interrupted changes");

    private async Task Recover(RecoveryMode mode, string title)
    {
        IsWorking = true;
        var outcome = await services.Jobs.Run(title, (core, progress, _) => core.Recover(null, mode, progress));
        IsWorking = false;
        if (outcome.Succeeded)
        {
            services.Notifications.Show(NotificationLevel.Success, "Recovered",
                mode == RecoveryMode.Rollback ? "Your game folders are back to how they were before the interruption." : "The interrupted changes were completed.");
            close();
        }
    }
}

public sealed partial class MainWindowViewModel : ObservableObject, INavigator
{
    private readonly Dictionary<string, PageViewModel> _pages = [];

    public MainWindowViewModel(AppServices services, DialogHost dialogHost)
    {
        Services = services;
        DialogHost = dialogHost;
        services.Navigator = this;

        NavItems =
        [
            new("home", "Home", "IconHome", () => new HomeViewModel(services)),
            new("games", "My Games", "IconGames", () => new GamesViewModel(services)),
            new("modlists", "Modlists", "IconModlists", () => new PlaceholderViewModel(services, "Modlists",
                "Share complete mod setups with friends and import theirs, using the open .mwlist format. " +
                "Files are fetched from their original sources, never redistributed without permission.", "Milestone 5")),
            new("downloads", "Downloads", "IconDownloads", () => new DownloadsViewModel(services)),
            new("plugins", "Plugins", "IconPlugins", () => new PlaceholderViewModel(services, "Plugins",
                "Game plugins teach ModIt how each game is modded (detection, load order, install rules), and source plugins connect mod sites. " +
                "Plugins run sandboxed, with permissions you approve.", "Milestone 3")),
            new("community", "Community", "IconCommunity", () => new PlaceholderViewModel(services, "Community",
                "Optional online features such as shared modlist links and community lists. ModIt works fully without an account; this area stays optional.",
                "Later (after public alpha)")),
            new("settings", "Settings", "IconSettings", () => new SettingsViewModel(services)),
        ];

        SelectedNav = NavItems[0];
    }

    public AppServices Services { get; }

    public DialogHost DialogHost { get; }

    public JobsViewModel Jobs => Services.Jobs;

    public NotificationsViewModel Notifications => Services.Notifications;

    public IReadOnlyList<NavItem> NavItems { get; }

    [ObservableProperty]
    public partial NavItem? SelectedNav { get; set; }

    [ObservableProperty]
    public partial PageViewModel? CurrentPage { get; set; }

    [ObservableProperty]
    public partial RecoveryViewModel? Recovery { get; set; }

    [ObservableProperty]
    public partial bool IsJobsOpen { get; set; }

    private bool _openingGame;

    partial void OnSelectedNavChanged(NavItem? value)
    {
        if (value is null || _openingGame)
        {
            return;
        }

        if (!_pages.TryGetValue(value.Key, out var page))
        {
            _pages[value.Key] = page = value.Create();
        }

        Show(page);
    }

    private void Show(PageViewModel page)
    {
        CurrentPage = page;
        _ = LoadSafely(page);
    }

    private async Task LoadSafely(PageViewModel page)
    {
        try
        {
            await page.LoadAsync();
        }
        catch (Exception ex)
        {
            Services.Notifications.Show(NotificationLevel.Error, $"Couldn't load {page.Title}", ex.Message);
        }
    }

    /// <summary>Checks for operations interrupted by a crash; must be resolved before anything else.</summary>
    public async Task CheckRecoveryAsync()
    {
        var interrupted = await Task.Run(() => Services.Core.FindInterrupted());
        if (interrupted.Count > 0)
        {
            Recovery = new RecoveryViewModel(Services, interrupted, () =>
            {
                Recovery = null;
                if (CurrentPage is not null)
                {
                    _ = CurrentPage.LoadAsync();
                }
            });
        }
    }

    [RelayCommand]
    private void ToggleJobs() => IsJobsOpen = !IsJobsOpen;

    public void OpenGame(string gameId)
    {
        _openingGame = true;
        SelectedNav = NavItems.First(n => n.Key == "games");
        _openingGame = false;
        Show(new GameWorkspaceViewModel(Services, gameId));
    }

    public void GoHome() => Navigate("home");

    public void GoToGames() => Navigate("games");

    private void Navigate(string key)
    {
        var item = NavItems.First(n => n.Key == key);
        if (SelectedNav == item)
        {
            OnSelectedNavChanged(item); // re-show the section root (e.g. leaving a game workspace)
        }
        else
        {
            SelectedNav = item;
        }
    }
}
