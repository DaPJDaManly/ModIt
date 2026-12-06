using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Core;
using ModIt.Desktop.Services;

namespace ModIt.Desktop.ViewModels;

/// <summary>
/// A filter on Get modpacks, from one of the game's settings chosen once per setup (e.g. the mod loader, the game
/// version): a list when the setting has fixed choices, else text.
/// </summary>
public sealed partial class PackFilterViewModel(GameSetting setting) : ObservableObject
{
    /// <summary>The first choice: no filter (e.g. "Any mod loader").</summary>
    public string Any => Placeholder;

    public string Key => setting.Key;

    public string Label => setting.Label;

    public bool HasChoices => setting.Options.Count > 0;

    public bool IsText => !HasChoices;

    public IReadOnlyList<string> Choices => [Any, .. setting.Options];

    [ObservableProperty]
    public partial string Choice { get; set; } = $"Any {setting.Label.ToLowerInvariant()}";

    [ObservableProperty]
    public partial string Text { get; set; } = "";

    public string? Value => HasChoices ? (Choice == Any ? null : Choice) : Text.Trim() is { Length: > 0 } t ? t : null;

    public string Placeholder => $"Any {setting.Label.ToLowerInvariant()}";
}

/// <summary>A tag the mod site lets search by (e.g. "Adventure"); every selected tag must be on a result.</summary>
public sealed partial class PackTagViewModel(BrowseChoice choice) : ObservableObject
{
    public string Id => choice.Id;

    public string Label => choice.Label;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>One build of a modpack in its version list; the first entry (no version) means "the newest that suits the filters".</summary>
public sealed record PackVersionOption(string? Version, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A modpack in the results: the package, and its version list (filled when first opened).</summary>
public sealed partial class PackItemViewModel : ObservableObject
{
    public const string NewestLabel = "Newest release";

    private readonly Func<PackItemViewModel, Task> _loadVersions;

    public PackItemViewModel(BrowseItemViewModel item, Func<PackItemViewModel, Task> loadVersions)
    {
        Item = item;
        _loadVersions = loadVersions;
        Versions.Add(new PackVersionOption(null, NewestLabel));
        SelectedVersion = Versions[0];
    }

    public BrowseItemViewModel Item { get; }

    public ObservableCollection<PackVersionOption> Versions { get; } = [];

    [ObservableProperty]
    public partial PackVersionOption? SelectedVersion { get; set; }

    public bool VersionsLoaded { get; set; }

    /// <summary>Opening the list loads every build on the site (once).</summary>
    [ObservableProperty]
    public partial bool IsVersionListOpen { get; set; }

    partial void OnIsVersionListOpenChanged(bool value)
    {
        if (value && !VersionsLoaded)
        {
            VersionsLoaded = true;
            _ = _loadVersions(this);
        }
    }
}

/// <summary>
/// Get modpacks: a game's modpacks on its mod sites, sorted and filtered the ways the site offers (its sort orders, its
/// tags, all of which a result must have) and by the game's own settings. Each pack shows its pictures and a list of
/// every build; installing one downloads it (checked against the site's hash), checks ModIt can set up what it's made
/// for, and creates a new setup with its settings, mods and files.
/// </summary>
public sealed partial class ModpacksViewModel(AppServices services, string typeKey) : PageViewModel(services)
{
    /// <summary>What mod sources call modpacks when browsing (a source that lists it offers them).</summary>
    public const string Content = "modpack";

    public string TypeKey { get; } = typeKey;

    private GameTypeDescriptor? Type => Services.Core.Integrations.GameTypes.FirstOrDefault(t => t.Key == TypeKey);

    public override string Title => "Get modpacks";

    public string BackText => Type?.DisplayName ?? "Back";

    public string Description => $"Each modpack becomes a new {(Type?.InstanceTerm ?? "installation").ToLowerInvariant()}, set up with the game version, mod loader, mods and files it was made with.";

    public ObservableCollection<ModSourceInfo> Sources { get; } = [];

    [ObservableProperty]
    public partial ModSourceInfo? SelectedSource { get; set; }

    public bool HasSeveralSources => Sources.Count > 1;

    public ObservableCollection<PackFilterViewModel> Filters { get; } = [];

    /// <summary>The site's sort orders (the first is its default).</summary>
    public ObservableCollection<BrowseChoice> Sorts { get; } = [];

    [ObservableProperty]
    public partial BrowseChoice? SelectedSort { get; set; }

    public bool HasSorts => Sorts.Count > 1;

    public ObservableCollection<PackTagViewModel> Tags { get; } = [];

    public bool HasTags => Tags.Count > 0;

    public bool HasSelectedTags => Tags.Any(t => t.IsSelected);

    public ObservableCollection<PackItemViewModel> Results { get; } = [];

    public bool HasResults => Results.Count > 0;

    [ObservableProperty]
    public partial string SearchText { get; set; } = "";

    [ObservableProperty]
    public partial bool IsSearching { get; set; }

    [ObservableProperty]
    public partial string? Status { get; set; }

    public bool HasStatus => Status is not null;

    partial void OnStatusChanged(string? value) => OnPropertyChanged(nameof(HasStatus));

    private int _searchRun;
    private bool _loading;
    private CancellationTokenSource? _iconLoading;

    /// <summary>Sources that offer modpacks for a game type.</summary>
    public static IReadOnlyList<ModSourceInfo> PackSources(ModItApp core, string typeKey) =>
        core.Sources.SourcesFor(typeKey).Where(s => s.ContentTypes.Contains(Content)).ToList();

    public override async Task LoadAsync()
    {
        if (Sources.Count == 0)
        {
            _loading = true;
            foreach (var s in PackSources(Services.Core, TypeKey))
            {
                Sources.Add(s);
            }

            foreach (var setting in Type?.Settings.Where(s => s.Locked) ?? [])
            {
                var filter = new PackFilterViewModel(setting);
                filter.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(PackFilterViewModel.Choice))
                    {
                        _ = SearchAsync();
                    }
                };
                Filters.Add(filter);
            }

            SelectedSource = Sources.FirstOrDefault();
            OnPropertyChanged(nameof(HasSeveralSources));
            _loading = false;
        }

        if (SelectedSource is null)
        {
            Status = "No mod site offers modpacks for this game. Turn one on in Plugins.";
            return;
        }

        await SearchAsync();
    }

    /// <summary>The source's own sort orders and tags for modpacks.</summary>
    partial void OnSelectedSourceChanged(ModSourceInfo? value)
    {
        var options = value?.BrowseOptions.GetValueOrDefault(Content);
        Sorts.Clear();
        foreach (var s in options?.Sorts ?? [])
        {
            Sorts.Add(s);
        }

        Tags.Clear();
        foreach (var t in options?.Tags ?? [])
        {
            var tag = new PackTagViewModel(t);
            tag.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PackTagViewModel.IsSelected))
                {
                    OnPropertyChanged(nameof(HasSelectedTags));
                    _ = SearchAsync();
                }
            };
            Tags.Add(tag);
        }

        var wasLoading = _loading;
        _loading = true;
        SelectedSort = Sorts.FirstOrDefault();
        _loading = wasLoading;
        OnPropertyChanged(nameof(HasSorts));
        OnPropertyChanged(nameof(HasTags));
        OnPropertyChanged(nameof(HasSelectedTags));
        if (value is not null && !_loading && Filters.Count > 0)
        {
            _ = SearchAsync();
        }
    }

    partial void OnSelectedSortChanged(BrowseChoice? value)
    {
        if (!_loading && value is not null)
        {
            _ = SearchAsync();
        }
    }

    [RelayCommand]
    private Task ClearTags()
    {
        _loading = true;
        foreach (var t in Tags)
        {
            t.IsSelected = false;
        }

        _loading = false;
        OnPropertyChanged(nameof(HasSelectedTags));
        return SearchAsync();
    }

    private Dictionary<string, string> Context(bool withFilters)
    {
        var context = new Dictionary<string, string>(StringComparer.Ordinal) { ["contentType"] = Content };
        if (withFilters)
        {
            foreach (var f in Filters)
            {
                if (f.Value is { } v)
                {
                    context[f.Key] = v;
                }
            }
        }

        return context;
    }

    private bool _freshNext;

    /// <summary>The same search again, straight from the site (packs uploaded or updated since the page was opened).</summary>
    [RelayCommand]
    private Task Refresh()
    {
        _freshNext = true;
        return SearchAsync();
    }

    [RelayCommand]
    private async Task SearchAsync()
    {
        if (SelectedSource is not { } source || _loading)
        {
            return;
        }

        var run = ++_searchRun;
        IsSearching = true;
        Status = null;
        var query = SearchText.Trim();
        var context = Context(withFilters: true);
        if (SelectedSort is { } sort)
        {
            context["sort"] = sort.Id;
        }

        if (Tags.Where(t => t.IsSelected).Select(t => t.Id).ToList() is { Count: > 0 } tags)
        {
            context["tags"] = string.Join(',', tags);
        }

        if (_freshNext)
        {
            _freshNext = false;
            context = ModSourcesExtensions.Fresh(context);
        }

        try
        {
            var found = await Task.Run(() => Services.Core.Sources.Search(source.PluginId, TypeKey, query, 30, CancellationToken.None, context));
            if (run != _searchRun)
            {
                return;
            }

            Results.Clear();
            foreach (var p in found)
            {
                Results.Add(new PackItemViewModel(new BrowseItemViewModel(p, false), LoadVersionsAsync));
            }

            OnPropertyChanged(nameof(HasResults));
            Status = Results.Count == 0 ? (query.Length > 0 ? $"No modpacks match \"{query}\"." : "No modpacks found with these filters.") : null;
            _ = LoadIconsAsync(source.PluginId, Results.Select(r => r.Item).ToList());
        }
        catch (ModItException ex)
        {
            if (run == _searchRun)
            {
                Results.Clear();
                OnPropertyChanged(nameof(HasResults));
                Status = $"Couldn't search {source.DisplayName}: {ex.Message}";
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

    private async Task LoadIconsAsync(string sourcePluginId, IReadOnlyList<BrowseItemViewModel> items)
    {
        _iconLoading?.Cancel();
        var cts = _iconLoading = new CancellationTokenSource();
        foreach (var item in items.Where(i => i.IconUrl is not null))
        {
            try
            {
                var path = await Task.Run(() => Services.Core.Sources.Image(sourcePluginId, item.IconUrl!, cts.Token));
                if (cts.IsCancellationRequested)
                {
                    return;
                }

                item.IconPath = path;
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ModItException)
            {
                // No icon: the initial shows instead.
            }
        }
    }

    /// <summary>Every build of the pack on the site, newest release first, each saying what it's made for.</summary>
    public async Task LoadVersionsAsync(PackItemViewModel pack)
    {
        if (SelectedSource is not { } source)
        {
            return;
        }

        var context = Context(withFilters: false);
        try
        {
            var listed = await Task.Run(() => Services.Core.Sources.Versions(source.PluginId, TypeKey, pack.Item.PackageId, CancellationToken.None, context));
            foreach (var v in listed)
            {
                pack.Versions.Add(new PackVersionOption(v.Version, v.Label ?? v.Version));
            }
        }
        catch (ModItException ex)
        {
            pack.VersionsLoaded = false; // try again next time it's opened
            Services.Notifications.Show(NotificationLevel.Warning, $"Couldn't list the versions of {pack.Item.Name}", ex.Message);
        }
    }

    [RelayCommand]
    private void Back() => Services.Navigator.OpenGameGroup(TypeKey);

    /// <summary>Installs the build chosen in the pack's version list; "Newest release" takes the newest that suits the filters.</summary>
    [RelayCommand]
    private async Task Install(PackItemViewModel pack)
    {
        if (SelectedSource is not { } source)
        {
            return;
        }

        if (pack.SelectedVersion?.Version is { } chosen)
        {
            await InstallVersionAsync(pack.Item, chosen);
            return;
        }

        var context = Context(withFilters: true);
        var listed = await Services.Jobs.Run($"Find versions of {pack.Item.Name}", (core, _, ct) => core.Sources.Versions(source.PluginId, TypeKey, pack.Item.PackageId, ct, context));
        if (!listed.Succeeded)
        {
            return;
        }

        if (listed.Value is not { Count: > 0 } versions)
        {
            Services.Notifications.Show(NotificationLevel.Warning, $"No build of {pack.Item.Name} to install",
                Filters.Any(f => f.Value is not null) ? "None suits these filters; clear them or pick a version from its list." : "The site lists no modpack file for it.");
            return;
        }

        await InstallVersionAsync(pack.Item, versions[0].Version);
    }

    private async Task InstallVersionAsync(BrowseItemViewModel item, string version)
    {
        if (SelectedSource is not { } source || Type is not { } type)
        {
            return;
        }

        var context = Context(withFilters: false);
        var folder = Path.Combine(Services.Core.Paths.TempDir, "modpack-" + Storage.Ids.New());
        try
        {
            var downloaded = await Services.Jobs.Run($"Download {item.Name}", (core, progress, ct) =>
            {
                var release = core.Sources.Resolve(source.PluginId, TypeKey, item.PackageId, version, ct, context);
                Directory.CreateDirectory(folder);
                return core.Sources.Download(source.PluginId, TypeKey, release, folder, progress, ct, context);
            }, source: source.DisplayName);
            if (downloaded.Succeeded && downloaded.Value is { } path)
            {
                ClosePictures();
                await GameAdding.InstallPackFileAsync(Services, type, source.PluginId, path, item.Name);
            }
        }
        finally
        {
            try
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
            catch (IOException)
            {
                // a leftover download in ModIt's temp folder; cleared with it
            }
        }
    }

    [RelayCommand]
    private static void OpenWebsite(PackItemViewModel pack)
    {
        if (pack.Item.WebsiteUrl is { } url && url.StartsWith("https://", StringComparison.Ordinal))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
    }

    // ------------------------------------------------------------------ pictures (the pack's gallery)

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsViewingPictures), nameof(PictureCaption))]
    public partial PackItemViewModel? PicturePack { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PictureCaption))]
    public partial int PictureIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPicture))]
    public partial string? PicturePath { get; set; }

    [ObservableProperty]
    public partial string? PictureStatus { get; set; }

    public bool IsViewingPictures => PicturePack is not null;

    public bool HasPicture => PicturePath is not null;

    public string PictureCaption => PicturePack is { } p ? $"{p.Item.Name} · {PictureIndex + 1} of {p.Item.Images.Count}" : "";

    [RelayCommand]
    private Task ShowPictures(PackItemViewModel pack)
    {
        PicturePack = pack;
        PictureIndex = 0;
        return LoadPictureAsync();
    }

    [RelayCommand]
    private Task NextPicture()
    {
        if (PicturePack is not { Item.Images.Count: > 1 } pack)
        {
            return Task.CompletedTask;
        }

        PictureIndex = (PictureIndex + 1) % pack.Item.Images.Count;
        return LoadPictureAsync();
    }

    [RelayCommand]
    private Task PreviousPicture()
    {
        if (PicturePack is not { Item.Images.Count: > 1 } pack)
        {
            return Task.CompletedTask;
        }

        PictureIndex = (PictureIndex - 1 + pack.Item.Images.Count) % pack.Item.Images.Count;
        return LoadPictureAsync();
    }

    [RelayCommand]
    private void ClosePictures()
    {
        PicturePack = null;
        PicturePath = null;
    }

    private async Task LoadPictureAsync()
    {
        if (PicturePack is not { } pack || SelectedSource is not { } source || pack.Item.Images.Count == 0)
        {
            return;
        }

        var index = PictureIndex;
        PicturePath = null;
        PictureStatus = "Loading picture…";
        string? path = null;
        try
        {
            path = await Task.Run(() => Services.Core.Sources.Image(source.PluginId, pack.Item.Images[index], CancellationToken.None));
        }
        catch (Exception ex) when (ex is IOException or ModItException)
        {
            // shown as "couldn't be loaded" below
        }

        if (PicturePack == pack && PictureIndex == index)
        {
            PicturePath = path;
            PictureStatus = path is null ? "This picture couldn't be loaded." : null;
        }
    }
}
