using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Core;
using ModIt.Desktop.Services;
using ModIt.Installation;

namespace ModIt.Desktop.ViewModels;

/// <summary>
/// A game's page of modlists; each opens its own workspace. Two kinds, shown the same way:
/// - a game whose plugin makes a separate setup per modlist (e.g. one per mod loader and version): TypeKey is the game
///   type's key, and each modlist is one of its games;
/// - a game with one folder (TypeKey "game:&lt;id&gt;"): each modlist is one of its profiles, and the one deployed is in
///   the game folder.
/// </summary>
public sealed partial class GameGroupViewModel(AppServices services, string typeKey) : PageViewModel(services)
{
    /// <summary>Starts the key of a game with one folder, whose modlists are its profiles.</summary>
    public const string SingleGamePrefix = "game:";

    public string TypeKey { get; } = typeKey;

    /// <summary>Set for a game with one folder: its id.</summary>
    public string? SingleGameId => TypeKey.StartsWith(SingleGamePrefix, StringComparison.Ordinal) ? TypeKey[SingleGamePrefix.Length..] : null;

    public bool IsSingleGame => SingleGameId is not null;

    private GameTypeDescriptor? Type => SingleGameId is { } id
        ? Services.Core.Library.FindGame(id) is { } game && GameDefinition.FromJson(game.DefinitionJson).GameType is { } gameType
            ? Services.Core.Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == gameType)
            : null
        : Services.Core.Integrations.GameTypes.FirstOrDefault(t => t.Key == TypeKey);

    public override string Title => SingleGameId is { } id ? Services.Core.Library.FindGame(id)?.DisplayName ?? "Game" : Type?.DisplayName ?? "Game";

    /// <summary>What one setup is called, plural, lowercase ("modlists").</summary>
    public string TermPlural => IsSingleGame ? "modlists" : (Type?.InstanceTerm ?? "Installation").ToLowerInvariant() + "s";

    public string Heading => $"Your {TermPlural}";

    public string CreateText => $"New {TermPlural[..^1]}";

    public string CreateTip => IsSingleGame ? "A new, empty modlist for this game" : "ModIt creates it in its own folder and sets it up for you";

    public string? ImportLabel => Type is { } t ? Services.Core.Modlists.ForeignImportersFor(t).FirstOrDefault()?.ProfileImportLabel : null;

    public bool CanImport => ImportLabel is not null;

    public string ImportText => $"Import a {ImportLabel}";

    /// <summary>A game ModIt sets up itself, with a mod site offering its modpacks: Get modpacks opens them.</summary>
    public bool CanGetModpacks => !IsSingleGame && Type is { ManagedFolder: not null } && ModpacksViewModel.PackSources(Services.Core, TypeKey).Count > 0;

    [RelayCommand]
    private void GetModpacks() => Services.Navigator.OpenModpacks(TypeKey);

    /// <summary>A game with one folder whose plugin lists tools (e.g. a load-order sorter): Tools opens them.</summary>
    public bool CanOpenTools => SingleGameId is { } id && ToolsViewModel.HasTools(Services.Core, id);

    [RelayCommand]
    private void OpenTools()
    {
        if (SingleGameId is { } id)
        {
            Services.Navigator.OpenTools(id);
        }
    }

    public string EmptyText => IsSingleGame
        ? "No modlists yet. Create one, then add mods to it; deploy it to put it in the game folder. You can make several and switch between them."
        : $"No {TermPlural} yet. Create one, or import a modpack: ModIt sets everything up for you.";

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
        var all = await Task.Run(() =>
        {
            var core = Services.Core;
            var found = SingleGameId is { } id ? GameQueries.ModlistsOf(core, id) : GameQueries.Summaries(core).Where(g => g.GroupKey == TypeKey).ToList();
            // Which were shared before: sharing one again updates it.
            return found.Select(g => (g.ProfileName ?? g.ActiveProfile) is { } p ? g with { SharedAs = core.SharedAs(g.GameId, p), Version = core.ModlistVersionOf(g.GameId, p) } : g).ToList();
        });
        Instances.Clear();
        foreach (var g in all)
        {
            Instances.Add(g);
        }

        HasInstances = Instances.Count > 0;
        CountText = Instances.Count == 1 ? $"1 {TermPlural[..^1]}" : $"{Instances.Count} {TermPlural}";
        IsLoaded = true;
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(CanImport));
        OnPropertyChanged(nameof(CanGetModpacks));
        OnPropertyChanged(nameof(CanOpenTools));
        OnPropertyChanged(nameof(ImportText));

        // A followed shared modlist of this game with a newer version: offered once per version per session.
        if (Instances.Count > 0)
        {
            _ = OfferModlistUpdatesAsync();
        }
    }

    private async Task OfferModlistUpdatesAsync()
    {
        if (await UpdatePrompts.OfferModlistUpdatesAsync(Services, SingleGameId) > 0)
        {
            await LoadAsync(); // the tiles show the new version
        }
    }

    [RelayCommand]
    private async Task OpenInstance(GameSummary game)
    {
        if (IsSharing)
        {
            await ShareModlistCommand.ExecuteAsync(game); // in share mode, choosing a modlist shares it
            return;
        }

        Services.Sounds.Play(UiSound.TabClick);
        Services.Navigator.OpenGame(game.GameId, game.ProfileName);
    }

    [RelayCommand]
    private void Back() => Services.Navigator.GoToGames();

    [RelayCommand]
    private async Task DeleteInstance(GameSummary game)
    {
        // Once confirmed, the tile shows the deletion's progress until it's done (then the list is read again).
        if (game.ProfileName is { } modlist)
        {
            await GameAdding.DeleteModlistAsync(Services, game.GameId, modlist, job => ShowDeleting(game, job));
        }
        else
        {
            await GameAdding.RemoveAsync(Services, game.GameId, job => ShowDeleting(game, job));
        }

        await LoadAsync();
    }

    /// <summary>The tile, in place, showing the deletion's progress.</summary>
    private void ShowDeleting(GameSummary game, JobItem job)
    {
        var at = Instances.IndexOf(game);
        if (at >= 0)
        {
            Instances[at] = game with { Deleting = job };
        }
    }

    [RelayCommand]
    private async Task Create()
    {
        if (SingleGameId is { } id)
        {
            await GameAdding.CreateModlistAsync(Services, id);
            return;
        }

        if (Type is { } type && await GameAdding.CreateManagedAsync(Services, type))
        {
            await LoadAsync();
        }
    }

    [RelayCommand]
    private async Task ImportPack()
    {
        if (SingleGameId is { } id)
        {
            if (Type is { } single)
            {
                await GameAdding.ImportForeignAsync(Services, single, id);
            }

            return;
        }

        if (Type is { } type && await GameAdding.ImportPackAsync(Services, type))
        {
            await LoadAsync();
        }
    }

    /// <summary>A game with one folder: removes the whole game (all its modlists) from ModIt.</summary>
    [RelayCommand]
    private async Task RemoveGame()
    {
        if (SingleGameId is { } id && await GameAdding.RemoveAsync(Services, id))
        {
            Services.Navigator.GoToGames();
        }
    }
}

/// <summary>The ways to add a game or a setup of one, shared by My Games and a game's own page.</summary>
internal static class GameAdding
{
    /// <summary>A new, empty modlist for a game with one folder (a profile), then opens it.</summary>
    public static async Task<bool> CreateModlistAsync(AppServices services, string gameId)
    {
        var existing = services.Core.Library.ListProfiles(services.Core.ResolveInstallation(gameId).Id).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var suggested = "My modlist";
        for (var i = 2; existing.Contains(suggested); i++)
        {
            suggested = $"My modlist {i}";
        }

        var name = (await services.Dialogs.PromptAsync("Name the new modlist", "Name", suggested))?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            return false;
        }

        if (existing.Contains(name))
        {
            services.Notifications.Show(NotificationLevel.Warning, "That name is taken", $"This game already has a modlist called \"{name}\".");
            return false;
        }

        var outcome = await services.Jobs.Run($"Create {name}", (core, progress, ct) => core.CreateProfile(gameId, name, progress: progress, cancellationToken: ct));
        if (outcome.Succeeded)
        {
            services.Navigator.OpenGame(gameId, name);
        }

        return outcome.Succeeded;
    }

    /// <summary>A modpack (as offered by a mod source plugin) becomes a new modlist of a game with one folder.</summary>
    public static async Task<bool> ImportForeignAsync(AppServices services, GameTypeDescriptor type, string gameId)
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

        var existing = services.Core.Library.ListProfiles(services.Core.ResolveInstallation(gameId).Id).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = pack.Name ?? Path.GetFileNameWithoutExtension(path);
        for (var (i, baseName) = (2, name); existing.Contains(name); i++)
        {
            name = $"{baseName} {i}";
        }

        string? replace = null;
        if (existing.FirstOrDefault(e => string.Equals(e, pack.Name ?? Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase)) is { } same)
        {
            if (await GameGroupViewModel.AskToReplaceAsync(services, same, name) is not { } replaces)
            {
                return false;
            }

            replace = replaces ? same : null;
        }

        if (!await services.Dialogs.ConfirmAsync(replace is null ? $"Create \"{name}\"?" : $"Replace \"{replace}\"?",
                $"{pack.Format}: {pack.Mods.Count} mod(s).\n\n{string.Join("\n\n", pack.Notes.Take(4))}\n\n{(replace is null ? "ModIt will make it a new modlist and install its mods." : $"Its mods take the place of the ones in \"{replace}\".")}".Replace("\n\n\n\n", "\n\n", StringComparison.Ordinal),
                replace is null ? "Create" : "Replace"))
        {
            return false;
        }

        var outcome = await services.Jobs.Run($"Import {name}", (core, progress, ct) => core.Modlists.ImportForeignProfile(gameId, source.PluginId, pack, name, progress, ct));
        if (outcome.Succeeded)
        {
            if (replace is not null && outcome.Value is { } result)
            {
                name = await GameGroupViewModel.FinishReplacingAsync(services, gameId, replace, name, result);
            }

            services.Navigator.OpenGame(gameId, name);
        }

        return outcome.Succeeded;
    }

    /// <summary>Deletes a modlist of a game with one folder (asking first). Its mods stay installed.</summary>
    public static async Task<bool> DeleteModlistAsync(AppServices services, string gameId, string modlist, Action<JobItem>? started = null)
    {
        if (!await services.Dialogs.ConfirmAsync($"Delete the modlist \"{modlist}\"?",
                "Its list of mods is deleted; the mods stay installed for your other modlists. If it's the one deployed, the game folder is put back as it was first.",
                "Delete", destructive: true))
        {
            return false;
        }

        var outcome = await services.Jobs.Run($"Delete {modlist}", (core, progress, ct) =>
        {
            core.DeleteProfile(gameId, modlist, progress, ct);
            return true;
        }, started: started);
        return outcome.Succeeded;
    }

    /// <summary>
    /// Asks how to remove a game or setup, then removes it. One ModIt created can go with its folder (worlds and
    /// configs too) or leave the folder; any other game always keeps its folder, with ModIt's files taken out first.
    /// Returns whether it was removed.
    /// </summary>
    public static async Task<bool> RemoveAsync(AppServices services, string gameId, Action<JobItem>? started = null)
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

        var outcome = await services.Jobs.Run($"Remove {game.DisplayName}", (core, progress, ct) => core.RemoveGame(gameId, deleteFolder, progress, ct), started: started);
        if (outcome.Succeeded)
        {
            services.Notifications.Show(NotificationLevel.Success, $"{game.DisplayName} removed",
                deleteFolder ? "It and its folder were deleted." : "It was removed from ModIt; its folder is still there.");
        }

        return outcome.Succeeded;
    }

    /// <summary>
    /// Removes every setup of a grouped game type (asking first, and whether to delete their folders too). Returns
    /// whether anything was removed.
    /// </summary>
    public static async Task<bool> RemoveAllAsync(AppServices services, string typeKey, Action<JobItem>? started = null)
    {
        var core = services.Core;
        var type = core.Integrations.GameTypes.FirstOrDefault(t => t.Key == typeKey);
        var games = core.Library.ListGames().Where(g => GameDefinition.FromJson(g.DefinitionJson).GameType is { } t && $"{g.PluginId}:{t}" == typeKey).ToList();
        if (games.Count == 0)
        {
            // Added, with no modlists yet: just take it off My Games.
            if (!core.AddedGameTypes().Contains(typeKey)
                || !await services.Dialogs.ConfirmAsync($"Remove {type?.DisplayName ?? typeKey}?", "It has no modlists yet. You can add it again from Supported Games.", "Remove"))
            {
                return false;
            }

            core.RemoveGameType(typeKey);
            return true;
        }

        var name = type?.DisplayName ?? games[0].DisplayName;
        var term = (type?.InstanceTerm ?? "Installation").ToLowerInvariant();
        var count = games.Count == 1 ? $"its {term}" : $"all {games.Count} of its {term}s";
        var choice = await services.Dialogs.ChooseAsync($"Remove {name}?",
            $"This removes {count}, with their profiles and mods, from ModIt. You can also delete their folders, including worlds, configs and screenshots. That can't be undone.",
            [$"Delete them and their folders", "Remove from ModIt, keep the folders"], selected: 1);
        if (choice is null)
        {
            return false;
        }

        var deleteFolders = choice == 0;
        var outcome = await services.Jobs.Run($"Remove {name}", (c, progress, ct) =>
        {
            foreach (var g in games)
            {
                var managed = GameDefinition.FromJson(g.DefinitionJson).Managed;
                c.RemoveGame(g.GameId, deleteFolders && managed, progress, ct);
            }
        }, started: started);
        if (outcome.Succeeded)
        {
            core.RemoveGameType(typeKey);
            services.Notifications.Show(NotificationLevel.Success, $"{name} removed",
                deleteFolders ? "Its setups and their folders were deleted." : "It was removed from ModIt; the folders are still there.");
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
        return path is not null && await InstallPackFileAsync(services, type, source.PluginId, path, null);
    }

    /// <summary>
    /// A modpack file (chosen, or downloaded from a mod source) becomes a new installation: read it, check ModIt can set
    /// up what it was made for, show what will happen, and on Create set it up with the pack's settings, mods and files.
    /// </summary>
    public static async Task<bool> InstallPackFileAsync(AppServices services, GameTypeDescriptor type, string sourceId, string path, string? fallbackName)
    {
        var read = await services.Jobs.Run($"Read {Path.GetFileName(path)}", (core, _, ct) => core.Modlists.ReadForeignProfileFor(type.Key, sourceId, path, ct));
        if (!read.Succeeded || read.Value is not { } pack)
        {
            return false;
        }

        var check = await services.Jobs.Run("Check the pack", (core, _, ct) => CheckPackSettings(core, type, pack.Settings, ct));
        if (!check.Succeeded)
        {
            return false;
        }

        var (blocking, warnings) = check.Value;
        var name = pack.Name ?? fallbackName ?? Path.GetFileNameWithoutExtension(path);
        if (blocking is not null)
        {
            services.Notifications.Show(NotificationLevel.Warning, $"ModIt can't set up \"{name}\"", blocking);
            return false;
        }

        var made = string.Join(" ", type.Settings.Select(s => pack.Settings.GetValueOrDefault(s.Key)).Where(v => !string.IsNullOrEmpty(v)));
        var missing = pack.Unavailable.Count > 0 ? $" {pack.Unavailable.Count} can't be downloaded automatically (listed afterwards)." : "";
        var message = $"{pack.Format}: {pack.Mods.Count} mod(s){(made.Length > 0 ? $", made for {made}" : "")}.{missing}\n\n" +
                      string.Join("\n\n", warnings.Concat(pack.Notes.Where(n => !n.StartsWith("The pack is made for", StringComparison.Ordinal))).Take(5)) +
                      $"\n\nModIt will create a new {type.InstanceTerm.ToLowerInvariant()} for it, set it up, install the mods (each checked against the pack's game and loader) and deploy them.";
        if (!await services.Dialogs.ConfirmAsync($"Create \"{name}\"?", message.Replace("\n\n\n\n", "\n\n", StringComparison.Ordinal), "Create"))
        {
            return false;
        }

        await CreateAndSetUpAsync(services, type, name, pack.Settings, (sourceId, pack));
        return true;
    }

    /// <summary>
    /// Whether ModIt can set up what a pack was made for, from the game plugin's own settings: a setting with a fixed
    /// list of choices must be one of them, a setting chosen once (e.g. the game version) must be given, and a setting
    /// whose choices depend on others (e.g. the loader build) must have some, else the pack can't be set up. A value the
    /// plugin doesn't offer is a warning: its own default is used.
    /// </summary>
    public static (string? Blocking, IReadOnlyList<string> Warnings) CheckPackSettings(ModItApp core, GameTypeDescriptor type, IReadOnlyDictionary<string, string> settings,
        CancellationToken cancellationToken = default)
    {
        var warnings = new List<string>();
        foreach (var s in type.Settings.Where(s => s.Locked))
        {
            var value = settings.GetValueOrDefault(s.Key);
            if (string.IsNullOrWhiteSpace(value))
            {
                return ($"The pack doesn't say which {s.Label.ToLowerInvariant()} it's for.", warnings);
            }

            if (s.Options.Count > 0 && !s.Options.Contains(value, StringComparer.OrdinalIgnoreCase))
            {
                return ($"It's made for {s.Label.ToLowerInvariant()} \"{value}\", which ModIt can't set up (it can: {string.Join(", ", s.Options)}).", warnings);
            }
        }

        foreach (var s in type.Settings.Where(s => s.OptionsFrom.Count > 0))
        {
            IReadOnlyList<(string Value, string Label)> options;
            try
            {
                options = core.SettingOptions(type, s.Key, settings, cancellationToken);
            }
            catch (ModItException)
            {
                options = [];
            }

            var made = string.Join(" ", s.OptionsFrom.Select(k => settings.GetValueOrDefault(k)).Where(v => !string.IsNullOrEmpty(v)));
            if (options.Count == 0)
            {
                return ($"ModIt found no {s.Label.ToLowerInvariant()} for {made}, so it can't set this pack up. That version may not be supported yet, or you may be offline.", warnings);
            }

            if (settings.GetValueOrDefault(s.Key) is { Length: > 0 } wanted && !options.Any(o => o.Value == wanted))
            {
                warnings.Add($"The pack asks for {s.Label.ToLowerInvariant()} {wanted}, which isn't available for {made}; ModIt will use {options[0].Label}.");
            }
        }

        return (null, warnings);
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
                core.Deploy(gameId, "Main", progress, ct);
            }

            return (setup, imported);
        });
        if (gameId is null || services.Core.Library.FindGame(gameId) is null)
        {
            return;
        }

        List<UnavailableMod> failed = [];
        if (outcome.Succeeded)
        {
            var (setup, imported) = outcome.Value;
            if (imported is not null)
            {
                services.Sounds.Play(UiSound.ModlistImported); // a modpack imported as a whole
            }

            var mods = imported is null ? "" : $" {imported.Items.Count(i => i.Outcome == ImportOutcome.Installed)} of {imported.Items.Count} mods installed.";
            var files = imported?.PackFiles is { } pf && pf.Written + pf.Mods.Count > 0
                ? $" The pack's own files were added ({pf.Written} config file(s){(pf.Mods.Count > 0 ? $", {pf.Mods.Count} extra mod(s) or pack(s)" : "")})."
                : "";
            services.Notifications.Show(NotificationLevel.Success, $"{name} is ready", $"Press Play to open the game's launcher with it selected.{mods}{files} {string.Join(" ", setup.Notes.TakeLast(1))}");
            if (imported?.PackFiles is { Problems.Count: > 0 } withProblems)
            {
                services.Notifications.Show(NotificationLevel.Warning, "Some of the pack's own files weren't added", string.Join(" ", withProblems.Problems.Take(3)));
            }

            failed = imported?.Items.Where(i => i.Outcome == ImportOutcome.Failed).Select(i => new UnavailableMod(i.Key, i.Detail ?? "Couldn't be installed", null)).ToList() ?? [];
        }
        else
        {
            services.Notifications.Show(NotificationLevel.Warning, $"{name} isn't fully set up", "It was created; open it and choose Set up now to try the rest again.");
        }

        services.Navigator.OpenGame(gameId);
        if (pack is { } p2 && p2.Pack.Unavailable.Concat(failed).ToList() is { Count: > 0 } list)
        {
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
