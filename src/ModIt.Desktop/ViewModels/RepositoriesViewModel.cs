using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Desktop.Services;

namespace ModIt.Desktop.ViewModels;

/// <summary>
/// One place files are shared through (a storage provider): a mod source plugin that accepts uploads and keeps a list
/// of destinations (repositories) and a token. Today that's GitHub; another provider (e.g. GitLab, or larger file
/// storage) is another plugin like it and shows here as its own section, with nothing else to change.
/// </summary>
public sealed partial class StorageProviderViewModel(AppServices services, string pluginId, string name, string listKey, string tokenKey) : ObservableObject
{
    public string PluginId { get; } = pluginId;

    public string Name { get; } = name;

    public ObservableCollection<RepositoryRowViewModel> Repositories { get; } = [];

    public bool HasRepositories => Repositories.Count > 0;

    [ObservableProperty]
    public partial string NewRepository { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TokenStatus))]
    public partial bool HasGeneralToken { get; set; }

    public string TokenStatus => HasGeneralToken ? "Saved in Windows Credential Manager" : "Not set. Only needed to upload.";

    [ObservableProperty]
    public partial string NewToken { get; set; } = "";

    /// <summary>Where a token for this provider is made (GitHub's page for the GitHub provider).</summary>
    public string? TokenHelpUrl => Name.Contains("GitHub", StringComparison.OrdinalIgnoreCase) ? UploadViewModel.TokenHelpUrl : null;

    public bool HasTokenHelp => TokenHelpUrl is not null;

    public void Refresh()
    {
        var plugins = services.Plugins!;
        HasGeneralToken = plugins.HasSecret(PluginId, tokenKey);
        Repositories.Clear();
        foreach (var repo in ReadRepositories())
        {
            Repositories.Add(new RepositoryRowViewModel(repo, plugins.HasSecret(PluginId, $"{tokenKey}:{repo.ToLowerInvariant()}"), HasGeneralToken));
        }

        OnPropertyChanged(nameof(HasRepositories));
    }

    /// <summary>The saved list, plus an older single-repository setting if there was one.</summary>
    private List<string> ReadRepositories()
    {
        var info = services.Plugins!.Get(PluginId)!;
        var text = string.Join('\n', info.Settings.Where(s => !s.Secret && s.Value is not null).Select(s => s.Value));
        return text.Split(['\n', '\r', ',', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(UploadViewModel.NormalizeRepository).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private async Task SaveRepositoriesAsync(IEnumerable<string> repos)
    {
        var manager = services.Plugins!;
        var values = new Dictionary<string, string>(StringComparer.Ordinal) { [listKey] = string.Join('\n', repos) };
        foreach (var other in manager.Get(PluginId)!.Settings.Where(s => !s.Secret && s.Key != listKey))
        {
            values[other.Key] = ""; // an older single-repository setting is folded into the list
        }

        await services.Jobs.Run("Save repositories", (_, _, _) => manager.SetSettingsAsync(PluginId, values).GetAwaiter().GetResult());
        await services.RefreshGameTypesAsync();
        Refresh();
    }

    [RelayCommand]
    private async Task AddRepository()
    {
        var repo = UploadViewModel.NormalizeRepository(NewRepository);
        if (repo is null)
        {
            services.Notifications.Show(NotificationLevel.Warning, "That isn't a repository", "Enter it as owner/name (e.g. alex/our-mods) or paste its link.");
            return;
        }

        var repos = ReadRepositories();
        if (!repos.Contains(repo, StringComparer.OrdinalIgnoreCase))
        {
            repos.Add(repo);
            await SaveRepositoriesAsync(repos);
        }

        NewRepository = "";
    }

    [RelayCommand]
    private async Task RemoveRepository(RepositoryRowViewModel row)
    {
        if (!await services.Dialogs.ConfirmAsync($"Remove {row.Name}?",
                "Its files and modlists stop showing in ModIt. Nothing online is changed, and what you installed stays installed.", "Remove"))
        {
            return;
        }

        await SaveRepositoriesAsync(ReadRepositories().Where(r => !r.Equals(row.Name, StringComparison.OrdinalIgnoreCase)));
        if (row.OwnToken)
        {
            services.Plugins!.SetSecret(PluginId, $"{tokenKey}:{row.Name.ToLowerInvariant()}", null);
            Refresh();
        }
    }

    [RelayCommand]
    private async Task SaveToken()
    {
        if (string.IsNullOrWhiteSpace(NewToken))
        {
            return;
        }

        var token = NewToken.Trim();
        NewToken = "";
        await services.Jobs.Run("Save token", (_, _, _) => services.Plugins!.SetSecret(PluginId, tokenKey, token));
        Refresh();
        services.Notifications.Show(NotificationLevel.Success, "Token saved", "Kept in Windows Credential Manager and only used to upload.");
    }

    [RelayCommand]
    private async Task RemoveToken()
    {
        await services.Jobs.Run("Remove token", (_, _, _) => services.Plugins!.SetSecret(PluginId, tokenKey, null));
        Refresh();
    }

    /// <summary>A separate token for one repository (e.g. one owned by a friend who gave you upload access).</summary>
    [RelayCommand]
    private async Task SetRepositoryToken(RepositoryRowViewModel row)
    {
        var token = await services.Dialogs.PromptAsync($"Token for {row.Name}", "Token that can upload here (empty: use your general token)", "");
        if (token is null)
        {
            return;
        }

        await services.Jobs.Run("Save token", (_, _, _) =>
            services.Plugins!.SetSecret(PluginId, $"{tokenKey}:{row.Name.ToLowerInvariant()}", string.IsNullOrWhiteSpace(token) ? null : token.Trim()));
        Refresh();
    }

    [RelayCommand]
    private static void OpenUrl(string url)
    {
        if (url.StartsWith("https://github.com/", StringComparison.Ordinal))
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
    }
}

/// <summary>Repositories: where your group shares files and modlists, and the tokens to upload there, per storage provider.</summary>
public sealed partial class RepositoriesViewModel(AppServices services) : PageViewModel(services)
{
    public override string Title => "Repositories";

    public ObservableCollection<StorageProviderViewModel> Providers { get; } = [];

    public bool HasProviders => Providers.Count > 0;

    public bool NoProviders => !HasProviders;

    public override Task LoadAsync()
    {
        Providers.Clear();
        if (Services.Plugins is { } manager && Services.ModSources is { } sources)
        {
            foreach (var source in sources.All.Where(s => s.CanPublish).DistinctBy(s => s.PluginId))
            {
                var info = manager.Get(source.PluginId);
                if (info?.Settings.FirstOrDefault(s => s.List && !s.Secret) is { } list && info.Settings.FirstOrDefault(s => s.Secret) is { } token)
                {
                    var provider = new StorageProviderViewModel(Services, source.PluginId, source.DisplayName, list.Key, token.Key);
                    provider.Refresh();
                    Providers.Add(provider);
                }
            }
        }

        OnPropertyChanged(nameof(HasProviders));
        OnPropertyChanged(nameof(NoProviders));
        return Task.CompletedTask;
    }
}
