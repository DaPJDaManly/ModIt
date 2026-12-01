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

/// <summary>
/// Get modpacks: a game's modpacks on its mod sites. Installing one downloads it (checked against the site's hash),
/// checks ModIt can set up what it's made for, and creates a new setup with its settings, mods and files.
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

    public ObservableCollection<BrowseItemViewModel> Results { get; } = [];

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
    private CancellationTokenSource? _iconLoading;

    /// <summary>Game types and their sources that offer modpacks.</summary>
    public static IReadOnlyList<ModSourceInfo> PackSources(ModItApp core, string typeKey) =>
        core.Sources.SourcesFor(typeKey).Where(s => s.ContentTypes.Contains(Content)).ToList();

    public override async Task LoadAsync()
    {
        if (Sources.Count == 0)
        {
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
        }

        if (SelectedSource is null)
        {
            Status = "No mod site offers modpacks for this game. Turn one on in Plugins.";
            return;
        }

        await SearchAsync();
    }

    partial void OnSelectedSourceChanged(ModSourceInfo? value)
    {
        if (value is not null && Filters.Count > 0)
        {
            _ = SearchAsync();
        }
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

    [RelayCommand]
    private async Task SearchAsync()
    {
        if (SelectedSource is not { } source)
        {
            return;
        }

        var run = ++_searchRun;
        IsSearching = true;
        Status = null;
        var query = SearchText.Trim();
        var context = Context(withFilters: true);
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
                Results.Add(new BrowseItemViewModel(p, false));
            }

            OnPropertyChanged(nameof(HasResults));
            Status = Results.Count == 0 ? (query.Length > 0 ? $"No modpacks match \"{query}\"." : "No modpacks found for these filters.") : null;
            _ = LoadIconsAsync(source.PluginId, Results.ToList());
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

    [RelayCommand]
    private void Back() => Services.Navigator.OpenGameGroup(TypeKey);

    /// <summary>Installs the newest build of the pack that suits the filters (the newest release first).</summary>
    [RelayCommand]
    private async Task Install(BrowseItemViewModel item)
    {
        var versions = await VersionsOf(item, withFilters: true);
        if (versions is null)
        {
            return;
        }

        if (versions.Count == 0)
        {
            Services.Notifications.Show(NotificationLevel.Warning, $"No build of {item.Name} to install",
                Filters.Any(f => f.Value is not null) ? "None suits these filters; clear them or pick a version with Versions." : "The site lists no modpack file for it.");
            return;
        }

        await InstallVersionAsync(item, versions[0]);
    }

    /// <summary>Every build of the pack, with what each is made for; the chosen one is installed.</summary>
    [RelayCommand]
    private async Task ChooseVersion(BrowseItemViewModel item)
    {
        var versions = await VersionsOf(item, withFilters: false);
        if (versions is not { Count: > 0 })
        {
            if (versions is not null)
            {
                Services.Notifications.Show(NotificationLevel.Warning, $"No builds of {item.Name}", "The site lists no modpack file for it.");
            }

            return;
        }

        var choice = await Services.Dialogs.ChooseAsync($"Install {item.Name}", "Which version? Each says the game version and mod loader it's made for.",
            versions.Select(v => v.Label ?? v.Version).ToList());
        if (choice is { } i)
        {
            await InstallVersionAsync(item, versions[i]);
        }
    }

    private async Task<IReadOnlyList<SourceVersion>?> VersionsOf(BrowseItemViewModel item, bool withFilters)
    {
        if (SelectedSource is not { } source)
        {
            return null;
        }

        var context = Context(withFilters);
        var listed = await Services.Jobs.Run($"Find versions of {item.Name}", (core, _, ct) => core.Sources.Versions(source.PluginId, TypeKey, item.PackageId, ct, context));
        return listed.Succeeded ? listed.Value : null;
    }

    private async Task InstallVersionAsync(BrowseItemViewModel item, SourceVersion version)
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
                var release = core.Sources.Resolve(source.PluginId, TypeKey, item.PackageId, version.Version, ct, context);
                Directory.CreateDirectory(folder);
                return core.Sources.Download(source.PluginId, TypeKey, release, folder, progress, ct, context);
            }, source: source.DisplayName);
            if (downloaded.Succeeded && downloaded.Value is { } path)
            {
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
    private static void OpenWebsite(BrowseItemViewModel item)
    {
        if (item.WebsiteUrl is { } url && url.StartsWith("https://", StringComparison.Ordinal))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
    }
}
