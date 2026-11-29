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

    public bool HasArtwork => ArtworkHeader is not null || ArtworkHero is not null;

    public bool NoArtwork => !HasArtwork;

    public string ModCountText => ModCount == 1 ? "1 mod" : $"{ModCount} mods";

    public string StatusText => IsDeployed ? $"Deployed: {ActiveProfile}" : ProfileCount == 0 ? "No profile yet" : "Not deployed";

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
    private void OpenGame(GameSummary game) => Services.Navigator.OpenGame(game.GameId);

    [RelayCommand]
    private void GoToGames() => Services.Navigator.GoToGames();

    [RelayCommand]
    private void AddGame() => Services.Navigator.Navigate("games/add");

    [RelayCommand]
    private void ImportModlist() => Services.Navigator.Navigate("modlists/import");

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

                result.Add(new GameSummary(g.GameId, g.DisplayName, inst.RootPath, deployedProfile ?? "Nothing deployed",
                    core.Library.ListMods(g.Id).Count(m => !m.Name.StartsWith('[')), profiles.Count)
                {
                    ActiveProfile = deployedProfile ?? profiles.FirstOrDefault()?.Name,
                    IsDeployed = deployedProfile is not null,
                    TypeName = g.PluginId == GamesViewModel.FolderGamePluginId ? "Custom folder" : type?.DisplayName ?? "Game",
                    SettingsText = definition.Settings.Count == 0 ? null : string.Join(" · ", definition.Settings.Values),
                    LastActive = lastActive.TryGetValue(g.Id, out var at) ? DateTimeOffset.FromUnixTimeMilliseconds(at) : null,
                    ArtworkHeader = Art("header"),
                    ArtworkHero = Art("hero"),
                    ArtworkLogo = Art("logo"),
                });
            }
        }

        return result.OrderByDescending(s => s.LastActive ?? DateTimeOffset.MinValue).ToList();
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
        _all = await Task.Run(() => GameQueries.Summaries(Services.Core));
        HasGames = _all.Count > 0;
        IsLoaded = true;
        OnPropertyChanged(nameof(CountText));
        ApplyView();
        if (IsAddPanelOpen)
        {
            await RefreshAddPanelAsync();
        }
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

    // ------------------------------------------------------------------ add a game (panel)

    public ObservableCollection<DetectedGame> DetectedGames { get; } = [];

    public ObservableCollection<GameTypeChoice> TypeChoices { get; } = [];

    public bool HasDetected => DetectedGames.Count > 0;

    [ObservableProperty]
    public partial bool IsAddPanelOpen { get; set; }

    public override void Invoke(string action)
    {
        if (action == "add")
        {
            _ = OpenAddPanel();
        }
    }

    [RelayCommand]
    private async Task OpenAddPanel()
    {
        IsAddPanelOpen = true;
        await RefreshAddPanelAsync();
    }

    [RelayCommand]
    private void CloseAddPanel() => IsAddPanelOpen = false;

    private async Task RefreshAddPanelAsync()
    {
        var core = Services.Core;
        var (detected, types) = await Task.Run(() =>
        {
            var added = core.Library.ListGames().SelectMany(g => core.Library.ListInstallations(g.Id)).Select(i => Path.GetFullPath(i.RootPath))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var found = new List<DetectedGame>();
            foreach (var t in core.Integrations.GameTypes.Where(t => t.SteamAppId is not null))
            {
                if (core.Stores.FindSteamApp(t.SteamAppId!) is { } folder && !added.Contains(Path.GetFullPath(folder)))
                {
                    found.Add(new DetectedGame(t, folder, core.Stores.FindArtwork(t.SteamAppId!, "header")));
                }
            }

            var choices = core.Integrations.GameTypes
                .Select(t => new GameTypeChoice(t, t.DisplayName, t.Description ?? (t.SteamAppId is null ? "Choose its folder." : "Choose its install folder."))
                {
                    CanCreate = t.ManagedFolder is not null,
                    ImportLabel = t.ManagedFolder is null ? null : core.Modlists.ForeignImportersFor(t).FirstOrDefault()?.ProfileImportLabel,
                })
                .ToList();
            if (choices.Count == 0)
            {
                choices.Add(new GameTypeChoice(null, "Custom folder", "Any folder; archive contents are copied into it as they are."));
            }

            return (found, choices);
        });

        DetectedGames.Clear();
        foreach (var d in detected)
        {
            DetectedGames.Add(d);
        }

        TypeChoices.Clear();
        foreach (var c in types)
        {
            TypeChoices.Add(c);
        }

        OnPropertyChanged(nameof(HasDetected));
    }

    /// <summary>One click: a detected game is added with its usual name (and asked for settings if it has any).</summary>
    [RelayCommand]
    private async Task AddDetected(DetectedGame game)
    {
        if (await AddAsync(game.Type, game.Folder, game.Type.DisplayName))
        {
            IsAddPanelOpen = false;
        }
    }

    [RelayCommand]
    private async Task AddOfType(GameTypeChoice choice)
    {
        if (await AddAsync(choice.Type, null, null))
        {
            IsAddPanelOpen = false;
        }
    }

    /// <summary>
    /// A new installation in ModIt's own folder for the game type (&lt;folder&gt;\Instances\&lt;name&gt;): asks for the
    /// settings and a name, then sets it up (launcher, runtime, loader) as a background job.
    /// </summary>
    [RelayCommand]
    private async Task CreateManaged(GameTypeChoice choice)
    {
        if (choice.Type is not { } type)
        {
            return;
        }

        var settings = await AskSettingsAsync(Services, type, null);
        if (settings is null)
        {
            return;
        }

        var suggested = string.Join(" ", settings.Values.Select(v => v.Length > 0 ? char.ToUpperInvariant(v[0]) + v[1..] : v));
        var name = await Services.Dialogs.PromptAsync($"Name the new {type.InstanceTerm.ToLowerInvariant()}", "Name", suggested.Length > 0 ? suggested : type.DisplayName);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        IsAddPanelOpen = false;
        await CreateAndSetUpAsync(type, name, settings, null);
    }

    /// <summary>A modpack (as offered by a mod source plugin) becomes a new installation with its loader, version and mods.</summary>
    [RelayCommand]
    private async Task ImportPackAsNew(GameTypeChoice choice)
    {
        if (choice.Type is not { } type || Services.Core.Modlists.ForeignImportersFor(type).FirstOrDefault() is not { } source)
        {
            return;
        }

        var path = await Services.Dialogs.PickFileAsync($"Choose a {source.ProfileImportLabel}", source.ProfileImportLabel!, source.ProfileImportPatterns);
        if (path is null)
        {
            return;
        }

        var read = await Services.Jobs.Run($"Read {Path.GetFileName(path)}", (core, _, ct) => core.Modlists.ReadForeignProfileFor(type.Key, source.PluginId, path, ct));
        if (!read.Succeeded || read.Value is not { } pack)
        {
            return;
        }

        var made = string.Join(" ", type.Settings.Select(s => pack.Settings.GetValueOrDefault(s.Key)).Where(v => v is not null));
        var message = $"{pack.Format}: {pack.Mods.Count} mod(s){(made.Length > 0 ? $", made for {made}" : "")}.\n\n" +
                      string.Join("\n\n", pack.Notes.Take(4)) +
                      $"\n\nModIt will create a new {type.InstanceTerm.ToLowerInvariant()} for it, set it up, install the mods and deploy them.";
        var name = pack.Name ?? Path.GetFileNameWithoutExtension(path);
        if (!await Services.Dialogs.ConfirmAsync($"Create \"{name}\"?", message, "Create"))
        {
            return;
        }

        IsAddPanelOpen = false;
        await CreateAndSetUpAsync(type, name, pack.Settings, (source.PluginId, pack));
    }

    private async Task CreateAndSetUpAsync(GameTypeDescriptor type, string name, IReadOnlyDictionary<string, string> settings, (string SourceId, ForeignProfile Pack)? pack)
    {
        string? gameId = null;
        var outcome = await Services.Jobs.Run($"Create {name}", (core, progress, ct) =>
        {
            gameId = UniqueGameId(core, name);
            core.CreateManagedGame(type, name, gameId, settings);
            if (pack is null)
            {
                core.CreateProfile(gameId, "Main");
            }

            var setup = core.SetUpManagedGame(gameId, progress, ct);
            ModlistImportResult? imported = null;
            if (pack is { } p)
            {
                imported = core.Modlists.ImportForeignProfile(gameId, p.SourceId, p.Pack, "Main", progress, ct);
                core.Deploy(gameId, "Main");
            }

            return (setup, imported);
        });
        await LoadAsync();
        if (gameId is null || Services.Core.Library.FindGame(gameId) is null)
        {
            return;
        }

        if (outcome.Succeeded)
        {
            var (setup, imported) = outcome.Value;
            var mods = imported is null ? "" : $" {imported.Items.Count(i => i.Outcome == ImportOutcome.Installed)} of {imported.Items.Count} mods installed.";
            Services.Notifications.Show(NotificationLevel.Success, $"{name} is ready", $"Press Play to open the game's launcher with it selected.{mods} {string.Join(" ", setup.Notes.TakeLast(1))}");
        }
        else
        {
            Services.Notifications.Show(NotificationLevel.Warning, $"{name} isn't fully set up", "It was created; open it and choose Set up now to try the rest again.");
        }

        Services.Navigator.OpenGame(gameId);
        if (pack is { Pack.Unavailable.Count: > 0 } missing)
        {
            var list = missing.Pack.Unavailable;
            var lines = string.Join("\n", list.Take(25).Select(u => $"• {u.Name}: {u.Reason}")) + (list.Count > 25 ? $"\n…and {list.Count - 25} more" : "");
            await Services.Dialogs.ConfirmAsync(list.Count == 1 ? "1 mod couldn't be downloaded" : $"{list.Count} mods couldn't be downloaded",
                $"{lines}\n\nDownload these yourself, then use Install from file on the Mods tab. To get a link to each one's page, import the same file on the Modlists page.", "OK");
        }
    }

    [RelayCommand]
    private void OpenGame(GameSummary game) => Services.Navigator.OpenGame(game.GameId);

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

    /// <summary>
    /// Adds one game: its folder (given, found through Steam, or chosen), a name (given or asked), and its settings.
    /// Returns whether it was added.
    /// </summary>
    private async Task<bool> AddAsync(GameTypeDescriptor? type, string? knownFolder, string? knownName)
    {
        // Store detection first (the core scans store libraries; plugins never scan disks).
        var folder = knownFolder;
        if (folder is null && type?.SteamAppId is { } appId && Services.Core.Stores.FindSteamApp(appId) is { } found &&
            await Services.Dialogs.ConfirmAsync($"Found {type.DisplayName}", $"{type.DisplayName} is installed through Steam at:\n{found}\n\nManage this installation?", "Use this folder"))
        {
            folder = found;
        }

        folder ??= await Services.Dialogs.PickFolderAsync(type is null ? "Choose the game's folder" : $"Choose the {type.DisplayName} folder");
        if (folder is null)
        {
            return false;
        }

        var defaultName = type is { AddMode: "detect" } ? type.DisplayName : Path.GetFileName(folder.TrimEnd('\\', '/'));
        var name = knownName ?? await Services.Dialogs.PromptAsync("Name this game", "Display name", defaultName);
        if (name is null)
        {
            return false;
        }

        IReadOnlyDictionary<string, string>? settings = null;
        if (type is { Settings.Count: > 0 })
        {
            settings = await AskSettingsAsync(Services, type, null);
            if (settings is null)
            {
                return false;
            }
        }

        var outcome = await Services.Jobs.Run($"Add {name}", (core, _, _) =>
        {
            var id = UniqueGameId(core, name);
            if (type is not null)
            {
                core.AddGame(type, name, folder, id, settings);
            }
            else
            {
                core.RegisterGame(id, name, FolderGamePluginId, new GameDefinition
                {
                    Roots = new() { ["game"] = "" },
                    DefaultInstallPlan = InstallPlan.Everything("game"),
                });
                core.AddInstallation(id, folder);
            }

            return id;
        });

        if (outcome.Succeeded)
        {
            Services.Notifications.Show(NotificationLevel.Success, "Game added", $"{name} is ready. Install mods from archives on your computer.");
            await LoadAsync();
        }

        return outcome.Succeeded;
    }

    /// <summary>Asks for each setting the game's plugin declares (a choice, or text). Null when the user cancels.</summary>
    internal static async Task<IReadOnlyDictionary<string, string>?> AskSettingsAsync(AppServices services, GameTypeDescriptor type, IReadOnlyDictionary<string, string>? current)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var s in type.Settings)
        {
            var now = current?.GetValueOrDefault(s.Key) ?? s.Default;
            if (s.Options.Count > 0)
            {
                var labels = s.Options.Select(o => o == now ? $"{o} (current)" : o).ToList();
                var choice = await services.Dialogs.ChooseAsync(type.DisplayName, s.Description is null ? s.Label : $"{s.Label}: {s.Description}", labels);
                if (choice is null)
                {
                    return null;
                }

                result[s.Key] = s.Options[choice.Value];
            }
            else
            {
                var text = await services.Dialogs.PromptAsync(type.DisplayName, s.Description is null ? s.Label : $"{s.Label} ({s.Description})", now ?? "");
                if (text is null)
                {
                    return null;
                }

                result[s.Key] = text.Trim();
            }
        }

        return result;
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
        ApplySearch();
    }

    public override string Title => "Settings";

    public string DataDirectory => Services.Core.Paths.Home;

    public string Version => ModItApp.AppVersion;

    public IReadOnlyList<ThemeChoice> Themes { get; } = Enum.GetValues<ThemeChoice>();

    [ObservableProperty]
    public partial ThemeChoice SelectedTheme { get; set; }

    partial void OnSelectedThemeChanged(ThemeChoice value) => Services.Theme.Apply(value);

    public IReadOnlyList<SettingsCategory> Categories { get; } =
    [
        new("appearance", "Appearance", "IconSparkle", "theme dark light system colors look"),
        new("storage", "Storage", "IconFolder", "data folder location library store backups journal disk"),
        new("security", "Plugins & security", "IconShield", "plugins sandbox permissions tokens credential manager secrets privacy network"),
        new("troubleshooting", "Troubleshooting", "IconWarning", "crash logs diagnostics bundle bug report support"),
        new("about", "About", "IconInfo", "version license mpl offline account"),
    ];

    public ObservableCollection<SettingsCategory> VisibleCategories { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAppearance), nameof(IsStorage), nameof(IsSecurity), nameof(IsTroubleshooting), nameof(IsAbout))]
    public partial SettingsCategory? SelectedCategory { get; set; }

    public bool IsAppearance => SelectedCategory?.Id == "appearance";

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

/// <summary>A game a plugin knows, found installed through Steam and not added yet.</summary>
public sealed record DetectedGame(GameTypeDescriptor Type, string Folder, string? Artwork)
{
    public string Name => Type.DisplayName;
}

/// <summary>A kind of game the user can add by choosing its folder.</summary>
/// <summary>A kind of game the add panel offers: add an existing folder, and (for managed types) create one or import a modpack.</summary>
public sealed record GameTypeChoice(GameTypeDescriptor? Type, string Name, string Description)
{
    public bool CanCreate { get; init; }

    /// <summary>The mod source's label for it (e.g. "modpack (…)") when a source can import one as a new installation.</summary>
    public string? ImportLabel { get; init; }

    public bool CanImport => ImportLabel is not null;

    public string CreateText => $"Create new {Type?.InstanceTerm.ToLowerInvariant() ?? "installation"}";

    public string FolderText => CanCreate ? "Use existing folder" : "Choose folder";

    public string ImportText => $"Import a {ImportLabel}";
}

/// <summary>A section of the Settings page; keywords make it findable by search.</summary>
public sealed record SettingsCategory(string Id, string Title, string IconKey, string Keywords);
