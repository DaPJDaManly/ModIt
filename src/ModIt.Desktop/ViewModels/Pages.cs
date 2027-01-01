using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Core;
using ModIt.Desktop.Services;
using ModIt.Installation;

namespace ModIt.Desktop.ViewModels;

public abstract partial class PageViewModel(AppServices services) : ObservableObject
{
    protected AppServices Services { get; } = services;

    public abstract string Title { get; }

    /// <summary>Called whenever the page becomes visible.</summary>
    public virtual Task LoadAsync() => Task.CompletedTask;

    /// <summary>Runs a named action another page asked for (e.g. "add" opens the add-game panel).</summary>
    public virtual void Invoke(string action)
    {
    }
}

// ====================================================================== Home

public sealed record GameSummary(string GameId, string Name, string Path, string DeployedProfile, int ModCount, int ProfileCount)
{
    public string Initial => Name.Length > 0 ? Name[..1].ToUpperInvariant() : "?";

    /// <summary>The deployed profile, or else the first one (what opening the game will show).</summary>
    public string? ActiveProfile { get; init; }

    public bool IsDeployed { get; init; }

    /// <summary>What kind of game this is (the game plugin's name for it, or "Custom folder").</summary>
    public string TypeName { get; init; } = "";

    /// <summary>Settings worth showing at a glance (e.g. "fabric · 1.21.1").</summary>
    public string? SettingsText { get; init; }

    public DateTimeOffset? LastActive { get; init; }

    public string? ArtworkHeader { get; init; }

    public string? ArtworkHero { get; init; }

    public string? ArtworkLogo { get; init; }

    /// <summary>A line shown under the logo on the tile (e.g. the game's edition), from the game's own files.</summary>
    public string? ArtworkSubtitle { get; init; }

    /// <summary>The tile shows the game's logo over its picture (official title art).</summary>
    public bool HasTitleLogo => IsGroup && ArtworkLogo is not null && !HeaderHasTitle; // a store header already shows the title

    /// <summary>The picture is the store's header for the game, which already shows its title.</summary>
    public bool HeaderHasTitle { get; init; }

    /// <summary>The tile writes the name under the picture only when the picture doesn't already show it.</summary>
    public bool ShowsName => !HasTitleLogo && !(HeaderHasTitle && HasArtwork);

    public bool HasArtwork => ArtworkHeader is not null || ArtworkHero is not null;

    public bool NoArtwork => !HasArtwork;

    public string ModCountText => ModCount == 1 ? "1 mod" : $"{ModCount} mods";

    /// <summary>For a modlist of a game with one folder: the profile it is (opening the tile opens that one).</summary>
    public string? ProfileName { get; init; }

    /// <summary>Where this modlist was shared before (sharing it again updates that one); null if never.</summary>
    public SharedModlist? SharedAs { get; init; }

    /// <summary>The shared version this modlist is, if it was shared or imported from a shared one.</summary>
    public ModlistVersion? Version { get; init; }

    public string? VersionText => Version?.Text;

    /// <summary>Being imported (a placeholder tile): the job, for its progress and to cancel it.</summary>
    public Services.JobItem? Importing { get; init; }

    public bool IsImporting => Importing is not null;

    /// <summary>Being deleted: the job, for its progress on the tile (a deletion can't be cancelled half-way).</summary>
    public Services.JobItem? Deleting { get; init; }

    public bool IsDeleting => Deleting is not null;

    /// <summary>Importing or being deleted: the tile shows the job's progress and can't be opened.</summary>
    public Services.JobItem? Working => Importing ?? Deleting;

    public bool IsWorking => Working is not null;

    /// <summary>The button share mode shows on the modlist.</summary>
    public string ShareText => SharedAs is null ? "Share Modlist" : "Update Modlist";

    /// <summary>Set for a game type whose setups are grouped (e.g. one per mod loader and version): its type key.</summary>
    public string? GroupKey { get; init; }

    /// <summary>This tile stands for all setups of one game (opens their page).</summary>
    public bool IsGroup { get; init; }

    /// <summary>Replaces the deploy status line (e.g. "2 of 3 modlists deployed" on a group).</summary>
    public string? StatusOverride { get; init; }

    public string StatusText => StatusOverride ?? (IsDeployed ? $"Deployed: {ActiveProfile}" : ProfileCount == 0 ? "No profile yet" : "Not deployed");

    public string LastActiveText => LastActive is { } t ? Ago.Text(t) : "";
}

/// <summary>Short relative times ("just now", "5 minutes ago", "yesterday", "12 Mar").</summary>
public static class Ago
{
    public static string Text(DateTimeOffset when, DateTimeOffset? now = null)
    {
        var span = (now ?? DateTimeOffset.Now) - when;
        return span.TotalSeconds switch
        {
            < 60 => "just now",
            < 3600 => $"{(int)span.TotalMinutes} min ago",
            < 86400 => (int)span.TotalHours == 1 ? "1 hour ago" : $"{(int)span.TotalHours} hours ago",
            < 172800 => "yesterday",
            < 604800 => $"{(int)span.TotalDays} days ago",
            _ => when.ToLocalTime().ToString("d MMM", System.Globalization.CultureInfo.CurrentCulture),
        };
    }
}

/// <summary>One line of the Home activity feed.</summary>
public sealed record ActivityEntry(string IconKey, string Text, string Detail, string When);

/// <summary>
/// The dashboard: games you managed most recently, what happened lately, and the few actions that start most tasks.
/// Everything comes from the library database; nothing is invented when it's empty.
/// </summary>
public sealed partial class HomeViewModel(AppServices services) : PageViewModel(services)
{
    public override string Title => "Home";

    /// <summary>Up to four most recently active games.</summary>
    public ObservableCollection<GameSummary> Games { get; } = [];

    public ObservableCollection<ActivityEntry> Activity { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMoreGames), nameof(AllGamesText))]
    public partial int GameCount { get; set; }

    public bool HasMoreGames => GameCount > Games.Count;

    public string AllGamesText => $"All {GameCount} games";

    [ObservableProperty]
    public partial int InterruptedCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool HasGames { get; set; }

    [ObservableProperty]
    public partial bool IsLoaded { get; set; }

    public bool IsEmpty => IsLoaded && !HasGames;

    partial void OnIsLoadedChanged(bool value) => OnPropertyChanged(nameof(IsEmpty));

    public bool HasActivity => Activity.Count > 0;

    public bool HasInterrupted => InterruptedCount > 0;

    partial void OnInterruptedCountChanged(int value) => OnPropertyChanged(nameof(HasInterrupted));

    public override async Task LoadAsync()
    {
        var (games, activity, interrupted) = await Task.Run(() =>
            (GameQueries.Summaries(Services.Core), Services.Core.Library.RecentActivity(12), Services.Core.FindInterrupted().Count));
        Games.Clear();
        foreach (var g in games.Take(4))
        {
            Games.Add(g);
        }

        Activity.Clear();
        foreach (var a in activity)
        {
            Activity.Add(Describe(a));
        }

        GameCount = games.Count;
        HasGames = games.Count > 0;
        InterruptedCount = interrupted;
        IsLoaded = true;
        OnPropertyChanged(nameof(HasActivity));
        OnPropertyChanged(nameof(HasMoreGames));
    }

    private static ActivityEntry Describe(ModIt.Storage.LibraryRepository.ActivityRow a)
    {
        var when = Ago.Text(DateTimeOffset.FromUnixTimeMilliseconds(a.At));
        return a.Kind switch
        {
            "game" => new("IconGames", $"Added {a.GameName}", "Game", when),
            "mod" => new("IconPackage", $"Installed {a.Subject}", a.GameName, when),
            "deploy" => new("IconDeploy", $"Deployed profile \"{a.Subject}\"", a.GameName, when),
            "modlist-authored" => new("IconModlists", $"Saved modlist {a.Subject}", "Modlist", when),
            _ => new("IconModlists", $"Imported modlist {a.Subject}", "Modlist", when),
        };
    }

    [RelayCommand]
    private void OpenGame(GameSummary game)
    {
        Services.Sounds.Play(UiSound.TabClick);
        Services.Navigator.OpenGame(game.GameId);
    }

    [RelayCommand]
    private void GoToGames() => Services.Navigator.GoToGames();

    [RelayCommand]
    private void AddGame() => Services.Navigator.Navigate("games/add");

    [RelayCommand]
    private void InstallFromFile() => Services.Navigator.Navigate("downloads/install");

    [RelayCommand]
    private void BrowsePlugins() => Services.Navigator.Navigate("plugins");
}

internal static class GameQueries
{
    /// <summary>Every added game with what the library pages show about it. Most recently active first.</summary>
    public static List<GameSummary> Summaries(ModItApp core)
    {
        var result = new List<GameSummary>();
        var lastActive = core.Library.LastActivityByGame();
        foreach (var g in core.Library.ListGames())
        {
            var definition = GameDefinition.FromJson(g.DefinitionJson);
            var type = core.Integrations.GameTypes.FirstOrDefault(t => t.PluginId == g.PluginId && t.GameType == definition.GameType);
            foreach (var inst in core.Library.ListInstallations(g.Id))
            {
                var deployment = core.Library.FindDeployment(inst.Id);
                var profiles = core.Library.ListProfiles(inst.Id);
                var deployedProfile = deployment?.ProfileId is long pid ? profiles.FirstOrDefault(p => p.Id == pid)?.Name : null;
                var appId = inst.Store == "steam" ? inst.StoreRef : null;
                string? Art(string kind)
                {
                    try
                    {
                        return appId is null ? null : core.Stores.FindArtwork(appId, kind);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        return null;
                    }
                }

                var header = Art("header");
                result.Add(new GameSummary(g.GameId, g.DisplayName, inst.RootPath, deployedProfile ?? "Nothing deployed",
                    core.Library.ListMods(g.Id).Count(m => !m.Name.StartsWith('[')), profiles.Count)
                {
                    ActiveProfile = deployedProfile ?? profiles.FirstOrDefault()?.Name,
                    IsDeployed = deployedProfile is not null,
                    TypeName = g.PluginId == GamesViewModel.FolderGamePluginId ? "Custom folder" : type?.DisplayName ?? "Game",
                    SettingsText = definition.Settings.Count == 0 ? null : string.Join(" · ", definition.Settings.Values),
                    LastActive = lastActive.TryGetValue(g.Id, out var at) ? DateTimeOffset.FromUnixTimeMilliseconds(at) : null,
                    ArtworkHeader = header ?? (type?.ManagedFolder is not null ? type.InstanceArtwork : null),
                    HeaderHasTitle = header is not null,
                    ArtworkHero = Art("hero"),
                    ArtworkLogo = Art("logo"),
                    GroupKey = type?.ManagedFolder is not null ? type.Key : null,
                });
            }
        }

        return result.OrderByDescending(s => s.LastActive ?? DateTimeOffset.MinValue).ToList();
    }

    /// <summary>The modlists of a game with one folder: one per profile, with the game's picture. Deployed first, then by name.</summary>
    public static List<GameSummary> ModlistsOf(ModItApp core, string gameId)
    {
        var game = core.ResolveGame(gameId);
        var summary = Summaries(core).FirstOrDefault(s => s.GameId == gameId);
        var inst = core.ResolveInstallation(gameId);
        var deployedId = core.Library.FindDeployment(inst.Id)?.ProfileId;
        var profiles = core.Library.ListProfiles(inst.Id);
        return profiles.Select(p =>
            {
                var mods = core.Library.ListProfileMods(p.Id).Count(m => !m.ModName.StartsWith('['));
                var deployed = p.Id == deployedId;
                return new GameSummary(gameId, p.Name, inst.RootPath, deployed ? p.Name : "Nothing deployed", mods, profiles.Count)
                {
                    ProfileName = p.Name,
                    ActiveProfile = p.Name,
                    IsDeployed = deployed,
                    StatusOverride = deployed ? "Deployed" : "Not deployed",
                    TypeName = game.DisplayName,
                    SettingsText = summary?.SettingsText,
                    LastActive = p.LastDeployedAt is long at ? DateTimeOffset.FromUnixTimeMilliseconds(at) : DateTimeOffset.FromUnixTimeMilliseconds(p.CreatedAt),
                    ArtworkHeader = summary?.ArtworkHeader,
                    ArtworkHero = summary?.ArtworkHero,
                };
            })
            .OrderByDescending(s => s.IsDeployed).ThenBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// What My Games shows: each ordinary game, and one tile per grouped game type standing for all its setups.
    /// </summary>
    public static List<GameSummary> LibraryTiles(ModItApp core, IReadOnlyList<GameSummary> summaries)
    {
        // A game with one folder opens its page of modlists (its profiles), like the games whose modlists are setups.
        var tiles = summaries.Where(s => s.GroupKey is null).Select(s => s with
        {
            IsGroup = true,
            GroupKey = GameGroupViewModel.SingleGamePrefix + s.GameId,
            TypeName = s.ProfileCount == 1 ? "1 modlist" : $"{s.ProfileCount} modlists",
            StatusOverride = s.IsDeployed ? $"Deployed: {s.ActiveProfile}" : "Nothing deployed",
        }).ToList();
        // Game types added before any setup of them exists (e.g. no instance yet) still have their tile.
        var groups = summaries.Where(s => s.GroupKey is not null).GroupBy(s => s.GroupKey!).Select(g => (g.Key, Items: g.ToList())).ToList();
        foreach (var added in core.AddedGameTypes().Where(k => groups.All(g => g.Key != k) && core.Integrations.GameTypes.Any(t => t.Key == k && t.ManagedFolder is not null)))
        {
            groups.Add((added, []));
        }

        foreach (var group in groups)
        {
            var type = core.Integrations.GameTypes.FirstOrDefault(t => t.Key == group.Key);
            GameArtworkFiles? official = null;
            try
            {
                official = type is null ? null : core.OfficialArtwork(type);
            }
            catch (Exception ex) when (ex is ModItException or IOException)
            {
                // no official pictures: the plugin's own picture is used
            }

            var term = (type?.InstanceTerm ?? "Installation").ToLowerInvariant();
            var count = group.Items.Count;
            var deployed = group.Items.Count(g => g.IsDeployed);
            tiles.Add(new GameSummary("group:" + group.Key, type?.DisplayName ?? group.Items.FirstOrDefault()?.TypeName ?? group.Key, "", "", group.Items.Sum(g => g.ModCount), 0)
            {
                IsGroup = true,
                GroupKey = group.Key,
                TypeName = count == 0 ? "No modlists yet" : count == 1 ? $"1 {term}" : $"{count} {term}s",
                IsDeployed = deployed > 0,
                StatusOverride = deployed == 0 ? "Nothing deployed" : $"{deployed} of {count} deployed",
                LastActive = group.Items.Max(g => g.LastActive),
                ArtworkHeader = official?.Header ?? type?.ArtworkHeader ?? group.Items.Select(g => g.ArtworkHeader).FirstOrDefault(a => a is not null),
                ArtworkLogo = official?.Logo,
                ArtworkSubtitle = official?.Subtitle,
            });
        }

        return tiles.OrderByDescending(s => s.LastActive ?? DateTimeOffset.MinValue).ToList();
    }
}

// ====================================================================== My Games

public sealed partial class GamesViewModel(AppServices services) : PageViewModel(services)
{
    public const string FolderGamePluginId = "user.folder";

    public override string Title => "My Games";

    private List<GameSummary> _all = [];

    /// <summary>The library as shown: filtered by the search and sorted.</summary>
    public ObservableCollection<GameSummary> Games { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(CountText))]
    public partial bool HasGames { get; set; }

    [ObservableProperty]
    public partial bool IsLoaded { get; set; }

    public bool IsEmpty => IsLoaded && !HasGames;

    partial void OnIsLoadedChanged(bool value) => OnPropertyChanged(nameof(IsEmpty));

    public string CountText => _all.Count == 1 ? "1 game" : $"{_all.Count} games";

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    partial void OnSearchTextChanged(string value) => ApplyView();

    public IReadOnlyList<string> SortOptions { get; } = ["Recently active", "Name", "Most mods"];

    [ObservableProperty]
    public partial string SelectedSort { get; set; } = "Recently active";

    partial void OnSelectedSortChanged(string value) => ApplyView();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsListView))]
    public partial bool IsGridView { get; set; } = true;

    public bool IsListView => !IsGridView;

    [ObservableProperty]
    public partial bool NoMatches { get; set; }

    [RelayCommand]
    private void ShowGrid() => IsGridView = true;

    [RelayCommand]
    private void ShowList() => IsGridView = false;

    public override async Task LoadAsync()
    {
        _all = await Task.Run(() => GameQueries.LibraryTiles(Services.Core, GameQueries.Summaries(Services.Core)));
        HasGames = _all.Count > 0;
        IsLoaded = true;
        OnPropertyChanged(nameof(CountText));
        ApplyView();
    }

    private void ApplyView()
    {
        var terms = SearchText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        IEnumerable<GameSummary> view = _all.Where(g => terms.All(t =>
            g.Name.Contains(t, StringComparison.OrdinalIgnoreCase) || g.TypeName.Contains(t, StringComparison.OrdinalIgnoreCase)));
        view = SelectedSort switch
        {
            "Name" => view.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase),
            "Most mods" => view.OrderByDescending(g => g.ModCount).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => view.OrderByDescending(g => g.LastActive ?? DateTimeOffset.MinValue),
        };
        Games.Clear();
        foreach (var g in view)
        {
            Games.Add(g);
        }

        NoMatches = HasGames && Games.Count == 0;
    }

    // ------------------------------------------------------------------ add a game, and each game's right-click menu

    public override void Invoke(string action)
    {
        if (action == "add")
        {
            OpenSupportedGames();
        }
    }

    /// <summary>Add a game: opens Supported Games, its own page inside My Games.</summary>
    [RelayCommand]
    private void OpenSupportedGames() => Services.Navigator.OpenSupportedGames();

    /// <summary>The game's folder in File Explorer (for a game with several setups, the folder that holds them).</summary>
    [RelayCommand]
    private void BrowseLocalFiles(GameSummary game)
    {
        if (FolderOf(game) is { } folder)
        {
            Services.Dialogs.OpenFolder(folder);
        }
    }

    private string? FolderOf(GameSummary game)
    {
        if (SingleGameOf(game) is not null)
        {
            return game.Path;
        }

        if (Services.Core.Integrations.GameTypes.FirstOrDefault(t => t.Key == game.GroupKey) is { ManagedFolder: not null } type)
        {
            return Services.Core.ManagedInstances(type); // Games\<type>: one folder per modlist
        }

        return null;
    }

    private static string? SingleGameOf(GameSummary game) =>
        game.GroupKey is { } key && key.StartsWith(GameGroupViewModel.SingleGamePrefix, StringComparison.Ordinal) ? key[GameGroupViewModel.SingleGamePrefix.Length..] : null;

    /// <summary>Removes the game from ModIt (asking first); for a game with several setups, all of them.</summary>
    [RelayCommand]
    private async Task RemoveGame(GameSummary game)
    {
        if (SingleGameOf(game) is { } gameId)
        {
            if (await GameAdding.RemoveAsync(Services, gameId))
            {
                await LoadAsync();
            }

            return;
        }

        if (game.GroupKey is { } key && await GameAdding.RemoveAllAsync(Services, key))
        {
            await LoadAsync();
        }
    }

    [RelayCommand]
    private void OpenGame(GameSummary game)
    {
        Services.Sounds.Play(UiSound.TabClick);
        if (game is { IsGroup: true, GroupKey: { } key })
        {
            Services.Navigator.OpenGameGroup(key);
        }
        else
        {
            Services.Navigator.OpenGame(game.GameId);
        }
    }

    /// <summary>
    /// Adds a game. The kinds of game on offer come from game plugins; with none available, a built-in
    /// "custom folder" fallback (archive contents copied 1:1) keeps ModIt usable.
    /// </summary>
    [RelayCommand]
    private async Task AddGame()
    {
        var types = Services.Core.Integrations.GameTypes;
        GameTypeDescriptor? type = null;
        if (types.Count > 1)
        {
            var choice = await Services.Dialogs.ChooseAsync("Add a game", "What kind of game is it?",
                types.Select(t => t.Description is null ? t.DisplayName : $"{t.DisplayName} — {t.Description}").ToList());
            if (choice is null)
            {
                return;
            }

            type = types[choice.Value];
        }
        else if (types.Count == 1)
        {
            type = types[0];
        }

        await AddAsync(type, null, null);
    }

    private async Task<bool> AddAsync(GameTypeDescriptor? type, string? knownFolder, string? knownName)
    {
        var added = await GameAdding.AddFolderAsync(Services, type, knownFolder, knownName);
        if (added)
        {
            await LoadAsync();
        }

        return added;
    }

    /// <summary>Asks for each setting the game's plugin declares (a choice, or text). Null when the user cancels.</summary>
    internal static async Task<IReadOnlyDictionary<string, string>?> AskSettingsAsync(AppServices services, GameTypeDescriptor type, IReadOnlyDictionary<string, string>? current)
    {
        // All settings in one form. Settings that can't change later (e.g. the mod loader) are chosen here, once.
        var memory = SettingFieldViewModel.MachineMemoryBytes();
        var fields = type.Settings.Select(s => new SettingFieldViewModel(s, current?.GetValueOrDefault(s.Key), lockedNow: false, memory)).ToList();
        var locked = type.Settings.Where(s => s.Locked).Select(s => s.Label.ToLowerInvariant()).ToList();
        var message = locked.Count > 0 ? $"The {string.Join(" and ", locked)} can't be changed later." : null;
        if (fields.Count == 0)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        // Settings whose choices depend on others (e.g. the mod loader version on the loader and game version) reload
        // whenever those change, and once now.
        SettingFieldViewModel.WireDynamic(fields, (key, now) => services.Core.SettingOptions(type, key, now), keepCurrent: current is not null); // given values (e.g. a shared modlist's loader version) stay chosen

        if (!await services.Dialogs.EditSettingsAsync(type.DisplayName, message, fields))
        {
            return null;
        }

        return fields.ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
    }

    internal static string UniqueGameId(ModItApp core, string name)
    {
        var slug = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (slug.Length == 0)
        {
            slug = "game";
        }

        slug = slug.Length > 40 ? slug[..40] : slug;
        var id = slug;
        for (var i = 2; core.Library.FindGame(id) is not null; i++)
        {
            id = $"{slug}-{i}";
        }

        return id;
    }
}

// ====================================================================== Downloads

public sealed partial class DownloadsViewModel(AppServices services) : PageViewModel(services)
{
    public override string Title => "Downloads";

    public ObservableCollection<GameSummary> Games { get; } = [];

    public JobsViewModel Jobs => Services.Jobs;

    public IReadOnlyList<string> Tabs { get; } = ["Active", "Completed", "Failed"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActiveTab), nameof(IsCompletedTab), nameof(IsFailedTab))]
    public partial string SelectedTab { get; set; } = "Active";

    public bool IsActiveTab => SelectedTab == "Active";

    public bool IsCompletedTab => SelectedTab == "Completed";

    public bool IsFailedTab => SelectedTab == "Failed";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallFromFileCommand), nameof(InstallPendingCommand))]
    public partial GameSummary? TargetGame { get; set; }

    /// <summary>An archive chosen or dropped, waiting for the user to confirm the game.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingFile), nameof(PendingFileName), nameof(PendingFileDetail))]
    [NotifyCanExecuteChangedFor(nameof(InstallPendingCommand))]
    public partial string? PendingFile { get; set; }

    public bool HasPendingFile => PendingFile is not null;

    public string PendingFileName => PendingFile is null ? "" : Path.GetFileName(PendingFile);

    public string PendingFileDetail
    {
        get
        {
            if (PendingFile is null)
            {
                return "";
            }

            try
            {
                return $"{JobItem.Bytes(new FileInfo(PendingFile).Length)} · {Path.GetDirectoryName(PendingFile)}";
            }
            catch (IOException)
            {
                return PendingFile;
            }
        }
    }

    public static readonly string[] ArchiveExtensions = [".zip", ".7z", ".rar", ".tar", ".gz", ".tgz"];

    public override async Task LoadAsync()
    {
        var games = await Task.Run(() => GameQueries.Summaries(Services.Core));
        var previous = TargetGame?.GameId;
        Games.Clear();
        foreach (var g in games)
        {
            Games.Add(g);
        }

        TargetGame = Games.FirstOrDefault(g => g.GameId == previous) ?? Games.FirstOrDefault();
    }

    public override void Invoke(string action)
    {
        if (action == "install" && InstallFromFileCommand.CanExecute(null))
        {
            InstallFromFileCommand.Execute(null);
        }
    }

    private bool CanInstall => TargetGame is not null;

    private bool CanInstallPending => TargetGame is not null && PendingFile is not null;

    /// <summary>Choose an archive; it waits in the install card so the game can be checked first.</summary>
    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallFromFile()
    {
        if (TargetGame is not { } game)
        {
            return;
        }

        var file = await Services.Dialogs.PickArchiveAsync($"Choose a mod archive for {game.Name}");
        if (file is not null)
        {
            PendingFile = file;
        }
    }

    /// <summary>A file dropped on the page.</summary>
    public void Drop(string path)
    {
        if (ArchiveExtensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
        {
            PendingFile = path;
        }
        else
        {
            Services.Notifications.Show(NotificationLevel.Warning, "Not an archive", $"{Path.GetFileName(path)} isn't a .zip, .7z, .rar or .tar archive.");
        }
    }

    [RelayCommand]
    private void ClearPending() => PendingFile = null;

    [RelayCommand(CanExecute = nameof(CanInstallPending))]
    private async Task InstallPending()
    {
        if (TargetGame is not { } game || PendingFile is not { } file)
        {
            return;
        }

        PendingFile = null;
        SelectedTab = "Active";
        var result = await ModActions.InstallArchive(Services, game.GameId, file);
        SelectedTab = result is null ? "Failed" : "Completed";
    }
}

internal static class ModActions
{
    /// <summary>Installs an archive the user chose: one mod, or (for a collection, e.g. a zip of mods) each mod inside it.</summary>
    public static async Task<IReadOnlyList<InstallResult>?> InstallArchive(AppServices services, string gameId, string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        var outcome = await services.Jobs.Run($"Install {name}", (core, progress, ct) => core.InstallMods(gameId, file, progress, ct), source: "Local file");
        if (!outcome.Succeeded || outcome.Value is null)
        {
            return null;
        }

        var all = outcome.Value;
        if (all.Installed.Count == 1 && all.Failed.Count == 0)
        {
            var r = all.Installed[0];
            var unmapped = r.UnmappedFiles.Count > 0 ? $" {r.UnmappedFiles.Count} file(s) were skipped by the install plan." : "";
            var notes = r.Notes.Count > 0 ? " " + string.Join(" ", r.Notes) : "";
            services.Notifications.Show(NotificationLevel.Success, r.ReusedExistingStaging ? "Already installed" : "Mod installed",
                $"{r.Mod.Name} ({r.Staging.FileCount:N0} files).{unmapped}{notes}");
        }
        else
        {
            var names = string.Join(", ", all.Installed.Select(r => r.Mod.Name).Take(8)) + (all.Installed.Count > 8 ? $" and {all.Installed.Count - 8} more" : "");
            services.Notifications.Show(all.Failed.Count == 0 ? NotificationLevel.Success : NotificationLevel.Warning,
                $"{all.Installed.Count} mods installed from {name}",
                $"Each is its own mod: {names}." + (all.Failed.Count == 0 ? "" :
                    $" Not installed: {string.Join("; ", all.Failed.Take(5).Select(f => $"{f.File} ({f.Error})"))}"));
        }

        return all.Installed;
    }
}

// ====================================================================== Settings

public sealed partial class SettingsViewModel : PageViewModel
{
    public SettingsViewModel(AppServices services) : base(services)
    {
        SelectedTheme = services.Theme.Current;
        var themeVariant = SkinThemeService.VariantOf(services.Theme.Current);
        Skins = ModIt.UI.Skins.SkinCatalog.All.Select(s => new SkinOptionViewModel(s, s.Id == services.Theme.Skin, themeVariant)).ToList();
        ApplySearch();
    }

    /// <summary>Every skin, with a preview drawn from its own tokens; choosing one applies it at once.</summary>
    public IReadOnlyList<SkinOptionViewModel> Skins { get; }

    /// <summary>ModIt's own skin is in use: the Theme (Dark, Light, System) applies to it. Other skins set their own.</summary>
    public bool IsDefaultSkin => Services.Theme.Skin == ModIt.UI.Skins.SkinCatalog.DefaultId;

    public string SkinName => ModIt.UI.Skins.SkinCatalog.Find(Services.Theme.Skin).Name;

    [RelayCommand]
    private void SelectSkin(SkinOptionViewModel skin)
    {
        Services.Theme.ApplySkin(skin.Id);
        foreach (var option in Skins)
        {
            option.IsSelected = option.Id == Services.Theme.Skin;
        }

        OnPropertyChanged(nameof(IsDefaultSkin));
        OnPropertyChanged(nameof(SkinName));
    }

    public override string Title => "Settings";

    public string DataDirectory => Services.Core.Paths.Home;

    public string Version => ModItApp.AppVersion;

    public IReadOnlyList<ThemeChoice> Themes { get; } = Enum.GetValues<ThemeChoice>();

    [ObservableProperty]
    public partial ThemeChoice SelectedTheme { get; set; }

    partial void OnSelectedThemeChanged(ThemeChoice value)
    {
        if (value == Services.Theme.Current)
        {
            return;
        }

        Services.Theme.Apply(value);
        Skins?.FirstOrDefault(s => s.Id == ModIt.UI.Skins.SkinCatalog.DefaultId)?.Refresh(SkinThemeService.VariantOf(value)); // its preview follows the Theme
    }

    /// <summary>Play ModIt's startup sound when it opens (on by default).</summary>
    public bool PlayStartupSound
    {
        get => StartupSound.Preferences(Services.Core.Paths.Home).PlayAtStart;
        set
        {
            var home = Services.Core.Paths.Home;
            StartupSound.Save(home, StartupSound.Preferences(home) with { PlayAtStart = value });
            OnPropertyChanged();
        }
    }

    [RelayCommand]
    private void PreviewStartupSound() => StartupSound.Preview(Services.Core.Paths.Home);

    /// <summary>Every sound ModIt makes (the startup sound and the interface sounds); off silences them all.</summary>
    public bool SoundEffects
    {
        get => StartupSound.Preferences(Services.Core.Paths.Home).Enabled;
        set
        {
            var home = Services.Core.Paths.Home;
            StartupSound.Save(home, StartupSound.Preferences(home) with { Enabled = value });
            OnPropertyChanged();
        }
    }

    /// <summary>The short interface sounds (tab clicks, downloads and imports finishing, sharing, What's New).</summary>
    public bool InterfaceSounds
    {
        get => StartupSound.Preferences(Services.Core.Paths.Home).InterfaceSounds;
        set
        {
            var home = Services.Core.Paths.Home;
            StartupSound.Save(home, StartupSound.Preferences(home) with { InterfaceSounds = value });
            OnPropertyChanged();
        }
    }

    /// <summary>Show mods their sites mark as adult (off by default).</summary>
    public bool AllowAdultMods
    {
        get => Services.Core.AllowAdultMods;
        set
        {
            Services.Core.AllowAdultMods = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Look for a newer ModIt when it starts (on by default).</summary>
    public bool CheckForAppUpdates
    {
        get => AppUpdates.Preferences(Services.Core.Paths.Home).CheckAtStart;
        set
        {
            var home = Services.Core.Paths.Home;
            AppUpdates.Save(home, AppUpdates.Preferences(home) with { CheckAtStart = value });
            OnPropertyChanged();
        }
    }

    /// <summary>Looks for a newer ModIt now and asks about it (even a version skipped before).</summary>
    [RelayCommand]
    private Task CheckForAppUpdate() => AppUpdates.OfferAsync(Services, askedByUser: true);

    public IReadOnlyList<SettingsCategory> Categories { get; } =
    [
        new("appearance", "Appearance", "IconSparkle", "theme dark light system colors look sound startup chime audio"),
        new("content", "Content", "IconPackage", "adult nsfw mature mods get mods filter"),
        new("storage", "Storage", "IconFolder", "data folder location library store backups journal disk"),
        new("security", "Plugins & security", "IconShield", "plugins sandbox permissions tokens credential manager secrets privacy network"),
        new("troubleshooting", "Troubleshooting", "IconWarning", "crash logs diagnostics bundle bug report support"),
        new("about", "About", "IconInfo", "version license mpl offline account update updates check newer"),
    ];

    public ObservableCollection<SettingsCategory> VisibleCategories { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAppearance), nameof(IsContent), nameof(IsStorage), nameof(IsSecurity), nameof(IsTroubleshooting), nameof(IsAbout))]
    public partial SettingsCategory? SelectedCategory { get; set; }

    public bool IsAppearance => SelectedCategory?.Id == "appearance";

    public bool IsContent => SelectedCategory?.Id == "content";

    public bool IsStorage => SelectedCategory?.Id == "storage";

    public bool IsSecurity => SelectedCategory?.Id == "security";

    public bool IsTroubleshooting => SelectedCategory?.Id == "troubleshooting";

    public bool IsAbout => SelectedCategory?.Id == "about";

    public bool NoMatches => VisibleCategories.Count == 0;

    public string PluginSummary => Services.Plugins is { } m
        ? $"{m.List().Count} plugin(s) installed, {m.List().Count(p => p.Enabled)} turned on."
        : "Plugins aren't available in this session.";

    partial void OnSearchTextChanged(string value) => ApplySearch();

    private void ApplySearch()
    {
        var q = SearchText.Trim();
        var keep = SelectedCategory;
        VisibleCategories.Clear();
        foreach (var c in Categories.Where(c => q.Length == 0 || c.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || c.Keywords.Contains(q, StringComparison.OrdinalIgnoreCase)))
        {
            VisibleCategories.Add(c);
        }

        SelectedCategory = keep is not null && VisibleCategories.Contains(keep) ? keep : VisibleCategories.FirstOrDefault();
        OnPropertyChanged(nameof(NoMatches));
    }

    public override Task LoadAsync()
    {
        OnPropertyChanged(nameof(PluginSummary));
        return Task.CompletedTask;
    }

    [RelayCommand]
    private void OpenPlugins() => Services.Navigator.Navigate("plugins");

    /// <summary>Writes a redacted diagnostics zip where the user chooses. Nothing is uploaded.</summary>
    [RelayCommand]
    private async Task CreateDiagnostics()
    {
        var target = await Services.Dialogs.SaveFileAsync("Save diagnostics bundle", $"modit-diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.zip", ".zip");
        if (target is null)
        {
            return;
        }

        var plugins = Services.Plugins;
        var outcome = await Services.Jobs.Run("Create diagnostics bundle", (core, _, _) =>
        {
            var extra = new List<(string, string)>();
            if (plugins is not null)
            {
                var list = plugins.List();
                extra.Add(("plugins.txt", string.Join("\n", list.Select(p =>
                    $"{p.Id} {p.Version} ({p.Kind}) enabled={p.Enabled} state={p.State} isolation={p.Isolation} trust={p.Trust}" +
                    $"{(p.Revoked is null ? "" : " REVOKED")} granted=[{string.Join(",", p.Permissions.Where(x => x.Granted).Select(x => x.Name))}]" +
                    $"{(p.LastError is null ? "" : " lastError=" + p.LastError)}{(p.Problems.Count == 0 ? "" : " problems=" + string.Join(" | ", p.Problems))}"))));
                extra.Add(("plugin-activity.txt", string.Join("\n", list.SelectMany(p => plugins.Audit.Recent(p.Id).Take(100))
                    .Select(a => $"{a.At:u} {a.PluginId} {a.Method} {a.Outcome} {a.Detail}"))));
            }

            return DiagnosticsBundle.Write(core, target, extra);
        });
        if (outcome.Succeeded)
        {
            Services.Notifications.Show(NotificationLevel.Success, "Diagnostics bundle saved",
                $"Saved to {target}. Your user folder, account name, e-mail addresses and keys were removed. Nothing was sent; attach the file to a bug report if you choose.");
        }
    }

    [RelayCommand]
    private void OpenDataDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{DataDirectory}\"") { UseShellExecute = false });
        }
    }
}

/// <summary>A section of the Settings page; keywords make it findable by search.</summary>
public sealed record SettingsCategory(string Id, string Title, string IconKey, string Keywords);
