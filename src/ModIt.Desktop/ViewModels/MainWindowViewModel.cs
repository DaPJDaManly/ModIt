using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Desktop.Services;
using ModIt.Installation;
using ModIt.Storage;

namespace ModIt.Desktop.ViewModels;

/// <summary>A sidebar destination. Secondary items (Plugins, Settings) sit at the bottom of the sidebar.</summary>
public sealed record NavItem(string Key, string Title, string IconKey, Func<PageViewModel> Create)
{
    public bool Secondary { get; init; }

    /// <summary>Shows a badge while background work (downloads, installs) is running.</summary>
    public bool ShowsActivity { get; init; }
}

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
            new("downloads", "Downloads", "IconDownloads", () => new DownloadsViewModel(services)) { ShowsActivity = true },
            new("upload", "Upload Files", "IconUpload", () => new UploadViewModel(services)),
            new("repositories", "Repositories", "IconKey", () => new RepositoriesViewModel(services)),
            new("community", "Community", "IconCommunity", () => new CommunityViewModel(services)),
            new("plugins", "Plugins", "IconPlugins", () => new PluginsViewModel(services)) { Secondary = true },
            new("settings", "Settings", "IconSettings", () => new SettingsViewModel(services)) { Secondary = true },
        ];

        PrimaryNav = NavItems.Where(n => !n.Secondary).ToList();
        SecondaryNav = NavItems.Where(n => n.Secondary).ToList();
        SelectedNav = NavItems[0];
    }

    public IReadOnlyList<NavItem> PrimaryNav { get; }

    public IReadOnlyList<NavItem> SecondaryNav { get; }

    // The two sidebar lists each select only their own items; SelectedNav is the single source of truth.
    public NavItem? SelectedPrimary
    {
        get => SelectedNav is { Secondary: false } n ? n : null;
        set
        {
            if (value is not null)
            {
                SelectedNav = value;
            }
        }
    }

    public NavItem? SelectedSecondary
    {
        get => SelectedNav is { Secondary: true } n ? n : null;
        set
        {
            if (value is not null)
            {
                SelectedNav = value;
            }
        }
    }

    // ------------------------------------------------------------------ sidebar collapse

    /// <summary>The user collapsed the sidebar to icons.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarCollapsed), nameof(SidebarWidth), nameof(SidebarExpanded))]
    public partial bool UserCollapsed { get; set; }

    /// <summary>The window is narrow, so the sidebar shows icons only.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SidebarCollapsed), nameof(SidebarWidth), nameof(SidebarExpanded))]
    public partial bool IsNarrow { get; set; }

    public bool SidebarCollapsed => UserCollapsed || IsNarrow;

    public bool SidebarExpanded => !SidebarCollapsed;

    public double SidebarWidth => SidebarCollapsed ? 76 : 248;

    [RelayCommand]
    private void ToggleSidebar() => UserCollapsed = !SidebarCollapsed;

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

    private bool _openingGame;

    partial void OnSelectedNavChanged(NavItem? value)
    {
        OnPropertyChanged(nameof(SelectedPrimary));
        OnPropertyChanged(nameof(SelectedSecondary));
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

    /// <summary>
    /// A sidebar item was clicked. Always lands on that section's main page, also when it was already selected but a
    /// page inside it (a game, a game's setups) is showing. Its click sound, unless the same press already played it
    /// by selecting the item (<paramref name="selectedByThisClick"/>): one click, one sound, however long it's held.
    /// </summary>
    public void SidebarClicked(NavItem item, bool selectedByThisClick = false)
    {
        if (!selectedByThisClick)
        {
            Services.Sounds.Play(UiSound.TabClick);
        }

        if (SelectedNav == item && (!_pages.TryGetValue(item.Key, out var root) || !ReferenceEquals(CurrentPage, root)))
        {
            Navigate(item.Key);
        }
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

    public void OpenGame(string gameId, string? profile = null)
    {
        _openingGame = true;
        SelectedNav = NavItems.First(n => n.Key == "games");
        _openingGame = false;
        Show(new GameWorkspaceViewModel(Services, gameId, profile));
    }

    public void OpenGameGroup(string typeKey)
    {
        _openingGame = true;
        SelectedNav = NavItems.First(n => n.Key == "games");
        _openingGame = false;
        Show(new GameGroupViewModel(Services, typeKey));
    }

    public void OpenSupportedGames()
    {
        _openingGame = true;
        SelectedNav = NavItems.First(n => n.Key == "games");
        _openingGame = false;
        Show(new SupportedGamesViewModel(Services));
    }

    public void OpenModpacks(string typeKey)
    {
        _openingGame = true;
        SelectedNav = NavItems.First(n => n.Key == "games");
        _openingGame = false;
        Show(new ModpacksViewModel(Services, typeKey));
    }

    public void OpenTools(string gameId, string? modlist = null)
    {
        _openingGame = true;
        SelectedNav = NavItems.First(n => n.Key == "games");
        _openingGame = false;
        Show(new ToolsViewModel(Services, gameId, modlist));
    }

    public void GoHome() => Navigate("home");

    public void GoToGames() => Navigate("games");

    /// <summary>Opens a destination; "games/add" also asks the page to run an action (open Supported Games).</summary>
    public void Navigate(string key)
    {
        var slash = key.IndexOf('/', StringComparison.Ordinal);
        var action = slash < 0 ? null : key[(slash + 1)..];
        key = slash < 0 ? key : key[..slash];
        var item = NavItems.First(n => n.Key == key);
        if (SelectedNav == item)
        {
            OnSelectedNavChanged(item); // re-show the section root (e.g. leaving a game workspace)
        }
        else
        {
            SelectedNav = item;
        }

        if (action is not null && CurrentPage is { } page)
        {
            page.Invoke(action);
        }
    }
}
