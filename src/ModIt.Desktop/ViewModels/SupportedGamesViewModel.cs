using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Core;
using ModIt.Desktop.Services;

namespace ModIt.Desktop.ViewModels;

/// <summary>A game ModIt supports (a game plugin's game type), as a tile on the Supported Games page.</summary>
public sealed record SupportedGame(GameTypeDescriptor Type, bool IsAdded, string? Folder)
{
    public string Name => Type.DisplayName;

    public string Initial => Name.Length > 0 ? Name[..1].ToUpperInvariant() : "?";

    public string? ArtworkHeader { get; init; }

    public string? ArtworkLogo { get; init; }

    public string? ArtworkSubtitle { get; init; }

    /// <summary>The picture is the store's header, which already shows the game's title.</summary>
    public bool HeaderHasTitle { get; init; }

    public bool HasArtwork => ArtworkHeader is not null;

    public bool NoArtwork => !HasArtwork;

    public bool HasTitleLogo => ArtworkLogo is not null;

    /// <summary>The name is written under the picture only when the picture doesn't already show it.</summary>
    public bool ShowsName => !HeaderHasTitle && !HasTitleLogo;

    public bool CanAdd => !IsAdded;

    public string HoverText => IsAdded ? "Already Added" : "Add game";

    public string Detail => IsAdded ? "Already added"
        : Folder is not null ? "Found on this PC"
        : Type.ManagedFolder is not null ? "ModIt sets it up for you"
        : Type.SteamAppId is not null ? "Choose its install folder"
        : "Choose its folder";
}

/// <summary>
/// Supported Games, a page inside My Games: every game ModIt can manage, as tiles. Games already added are greyed out;
/// clicking any other adds it.
/// </summary>
public sealed partial class SupportedGamesViewModel(AppServices services) : PageViewModel(services)
{
    public override string Title => "Supported Games";

    public ObservableCollection<SupportedGame> Games { get; } = [];

    [ObservableProperty]
    public partial bool IsLoaded { get; set; }

    public bool IsEmpty => IsLoaded && Games.Count == 0;

    public override async Task LoadAsync()
    {
        var core = Services.Core;
        var games = await Task.Run(() => Find(core));
        Games.Clear();
        foreach (var g in games)
        {
            Games.Add(g);
        }

        IsLoaded = true;
        OnPropertyChanged(nameof(IsEmpty));
    }

    private static List<SupportedGame> Find(ModItApp core)
    {
        var addedTypes = new HashSet<string>(StringComparer.Ordinal);
        var addedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in core.Library.ListGames())
        {
            if (GameDefinition.FromJson(g.DefinitionJson).GameType is { } gameType)
            {
                addedTypes.Add($"{g.PluginId}:{gameType}");
            }

            foreach (var i in core.Library.ListInstallations(g.Id))
            {
                addedFolders.Add(Path.GetFullPath(i.RootPath));
            }
        }

        var result = new List<SupportedGame>();
        foreach (var type in core.Integrations.GameTypes)
        {
            // Only actual games: one found through a store, or one ModIt sets up in its own folder. A kind of game that
            // can be any folder (e.g. a custom folder) isn't a game of its own, so it isn't listed.
            if (!IsSpecificGame(type))
            {
                continue;
            }

            const bool once = true;
            string? folder = null, header = null;
            GameArtworkFiles? official = null;
            try
            {
                if (type.SteamAppId is { } appId)
                {
                    folder = core.Stores.FindSteamApp(appId);
                    header = core.Stores.FindArtwork(appId, "header");
                }

                official = core.OfficialArtwork(type);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ModItException)
            {
                // no pictures or store info: the tile shows the plugin's picture or the initial
            }

            var added = once && (addedTypes.Contains(type.Key) || (folder is not null && addedFolders.Contains(Path.GetFullPath(folder))));
            result.Add(new SupportedGame(type, added, added ? null : folder)
            {
                ArtworkHeader = header ?? official?.Header ?? type.ArtworkHeader,
                HeaderHasTitle = header is not null,
                ArtworkLogo = header is null ? official?.Logo : null,
                ArtworkSubtitle = header is null ? official?.Subtitle : null,
            });
        }

        return result.OrderBy(g => g.IsAdded).ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>A particular game (found through a store, or set up by ModIt), not "any folder".</summary>
    public static bool IsSpecificGame(GameTypeDescriptor type) => type.SteamAppId is not null || type.ManagedFolder is not null;

    [RelayCommand]
    private void Back() => Services.Navigator.GoToGames();

    /// <summary>Adds the game: one found on this PC is added from there; others ask for their folder, or are set up by ModIt.</summary>
    [RelayCommand]
    private async Task Add(SupportedGame game)
    {
        if (game.IsAdded)
        {
            return;
        }

        var type = game.Type;
        if (type.ManagedFolder is not null)
        {
            var term = type.InstanceTerm.ToLowerInvariant();
            var importLabel = Services.Core.Modlists.ForeignImportersFor(type).FirstOrDefault()?.ProfileImportLabel;
            List<string> options = [$"Create a new {term} (ModIt sets it up)"];
            if (importLabel is not null)
            {
                options.Add($"Import a {importLabel}");
            }

            options.Add("Use a folder I already have");
            var choice = await Services.Dialogs.ChooseAsync($"Add {type.DisplayName}", "How do you want to add it?", options);
            if (choice is null)
            {
                return;
            }

            if (choice == 0)
            {
                await GameAdding.CreateManagedAsync(Services, type); // opens the new one when it's ready
            }
            else if (importLabel is not null && choice == 1)
            {
                await GameAdding.ImportPackAsync(Services, type);
            }
            else if (await GameAdding.AddFolderAsync(Services, type, null, null))
            {
                Services.Navigator.GoToGames();
            }

            return;
        }

        if (await GameAdding.AddFolderAsync(Services, type, game.Folder, game.Folder is null ? null : type.DisplayName))
        {
            Services.Navigator.GoToGames();
        }
    }

    /// <summary>No game plugin turned on: any folder can still be managed (archive contents copied as they are).</summary>
    [RelayCommand]
    private async Task AddCustomFolder()
    {
        if (await GameAdding.AddFolderAsync(Services, null, null, null))
        {
            Services.Navigator.GoToGames();
        }
    }

    [RelayCommand]
    private void OpenPlugins() => Services.Navigator.Navigate("plugins");
}
