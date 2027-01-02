using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Core;
using ModIt.Desktop.Services;
using ModIt.Installation;
using ModIt.Storage;

namespace ModIt.Desktop.ViewModels;

/// <summary>One tab of a game's workspace. Kind picks what ModIt draws; PathPrefix narrows a mods view to one folder.</summary>
public sealed record WorkspaceSection(string Id, string Title, string IconKey)
{
    public string Kind { get; init; } = Id;

    public string? PathPrefix { get; init; }

    public string? Description { get; init; }

    /// <summary>For a browse tab: what it browses ("mod", "shader", "resourcepack").</summary>
    public string Content { get; init; } = "mod";
}

public sealed record AvailableMod(string Name, string Versions);

public sealed record PlanOpRow(string Kind, string Path)
{
    public string Label => Kind switch
    {
        OpKinds.Link => "Link",
        OpKinds.Copy => "Copy",
        OpKinds.Remove => "Remove",
        OpKinds.Backup => "Back up original",
        OpKinds.Restore => "Restore original",
        OpKinds.Quarantine => "Move aside",
        OpKinds.Mkdir => "Create folder",
        OpKinds.Rmdir => "Remove folder",
        _ => Kind,
    };
}

public sealed record ConflictRow(string Path, string Winner, string Losers);

/// <summary>A package from a mod source, as shown in Browse.</summary>
public sealed partial class BrowseItemViewModel(ModIt.Core.SourcePackage package, bool installed) : ExpandableRow
{
    protected override string RowName => Name;

    /// <summary>The mod source this came from, when it isn't the one selected for browsing (installed mods).</summary>
    public string? SourcePluginId { get; init; }

    public string PackageId => package.PackageId;

    public string Name => package.Name.Replace('_', ' ');

    public string Owner => package.Owner;

    public string? Summary => package.Summary;

    public string Version => package.LatestVersion;

    public string DownloadsText => $"{Count(package.Downloads)} downloads";

    public bool HasEndorsements => package.Endorsements is not null;

    public string EndorsementsText => $"{Count(package.Endorsements ?? 0)} endorsements";

    public bool HasUpdated => package.Updated is not null;

    public string UpdatedText => package.Updated is { } updated ? $"Updated {updated.ToLocalTime():d MMM yyyy}" : "";

    /// <summary>The site's category for it, when it has exactly one (e.g. "Armour").</summary>
    public string? Category => package.Categories.Count == 1 && !IsClientSide && !IsServerSide ? package.Categories[0] : null;

    public bool HasCategory => Category is not null;

    /// <summary>The site only lists it: open its page to get it there.</summary>
    public bool BrowseOnly { get; init; }

    public bool CanInstall => !BrowseOnly;

    /// <summary>Its page has several files that can be listed (this replaces Versions).</summary>
    public bool HasFiles { get; init; }

    public bool HasVersions => CanInstall && !HasFiles;

    public bool ShowInstall => !BrowseOnly && !Installed;

    /// <summary>The version in the modlist, when it's installed.</summary>
    public string? InstalledVersion { get; init; }

    /// <summary>In the modlist, at an older version than the site lists now (e.g. a friend uploaded an update).</summary>
    public bool HasUpdate => Installed && InstalledVersion is { } v && ModIt.Core.LooseVersion.Newer(v, Version) is not null;

    public bool ShowInstalled => Installed && !HasUpdate;

    public string UpdateTip => $"Version {InstalledVersion} is in this modlist; install {Version} in its place";

    private static string Count(long n) => n switch
    {
        >= 1_000_000 => $"{n / 1_000_000.0:0.#}M",
        >= 1_000 => $"{n / 1_000.0:0.#}k",
        _ => $"{n}",
    };

    /// <summary>Only categories the community itself assigned; ModIt doesn't guess client/server compatibility.</summary>
    public bool IsClientSide => package.Categories.Contains("Client-side", StringComparer.OrdinalIgnoreCase);

    public bool IsServerSide => package.Categories.Contains("Server-side", StringComparer.OrdinalIgnoreCase);

    public bool Deprecated => package.Deprecated;

    public string? WebsiteUrl => package.WebsiteUrl;

    /// <summary>View page next to Install; when the site only lists it, that button is the main one instead.</summary>
    public bool HasPage => !BrowseOnly && WebsiteUrl?.StartsWith("https://", StringComparison.Ordinal) == true;

    public string? IconUrl => package.IconUrl;

    public IReadOnlyList<string> Images { get; private set; } = package.Images;

    /// <summary>The full set of pictures, once fetched from the site (search results may carry only the main one).</summary>
    public void UseImages(IReadOnlyList<string> images)
    {
        if (images.Count > Images.Count)
        {
            Images = images;
            OnPropertyChanged(nameof(Images));
            OnPropertyChanged(nameof(HasImages));
        }

        OnPropertyChanged(nameof(PicturesText));
    }

    /// <summary>The full set of pictures was asked for already (installed mods' details are full from the start).</summary>
    public bool DetailsFetched { get; set; }

    public bool HasImages => Images.Count > 0;

    // One picture from a search may be only the main one (the rest come when they're opened), so it isn't counted yet.
    public string PicturesText => Images.Count == 1 ? (DetailsFetched ? "1 picture" : "Pictures") : $"{Images.Count} pictures";

    public string Initial => Name.Length > 0 ? Name[..1].ToUpperInvariant() : "?";

    /// <summary>The downloaded icon, once it has loaded.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasIcon))]
    public partial string? IconPath { get; set; }

    public bool HasIcon => IconPath is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowInstall), nameof(HasUpdate), nameof(ShowInstalled))]
    public partial bool Installed { get; set; } = installed;
}

/// <summary>A problem the game plugin found: one short sentence, the longer explanation on request, and its fixes.</summary>
public sealed partial class DiagnosticItemViewModel(NotificationLevel level, string message, string? details, IReadOnlyList<DiagnosticActionViewModel> actions) : ObservableObject
{
    public string Message { get; } = message;

    public string? Details { get; } = details;

    public bool HasDetails => Details is { Length: > 0 };

    public bool IsError => level == NotificationLevel.Error;

    public bool IsWarning => level == NotificationLevel.Warning;

    public string Heading => level switch { NotificationLevel.Error => "Problem", NotificationLevel.Warning => "Warning", _ => "Note" };

    public IReadOnlyList<DiagnosticActionViewModel> Actions { get; } = actions;

    public bool HasActions => Actions.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsButtonText))]
    public partial bool ShowDetails { get; set; }

    public string DetailsButtonText => ShowDetails ? "Hide details" : "Details";

    /// <summary>The problem as the game plugin reported it (to dismiss it).</summary>
    public GameDiagnostic? Problem { get; init; }

    [RelayCommand]
    private void ToggleDetails() => ShowDetails = !ShowDetails;
}

/// <summary>One fix button. The first fix of a problem is the suggested one.</summary>
public sealed class DiagnosticActionViewModel(GameDiagnosticAction action, bool suggested)
{
    public GameDiagnosticAction Action { get; } = action;

    public string Label => Action.Label;

    public bool IsSuggested { get; } = suggested;

    public string Tip => Action.Kind switch
    {
        "remove" => "Take it out of this modlist (it stays in your library, so you can add it back)",
        "add" => "Add it to this modlist from your library",
        "get" => "Download it from the mod site and add it to this modlist, with anything it needs",
        "open-page" => $"Open {(Uri.TryCreate(Action.Url, UriKind.Absolute, out var page) ? page.Host : "its page")} in your browser",
        "tools" => "Open this game's Tools page",
        "add-files" => "Add these files to this modlist as a mod of their own, so the game gets them",
        "install" => "Find it on the mod site and add it to this modlist, with anything it needs",
        _ => Action.Range is { } r ? $"Pick another version from the mod site (needed: {r})" : "Pick another version from the mod site",
    };
}

public sealed partial class ModRowViewModel : ExpandableRow, IDraggableRow
{
    private readonly GameWorkspaceViewModel _owner;
    private bool _loading = true;

    public ModRowViewModel(GameWorkspaceViewModel owner, ProfileModRow row, int index)
    {
        _owner = owner;
        Name = row.ModName;
        Version = row.Version;
        StagingId = row.StagingId;
        Position = index + 1;
        Enabled = row.Enabled;
        _loading = false;
    }

    public string Name { get; }

    public string Version { get; }

    public int Position { get; }

    public long StagingId { get; }

    /// <summary>What its mod site says about it (title, summary, icon, pictures), once loaded; null for mods added from a file.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(ExpandName), nameof(Summary), nameof(Owner), nameof(HasOwner), nameof(HasIcon), nameof(IconPath), nameof(HasImages), nameof(PicturesText), nameof(HasFiles))]
    public partial BrowseItemViewModel? Info { get; set; }

    public string Title => Info?.Name ?? Name;

    protected override string RowName => Title;

    protected override double ExpandedIconSize => 48;

    public string? Summary => Info?.Summary ?? (FromSite ? null : "Added from a file.");

    public string? Owner => Info?.Owner is { Length: > 0 } o ? o : null;

    public bool HasOwner => Owner is not null;

    public string Initial => Title.Length > 0 ? Title[..1].ToUpperInvariant() : "?";

    public string? IconPath => Info?.IconPath;

    public bool HasIcon => Info?.IconPath is not null;

    public bool HasImages => Info?.HasImages == true;

    public string PicturesText => Info?.PicturesText ?? "";

    public bool HasFiles => Info?.HasFiles == true;

    /// <summary>It came from a mod site that's available, so other versions can be picked from there.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary), nameof(VersionTip), nameof(CanUpdate))]
    public partial bool FromSite { get; set; }

    public string VersionTip => FromSite ? "Pick another version from its mod site" : "Added from a file: install another version from a file to change it";

    /// <summary>A newer version its mod site has (e.g. a friend uploaded an update), or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUpdate), nameof(UpdateText), nameof(CanUpdate))]
    public partial string? UpdateVersion { get; set; }

    public bool HasUpdate => UpdateVersion is not null;

    /// <summary>A newer version is out, and the user dismissed it.</summary>
    public bool UpdateHidden { get; set; }

    /// <summary>ModIt can install the update itself (from a site it installs from, not one it only browses).</summary>
    public bool CanUpdate => HasUpdate && FromSite;

    public string UpdateText => UpdateVersion is { } v ? $"{v} is out" : "";

    /// <summary>It's being dragged to a category.</summary>
    [ObservableProperty]
    public partial bool IsDragged { get; set; }

    /// <summary>The icon arrived after Info was set.</summary>
    public void IconLoaded()
    {
        OnPropertyChanged(nameof(IconPath));
        OnPropertyChanged(nameof(HasIcon));
    }

    [ObservableProperty]
    public partial bool Enabled { get; set; }

    partial void OnEnabledChanged(bool value)
    {
        if (!_loading)
        {
            _ = _owner.SetEnabledAsync(this, value);
        }
    }
}

/// <summary>
/// The management environment for one game. Milestone 2 provides the default workspace
/// (GAME_INTEGRATION_SPEC.md §6); game plugins will add or replace sections from Milestone 3 on.
/// </summary>
public sealed partial class GameWorkspaceViewModel : PageViewModel
{
    private readonly string _gameId;

    /// <summary>The modlist to show first (for a game with one folder, its modlists are its profiles).</summary>
    private readonly string? _openProfile;

    public GameWorkspaceViewModel(AppServices services, string gameId, string? profile = null) : base(services)
    {
        _gameId = gameId;
        _openProfile = profile;
        SelectedSection = Sections[0];
        SelectedModItems.CollectionChanged += (_, _) => OnPropertyChanged(nameof(SelectedMod));
    }

    public override string Title => DisplayName;

    public string GameId => _gameId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeroTitle), nameof(BackText), nameof(RemoveText))]
    public partial string DisplayName { get; set; } = "";

    /// <summary>
    /// The big title: the modlist's name. For a game with one folder that's the profile shown (its modlists are its
    /// profiles); for a game whose modlists are separate setups, the setup's own name.
    /// </summary>
    public string HeroTitle => GroupKey is null && SelectedProfile is { } p ? p.Name : DisplayName;

    [ObservableProperty]
    public partial string InstallPath { get; set; } = "";

    [ObservableProperty]
    public partial string Kind { get; set; } = "";

    // ------------------------------------------------------------------ modlist folders (each modlist's own copy of the game folder)

    /// <summary>The game's plugin lets each modlist play from its own copy of the game folder.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRootDirectory))]
    public partial bool SupportsModlistFolders { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRootDirectory))]
    public partial bool ModlistFoldersOn { get; set; }

    [ObservableProperty]
    public partial string ModlistFolderPath { get; set; } = "";

    [ObservableProperty]
    public partial string ModlistFolderStatus { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RootDirectoryTip))]
    public partial bool ModlistFolderExists { get; set; }

    /// <summary>The ⋯ menu's "Open root directory": the selected modlist's own game folder, where everything ModIt adds for it goes.</summary>
    public bool HasRootDirectory => SupportsModlistFolders && ModlistFoldersOn;

    public string RootDirectoryTip => ModlistFolderExists
        ? "This modlist's own game folder: everything ModIt adds for it (script extender, ENB, DLLs, Data mods)"
        : "Made the first time this modlist is deployed";

    /// <summary>Where deployed files are now: the deployed modlist's own folder, or the game folder.</summary>
    [ObservableProperty]
    public partial string DeployedFolder { get; set; } = "";

    private bool _loadingFolders;

    partial void OnModlistFoldersOnChanged(bool value)
    {
        if (_loadingFolders || !SupportsModlistFolders)
        {
            return;
        }

        Services.Core.SetModlistFolders(_gameId, value);
        UpdateModlistFolder();
        Services.Notifications.Show(NotificationLevel.Info, value ? "Each modlist gets its own game folder" : "Modlists use the game folder",
            value ? "Deploy a modlist to move it into its own copy of the game folder; the game folder goes back to how the store installed it."
                  : "Deploy a modlist to move it back into the game folder. The modlists' own folders are kept until you delete them.");
    }

    /// <summary>Reads where the selected modlist plays from.</summary>
    private void UpdateModlistFolder()
    {
        var core = Services.Core;
        _loadingFolders = true;
        try
        {
            SupportsModlistFolders = core.SupportsModlistFolders(_gameId);
            ModlistFoldersOn = core.ModlistFoldersOn(_gameId);
            var roots = ModIt.Core.ModItApp.RootsOf(core.ResolveInstallation(_gameId));
            DeployedFolder = roots.TryGetValue("game", out var game) ? game : InstallPath;
            if (!SupportsModlistFolders || SelectedProfile is not { } profile)
            {
                ModlistFolderPath = "";
                ModlistFolderStatus = "";
                ModlistFolderExists = false;
                return;
            }

            var folder = core.ModlistFolderOf(_gameId, profile.Name);
            ModlistFolderPath = folder.Path;
            ModlistFolderExists = folder.Exists;
            DeployedFolder = folder.Active ? folder.Path : DeployedFolder;
            ModlistFolderStatus = !ModlistFoldersOn ? "Off: this game's modlists deploy into the game folder."
                : folder.Active ? $"{profile.Name} plays from its own game folder. Its mods, script extender and other game-folder files are there, not in the game folder."
                : folder.Exists ? $"{profile.Name}'s own game folder is ready; deploying it plays from there."
                : $"Made automatically the first time {profile.Name} is deployed: a copy of the game folder (large archives are shared, not copied, on the same drive).";
        }
        catch (ModIt.Core.ModItException)
        {
            SupportsModlistFolders = false;
        }
        finally
        {
            _loadingFolders = false;
        }
    }

    /// <summary>The selected modlist's mods: one folder per mod in it, its files (no links pretending to be files).</summary>
    [RelayCommand]
    private Task OpenModsFolder() => OpenInModlist(mods: true);

    /// <summary>The selected modlist's own folder (Games\&lt;Game&gt;\&lt;Modlist&gt;).</summary>
    [RelayCommand]
    private Task OpenModlistFolder() => OpenInModlist(mods: false);

    private async Task OpenInModlist(bool mods)
    {
        if (SelectedProfile is not { } profile)
        {
            return;
        }

        try
        {
            var folder = await Task.Run(() =>
            {
                var core = Services.Core;
                core.SyncModlistDirectory(_gameId, profile.Name); // up to date (and made, for a modlist from before)
                var modlist = core.ModlistDirectoryOf(_gameId, profile.Name);
                var game = core.ResolveGame(_gameId);
                return mods && core.LayoutOf(game).ModsFolder is { } name ? Path.Combine(modlist, name) : modlist;
            });
            if (OperatingSystem.IsWindows())
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = false });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ModIt.Core.ModItException)
        {
            Services.Notifications.Show(NotificationLevel.Error, "Couldn't open the folder", ex.Message);
        }
    }

    /// <summary>Renames the selected modlist (and its folder).</summary>
    [RelayCommand]
    private async Task RenameModlist()
    {
        if (SelectedProfile is not { } profile || await Services.Dialogs.PromptAsync("Rename modlist", "New name", profile.Name) is not { Length: > 0 } name ||
            name.Trim() == profile.Name)
        {
            return;
        }

        var outcome = await Services.Jobs.Run($"Rename {profile.Name}", (core, _, _) => core.RenameProfile(_gameId, profile.Name, name));
        if (outcome.Succeeded)
        {
            await LoadAsync();
            SelectedProfile = Profiles.FirstOrDefault(p => p.Id == profile.Id) ?? SelectedProfile;
        }
    }

    /// <summary>A copy of the selected modlist, with its own folder (its immutable files shared, mutable ones its own).</summary>
    [RelayCommand]
    private async Task DuplicateModlist()
    {
        if (SelectedProfile is not { } profile || await Services.Dialogs.PromptAsync("Duplicate modlist", "Name of the copy", profile.Name + " (copy)") is not { Length: > 0 } name)
        {
            return;
        }

        var outcome = await Services.Jobs.Run($"Duplicate {profile.Name}", (core, progress, ct) => core.DuplicateProfile(_gameId, profile.Name, name.Trim(), progress, ct));
        if (outcome.Succeeded)
        {
            await LoadAsync();
            SelectedProfile = Profiles.FirstOrDefault(p => p.Name == name.Trim()) ?? SelectedProfile;
        }
    }

    [RelayCommand]
    private void OpenRootDirectory()
    {
        if (OperatingSystem.IsWindows() && Directory.Exists(ModlistFolderPath))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{ModlistFolderPath}\"") { UseShellExecute = false });
        }
    }

    /// <summary>
    /// The workspace's tabs. Each game plugin describes its own layout (e.g. separate tabs for resource packs, or a load order
    /// tab and a conflicts tab); games without one get ModIt's default layout.
    /// </summary>
    public ObservableCollection<WorkspaceSection> Sections { get; } =
    [
        new("overview", "Overview", "IconHome"),
        new("mods", "Mods", "IconLayers"),
        new("files", "Files & conflicts", "IconModlists"),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOverview), nameof(IsMods), nameof(IsFiles), nameof(IsBrowse), nameof(IsLoadOrder), nameof(IsGameSettings), nameof(SectionDescription), nameof(ModsCaption), nameof(ModsHeading))]
    public partial WorkspaceSection SelectedSection { get; set; }

    public bool IsOverview => SelectedSection.Kind is "overview" or "settings";

    public bool IsMods => SelectedSection.Kind == "mods";

    public bool IsFiles => SelectedSection.Kind == "files";

    public bool IsBrowse => SelectedSection.Kind == "browse";

    public bool IsLoadOrder => SelectedSection.Kind == "order";

    public bool IsGameSettings => SelectedSection.Kind == "game-settings";

    public string? SectionDescription => SelectedSection.Description;

    public string ModsHeading => $"{SelectedSection.Title} in this modlist";

    private static string IconFor(string kind) => kind switch
    {
        "overview" or "settings" => "IconHome",
        "mods" => "IconLayers",
        "browse" => "IconDownloads",
        "order" => "IconModlists",
        _ => "IconCompare",
    };

    /// <summary>Rebuilds the tabs from the game plugin's layout (or the default), keeping the current tab when it still exists.</summary>
    private void BuildSections(GameTypeDescriptor? type, IReadOnlyList<ModIt.Core.ModSourceInfo> sources)
    {
        var views = type is { Views.Count: > 0 }
            ? type.Views.Select(v => new WorkspaceSection(v.Id, v.Label, IconFor(v.Kind)) { Kind = v.Kind, PathPrefix = v.PathPrefix, Description = v.Description, Content = v.Content ?? "mod" })
            : DefaultSections(type);
        // A browse tab only when some mod source can browse what it shows (mods, shader packs, …).
        var wanted = views.Where(s => s.Kind != "browse" || sources.Any(src => src.ContentTypes.Contains(s.Content))).ToList();
        // Last, for every game: its settings, editable files and where it's installed.
        wanted.Add(new WorkspaceSection("game-settings", "Settings", "IconSettings") { Kind = "game-settings" });

        if (wanted.Select(s => s.Id).SequenceEqual(Sections.Select(s => s.Id)))
        {
            return;
        }

        var keep = SelectedSection.Id;
        Sections.Clear();
        foreach (var s in wanted)
        {
            Sections.Add(s);
        }

        SelectedSection = Sections.FirstOrDefault(s => s.Id == keep) ?? Sections[0];
    }

    private static IEnumerable<WorkspaceSection> DefaultSections(GameTypeDescriptor? type)
    {
        yield return new("overview", "Overview", "IconHome");
        yield return new("mods", "Mods", "IconLayers");
        if (type is { GeneratesFiles: true })
        {
            yield return new("loadorder", "Load order", "IconModlists") { Kind = "order" };
        }

        yield return new("browse", "Get mods", "IconDownloads");
        yield return new("files", "Files & conflicts", "IconCompare");
    }

    // ------------------------------------------------------------------ mods shown in the current tab

    /// <summary>The profile's mods as shown in the current tab: narrowed to its folder (if it has one) and to the search.</summary>
    public ObservableCollection<ModRowViewModel> VisibleMods { get; } = [];

    private readonly Dictionary<string, HashSet<long>> _stagingsByPrefix = new(StringComparer.Ordinal);

    [ObservableProperty]
    public partial string ModSearch { get; set; } = "";

    partial void OnModSearchChanged(string value) => ApplyModFilter();

    public bool NoVisibleMods => VisibleMods.Count == 0;

    public string NoModsText => Mods.Count == 0
        ? "No mods in this modlist yet. Get some from the Get mods tab, install a file, or add one you already have from the ⋯ menu."
        : SelectedSection.PathPrefix is not null ? $"Nothing in this modlist goes into {SelectedSection.PathPrefix.TrimEnd('/')}." : "No mods match your search.";

    private void ApplyModFilter()
    {
        var prefix = SelectedSection.PathPrefix;
        var allowed = prefix is not null && _stagingsByPrefix.TryGetValue(prefix, out var set) ? set : null;
        var terms = ModSearch.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var matching = Mods.Where(m => (prefix is null || (allowed?.Contains(m.StagingId) ?? false))
                                       && terms.All(t => m.Name.Contains(t, StringComparison.OrdinalIgnoreCase) || m.Title.Contains(t, StringComparison.OrdinalIgnoreCase)));
        var byTitle = StringComparer.OrdinalIgnoreCase;
        var sorted = ModSort switch
        {
            "Name (A–Z)" => matching.OrderBy(m => m.Title, byTitle),
            "Name (Z–A)" => matching.OrderByDescending(m => m.Title, byTitle),
            "Turned on first" => matching.OrderBy(m => m.Enabled ? 0 : 1).ThenBy(m => m.Title, byTitle),
            "Turned off first" => matching.OrderBy(m => m.Enabled ? 1 : 0).ThenBy(m => m.Title, byTitle),
            "From a mod site first" => matching.OrderBy(m => m.FromSite ? 0 : 1).ThenBy(m => m.Title, byTitle),
            "Added from a file first" => matching.OrderBy(m => m.FromSite ? 1 : 0).ThenBy(m => m.Title, byTitle),
            _ => matching, // load order: lowest priority first
        };
        var shown = (IsCategoryView ? matching : sorted).ToList();
        if (!VisibleMods.SequenceEqual(shown))
        {
            VisibleMods.Clear();
            foreach (var m in shown)
            {
                VisibleMods.Add(m);
            }
        }

        ShowModItems();

        OnPropertyChanged(nameof(NoVisibleMods));
        OnPropertyChanged(nameof(NoModsText));
    }

    /// <summary>Ways to sort the Mods tab. Only load order shows (and lets you change) which mod wins file conflicts.</summary>
    public IReadOnlyList<string> ModSortOptions { get; } =
        ["Load order", "Name (A–Z)", "Name (Z–A)", "Turned on first", "Turned off first", "From a mod site first", "Added from a file first"];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoadOrderSort), nameof(ShowModArrows), nameof(ShowSortHint))]
    public partial string ModSort { get; set; } = "Load order";

    partial void OnModSortChanged(string value) => ApplyModFilter();

    /// <summary>The list is in load order, so moving mods up and down makes sense.</summary>
    public bool IsLoadOrderSort => ModSort == "Load order";

    // ------------------------------------------------------------------ header

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHero))]
    public partial string? HeroArtwork { get; set; }

    public bool HasHero => HeroArtwork is not null;

    [ObservableProperty]
    public partial string TypeName { get; set; } = "";

    /// <summary>Problems and notes reported by the game plugin for the selected profile.</summary>
    public ObservableCollection<DiagnosticItemViewModel> Diagnostics { get; } = [];

    public bool HasDiagnostics => Diagnostics.Count > 0;

    partial void OnSelectedSectionChanged(WorkspaceSection value)
    {
        // Every visit to a browse tab starts fresh: an empty search box and the tab's default list, whatever was
        // searched there or on another tab before.
        ModSearch = ""; // the installed-mods filter too
        IniSearch = "";
        CollapseRows();
        if (value.Kind == "browse")
        {
            SearchText = "";
            _searchRun++;
            IsSearching = false;
            BrowseResults.Clear();
            BrowseStatus = null;
            _resultsContent = null;
            OnPropertyChanged(nameof(SearchPlaceholder));
            var run = _searchRun;
            FillBrowseOptions(SelectedSource); // the tab's default sort, all categories
            RefreshBrowseSources(); // may switch the source, which starts its own search
            if (run == _searchRun)
            {
                _ = SearchAsync();
            }
        }
        else
        {
            SearchText = "";
            _searchRun++; // a search still running for the tab left behind is dropped
            IsSearching = false;
        }

        ApplyModFilter();
    }

    // ------------------------------------------------------------------ launch

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPlay))]
    public partial string? LaunchUri { get; set; }

    /// <summary>The game can be started (through its store, or the launcher ModIt set up).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPlay), nameof(NeedsSetup))]
    public partial bool Launchable { get; set; }

    /// <summary>ModIt created this installation and can set it up again (Repair).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NeedsSetup))]
    public partial bool IsManaged { get; set; }

    public bool CanPlay => Launchable;

    /// <summary>The managed launcher or game is running, so Play waits until it has closed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayLabel))]
    [NotifyCanExecuteChangedFor(nameof(PlayCommand))]
    public partial bool IsRunning { get; set; }

    public string PlayLabel => IsRunning ? "Running…" : "Play";

    private bool CanStartPlaying => !IsRunning;

    private Avalonia.Threading.DispatcherTimer? _runWatch;

    /// <summary>Checks whether the game is running now, and keeps checking every 2 seconds until it has closed.</summary>
    public async Task WatchRunningAsync()
    {
        if (!IsManaged)
        {
            return;
        }

        var state = await Task.Run(() =>
        {
            try
            {
                return Services.Core.RunState(_gameId);
            }
            catch (ModItException)
            {
                return GameRunState.NotRunning; // game removed meanwhile
            }
        });
        IsRunning = state.Running;
        if (state.EndedLeftovers && !state.Running)
        {
            Services.Notifications.Show(NotificationLevel.Info, "Launcher closed", "The game's launcher kept running in the background after its window closed, so ModIt ended it. You can press Play again.");
        }

        if (IsRunning && _runWatch is null)
        {
            _runWatch = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _runWatch.Tick += async (_, _) =>
            {
                _runWatch?.Stop();
                await WatchRunningAsync();
                _runWatch?.Start();
            };
            _runWatch.Start();
        }
        else if (!IsRunning && _runWatch is not null)
        {
            _runWatch.Stop();
            _runWatch = null;
        }
    }

    /// <summary>A managed installation whose setup hasn't finished.</summary>
    public bool NeedsSetup => IsManaged && !Launchable;

    /// <summary>Sets a managed installation up again: downloads anything missing and repairs its launcher profile.</summary>
    [RelayCommand]
    private async Task Repair()
    {
        var outcome = await Services.Jobs.Run($"Set up {DisplayName}", (core, progress, ct) => core.SetUpManagedGame(_gameId, progress, ct));
        Launchable = Services.Core.CanLaunch(_gameId);
        if (outcome.Succeeded && outcome.Value is { } result)
        {
            Services.Notifications.Show(NotificationLevel.Success, $"{DisplayName} is set up", string.Join(" ", result.Notes.Take(3)));
        }
    }

    // ------------------------------------------------------------------ settings (declared by the game plugin)

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSettings))]
    public partial string? SettingsSummary { get; set; }

    public bool HasSettings => SettingsSummary is not null;

    private GameTypeDescriptor? GameType()
    {
        var game = Services.Core.ResolveGame(_gameId);
        var gameType = GameDefinition.FromJson(game.DefinitionJson).GameType;
        return Services.Core.Integrations.GameTypes.FirstOrDefault(t => t.PluginId == game.PluginId && t.GameType == gameType);
    }

    /// <summary>The game's editable files (e.g. its server list and options), on the Overview.</summary>
    public ObservableCollection<DocumentEditorViewModel> Documents { get; } = [];

    public bool HasDocuments => Documents.Count > 0;

    /// <summary>The Settings tab's form: every setting at once; ones chosen when the game was added are shown, not editable.</summary>
    public ObservableCollection<SettingFieldViewModel> SettingsFields { get; } = [];

    private void RefreshSettings()
    {
        var type = GameType();
        var values = Services.Core.SettingsOf(_gameId);
        _settingsShown = values;
        SettingsSummary = type is { Settings.Count: > 0 }
            ? string.Join(" · ", type.Settings.Select(s => $"{s.Label}: {(s.Kind == "memory" && values.GetValueOrDefault(s.Key, s.Default ?? "") is { Length: > 0 } gb ? gb + " GB" : values.GetValueOrDefault(s.Key, "not set"))}"))
            : null;
        SettingsFields.Clear();
        var memory = SettingFieldViewModel.MachineMemoryBytes();
        foreach (var s in type?.Settings ?? [])
        {
            SettingsFields.Add(new SettingFieldViewModel(s, values.GetValueOrDefault(s.Key), lockedNow: s.Locked, memory));
        }

        // Choices that come from the game plugin (e.g. the mod loader's builds), with the current one kept selected.
        if (type is not null && SettingsFields.Any(f => f.IsDynamic && !f.IsLocked))
        {
            SettingFieldViewModel.WireDynamic(SettingsFields.ToList(), (key, current) => Services.Core.SettingOptions(type, key, current), keepCurrent: true);
        }
    }

    /// <summary>The settings the Settings tab shows, to notice when the game plugin fills one in (e.g. an older instance's loader version).</summary>
    private IReadOnlyDictionary<string, string>? _settingsShown;

    private void RefreshSettingsIfChanged()
    {
        var now = Services.Core.SettingsOf(_gameId);
        if (_settingsShown is null || now.Count != _settingsShown.Count || now.Any(p => _settingsShown.GetValueOrDefault(p.Key) != p.Value))
        {
            RefreshSettings();
        }
    }

    /// <summary>Opens the Settings tab.</summary>
    [RelayCommand]
    private void ChangeSettings()
    {
        if (Sections.FirstOrDefault(s => s.Kind == "game-settings") is { } tab)
        {
            SelectedSection = tab;
        }
    }

    /// <summary>Saves the Settings tab's form.</summary>
    [RelayCommand]
    private async Task SaveSettings()
    {
        if (GameType() is not { } type)
        {
            return;
        }

        var before = Services.Core.SettingsOf(_gameId);
        IReadOnlyDictionary<string, string> settings = SettingsFields.ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);

        // A setting that means installing something else (e.g. another mod loader version): say what happens, and which
        // problems it would cause with the mods in this profile, before changing anything.
        var reinstall = type.Settings.Where(s => s.NeedsSetup && settings.GetValueOrDefault(s.Key, "") is { Length: > 0 } v && v != before.GetValueOrDefault(s.Key, "")).ToList();
        if (reinstall.Count > 0)
        {
            var profile = SelectedProfile?.Name;
            JobOutcome<List<GameDiagnostic>>? check = profile is null
                ? null
                : await Services.Jobs.Run("Check the mods with the new settings", (core, _, _) =>
                {
                    var now = core.ProblemsWithSettings(_gameId, profile, before).Select(d => (d.Code, d.Message)).ToHashSet();
                    return core.ProblemsWithSettings(_gameId, profile, settings).Where(d => d.Severity == "error" && !now.Contains((d.Code, d.Message))).ToList();
                });
            var added = check is { Succeeded: true, Value: { } list } ? list : [];
            var what = string.Join(", ", reinstall.Select(s => $"{s.Label.ToLowerInvariant()} {settings[s.Key]}"));
            var message = $"ModIt will set {DisplayName} up again with {what}." + (added.Count == 0
                ? (profile is null ? "" : $" No mods in \"{profile}\" have a problem with it.")
                : $"\n\nWith it, {(added.Count == 1 ? "this problem comes" : $"these {added.Count} problems come")} up in \"{profile}\":\n" +
                  string.Join("\n", added.Take(8).Select(d => "• " + d.Message)) + (added.Count > 8 ? $"\n• …and {added.Count - 8} more" : ""));
            if (!await Services.Dialogs.ConfirmAsync(added.Count == 0 ? $"Change the {reinstall[0].Label.ToLowerInvariant()}?" : "Some mods won't work with this",
                    message, added.Count == 0 ? "Change" : "Change anyway"))
            {
                return;
            }
        }

        var outcome = await Services.Jobs.Run("Change game settings", (core, _, _) =>
        {
            core.UpdateGameSettings(_gameId, settings);
            return true;
        });
        if (outcome.Succeeded)
        {
            RefreshSettings();
            var changed = type.Settings.Where(s => settings.GetValueOrDefault(s.Key, s.Default ?? "") != before.GetValueOrDefault(s.Key, s.Default ?? "")).Select(s => s.Key).ToList();

            // Settings used only when starting (e.g. memory) need no new setup, once the launch already reads them.
            var startOnly = changed.Count > 0 && changed.All(k => Services.Core.AppliesWhenStarting(_gameId, k));
            if (startOnly)
            {
                Services.Notifications.Show(NotificationLevel.Success, "Settings saved", "They're used the next time you press Play.");
                return;
            }

            BrowseResults.Clear();
            if (reinstall.Count > 0 && changed.All(k => reinstall.Any(s => s.Key == k) || Services.Core.AppliesWhenStarting(_gameId, k)))
            {
                // Already agreed to above: install it now (or, for a folder ModIt doesn't set up, say so).
                if (IsManaged)
                {
                    await RepairCommand.ExecuteAsync(null);
                }
                else
                {
                    Services.Notifications.Show(NotificationLevel.Success, "Settings saved", "Install that version in the game's own launcher; ModIt checks the mods against it.");
                }

                await RefreshProfileAsync();
                return;
            }

            Services.Notifications.Show(NotificationLevel.Success, "Settings saved", "New searches and installs use the new settings. Mods you already have aren't changed.");
            if (IsManaged && changed.Count > 0 && await Services.Dialogs.ConfirmAsync("Set up for the new settings?",
                    $"{DisplayName} needs the matching game version and mod loader before it can start with these settings. ModIt can download and set them up now.", "Set up now"))
            {
                await RepairCommand.ExecuteAsync(null);
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanStartPlaying))]
    private async Task Play()
    {
        // A mod's INI edited since the page last looked would otherwise start the game with the old one.
        if (!HasPendingChanges && SelectedProfile is { Name: var edited })
        {
            var check = await Services.Jobs.Run("Check edited files", (core, _, _) => core.HasUndeployedEdits(_gameId, edited));
            if (!check.Succeeded)
            {
                return; // its error is already shown
            }

            if (check.Value)
            {
                await RefreshProfileAsync();
            }
        }

        if (HasPendingChanges && SelectedProfile is not null)
        {
            var choice = await Services.Dialogs.ChooseAsync("The game folder isn't up to date",
                $"\"{SelectedProfile.Name}\" has {PendingCount:N0} change(s) that aren't deployed yet.",
                ["Deploy, then play", "Play without deploying"]);
            if (choice is null)
            {
                return;
            }

            if (choice == 0)
            {
                await DeployCommand.ExecuteAsync(null);
                if (!_deployed)
                {
                    return; // its error is already shown
                }
            }
        }

        // Files deployed earlier but since removed from the game folder (by hand, or another program) would leave mods
        // missing their libraries in game, while ModIt's list still says everything is in place.
        var missing = await Task.Run(() => Services.Core.MissingDeployedFiles(_gameId));
        if (missing.Count > 0)
        {
            var sample = string.Join(", ", missing.Take(3).Select(Path.GetFileName)) + (missing.Count > 3 ? $" and {missing.Count - 3:N0} more" : "");
            var choice = await Services.Dialogs.ChooseAsync("Some mod files are missing from the game folder",
                $"{missing.Count:N0} file(s) ModIt put in the game folder have been removed since ({sample}). Without them, mods that need them won't load. ModIt can put them back from its library.",
                ["Put them back, then play", "Play without them"]);
            if (choice is null)
            {
                return;
            }

            if (choice == 0)
            {
                var repaired = await Services.Jobs.Run("Put back missing files", (core, progress, ct) => core.Verify(_gameId, repair: true, progress, ct, keepChanged: true));
                if (!repaired.Succeeded)
                {
                    return; // its error is already shown
                }
            }
        }

        if (!await OfferLaunchProgramAsync())
        {
            return;
        }

        var via = await Task.Run(() => Services.Core.LaunchProgramFor(_gameId));
        var outcome = await Services.Jobs.Run($"Start {DisplayName}", (core, _, _) => core.Launch(_gameId));
        if (outcome.Succeeded)
        {
            Services.Notifications.Show(NotificationLevel.Info, $"Starting {DisplayName}",
                IsManaged ? "The game's launcher is opening with this instance selected; press Play there."
                : via is { } program ? $"The game is starting through {program.Name}."
                : "The game is starting through Steam.");
            if (IsManaged)
            {
                IsRunning = true; // until the first check confirms it either way (the launcher takes a moment to appear)
                await Task.Delay(TimeSpan.FromSeconds(3));
                await WatchRunningAsync();
            }
        }
    }

    // ------------------------------------------------------------------ browse (mod sources)

    private ModIt.Core.ModSourceInfo? _source => SelectedSource;

    /// <summary>Every mod source for this game, whatever it browses.</summary>
    private IReadOnlyList<ModIt.Core.ModSourceInfo> _allSources = [];

    /// <summary>What the current browse tab shows: "mod", "shader", "resourcepack".</summary>
    public string BrowseContent => SelectedSection.Kind == "browse" ? SelectedSection.Content : "mod";

    /// <summary>The content type the shown results are for.</summary>
    private string? _resultsContent;

    private CancellationTokenSource? _iconLoading;

    /// <summary>The sources that can browse the current tab's content.</summary>
    private void RefreshBrowseSources()
    {
        var content = BrowseContent;
        var fitting = _allSources.Where(s => s.ContentTypes.Contains(content)).ToList();
        var keepSource = SelectedSource?.PluginId;
        if (!fitting.Select(s => s.PluginId).SequenceEqual(BrowseSources.Select(s => s.PluginId)))
        {
            BrowseSources.Clear();
            foreach (var s in fitting)
            {
                BrowseSources.Add(s);
            }
        }

        // Keep the same source when it still fits (a reload makes new, equal-looking records; switching would re-search).
        var next = fitting.FirstOrDefault(s => s.PluginId == keepSource) ?? fitting.FirstOrDefault();
        if (next?.PluginId != SelectedSource?.PluginId)
        {
            SelectedSource = next;
        }

        OnPropertyChanged(nameof(HasSeveralSources));
    }

    public string SearchPlaceholder => $"Search {ContentWord}";

    private string ContentWord => BrowseContent switch
    {
        "shader" => "shader packs",
        "resourcepack" => "resource packs",
        _ => "mods",
    };

    /// <summary>Downloads the results' icons in the background (a few at a time); a new search cancels the old ones.</summary>
    private async Task LoadIconsAsync(string sourcePluginId, IReadOnlyList<BrowseItemViewModel> items)
    {
        _iconLoading?.Cancel();
        var cts = _iconLoading = new CancellationTokenSource();
        using var gate = new SemaphoreSlim(6);
        await Task.WhenAll(items.Where(i => i.IconUrl is not null).Select(async item =>
        {
            await gate.WaitAsync();
            try
            {
                if (cts.IsCancellationRequested)
                {
                    return;
                }

                var path = await Task.Run(() => Services.Core.Sources.Image(sourcePluginId, item.IconUrl!, cts.Token));
                if (!cts.IsCancellationRequested)
                {
                    item.IconPath = path;
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ModItException)
            {
                // No icon: the initial shows instead.
            }
            finally
            {
                gate.Release();
            }
        }));
    }

    // ------------------------------------------------------------------ picture viewer

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsViewingPictures), nameof(PictureCaption))]
    public partial BrowseItemViewModel? PictureItem { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PictureCaption))]
    public partial int PictureIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPicture))]
    public partial string? PicturePath { get; set; }

    [ObservableProperty]
    public partial string? PictureStatus { get; set; }

    public bool IsViewingPictures => PictureItem is not null;

    public bool HasPicture => PicturePath is not null;

    public string PictureCaption => PictureItem is { } item ? $"{item.Name} · {PictureIndex + 1} of {item.Images.Count}" : "";

    [RelayCommand]
    private async Task ShowPictures(BrowseItemViewModel item)
    {
        PictureItem = item;
        PictureIndex = 0;
        var loading = LoadPictureAsync();

        // Search results may carry only the main picture: ask the site for all of them, once.
        if (!item.DetailsFetched && (item.SourcePluginId ?? _source?.PluginId) is { } source)
        {
            item.DetailsFetched = true;
            try
            {
                var details = await Task.Run(() => Services.Core.PackageDetails(_gameId, source, item.PackageId, CancellationToken.None));
                if (details is not null)
                {
                    item.UseImages(details.Images);
                    OnPropertyChanged(nameof(PictureCaption));
                }
            }
            catch (Exception ex) when (ex is ModItException or IOException)
            {
                // the pictures already known are shown
            }
        }

        await loading;
    }

    [RelayCommand]
    private Task NextPicture()
    {
        if (PictureItem is not { Images.Count: > 1 } item)
        {
            return Task.CompletedTask;
        }

        PictureIndex = (PictureIndex + 1) % item.Images.Count;
        return LoadPictureAsync();
    }

    [RelayCommand]
    private Task PreviousPicture()
    {
        if (PictureItem is not { Images.Count: > 1 } item)
        {
            return Task.CompletedTask;
        }

        PictureIndex = (PictureIndex - 1 + item.Images.Count) % item.Images.Count;
        return LoadPictureAsync();
    }

    [RelayCommand]
    private void ClosePictures()
    {
        PictureItem = null;
        PicturePath = null;
    }

    private async Task LoadPictureAsync()
    {
        if (PictureItem is not { } item || (_source ?? _allSources.FirstOrDefault()) is not { } source || item.Images.Count == 0)
        {
            return;
        }

        var index = PictureIndex;
        PicturePath = null;
        PictureStatus = "Loading picture…";
        var path = await Task.Run(() => Services.Core.Sources.Image(item.SourcePluginId ?? source.PluginId, item.Images[index], CancellationToken.None));
        if (PictureItem == item && PictureIndex == index)
        {
            PicturePath = path;
            PictureStatus = path is null ? "This picture couldn't be loaded." : null;
        }
    }

    /// <summary>Mod sources for this game: game-specific ones first, then ones that serve every game (e.g. group mods).</summary>
    public ObservableCollection<ModIt.Core.ModSourceInfo> BrowseSources { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SourceName), nameof(HasSeveralSources), nameof(IsBrowseOnly), nameof(BrowseDescription))]
    public partial ModIt.Core.ModSourceInfo? SelectedSource { get; set; }

    public bool HasSeveralSources => BrowseSources.Count > 1;

    partial void OnSelectedSourceChanged(ModIt.Core.ModSourceInfo? value)
    {
        BrowseResults.Clear();
        FillBrowseOptions(value);
        if (value is not null && IsBrowse)
        {
            _ = SearchAsync();
        }
    }

    /// <summary>The site only lists mods: each links to its page there, and nothing is installed from it.</summary>
    public bool IsBrowseOnly => SelectedSource?.BrowseOnly == true;

    public string BrowseDescription => IsBrowseOnly
        ? SelectedSource?.MissingSetting is { } setting
            ? $"Browse only: open a mod's page to download it from {SourceName}, or save your {setting} for {SourceName} on the Plugins page to install from here."
            : $"Browse only: open a mod's page to download it from {SourceName}. ModIt can't install from {SourceName} yet."
        : "Downloaded from the site itself; anything a mod needs comes along automatically.";

    // ------------------------------------------------------------------ sort orders and categories

    /// <summary>The source's sort orders for this tab (the first is its default).</summary>
    public ObservableCollection<ModIt.Core.BrowseChoice> BrowseSorts { get; } = [];

    [ObservableProperty]
    public partial ModIt.Core.BrowseChoice? SelectedBrowseSort { get; set; }

    public bool HasBrowseSorts => BrowseSorts.Count > 1;

    /// <summary>Categories the source offers for this game, after "All categories" (empty when it has none).</summary>
    public ObservableCollection<ModIt.Core.BrowseChoice> BrowseCategories { get; } = [];

    [ObservableProperty]
    public partial ModIt.Core.BrowseChoice? SelectedBrowseCategory { get; set; }

    /// <summary>A plain category list, for sites without a category filter in the Filters panel.</summary>
    public bool HasBrowseCategories => BrowseCategories.Count > 1 && Filters?.Has("category") != true;

    private static readonly ModIt.Core.BrowseChoice AllCategories = new("", "All categories");

    /// <summary>Set while the pickers are filled in code, so filling them doesn't start searches.</summary>
    private bool _fillingOptions;

    private void FillBrowseOptions(ModIt.Core.ModSourceInfo? source)
    {
        _fillingOptions = true;
        BrowseSorts.Clear();
        foreach (var s in source?.BrowseOptions.GetValueOrDefault(BrowseContent)?.Sorts ?? [])
        {
            BrowseSorts.Add(s);
        }

        SelectedBrowseSort = BrowseSorts.FirstOrDefault();
        BrowseCategories.Clear();
        SelectedBrowseCategory = null;
        _fillingOptions = false;
        FillFilters(source);
        OnPropertyChanged(nameof(HasBrowseSorts));
        OnPropertyChanged(nameof(HasBrowseCategories));
    }

    /// <summary>The categories a search came back with; the chosen one stays chosen.</summary>
    private void ShowCategories(IReadOnlyList<ModIt.Core.BrowseChoice> categories)
    {
        var chosen = SelectedBrowseCategory?.Id ?? "";
        _fillingOptions = true;
        BrowseCategories.Clear();
        if (categories.Count > 0)
        {
            BrowseCategories.Add(AllCategories);
            foreach (var c in categories)
            {
                BrowseCategories.Add(c);
            }
        }

        SelectedBrowseCategory = BrowseCategories.FirstOrDefault(c => c.Id == chosen) ?? BrowseCategories.FirstOrDefault();
        _fillingOptions = false;
        OnPropertyChanged(nameof(HasBrowseCategories));
    }

    partial void OnSelectedBrowseSortChanged(ModIt.Core.BrowseChoice? value)
    {
        if (!_fillingOptions && value is not null && IsBrowse)
        {
            _ = SearchAsync();
        }
    }

    partial void OnSelectedBrowseCategoryChanged(ModIt.Core.BrowseChoice? value)
    {
        if (!_fillingOptions && value is not null && IsBrowse)
        {
            _ = SearchAsync();
        }
    }

    /// <summary>Opens the mod's page on its site in the browser (https pages only).</summary>
    [RelayCommand]
    private void OpenBrowsePage(BrowseItemViewModel item) => OpenPage(item.WebsiteUrl);

    private static void OpenHttps(string? link)
    {
        if (link is { } url && url.StartsWith("https://", StringComparison.Ordinal) && Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
    }

    public ObservableCollection<BrowseItemViewModel> BrowseResults { get; } = [];

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    [ObservableProperty]
    public partial bool IsSearching { get; set; }

    [ObservableProperty]
    public partial string? BrowseStatus { get; set; }

    public string SourceName => _source?.DisplayName ?? "";

    [RelayCommand]
    private Task Search() => SearchAsync();

    /// <summary>The same search again, straight from the site (new uploads and updates since the page was opened).</summary>
    [RelayCommand]
    private Task RefreshBrowse() => SearchAsync(fresh: true);

    private async Task SearchAsync(bool fresh = false)
    {
        if (_source is not { } source || Services.Core.GameKey(_gameId) is not { } gameKey)
        {
            return;
        }

        var run = ++_searchRun;
        IsSearching = true;
        BrowseStatus = BrowseResults.Count == 0 && SearchText.Length == 0 ? $"Loading {source.DisplayName}…" : "Searching…";
        var query = SearchText;
        var content = BrowseContent;
        var context = new Dictionary<string, string>(Services.Core.SourceContext(_gameId, content));
        if (SelectedBrowseSort is { } sort)
        {
            context["sort"] = sort.Id;
        }

        if (SelectedBrowseCategory is { Id.Length: > 0 } category)
        {
            context["category"] = category.Id;
        }

        foreach (var (key, value) in Filters?.Filters.SelectMany(f => f.Context()) ?? [])
        {
            context[key] = value;
        }

        FiltersChanged();
        var adult = Services.Core.AllowAdultMods;
        if (adult)
        {
            context[ModIt.Core.ModSourcesExtensions.AdultKey] = "1";
        }

        if (fresh)
        {
            context = ModIt.Core.ModSourcesExtensions.Fresh(context);
            BrowseStatus = "Refreshing…";
        }

        try
        {
            var (page, installed) = await Task.Run(() =>
            {
                var found = Services.Core.Sources.SearchPage(source.PluginId, gameKey, query, 100, CancellationToken.None, context);
                return (found, InProfile());
            });
            if (run != _searchRun)
            {
                return; // a newer search, or another tab, took over
            }

            BrowseResults.Clear();
            foreach (var p in page.Packages.Where(p => adult || !p.Nsfw))
            {
                BrowseResults.Add(new BrowseItemViewModel(p, !source.BrowseOnly && installed.Contains(p.PackageId))
                {
                    BrowseOnly = source.BrowseOnly,
                    HasFiles = source.ListsFiles,
                    InstalledVersion = Mods.FirstOrDefault(m => string.Equals(m.Name, p.PackageId, StringComparison.OrdinalIgnoreCase))?.Version,
                });
            }

            ShowCategories(page.Categories);
            foreach (var filter in Filters?.Lists ?? [])
            {
                filter.Fill(page.FilterChoices.GetValueOrDefault(filter.Filter.Id) ?? []);
            }

            _resultsContent = content;
            BrowseStatus = BrowseResults.Count == 0 ? $"No {ContentWord} found."
                : page.Total is long total && total > BrowseResults.Count ? $"Showing the first {BrowseResults.Count} of {total:N0} {ContentWord}. {(HasFilters ? "Search or use Filters" : "Search or pick a category")} to narrow them down."
                : null;
            _ = LoadIconsAsync(source.PluginId, BrowseResults.ToList());
        }
        catch (Exception ex)
        {
            if (run == _searchRun)
            {
                BrowseStatus = $"Couldn't load {source.DisplayName}: {ex.Message}";
            }
        }
        finally
        {
            if (run == _searchRun)
            {
                IsSearching = false;
            }
        }
    }

    /// <summary>Counts searches (and tab changes), so only the latest one's results are shown.</summary>
    private int _searchRun;

    [RelayCommand]
    private Task InstallPackage(BrowseItemViewModel item) => InstallPackageVersionAsync(item, null);

    /// <summary>The mods in the selected profile ("Installed" on Get mods means in this profile, not just in the library).</summary>
    private HashSet<string> InProfile()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (SelectedProfile is { } profile)
        {
            foreach (var row in Services.Core.Library.ListProfileMods(profile.Id))
            {
                names.Add(row.ModName);
            }
        }

        return names;
    }

    /// <summary>Lets the user pick which version of a mod from the site to install (recommended: the newest that suits this game).</summary>
    [RelayCommand]
    private async Task ChooseBrowseVersion(BrowseItemViewModel item)
    {
        if (_source is not { } source)
        {
            return;
        }

        var contentType = BrowseContent;
        var listed = await Services.Jobs.Run($"Find versions of {item.Name}", (core, _, ct) => core.PackageVersions(_gameId, source.PluginId, item.PackageId, contentType, ct));
        if (!listed.Succeeded || listed.Value is not { } options)
        {
            return;
        }

        var current = Mods.FirstOrDefault(m => string.Equals(m.Name, item.PackageId, StringComparison.OrdinalIgnoreCase))?.Version;
        if (await PickVersionAsync(item.Name, options, current, "Versions for this game's settings, newest first.") is { } version)
        {
            await InstallPackageVersionAsync(item, version);
        }
    }

    /// <summary>Switches a mod in the profile to another version from its mod site.</summary>
    [RelayCommand]
    private async Task ChangeModVersion(ModRowViewModel mod)
    {
        if (SelectedProfile is not { } selected)
        {
            return;
        }

        if (!mod.FromSite)
        {
            Services.Notifications.Show(NotificationLevel.Info, "Added from a file",
                $"{mod.Title} was installed from a file, so ModIt can't list its other versions. Install the version you want with Install from file.");
            return;
        }

        var profile = selected.Name;
        var listed = await Services.Jobs.Run($"Find versions of {mod.Title}", (core, _, ct) => core.ModVersions(_gameId, profile, mod.Name, ct));
        if (!listed.Succeeded || listed.Value is not { } options)
        {
            return;
        }

        if (await PickVersionAsync(mod.Title, options, mod.Version, "Versions for this game's settings, newest first.") is not { } version || version == mod.Version)
        {
            return;
        }

        var outcome = await Services.Jobs.Run($"Change {mod.Title} version", (core, progress, ct) => core.ChangeModVersion(_gameId, profile, mod.Name, version, progress, ct));
        if (outcome.Succeeded && outcome.Value is { } done)
        {
            Services.Notifications.Show(NotificationLevel.Success, $"{mod.Title} changed", done + " Deploy to apply.");
            await RefreshProfileAsync();
        }
    }

    /// <summary>The installed mod's pictures, from its mod site.</summary>
    [RelayCommand]
    private Task ShowModPictures(ModRowViewModel mod) => mod.Info is { } info ? ShowPictures(info) : Task.CompletedTask;

    /// <summary>
    /// Asks which version to use: "Recommended version" first (preselected), then the site's versions; the current one is
    /// marked. Null when cancelled or there are none.
    /// </summary>
    private async Task<string?> PickVersionAsync(string name, VersionOptions options, string? current, string intro)
    {
        if (options.Choices.Count == 0)
        {
            Services.Notifications.Show(NotificationLevel.Warning, "No versions found", $"The mod site lists no version of {name} for this game's settings.");
            return null;
        }

        // Just the site's versions for this game, newest first; the one in the profile is marked (and preselected).
        var shown = options.Choices.Take(30).ToList();
        if (current is not null && !shown.Contains(current) && options.Choices.Contains(current))
        {
            shown.Add(current);
        }

        var labels = shown.Select(v => options.LabelOf(v) + (v == current ? " (current)" : "")).ToList();
        var pick = await Services.Dialogs.ChooseAsync($"Version of {name}",
            (current is null ? "" : $"In the modlist now: {options.LabelOf(current)}.\n") + intro, labels, Math.Max(0, current is null ? 0 : shown.IndexOf(current)));
        return pick is null ? null : shown[pick.Value];
    }

    private readonly Dictionary<string, InstalledPackage> _modInfo = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Fills the Mods tab's cards from the mod sites (title, summary, icon, pictures, newest version), once per mod, then
    /// their icons; with fresh, asks the sites again (Check for updates). Marks the mods a newer version is out for.
    /// </summary>
    private async Task LoadModInfoAsync(string profile, IReadOnlyList<ModRowViewModel> rows, bool fresh = false)
    {
        try
        {
            var missing = fresh || rows.Any(r => !_modInfo.ContainsKey(r.Name));
            var (info, fromSite, unlinked) = await Task.Run(() =>
            {
                var core = Services.Core;
                var found = missing ? core.InstalledPackages(_gameId, profile, CancellationToken.None, fresh) : new Dictionary<string, InstalledPackage>();
                var canChange = rows.Where(r => core.CanChangeVersion(_gameId, profile, r.Name)).Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                return (found, canChange, core.UnlinkedMods(_gameId, profile).Count);
            });
            UnlinkedCount = unlinked;
            foreach (var (name, package) in info)
            {
                _modInfo[name] = package;
            }

            var icons = new List<(ModRowViewModel Row, BrowseItemViewModel Item, string Source)>();
            var hidden = Services.Core.HiddenModUpdates(_gameId, profile);
            foreach (var row in rows)
            {
                row.FromSite = fromSite.Contains(row.Name);
                if (_modInfo.TryGetValue(row.Name, out var p))
                {
                    var item = new BrowseItemViewModel(p.Package, true) { SourcePluginId = p.Source, DetailsFetched = true, HasFiles = ListsFiles(p.Source) };
                    row.Info = item;
                    ShowUpdate(row, hidden);
                    if (item.IconUrl is not null)
                    {
                        icons.Add((row, item, p.Source));
                    }
                }
            }

            if (!IsLoadOrderSort)
            {
                ApplyModFilter(); // titles from the sites change the order of a sorted list
            }

            using var gate = new SemaphoreSlim(6);
            await Task.WhenAll(icons.Select(async x =>
            {
                await gate.WaitAsync();
                try
                {
                    x.Item.IconPath = await Task.Run(() => Services.Core.Sources.Image(x.Source, x.Item.IconUrl!, CancellationToken.None));
                    x.Row.IconLoaded();
                }
                catch (Exception ex) when (ex is IOException or ModItException)
                {
                    // the initial shows instead
                }
                finally
                {
                    gate.Release();
                }
            }));
        }
        catch (Exception ex) when (ex is ModItException or IOException)
        {
            // Details are a nicety: the list works without them.
        }
    }

    private async Task InstallPackageVersionAsync(BrowseItemViewModel item, string? version)
    {
        if (_source is { } source && await InstallFromSiteAsync(item.Name, source, item.PackageId, version, BrowseContent))
        {
            item.Installed = true;
        }
    }

    /// <summary>Installs a package (or one of its files) into the selected modlist, with what it needs; true when it's in.</summary>
    private async Task<bool> InstallFromSiteAsync(string name, ModIt.Core.ModSourceInfo source, string packageId, string? version, string? contentType)
    {
        if (SelectedProfile is null)
        {
            var created = await Services.Jobs.Run("Create profile", (core, progress, ct) => core.CreateProfile(_gameId, "Default", progress: progress, cancellationToken: ct));
            if (!created.Succeeded)
            {
                return false;
            }

            await LoadAsync();
        }

        var profile = SelectedProfile!.Name;
        var outcome = await Services.Jobs.Run($"Install {name}", (core, progress, ct) =>
            core.InstallWithRequirements(_gameId, source.PluginId, packageId, version, profile, progress, ct, contentType), source: source.DisplayName);
        if (outcome.Succeeded && outcome.Value is { Installed: { } result, Requirements: { } required })
        {
            var deps = result.Steps.Count(s => s.Dependency) + required.Installed.Count;
            var downloaded = result.Steps.Count(s => !s.AlreadyInstalled) + required.Installed.Count;
            Services.Sounds.Play(UiSound.ModDownloaded); // one mod the user chose (a modlist import plays its own, once)
            Services.Notifications.Show(NotificationLevel.Success, $"Installed {name}",
                $"{downloaded} download(s){(deps > 0 ? $", including {deps} required mod(s)" : "")}. Added to \"{profile}\" — deploy to apply.");
            await RefreshProfileAsync();
            ShowRequirements(name, source, required);
            return true;
        }

        return false;
    }

    /// <summary>Hides a problem on the Overview for good, in this modlist (its Settings bring it back).</summary>
    [RelayCommand]
    private async Task DismissProblem(DiagnosticItemViewModel item)
    {
        if (item.Problem is not { } problem || SelectedProfile is not { } selected)
        {
            return;
        }

        var outcome = await Services.Jobs.Run("Dismiss problem", (core, _, _) =>
        {
            core.DismissProblem(_gameId, selected.Name, problem);
            return true;
        });
        if (outcome.Succeeded)
        {
            Diagnostics.Remove(item);
            OnPropertyChanged(nameof(HasDiagnostics));
            ShowDismissals();
        }
    }

    /// <summary>Carries out a fix suggested for a problem on the Overview, then checks the profile again.</summary>
    [RelayCommand]
    private async Task ApplyFix(DiagnosticActionViewModel fix)
    {
        if (SelectedProfile is not { } selected)
        {
            return;
        }

        if (fix.Action.Kind == "settings")
        {
            ChangeSettings(); // e.g. to choose another mod loader version
            return;
        }

        if (fix.Action.Kind == "tools")
        {
            OpenTools();
            return;
        }

        if (fix.Action.Kind == "open-page")
        {
            OpenPage(fix.Action.Url);
            return;
        }

        if (fix.Action is { Kind: "get", ModId: { } wanted, Range: { } site })
        {
            var page = Diagnostics.Where(d => d.Actions.Contains(fix)).SelectMany(d => d.Actions).FirstOrDefault(a => a.Action.Kind == "open-page")?.Action.Url;
            await GetFromSiteAsync(wanted, site, wanted, page);
            return;
        }

        var profile = selected.Name;
        string? version = null;
        if (fix.Action.Kind == "change-version")
        {
            var mod = fix.Action.Mods[0];
            var listed = await Services.Jobs.Run($"Find versions of {mod}", (core, _, ct) => core.VersionChoices(_gameId, profile, fix.Action, ct));
            if (!listed.Succeeded || listed.Value is not { } options)
            {
                return;
            }

            var choices = options.Choices;

            if (choices.Count == 0)
            {
                Services.Notifications.Show(NotificationLevel.Warning, "No other versions",
                    $"The mod site has no version of {mod} for this instance's settings. Removing a mod may fix it instead.");
                return;
            }

            var current = Mods.FirstOrDefault(m => string.Equals(m.Name, mod, StringComparison.OrdinalIgnoreCase))?.Version;
            var range = fix.Action.Range;

            // The site's versions, newest first. A version is marked only when ModIt confirmed from its own file that it
            // meets what's needed; no guesses from version names.
            var confirmed = range is not null && options.Exact ? options.Recommended : null;
            var shown = choices.Take(30).ToList();
            if (confirmed is not null && !shown.Contains(confirmed))
            {
                shown.Add(confirmed);
            }

            var labels = shown.Select(v => options.LabelOf(v) + (v == confirmed ? " — meets what's needed" : "") + (v == current ? " (current)" : "")).ToList();
            var preselect = confirmed is not null ? shown.IndexOf(confirmed) : current is not null && shown.Contains(current) ? shown.IndexOf(current) : 0;
            var advice = confirmed is not null
                ? "The marked version's own file meets what's needed."
                : range is not null && options.Exact is false && options.Recommended is null
                    ? "ModIt couldn't confirm that any of these meets what's needed. Another fix on the Overview may work better, such as changing the other mod's version or removing one of them."
                    : "";
            // Plain words for what's needed: "not (,4.3.3)" is about the mod in ModId; "works with veil 4.3.2" is a pair.
            var needed = range switch
            {
                null => null,
                _ when range.StartsWith("works with ", StringComparison.Ordinal) => $"a version that can run with {range[11..]}",
                _ when range.StartsWith("not ", StringComparison.Ordinal) => $"a version whose {fix.Action.ModId ?? mod} is outside {range[4..]}",
                _ when fix.Action.ModId is { } id && !string.Equals(id, mod, StringComparison.OrdinalIgnoreCase) => $"a version whose {id} is {range}",
                _ => range,
            };
            var pick = await Services.Dialogs.ChooseAsync($"Change version of {mod}",
                (needed is not null ? $"Needed: {needed}.\n" : "") + (current is null ? "" : $"In the modlist now: {current}.\n") + advice,
                labels, preselect);
            if (pick is null)
            {
                return;
            }

            version = shown[pick.Value];
            if (version == current)
            {
                return;
            }
        }

        var outcome = await Services.Jobs.Run(fix.Label, (core, progress, ct) => core.ApplyDiagnosticAction(_gameId, profile, fix.Action, version, progress, ct));
        if (outcome.Succeeded && outcome.Value is { } done)
        {
            Services.Notifications.Show(NotificationLevel.Success, fix.Label, done + " Deploy to apply.");
            await RefreshProfileAsync();
        }
    }

    /// <summary>Asks the mod sites again for every mod's newest version (friends' uploads included) and marks the ones out of date.</summary>
    [RelayCommand]
    private async Task CheckForUpdates()
    {
        if (SelectedProfile is not { } selected)
        {
            return;
        }

        CollapseRows();
        await LoadModInfoAsync(selected.Name, Mods.ToList(), fresh: true);
        var dismissed = Mods.Count(m => m.UpdateHidden);
        if (Mods.Any(m => m.HasUpdate))
        {
            await OfferModUpdatesAsync(askedByUser: true);
        }
        else if (dismissed > 0)
        {
            Services.Notifications.Show(NotificationLevel.Info, "No other updates", $"Updates you dismissed: {dismissed}. This modlist's Settings can show them again.");
        }
        else
        {
            Services.Notifications.Show(NotificationLevel.Success, "Everything is up to date", "Every mod from a mod site is at its newest version.");
        }
    }

    /// <summary>
    /// Asks whether to update the modlist's mods a newer version is out for: when the modlist opens (once per version
    /// per session) and on Check for updates. Mods ModIt can only browse for are named with where to get them.
    /// </summary>
    private async Task OfferModUpdatesAsync(bool askedByUser)
    {
        if (SelectedProfile is not { } selected)
        {
            return;
        }

        var profile = selected.Name;
        var updates = Mods.Where(m => m.HasUpdate).ToList(); // without the dismissed ones
        var fresh = updates.Where(m => UpdatePrompts.FirstTime($"mod|{_gameId}|{profile}|{m.Name}|{m.UpdateVersion}")).ToList();
        if (updates.Count == 0 || (!askedByUser && fresh.Count == 0))
        {
            return;
        }

        var installable = updates.Where(m => m.CanUpdate).ToList();
        var lines = updates.Take(10).Select(m => $"• {m.Title}: {m.Version} → {m.UpdateVersion}{(m.CanUpdate ? "" : " (get it from its site)")}");
        var message = $"Newer versions are out for {updates.Count} mod(s) in \"{profile}\":\n\n{string.Join("\n", lines)}"
                      + (updates.Count > 10 ? $"\n…and {updates.Count - 10} more" : "")
                      + (installable.Count > 0 ? "\n\nUpdate them now? Deploy afterwards to apply them to the game." : "");
        if (installable.Count == 0)
        {
            if (await Services.Dialogs.ChooseAsync("Updates available", message, ["Close", UpdatePrompts.DontNotify, SkipText(updates)]) is (1 or 2) and var answer)
            {
                await DismissUpdatesAsync(profile, updates, onlyThisVersion: answer == 2);
            }

            return;
        }

        var choice = await Services.Dialogs.ChooseAsync("Updates available", message,
            [installable.Count == 1 ? $"Update {installable[0].Title}" : $"Update all {installable.Count}", "Not now", UpdatePrompts.DontNotify, SkipText(updates)]);
        if (choice is 2 or 3)
        {
            await DismissUpdatesAsync(profile, updates, onlyThisVersion: choice == 3);
        }

        if (choice != 0)
        {
            return;
        }

        var done = 0;
        foreach (var mod in installable)
        {
            if (await UpdateOneAsync(profile, mod))
            {
                done++;
            }
        }

        if (done > 0)
        {
            Services.Notifications.Show(NotificationLevel.Success, done == 1 ? "1 mod updated" : $"{done} mods updated", "Deploy to apply.");
            await RefreshProfileAsync();
        }
    }

    private static string SkipText(IReadOnlyList<ModRowViewModel> updates) => updates.Count == 1 ? "Skip this version" : "Skip these versions";

    /// <summary>
    /// Hides these mods' updates in this modlist, on their rows too: only the versions out now, or all of them. Settings lists them.
    /// </summary>
    private async Task DismissUpdatesAsync(string profile, IReadOnlyList<ModRowViewModel> mods, bool onlyThisVersion)
    {
        var hide = mods.Where(m => m.HasUpdate).Select(m => (m.Name, m.Title, Version: m.UpdateVersion!)).ToList();
        await Services.Jobs.Run(hide.Count == 1 ? $"Dismiss the update of {hide[0].Title}" : "Dismiss updates", (core, _, _) =>
        {
            foreach (var (name, title, version) in hide)
            {
                if (onlyThisVersion)
                {
                    core.SkipModUpdate(_gameId, profile, name, title, version);
                }
                else
                {
                    core.DismissModUpdates(_gameId, profile, name, title);
                }
            }

            return true;
        });
        var hidden = Services.Core.HiddenModUpdates(_gameId, profile);
        foreach (var row in Mods)
        {
            ShowUpdate(row, hidden);
        }

        ShowDismissals();
    }

    /// <summary>Says on a mod's row that a newer version is out, unless the user dismissed it.</summary>
    private void ShowUpdate(ModRowViewModel row, Func<string, string, bool> hidden)
    {
        var newer = _modInfo.TryGetValue(row.Name, out var p) ? ModIt.Core.LooseVersion.Newer(row.Version, p.Package.LatestVersion) : null;
        row.UpdateHidden = newer is not null && hidden(row.Name, newer);
        row.UpdateVersion = row.UpdateHidden ? null : newer;
    }

    /// <summary>A mod's row: the newer version isn't wanted here (e.g. it's for another game version, or another mod needs this one).</summary>
    [RelayCommand]
    private async Task DismissUpdate(ModRowViewModel mod)
    {
        if (SelectedProfile is not { } selected || mod.UpdateVersion is not { } version)
        {
            return;
        }

        var choice = await Services.Dialogs.ChooseAsync($"Dismiss the update of {mod.Title}?",
            $"Version {version} is out and you have {mod.Version}. If it doesn't suit your game version or your other mods, ModIt can stop offering it in this modlist. Settings can show it again.",
            [$"Skip version {version}, and tell me about later ones", "Don't tell me about any update of this mod"]);
        if (choice is { } picked)
        {
            await DismissUpdatesAsync(selected.Name, [mod], onlyThisVersion: picked == 0);
        }
    }

    /// <summary>The cards' site details, then (when a newer version of a mod is out that wasn't offered yet) the update question.</summary>
    private async Task LoadInfoThenOfferUpdatesAsync(string profile)
    {
        await LoadModInfoAsync(profile, Mods.ToList());
        await CheckLaunchProgramAsync(profile);
        await RefreshAdviceAsync(profile);
        if (SelectedProfile?.Name == profile && Mods.Any(m => m.HasUpdate))
        {
            await OfferModUpdatesAsync(askedByUser: false);
        }
    }

    /// <summary>What the game's plugin worked out for the modlist when it was last loaded.</summary>
    private GeneratedFiles? _generated;

    /// <summary>
    /// Once the mods' pages were read (they say what each mod needs): the warning that mods need a program the game must be
    /// started through (e.g. a script extender) and the modlist doesn't have it.
    /// </summary>
    private async Task CheckLaunchProgramAsync(string profile)
    {
        var generated = _generated;
        var (problem, fixes) = await Task.Run(() => LaunchProblem(profile, generated));
        if (SelectedProfile?.Name != profile || !ReferenceEquals(generated, _generated))
        {
            return; // another modlist, or a newer load that checks by itself
        }

        var shown = Diagnostics.FirstOrDefault(d => d.Problem?.Code == ModItApp.LaunchProgramMissing);
        if (problem?.Message == shown?.Message && problem?.Details == shown?.Details)
        {
            return;
        }

        if (shown is not null)
        {
            Diagnostics.Remove(shown);
        }

        if (problem is not null)
        {
            Diagnostics.Insert(0, new DiagnosticItemViewModel(NotificationLevel.Warning, problem.Message, problem.Details,
                fixes.Select((a, i) => new DiagnosticActionViewModel(a, i == 0)).ToList()) { Problem = problem });
        }

        OnPropertyChanged(nameof(HasDiagnostics));
    }

    /// <summary>The launch program warning for a modlist (unless dismissed), and the fixes ModIt can do for it.</summary>
    private (GameDiagnostic? Problem, IReadOnlyList<GameDiagnosticAction> Fixes) LaunchProblem(string profile, GeneratedFiles? generated) =>
        Services.Core.LaunchProgramProblem(_gameId, profile, generated) is { } p && !Services.Core.IsDismissed(_gameId, profile, p)
            ? (p, p.Actions.Where(a => Services.Core.CanApply(_gameId, profile, a)).ToList())
            : (null, []);

    /// <summary>Before playing: mods that won't work without a program the modlist lacks. False: don't start.</summary>
    private async Task<bool> OfferLaunchProgramAsync()
    {
        if (SelectedProfile is not { } selected)
        {
            return true;
        }

        var generated = _generated;
        var (problem, fixes) = await Task.Run(() => LaunchProblem(selected.Name, generated));
        if (problem is null)
        {
            return true;
        }

        var fix = fixes.FirstOrDefault();
        var choice = await Services.Dialogs.ChooseAsync("Some mods won't work", problem.Message + (problem.Details is { } d ? "\n" + d : ""),
            fix is null ? ["Play anyway"] : [$"{fix.Label}, deploy, then play", "Play anyway"]);
        if (choice is null)
        {
            return false;
        }

        if (fix is null || choice != 0)
        {
            return true;
        }

        var outcome = await Services.Jobs.Run(fix.Label, (core, progress, ct) => core.ApplyDiagnosticAction(_gameId, selected.Name, fix, null, progress, ct));
        if (!outcome.Succeeded)
        {
            return false; // its error is already shown
        }

        await RefreshProfileAsync();
        await DeployCommand.ExecuteAsync(null);
        return _deployed; // if not, its error is already shown
    }

    /// <summary>Installs the newer version of a mod its site has, in place of the one in the modlist.</summary>
    [RelayCommand]
    private async Task UpdateMod(ModRowViewModel mod)
    {
        if (SelectedProfile is not { } selected || mod.UpdateVersion is not { } target)
        {
            return;
        }

        if (!mod.FromSite)
        {
            Services.Notifications.Show(NotificationLevel.Info, $"{target} is out",
                $"ModIt can't install {mod.Title} from its site. Download version {target} there and use Install from file.");
            return;
        }

        if (await UpdateOneAsync(selected.Name, mod))
        {
            Services.Notifications.Show(NotificationLevel.Success, $"{mod.Title} updated", $"Now at version {target}. Deploy to apply.");
            await RefreshProfileAsync();
        }
    }

    /// <summary>One mod to its site's newer version (the version the site lists for this game that matches it, else its newest).</summary>
    private async Task<bool> UpdateOneAsync(string profile, ModRowViewModel mod)
    {
        var target = mod.UpdateVersion!;
        var outcome = await Services.Jobs.Run($"Update {mod.Title}", (core, progress, ct) =>
        {
            var choices = core.ModVersions(_gameId, profile, mod.Name, ct).Choices;
            var version = choices.FirstOrDefault(c => ModIt.Core.LooseVersion.Same(c, target)) ?? choices.FirstOrDefault()
                          ?? throw new ModItException($"The mod site lists no version of {mod.Title} for this game's settings.");
            return core.ChangeModVersion(_gameId, profile, mod.Name, version, progress, ct);
        });
        return outcome.Succeeded;
    }

    /// <summary>Get Mods: updates a mod already in the modlist to the version listed.</summary>
    [RelayCommand]
    private Task UpdateBrowse(BrowseItemViewModel item)
    {
        if (Mods.FirstOrDefault(m => string.Equals(m.Name, item.PackageId, StringComparison.OrdinalIgnoreCase)) is not { } row)
        {
            return Task.CompletedTask;
        }

        row.UpdateVersion ??= item.Version;
        return UpdateMod(row);
    }

    /// <summary>Mods in the modlist that aren't tied to a mod site page (added from a file or imported), which Link Imports can look up.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLinkImports), nameof(LinkImportsTip))]
    public partial int UnlinkedCount { get; set; }

    public bool CanLinkImports => UnlinkedCount > 0;

    public string LinkImportsTip =>
        $"Find the {UnlinkedCount:N0} mod(s) added from a file or imported on this game's mod site, to show their page's pictures, versions and what they need. Their files aren't changed.";

    /// <summary>Links mods added from a file or imported from another manager to their pages on the game's mod sites.</summary>
    [RelayCommand]
    private async Task LinkImports()
    {
        if (SelectedProfile is not { } selected)
        {
            return;
        }

        var profile = selected.Name;
        var outcome = await Services.Jobs.Run("Link imported mods", (core, progress, ct) => core.LinkImports(_gameId, profile, progress, ct));
        if (!outcome.Succeeded || outcome.Value is not { } report)
        {
            return;
        }

        if (report.NotLinked.Count == 0)
        {
            Services.Notifications.Show(NotificationLevel.Success, "Mods linked", $"Linked {report.Linked.Count:N0} mod(s) to their mod site pages.");
        }
        else
        {
            var lines = report.NotLinked.Take(15).Select(n => $"• {n.Mod}: {n.Problem}").ToList();
            var message = $"Linked {report.Linked.Count:N0} mod(s) to their mod site pages. {report.NotLinked.Count:N0} weren't linked:\n\n{string.Join("\n", lines)}"
                          + (report.NotLinked.Count > lines.Count ? $"\n…and {report.NotLinked.Count - lines.Count} more (copy the list to see them all)" : "")
                          + "\n\nRenaming a mod to its name on the site, then linking again, can help.";
            var choice = await Services.Dialogs.ChooseAsync(report.Linked.Count > 0 ? "Some mods linked" : "No mods linked", message, ["Copy the list"]);
            if (choice is 0)
            {
                await Services.Dialogs.CopyTextAsync(string.Join("\n", report.NotLinked.Select(n => $"{n.Mod}: {n.Problem}")));
            }
        }

        await RefreshProfileAsync();
    }

    /// <summary>What a mod in the modlist is known to need, from its mod site page.</summary>
    [RelayCommand]
    private async Task ShowModDependencies(ModRowViewModel mod)
    {
        if (SelectedProfile is not { } selected)
        {
            return;
        }

        var profile = selected.Name;
        var found = await Services.Jobs.Run($"Find what {mod.Title} needs", (core, _, ct) => core.ModDependencies(_gameId, profile, mod.Name, ct));
        if (found.Succeeded && found.Value is { } deps)
        {
            await ShowDependenciesAsync(mod.Title, deps, profile);
        }
    }

    /// <summary>What a mod on the Get Mods page is known to need, from its page (marking the ones in the selected modlist).</summary>
    [RelayCommand]
    private async Task ShowBrowseDependencies(BrowseItemViewModel item)
    {
        if ((item.SourcePluginId ?? _source?.PluginId) is not { } source)
        {
            return;
        }

        var profile = SelectedProfile?.Name;
        var found = await Services.Jobs.Run($"Find what {item.Name} needs", (core, _, ct) => core.PackageDependencies(_gameId, profile, source, item.PackageId, null, ct));
        if (found.Succeeded && found.Value is { } deps)
        {
            await ShowDependenciesAsync(item.Name, deps, profile);
        }
    }

    /// <summary>Lists what a mod needs (and which of those the modlist has), offering to install the missing ones ModIt can download.</summary>
    private async Task ShowDependenciesAsync(string name, KnownDependencies deps, string? profile)
    {
        var title = $"What {name} needs";
        if (!deps.Known)
        {
            await Services.Dialogs.ShowInfoAsync(title, deps.Detail ?? "ModIt doesn't know what this mod needs. See the mod's page.", "Close");
            return;
        }

        if (deps.Items.Count == 0)
        {
            await Services.Dialogs.ShowInfoAsync(title, "Its mod site lists nothing it needs.", "Close");
            return;
        }

        string Line(KnownDependency d) =>
            $"• {d.Name}{(d.Version is { Length: > 0 } v ? $" {v}" : "")}"
            + (profile is null ? "" : d.InProfile ? " — in this modlist" : " — not in this modlist")
            + (d.Notes is { Length: > 0 } n ? $"\n   {n}" : "")
            + (d.PackageId is null && d.Url is { } url ? $"\n   {url}" : "");
        var message = string.Join("\n", deps.Items.Take(20).Select(Line))
                      + (deps.Items.Count > 20 ? $"\n…and {deps.Items.Count - 20} more" : "")
                      + "\n\nAuthors' notes may say a requirement is optional.";
        var missing = profile is null || !deps.CanInstall || deps.Source is null
            ? []
            : deps.Items.Where(d => !d.InProfile && d.PackageId is not null)
                .Select(d => new MissingDependency(d.PackageId!, d.Source ?? deps.Source, [name], false)).ToList();
        if (missing.Count == 0)
        {
            await Services.Dialogs.ShowInfoAsync(title, message, "Close");
            return;
        }

        var choice = await Services.Dialogs.ChooseAsync(title, message, [$"Install {missing.Count} missing"]);
        if (choice is not 0 || profile is null)
        {
            return;
        }

        var added = await Services.Jobs.Run($"Install what {name} needs", (core, progress, ct) => core.AddMissingDependencies(_gameId, profile, missing, progress, ct));
        if (added.Succeeded)
        {
            Services.Notifications.Show(NotificationLevel.Success, "Installed", $"{missing.Count} mod(s) {name} needs were added to \"{profile}\" — deploy to apply.");
            await RefreshProfileAsync();
        }
    }

    /// <summary>The game has mod sources, so mods installed from them can be checked for what they require.</summary>
    public bool CanCheckDependencies => _allSources.Any(s => !s.BrowseOnly);

    /// <summary>The game has mod sites (even browse-only ones), so its mods can be checked for updates.</summary>
    public bool HasModSites => _allSources.Count > 0;

    /// <summary>
    /// Asks each mod's source what it requires and has the game's plugin read the mods' own files; lists what the profile lacks,
    /// incompatible mods, and mods made for another version or mod loader, and offers to add what's missing.
    /// </summary>
    [RelayCommand]
    private async Task CheckDependencies()
    {
        if (SelectedProfile is not { } selected)
        {
            return;
        }

        var profile = selected.Name;
        var outcome = await Services.Jobs.Run("Check dependencies", (core, progress, ct) => core.CheckDependencies(_gameId, profile, progress, ct));
        if (!outcome.Succeeded || outcome.Value is not { } report)
        {
            return;
        }

        var caveats = new List<string>();
        if (report.Unchecked.Count > 0)
        {
            caveats.Add($"{report.Unchecked.Count:N0} mod(s) added from a file couldn't be checked.");
        }

        if (report.Failed.Count > 0)
        {
            caveats.Add($"{report.Failed.Count:N0} couldn't be looked up ({string.Join(", ", report.Failed.Take(3).Select(f => f.Mod))}{(report.Failed.Count > 3 ? ", …" : "")}); try again later.");
        }

        var issues = report.Problems.Where(p => p.Severity is "error" or "warning").ToList();
        if (report.AllGood)
        {
            Services.Notifications.Show(report.Failed.Count > 0 ? NotificationLevel.Warning : NotificationLevel.Success, "No problems found",
                string.Join(" ", new[] { $"Checked {report.Checked:N0} mod(s): each has the mods it requires, and none conflict or are made for another version or mod loader." }.Concat(caveats)));
            return;
        }

        // The whole list, for the dialog and to copy.
        static string Needed(IReadOnlyList<string> by) => string.Join(", ", by.Take(3)) + (by.Count > 3 ? $" and {by.Count - 3} more" : "");
        static string MissingLine(MissingDependency m) =>
            $"• {m.PackageId}{(m.Disabled ? " (turned off)" : "")} — {(m.NeededBy.Count > 0 ? "needed by " + Needed(m.NeededBy) : m.Detail)}";
        var all = new List<string>();
        if (report.Missing.Count > 0)
        {
            all.Add($"Required mods missing from \"{profile}\" (ModIt can add these):");
            all.AddRange(report.Missing.Select(MissingLine));
        }

        foreach (var (heading, severity) in new[] { ("Problems:", "error"), ("Warnings:", "warning") })
        {
            var group = issues.Where(p => p.Severity == severity).ToList();
            if (group.Count > 0)
            {
                all.Add(all.Count > 0 ? "\n" + heading : heading);
                all.AddRange(group.Select(p => "• " + p.Message));
            }
        }

        var shown = all.Take(18).ToList();
        var message = $"Checked {report.Checked:N0} mod(s).\n\n{string.Join("\n", shown)}"
                      + (all.Count > shown.Count ? $"\n…and {all.Count - shown.Count} more (copy the list to see them all)" : "")
                      + (caveats.Count > 0 ? "\n\n" + string.Join(" ", caveats) : "")
                      + (report.Missing.Count > 0 ? "\n\nAdd them turns on the ones that are off and downloads the rest (with anything they need in turn)." : "");
        var title = report.Missing.Count > 0 && issues.Count > 0 ? $"{report.Missing.Count} missing mod(s), {issues.Count} other problem(s)"
            : report.Missing.Count > 0 ? $"{report.Missing.Count} required mod(s) missing"
            : $"{issues.Count} problem(s) found";
        var options = report.Missing.Count > 0 ? new[] { $"Add {report.Missing.Count} missing mod(s)", "Copy the list" } : new[] { "Copy the list" };
        var choice = await Services.Dialogs.ChooseAsync(title, message, options);
        if (choice is null)
        {
            return;
        }

        if (options[choice.Value] == "Copy the list")
        {
            var withDetails = all.Concat(issues.Where(p => p.Details is { Length: > 0 }).Select(p => $"\n{p.Message}\n  {p.Details}"));
            await Services.Dialogs.CopyTextAsync($"{DisplayName} — {profile}\n" + string.Join("\n", withDetails));
            Services.Notifications.Show(NotificationLevel.Success, "Copied", "The list of problems is on the clipboard.");
            return;
        }

        var added = await Services.Jobs.Run("Add missing dependencies", (core, progress, ct) => core.AddMissingDependencies(_gameId, profile, report.Missing, progress, ct));
        if (added.Succeeded && added.Value is { } result)
        {
            var downloaded = result.Steps.Count(s => !s.AlreadyInstalled);
            Services.Notifications.Show(NotificationLevel.Success, "Missing dependencies added",
                $"{report.Missing.Count} added to \"{profile}\"{(downloaded > 0 ? $" ({downloaded} download(s))" : "")} — deploy to apply.");
            await RefreshProfileAsync();
        }
    }

    public ObservableCollection<ProfileRow> Profiles { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProfile), nameof(SelectedProfileIsDeployed), nameof(HeroTitle), nameof(CanDeleteModlist), nameof(CanDuplicateModlist), nameof(HasModsFolder))]
    [NotifyCanExecuteChangedFor(nameof(DeployCommand), nameof(InstallFromFileCommand))]
    public partial ProfileRow? SelectedProfile { get; set; }

    public bool HasProfile => SelectedProfile is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedProfileIsDeployed), nameof(HasDeployment))]
    public partial string? DeployedProfileName { get; set; }

    public bool HasDeployment => DeployedProfileName is not null;

    public bool SelectedProfileIsDeployed => SelectedProfile is not null && SelectedProfile.Name == DeployedProfileName;

    public ObservableCollection<ModRowViewModel> Mods { get; } = [];

    public ObservableCollection<AvailableMod> AvailableMods { get; } = [];

    public ObservableCollection<PlanOpRow> PendingOps { get; } = [];

    public ObservableCollection<ConflictRow> Conflicts { get; } = [];

    [ObservableProperty]
    public partial int EnabledCount { get; set; }

    [ObservableProperty]
    public partial int DeployedFileCount { get; set; }

    [ObservableProperty]
    public partial int OriginalsBackedUp { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingChanges), nameof(StatusText), nameof(PendingChip))]
    public partial int PendingCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial int UnchangedCount { get; set; }

    public bool HasPendingChanges => PendingCount > 0;

    public string PendingChip => PendingCount == 1 ? "1 change to deploy" : $"{PendingCount:N0} changes to deploy";

    /// <summary>The first changes by name, e.g. "Copy: game/Data/a.esp, and 3 more (see Files &amp; conflicts)".</summary>
    private string PendingSummary => string.Join(", ", PendingOps.Take(2).Select(o => $"{o.Label}: {o.Path}")) +
        (PendingCount > 2 ? $", and {PendingCount - 2:N0} more (see Files & conflicts)" : "");

    public string StatusText => SelectedProfile is null
        ? "Create a modlist to start managing mods."
        : HasPendingChanges
            ? $"{(PendingCount == 1 ? "1 change" : $"{PendingCount:N0} changes")} not deployed yet — the game folder doesn't match \"{SelectedProfile.Name}\". {PendingSummary}."
            : SelectedProfileIsDeployed ? $"Up to date. {UnchangedCount:N0} file(s) deployed." : "Nothing to deploy.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeployCommand), nameof(PurgeCommand), nameof(VerifyCommand))]
    public partial bool IsBusy { get; set; }

    /// <summary>The deploy whose progress the page shows while it runs.</summary>
    [ObservableProperty]
    public partial JobItem? Deploying { get; set; }

    /// <summary>A deploy started before this page was opened (e.g. after going to another page and back) shows here too.</summary>
    private void FollowRunningDeploy()
    {
        if (Deploying is { IsRunning: true } || Services.Jobs.Deploying(_gameId) is not { } job)
        {
            return;
        }

        Deploying = job;
        IsBusy = true;
        job.PropertyChanged += Finished;

        async void Finished(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(JobItem.State))
            {
                return;
            }

            job.PropertyChanged -= Finished;
            IsBusy = false;
            await LoadAsync();
        }
    }

    private bool _suppressProfileReload;

    /// <summary>
    /// Rows start collapsed on every visit, on refresh and in another modlist. (Results on the Get tabs are new rows
    /// after every search or refresh, so those only need it when the page is loaded again.)
    /// </summary>
    private void CollapseRows()
    {
        foreach (var row in Mods.Concat<ExpandableRow>(BrowseResults))
        {
            row.IsExpanded = false;
        }
    }

    partial void OnSelectedProfileChanged(ProfileRow? value)
    {
        CollapseRows();
        if (!_suppressProfileReload)
        {
            _ = RefreshProfileAsync();
        }
    }

    public override async Task LoadAsync()
    {
        CollapseRows();
        FollowRunningDeploy();
        var data = await Task.Run(() =>
        {
            var core = Services.Core;
            var game = core.ResolveGame(_gameId);
            var inst = core.ResolveInstallation(_gameId);
            var profiles = core.Library.ListProfiles(inst.Id);
            var deployment = core.Library.FindDeployment(inst.Id);
            var deployedName = deployment?.ProfileId is long pid ? core.Library.GetProfile(pid).Name : null;
            return (game, inst, profiles, deployedName);
        });

        DisplayName = data.game.DisplayName;
        OnPropertyChanged(nameof(Title));
        InstallPath = data.inst.RootPath;
        Kind = data.game.PluginId switch
        {
            GamesViewModel.FolderGamePluginId => "Custom folder (built-in) · files are copied 1:1",
            var pluginId when !Services.Core.Integrations.IsAvailable(pluginId) =>
                $"{Services.Plugins?.Get(pluginId)?.Name ?? pluginId} · plugin unavailable, using saved install rules",
            var pluginId => Services.Plugins?.Get(pluginId)?.Name ?? pluginId,
        };
        DeployedProfileName = data.deployedName;
        LaunchUri = Services.Core.LaunchUriFor(_gameId);
        Launchable = Services.Core.CanLaunch(_gameId);
        IsManaged = GameDefinition.FromJson(data.game.DefinitionJson).Managed;
        RefreshSettings();
        _ = WatchRunningAsync();
        OnPropertyChanged(nameof(BackText));
        OnPropertyChanged(nameof(RemoveText));
        OnPropertyChanged(nameof(HasTools));

        // Sections contributed by available mod sources.
        _allSources = Services.Core.GameKey(_gameId) is { } key
            ? Services.Core.Sources.SourcesFor(key).OrderBy(s => s.GameKey == "*").ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        RefreshBrowseSources();
        OnPropertyChanged(nameof(CanCheckDependencies));
        OnPropertyChanged(nameof(HasModSites));

        // Editable files (e.g. the server list and options), shown on the Overview; loaded once per visit.
        if (Documents.Count == 0)
        {
            foreach (var doc in Services.Core.Documents(_gameId))
            {
                var editor = new DocumentEditorViewModel(Services, _gameId, doc);
                Documents.Add(editor);
                _ = editor.LoadAsync();
            }

            OnPropertyChanged(nameof(HasDocuments));
        }

        // The layout comes from the game plugin; artwork from the store client's own cache.
        var type = GameType();
        BuildSections(type, _allSources);
        TypeName = type?.DisplayName ?? (data.game.PluginId == GamesViewModel.FolderGamePluginId ? "Custom folder" : "Game");
        HeroArtwork = data.inst.Store == "steam" && data.inst.StoreRef is { } appId
            ? await Task.Run(() => Services.Core.Stores.FindArtwork(appId, "hero") ?? Services.Core.Stores.FindArtwork(appId, "header"))
            : type?.ManagedFolder is not null ? type.InstanceArtwork : null;

        var keep = SelectedProfile?.Name ?? _openProfile ?? data.deployedName;
        _suppressProfileReload = true;
        Profiles.Clear();
        foreach (var p in data.profiles)
        {
            Profiles.Add(p);
        }

        SelectedProfile = Profiles.FirstOrDefault(p => p.Name == keep) ?? Profiles.FirstOrDefault();
        _suppressProfileReload = false;
        await RefreshProfileAsync();
        _ = OfferModlistUpdatesAsync();
    }

    /// <summary>Reloads the selected profile's mods, the installed-but-unused mods, and the pending deployment plan.</summary>
    public async Task RefreshProfileAsync()
    {
        var profile = SelectedProfile;
        _loadRun++;
        var pluginMoves = _pluginMoves;
        UpdateModlistFolder();
        var data = await Task.Run(() =>
        {
            var core = Services.Core;
            var game = core.ResolveGame(_gameId);
            var inst = core.ResolveInstallation(_gameId);
            var rows = profile is null ? [] : core.Library.ListProfileMods(profile.Id);
            var inProfile = rows.Select(r => r.ModId).ToHashSet();
            var available = core.Library.ListMods(game.Id)
                .Where(m => !inProfile.Contains(m.Id) && m.Name != ModIt.Core.ModItApp.GeneratedModName)
                .Select(m => new AvailableMod(m.Name, string.Join(", ", core.Library.ListModVersions(m.Id).Select(v => v.Version))))
                .ToList();
            DeploymentPreview? preview = profile is null ? null : core.PreviewDeploy(_gameId, profile.Name);
            var launch = profile is null ? null : core.LaunchProgramProblem(_gameId, profile.Name, preview?.Generated);
            IReadOnlyList<GameDiagnostic> problems = [.. launch is null ? Array.Empty<GameDiagnostic>() : [launch], .. profile is null ? [] : core.ModlistAdvice(_gameId, profile.Name), .. preview?.Generated?.Diagnostics ?? []];
            // Which suggested fixes ModIt can actually do for this profile (e.g. a version change needs the mod's site).
            var doable = profile is null
                ? []
                : problems.SelectMany(d => d.Actions).Distinct().Where(a => core.CanApply(_gameId, profile.Name, a)).ToHashSet();
            var dismissed = profile is null ? [] : problems.Where(d => core.IsDismissed(_gameId, profile.Name, d)).ToHashSet();
            var deployedFiles = core.Library.GetDeployedFiles(inst.Id).Count;
            var originals = core.Library.GetBaselines(inst.Id).Count;
            var names = rows.ToDictionary(r => r.StagingUid, r => r.ModName);
            var byPrefix = profile is null
                ? []
                : Sections.Where(s => s.PathPrefix is not null).Select(s => s.PathPrefix!).Distinct()
                    .ToDictionary(p => p, p => core.Library.StagingsWithPathPrefix(profile.Id, p));
            var pluginless = profile is null ? [] : core.ModsWithoutPlugins(_gameId, profile.Name, preview?.Generated);
            IReadOnlyList<ModIni> inis = profile is null ? [] : core.ModInis(_gameId, profile.Name);
            var version = profile is null ? null : core.ModlistVersionOf(_gameId, profile.Name);
            return (rows, available, preview, deployedFiles, originals, names, byPrefix, doable, dismissed, problems, pluginless, inis, version);
        });

        if (!ReferenceEquals(profile, SelectedProfile))
        {
            return; // selection changed while loading; a newer refresh is on its way
        }

        RefreshSettingsIfChanged(); // checking the mods may have filled in a setting (e.g. an older instance's loader version)

        // Rows the user opened stay open when the list is redrawn after a change (moving, installing or updating a mod).
        var open = Mods.Where(m => m.IsExpanded).Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Mods.Clear();
        for (var i = 0; i < data.rows.Count; i++)
        {
            Mods.Add(new ModRowViewModel(this, data.rows[i], i) { IsExpanded = open.Contains(data.rows[i].ModName) });
        }

        SetInis(data.inis);
        Version = data.version;
        _ = FindModlistUpdateAsync();
        _stagingsByPrefix.Clear();
        foreach (var (prefix, set) in data.byPrefix)
        {
            _stagingsByPrefix[prefix] = set;
        }

        LoadCategories();
        if (profile is not null)
        {
            _ = LoadInfoThenOfferUpdatesAsync(profile.Name);
        }

        // Get mods' "Installed" follows the profile: a removed mod can be installed again.
        var inProfile = Mods.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var result in BrowseResults)
        {
            result.Installed = inProfile.Contains(result.PackageId);
        }

        AvailableMods.Clear();
        foreach (var m in data.available)
        {
            AvailableMods.Add(m);
        }

        EnabledCount = data.rows.Count(r => r.Enabled);
        DeployedFileCount = data.deployedFiles;
        OriginalsBackedUp = data.originals;

        PendingOps.Clear();
        Conflicts.Clear();
        if (data.preview is { } preview)
        {
            foreach (var op in preview.Plan.Ops.Take(500))
            {
                PendingOps.Add(new PlanOpRow(op.Kind, $"{op.RootId}/{op.RelPath}"));
            }

            string Name(string uid) => data.names.TryGetValue(uid, out var n) ? n : uid;
            foreach (var c in preview.Conflicts.Take(500))
            {
                Conflicts.Add(new ConflictRow($"{c.RootId}/{c.RelPath}", Name(c.WinnerStagingUid), string.Join(", ", c.LoserStagingUids.Select(Name))));
            }

            PendingCount = preview.Plan.Ops.Count;
            UnchangedCount = preview.Plan.UnchangedFiles;
        }
        else
        {
            PendingCount = 0;
            UnchangedCount = 0;
        }

        // Game-plugin output: load order (as its own section) and diagnostics (on the overview).
        if (pluginMoves == _pluginMoves) // else a plugin moved meanwhile, and what's shown is newer; that move refreshes too
        {
            ShowLoadOrder(data.preview?.Generated, data.pluginless);
        }
        Diagnostics.Clear();

        ShowDismissals();
        _generated = data.preview?.Generated;
        foreach (var d in data.problems.Where(d => !data.dismissed.Contains(d)))
        {
            Diagnostics.Add(Item(d, d.Actions.Where(data.doable.Contains)));
        }

        if (profile is not null)
        {
            _ = LoadLogsAsync(profile.Name);
        }

        OnPropertyChanged(nameof(HasDiagnostics));
        OnPropertyChanged(nameof(StatusText));
    }

    // ------------------------------------------------------------------ profile & mod commands

    [RelayCommand]
    private async Task NewProfile()
    {
        var name = await Services.Dialogs.PromptAsync("New profile", "Profile name", Profiles.Count == 0 ? "Default" : "");
        if (name is null)
        {
            return;
        }

        var outcome = await Services.Jobs.Run("Create profile", (core, progress, ct) => core.CreateProfile(_gameId, name, progress: progress, cancellationToken: ct));
        if (outcome.Succeeded)
        {
            _suppressProfileReload = true;
            Profiles.Add(outcome.Value!);
            SelectedProfile = outcome.Value;
            _suppressProfileReload = false;
            await RefreshProfileAsync();
        }
    }

    [RelayCommand(CanExecute = nameof(HasProfile))]
    private async Task InstallFromFile()
    {
        var file = await Services.Dialogs.PickArchiveAsync($"Choose a mod archive for {DisplayName}");
        if (file is null || SelectedProfile is not { } profile)
        {
            return;
        }

        var results = await ModActions.InstallArchive(Services, _gameId, file);
        if (results is { Count: > 0 })
        {
            await Services.Jobs.Run("Add to profile", (core, _, _) =>
            {
                var already = core.Library.ListProfileMods(core.ResolveProfile(_gameId, profile.Name).Id).Select(m => m.ModName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var r in results.Where(r => !already.Contains(r.Mod.Name)))
                {
                    core.AddModToProfile(_gameId, profile.Name, r.Mod.Name);
                }
            });
            await RefreshProfileAsync();
        }
    }

    [RelayCommand]
    private async Task AddToProfile(AvailableMod mod)
    {
        if (SelectedProfile is not { } profile)
        {
            return;
        }

        await Services.Jobs.Run($"Add {mod.Name}", (core, _, _) => core.AddModToProfile(_gameId, profile.Name, mod.Name));
        await RefreshProfileAsync();
    }

    [RelayCommand]
    private async Task RemoveFromProfile(ModRowViewModel mod)
    {
        if (SelectedProfile is not { } profile)
        {
            return;
        }

        await Services.Jobs.Run($"Remove {mod.Name}", (core, _, _) => core.RemoveModFromProfile(_gameId, profile.Name, mod.Name));
        await RefreshProfileAsync();
    }

    [RelayCommand]
    private Task MoveUp(ModRowViewModel mod) => Move(mod, -1);

    [RelayCommand]
    private Task MoveDown(ModRowViewModel mod) => Move(mod, +1);

    private async Task Move(ModRowViewModel mod, int delta)
    {
        if (SelectedProfile is not { } profile)
        {
            return;
        }

        var index = Mods.IndexOf(mod);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= Mods.Count)
        {
            return;
        }

        await MoveToAsync(profile.Name, mod, target);
    }

    private async Task MoveToAsync(string profile, ModRowViewModel mod, int target)
    {
        await Services.Jobs.Run($"Reorder {mod.Name}", (core, _, _) => core.MoveMod(_gameId, profile, mod.Name, target));
        await RefreshProfileAsync();
        SelectedMod = Mods.FirstOrDefault(m => m.Name == mod.Name);
    }

    internal async Task SetEnabledAsync(ModRowViewModel mod, bool enabled)
    {
        if (SelectedProfile is not { } profile)
        {
            return;
        }

        if (enabled)
        {
            await Services.Jobs.Run($"Enable {mod.Title}", (core, _, _) => core.SetModEnabled(_gameId, profile.Name, mod.Name, true));
        }
        else
        {
            // Mods that need this one can't work without it, so they're turned off with it.
            var outcome = await Services.Jobs.Run($"Disable {mod.Title}", (core, _, _) => core.DisableWithDependents(_gameId, profile.Name, mod.Name));
            if (outcome.Succeeded && outcome.Value is { Count: > 0 } dependents)
            {
                string Title(string name) => Mods.FirstOrDefault(m => m.Name == name)?.Title ?? name;
                Services.Notifications.Show(NotificationLevel.Info, $"Also turned off {dependents.Count} mod(s)",
                    $"These need {mod.Title}, so they were turned off with it: {string.Join(", ", dependents.Take(8).Select(Title))}{(dependents.Count > 8 ? $" and {dependents.Count - 8} more" : "")}.");
            }
        }

        await RefreshProfileAsync();
    }

    // ------------------------------------------------------------------ deployment commands

    private bool CanDeploy => SelectedProfile is not null && !IsBusy;

    /// <summary>Whether the last deploy worked. Playing goes by this, never by the count of changes, which says what's left.</summary>
    private bool _deployed;

    private bool CanRunMaintenance => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanDeploy))]
    private async Task Deploy()
    {
        if (SelectedProfile is not { } profile)
        {
            return;
        }

        _deployed = false;
        IsBusy = true;
        try
        {
            var outcome = await Services.Jobs.Deploy(_gameId, profile.Name, job => Deploying = job);
            _deployed = outcome.Succeeded;
            if (outcome.Succeeded && outcome.Value is { } r)
            {
                ReportDeployment($"Deployed \"{profile.Name}\"", r);
            }

            await LoadAsync();
            if (_deployed && HasPendingChanges && SelectedProfile?.Id == profile.Id)
            {
                // Shouldn't happen; if it does, say what it is instead of asking for another deploy each time.
                Services.Notifications.Show(NotificationLevel.Warning, "Deployed, but something still differs",
                    $"You can play. ModIt still counts: {PendingSummary}. Deploying again may not change that, so please report it.");
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunMaintenance))]
    private async Task Purge()
    {
        var ok = await Services.Dialogs.ConfirmAsync(
            "Remove all deployed mods?",
            $"Every file ModIt deployed into {(DeployedFolder.Length > 0 ? DeployedFolder : InstallPath)} will be removed and every original file it replaced will be restored. " +
            "Your modlists and installed mods are kept, so you can deploy again at any time.",
            "Remove deployed files", destructive: true);
        if (!ok)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var outcome = await Services.Jobs.Run("Purge", (core, progress, ct) => core.Purge(_gameId, progress, ct));
            if (outcome.Succeeded && outcome.Value is { } r)
            {
                ReportDeployment("Game folder restored", r);
            }

            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunMaintenance))]
    private async Task Verify()
    {
        IsBusy = true;
        try
        {
            var outcome = await Services.Jobs.Run("Verify", (core, progress, ct) => core.Verify(_gameId, repair: false, progress, ct));
            if (!outcome.Succeeded || outcome.Value is not { } report)
            {
                return;
            }

            if (report.Healthy)
            {
                Services.Notifications.Show(NotificationLevel.Success, "Verified", "Deployed files and stored mods are intact.");
                return;
            }

            var summary = $"{report.MissingDeployedFiles.Count} missing, {report.ModifiedDeployedFiles.Count} modified deployed file(s); " +
                          $"{report.CorruptStagings.Count} damaged stored mod(s); {report.InterruptedTransactions.Count} interrupted operation(s).";
            var repair = await Services.Dialogs.ConfirmAsync("Problems found", summary +
                " Repair rebuilds damaged mods from their archives and redeploys affected files. Modified files are kept in the overwrite folder.",
                "Repair");
            if (repair)
            {
                var fixedOutcome = await Services.Jobs.Run("Repair", (core, progress, ct) => core.Verify(_gameId, repair: true, progress, ct));
                if (fixedOutcome.Succeeded)
                {
                    Services.Notifications.Show(NotificationLevel.Success, "Repaired", string.Join("; ", fixedOutcome.Value!.RepairActions.DefaultIfEmpty("Nothing needed repair.")));
                }
            }

            await LoadAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Where Back goes: the game's own page when its setups are grouped (e.g. all modlists of one game), else My Games.</summary>
    private string? GroupKey => GameType() is { ManagedFolder: not null } t ? t.Key : null;

    public string BackText => GroupKey is not null ? GameType()!.DisplayName : DisplayName;

    /// <summary>Every game has a page of its modlists; for a game with one folder they are its profiles (key "game:&lt;id&gt;").</summary>
    private string BackKey => GroupKey ?? GameGroupViewModel.SingleGamePrefix + _gameId;

    /// <summary>A game with one folder: its modlists are profiles, so one can be deleted here.</summary>
    public bool CanDeleteModlist => GroupKey is null && SelectedProfile is not null;

    /// <summary>Duplicating makes a new modlist of this game (not for a game whose modlists are separate installations).</summary>
    public bool CanDuplicateModlist => CanDeleteModlist && !IsManaged;

    /// <summary>The game keeps a mods folder in each modlist folder (not one whose modlist folder is the game instance itself).</summary>
    public bool HasModsFolder => SelectedProfile is not null && Services.Core.LayoutOf(Services.Core.ResolveGame(_gameId)).ModsFolder is not null;

    [RelayCommand]
    private async Task DeleteModlist()
    {
        if (SelectedProfile is { } profile && await GameAdding.DeleteModlistAsync(Services, _gameId, profile.Name))
        {
            Services.Navigator.OpenGameGroup(BackKey);
        }
    }

    /// <summary>Removes this game or setup (asking how), then goes back.</summary>
    [RelayCommand]
    private async Task Remove()
    {
        var back = GroupKey;
        if (await GameAdding.RemoveAsync(Services, _gameId))
        {
            if (back is not null)
            {
                Services.Navigator.OpenGameGroup(back);
            }
            else
            {
                Services.Navigator.GoToGames(); // the game and all its modlists are gone
            }
        }
    }

    public string RemoveText => IsManaged && GroupKey is not null && GameType() is { } t ? $"Delete this {t.InstanceTerm.ToLowerInvariant()}…" : $"Remove {DisplayName} from ModIt…";

    [RelayCommand]
    private void Back() => Services.Navigator.OpenGameGroup(BackKey);

    /// <summary>The game's plugin lists tools (e.g. a load-order sorter): Tools opens them for this modlist.</summary>
    public bool HasTools => ToolsViewModel.HasTools(Services.Core, _gameId);

    [RelayCommand]
    private void OpenTools() => Services.Navigator.OpenTools(_gameId, SelectedProfile?.Name);

    [RelayCommand]
    private void OpenFolder()
    {
        if (OperatingSystem.IsWindows() && Directory.Exists(InstallPath))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{InstallPath}\"") { UseShellExecute = false });
        }
    }

    private void ReportDeployment(string title, DeploymentReport r)
    {
        var parts = new List<string>();
        if (r.Linked + r.Copied > 0)
        {
            parts.Add($"{r.Linked + r.Copied:N0} placed");
        }

        if (r.Removed > 0)
        {
            parts.Add($"{r.Removed:N0} removed");
        }

        if (r.BackedUp > 0)
        {
            parts.Add($"{r.BackedUp:N0} original(s) backed up");
        }

        if (r.Restored > 0)
        {
            parts.Add($"{r.Restored:N0} original(s) restored");
        }

        Services.Notifications.Show(NotificationLevel.Success, title, parts.Count == 0 ? "Already up to date." : string.Join(", ", parts) + ".");
        if (r.HardlinkFallbacks.Count > 0)
        {
            Services.Notifications.Show(NotificationLevel.Warning, "Some files were copied",
                $"{r.HardlinkFallbacks.Count:N0} file(s) couldn't be hard-linked and were copied instead (e.g. different drive).");
        }

        foreach (var warning in r.Warnings.Where(w => !w.StartsWith("[info]", StringComparison.Ordinal)).Take(5))
        {
            Services.Notifications.Show(warning.StartsWith("[error]", StringComparison.Ordinal) ? NotificationLevel.Error : NotificationLevel.Warning,
                $"{DisplayName} reports a problem", warning[(warning.IndexOf(']') + 2)..]);
        }

        if (r.Quarantined.Count > 0)
        {
            Services.Notifications.Show(NotificationLevel.Warning, "Modified files kept",
                $"{r.Quarantined.Count:N0} file(s) had been changed since deployment and were moved to the overwrite folder instead of deleted.");
        }
    }
}
