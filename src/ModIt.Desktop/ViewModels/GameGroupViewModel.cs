using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Core;
using ModIt.Desktop.Services;
using ModIt.Installation;

namespace ModIt.Desktop.ViewModels;

/// <summary>
/// One game whose plugin manages several separate setups of it (e.g. one per mod loader and version): My Games shows
/// it as a single tile, and this page shows its setups as tiles. Each opens its own workspace.
/// </summary>
public sealed partial class GameGroupViewModel(AppServices services, string typeKey) : PageViewModel(services)
{
    public string TypeKey { get; } = typeKey;

    private GameTypeDescriptor? Type => Services.Core.Integrations.GameTypes.FirstOrDefault(t => t.Key == TypeKey);

    public override string Title => Type?.DisplayName ?? "Game";

    /// <summary>What one setup is called, plural, lowercase ("modlists").</summary>
    public string TermPlural => (Type?.InstanceTerm ?? "Installation").ToLowerInvariant() + "s";

    public string Heading => $"Your {TermPlural}";

    public string CreateText => $"Create new {(Type?.InstanceTerm ?? "installation").ToLowerInvariant()}";

    public string? ImportLabel => Type is { } t ? Services.Core.Modlists.ForeignImportersFor(t).FirstOrDefault()?.ProfileImportLabel : null;

    public bool CanImport => ImportLabel is not null;

    public string ImportText => $"Import a {ImportLabel}";

    public string EmptyText => $"No {TermPlural} yet. Create one, or import a modpack: ModIt sets everything up for you.";

    public ObservableCollection<GameSummary> Instances { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool HasInstances { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    public partial bool IsLoaded { get; set; }

    public bool IsEmpty => IsLoaded && !HasInstances;

    [ObservableProperty]
    public partial string CountText { get; set; } = "";

    public override async Task LoadAsync()
    {
        var all = await Task.Run(() => GameQueries.Summaries(Services.Core));
        Instances.Clear();
        foreach (var g in all.Where(g => g.GroupKey == TypeKey))
        {
            Instances.Add(g);
        }

        HasInstances = Instances.Count > 0;
        CountText = Instances.Count == 1 ? $"1 {TermPlural[..^1]}" : $"{Instances.Count} {TermPlural}";
        IsLoaded = true;
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(CanImport));
        OnPropertyChanged(nameof(ImportText));
    }

    [RelayCommand]
    private void OpenInstance(GameSummary game) => Services.Navigator.OpenGame(game.GameId);

    [RelayCommand]
    private void Back() => Services.Navigator.GoToGames();

    [RelayCommand]
    private async Task DeleteInstance(GameSummary game)
    {
        if (await GameAdding.RemoveAsync(Services, game.GameId))
        {
            await LoadAsync();
        }
    }

    [RelayCommand]
    private async Task Create()
    {
        if (Type is { } type && await GameAdding.CreateManagedAsync(Services, type))
        {
            await LoadAsync();
        }
    }

    [RelayCommand]
    private async Task ImportPack()
    {
        if (Type is { } type && await GameAdding.ImportPackAsync(Services, type))
        {
            await LoadAsync();
        }
    }

    [RelayCommand]
    private async Task UseFolder()
    {
        if (Type is { } type && await GameAdding.AddFolderAsync(Services, type, null, null))
        {
            await LoadAsync();
        }
    }
}

/// <summary>The ways to add a game or a setup of one, shared by My Games and a game's own page.</summary>
internal static class GameAdding
{
    /// <summary>
    /// Asks how to remove a game or setup, then removes it. One ModIt created can go with its folder (worlds and
    /// configs too) or leave the folder; any other game always keeps its folder, with ModIt's files taken out first.
    /// Returns whether it was removed.
    /// </summary>
    public static async Task<bool> RemoveAsync(AppServices services, string gameId)
    {
        var game = services.Core.ResolveGame(gameId);
        var definition = GameDefinition.FromJson(game.DefinitionJson);
        var term = services.Core.Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == definition.GameType) is { ManagedFolder: not null } type
            ? type.InstanceTerm.ToLowerInvariant()
            : "game";
        bool deleteFolder;
        if (definition.Managed)
        {
            var choice = await services.Dialogs.ChooseAsync($"Delete \"{game.DisplayName}\"?",
                $"This removes the {term}, its profiles and its mods from ModIt. You can also delete its folder, including its worlds, configs and screenshots. That can't be undone.",
                [$"Delete the {term} and its folder", "Remove from ModIt, keep the folder"]);
            if (choice is null)
            {
                return false;
            }

            deleteFolder = choice == 0;
        }
        else
        {
            if (!await services.Dialogs.ConfirmAsync($"Remove \"{game.DisplayName}\" from ModIt?",
                    "Everything ModIt put in its folder is removed and the original files are put back first. The folder itself and anything else in it stay. Its profiles and mods are removed from ModIt.",
                    "Remove", destructive: true))
            {
                return false;
            }

            deleteFolder = false;
        }

        var outcome = await services.Jobs.Run($"Remove {game.DisplayName}", (core, progress, ct) => core.RemoveGame(gameId, deleteFolder, progress, ct));
        if (outcome.Succeeded)
        {
            services.Notifications.Show(NotificationLevel.Success, $"{game.DisplayName} removed",
                deleteFolder ? "It and its folder were deleted." : "It was removed from ModIt; its folder is still there.");
        }

        return outcome.Succeeded;
    }

    /// <summary>
    /// A new installation in ModIt's own folder for the game type (&lt;folder&gt;\Instances\&lt;name&gt;): asks for the
    /// settings and a name, then sets it up (launcher, runtime, loader) as a background job.
    /// </summary>
    public static async Task<bool> CreateManagedAsync(AppServices services, GameTypeDescriptor type)
    {
        var settings = await GamesViewModel.AskSettingsAsync(services, type, null);
        if (settings is null)
        {
            return false;
        }

        var suggested = string.Join(" ", settings.Values.Select(v => v.Length > 0 ? char.ToUpperInvariant(v[0]) + v[1..] : v));
        var name = await services.Dialogs.PromptAsync($"Name the new {type.InstanceTerm.ToLowerInvariant()}", "Name", suggested.Length > 0 ? suggested : type.DisplayName);
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        await CreateAndSetUpAsync(services, type, name, settings, null);
        return true;
    }

    /// <summary>A modpack (as offered by a mod source plugin) becomes a new installation with its loader, version and mods.</summary>
    public static async Task<bool> ImportPackAsync(AppServices services, GameTypeDescriptor type)
    {
        if (services.Core.Modlists.ForeignImportersFor(type).FirstOrDefault() is not { } source)
        {
            return false;
        }

        var path = await services.Dialogs.PickFileAsync($"Choose a {source.ProfileImportLabel}", source.ProfileImportLabel!, source.ProfileImportPatterns);
        if (path is null)
        {
            return false;
        }

        var read = await services.Jobs.Run($"Read {Path.GetFileName(path)}", (core, _, ct) => core.Modlists.ReadForeignProfileFor(type.Key, source.PluginId, path, ct));
        if (!read.Succeeded || read.Value is not { } pack)
        {
            return false;
        }

        var made = string.Join(" ", type.Settings.Select(s => pack.Settings.GetValueOrDefault(s.Key)).Where(v => v is not null));
        var message = $"{pack.Format}: {pack.Mods.Count} mod(s){(made.Length > 0 ? $", made for {made}" : "")}.\n\n" +
                      string.Join("\n\n", pack.Notes.Take(4)) +
                      $"\n\nModIt will create a new {type.InstanceTerm.ToLowerInvariant()} for it, set it up, install the mods and deploy them.";
        var name = pack.Name ?? Path.GetFileNameWithoutExtension(path);
        if (!await services.Dialogs.ConfirmAsync($"Create \"{name}\"?", message, "Create"))
        {
            return false;
        }

        await CreateAndSetUpAsync(services, type, name, pack.Settings, (source.PluginId, pack));
        return true;
    }

    private static async Task CreateAndSetUpAsync(AppServices services, GameTypeDescriptor type, string name, IReadOnlyDictionary<string, string> settings,
        (string SourceId, ForeignProfile Pack)? pack)
    {
        string? gameId = null;
        var outcome = await services.Jobs.Run($"Create {name}", (core, progress, ct) =>
        {
            gameId = GamesViewModel.UniqueGameId(core, name);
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
        if (gameId is null || services.Core.Library.FindGame(gameId) is null)
        {
            return;
        }

        if (outcome.Succeeded)
        {
            var (setup, imported) = outcome.Value;
            var mods = imported is null ? "" : $" {imported.Items.Count(i => i.Outcome == ImportOutcome.Installed)} of {imported.Items.Count} mods installed.";
            services.Notifications.Show(NotificationLevel.Success, $"{name} is ready", $"Press Play to open the game's launcher with it selected.{mods} {string.Join(" ", setup.Notes.TakeLast(1))}");
        }
        else
        {
            services.Notifications.Show(NotificationLevel.Warning, $"{name} isn't fully set up", "It was created; open it and choose Set up now to try the rest again.");
        }

        services.Navigator.OpenGame(gameId);
        if (pack is { Pack.Unavailable.Count: > 0 } missing)
        {
            var list = missing.Pack.Unavailable;
            var lines = string.Join("\n", list.Take(25).Select(u => $"• {u.Name}: {u.Reason}")) + (list.Count > 25 ? $"\n…and {list.Count - 25} more" : "");
            if (await services.Dialogs.ConfirmAsync(list.Count == 1 ? "1 mod couldn't be downloaded" : $"{list.Count} mods couldn't be downloaded",
                    $"{lines}\n\nDownload these yourself, then use Install from file on the Mods tab. Copy the list to paste it anywhere (with each mod's page link).", "Copy list"))
            {
                await services.Dialogs.CopyTextAsync(UnavailableList.Format(list.Select(u => (u.Name, u.Reason, u.Url))));
                services.Notifications.Show(NotificationLevel.Info, "List copied", $"{list.Count} mod(s) with their pages, ready to paste.");
            }
        }
    }

    /// <summary>
    /// Adds one existing game folder: given, found through Steam, or chosen; then a name (given or asked) and its
    /// settings. Returns whether it was added.
    /// </summary>
    public static async Task<bool> AddFolderAsync(AppServices services, GameTypeDescriptor? type, string? knownFolder, string? knownName)
    {
        // Store detection first (the core scans store libraries; plugins never scan disks).
        var folder = knownFolder;
        if (folder is null && type?.SteamAppId is { } appId && services.Core.Stores.FindSteamApp(appId) is { } found &&
            await services.Dialogs.ConfirmAsync($"Found {type.DisplayName}", $"{type.DisplayName} is installed through Steam at:\n{found}\n\nManage this installation?", "Use this folder"))
        {
            folder = found;
        }

        folder ??= await services.Dialogs.PickFolderAsync(type is null ? "Choose the game's folder" : $"Choose the {type.DisplayName} folder");
        if (folder is null)
        {
            return false;
        }

        var defaultName = type is { AddMode: "detect" } ? type.DisplayName : Path.GetFileName(folder.TrimEnd('\\', '/'));
        var name = knownName ?? await services.Dialogs.PromptAsync("Name this game", "Display name", defaultName);
        if (name is null)
        {
            return false;
        }

        IReadOnlyDictionary<string, string>? settings = null;
        if (type is { Settings.Count: > 0 })
        {
            settings = await GamesViewModel.AskSettingsAsync(services, type, null);
            if (settings is null)
            {
                return false;
            }
        }

        var outcome = await services.Jobs.Run($"Add {name}", (core, _, _) =>
        {
            var id = GamesViewModel.UniqueGameId(core, name);
            if (type is not null)
            {
                core.AddGame(type, name, folder, id, settings);
            }
            else
            {
                core.RegisterGame(id, name, GamesViewModel.FolderGamePluginId, new GameDefinition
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
            services.Notifications.Show(NotificationLevel.Success, "Game added", $"{name} is ready. Install mods from archives on your computer.");
        }

        return outcome.Succeeded;
    }
}

/// <summary>A plain-text list of mods that couldn't be downloaded, to paste anywhere.</summary>
public static class UnavailableList
{
    public static string Format(IEnumerable<(string Name, string Reason, string? Url)> items) =>
        string.Join(Environment.NewLine, items.Select(i => i.Url is null ? $"{i.Name} — {i.Reason}" : $"{i.Name} — {i.Reason} — {i.Url}"));
}
