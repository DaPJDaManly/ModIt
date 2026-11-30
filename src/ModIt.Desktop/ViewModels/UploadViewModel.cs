using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Core;
using ModIt.Desktop.Services;

namespace ModIt.Desktop.ViewModels;

public sealed partial class RepositoryRowViewModel(UploadViewModel owner, string name, bool ownToken) : ObservableObject
{
    public string Name { get; } = name;

    public bool OwnToken { get; } = ownToken;

    public string TokenText => OwnToken ? "Has its own token" : owner.HasGeneralToken ? "Uses your GitHub token" : "No token yet (needed to upload, not to download)";

    public string Url => $"https://github.com/{Name}";
}

/// <summary>Information read from inside a mod archive to fill in the upload form.</summary>
public sealed record ModFileInfo(string? Name, string? Version, IReadOnlyList<string> Requires);

/// <summary>
/// Upload your own mods: manage the GitHub repositories you share mods through (and their tokens), then upload a mod
/// to one of them, all on one page. Works with any mod source that accepts uploads and keeps a list of destinations.
/// </summary>
public sealed partial class UploadViewModel(AppServices services) : PageViewModel(services)
{
    public const string TokenHelpUrl = "https://github.com/settings/personal-access-tokens/new";

    public override string Title => "Upload Files";

    private string? _pluginId;
    private string? _listKey;
    private string? _tokenKey;

    public bool Available => _pluginId is not null;

    public bool Unavailable => !Available;

    public ObservableCollection<RepositoryRowViewModel> Repositories { get; } = [];

    /// <summary>The games (one entry per game, however many modlists it has).</summary>
    public ObservableCollection<UploadGame> Games { get; } = [];

    /// <summary>The selected game's modlists.</summary>
    public ObservableCollection<UploadModlist> Modlists { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddToModlistText))]
    public partial UploadModlist? SelectedModlist { get; set; }

    /// <summary>After uploading, also install the file in the chosen modlist (on by default).</summary>
    [ObservableProperty]
    public partial bool AddToModlist { get; set; } = true;

    public string AddToModlistText => SelectedModlist is { } m ? $"Also add it to \"{m.Name}\"" : "Also add it to the modlist";

    public bool HasModlists => Modlists.Count > 0;

    public bool HasRepositories => Repositories.Count > 0;

    [ObservableProperty]
    public partial string NewRepository { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TokenStatus))]
    public partial bool HasGeneralToken { get; set; }

    public string TokenStatus => HasGeneralToken ? "Saved in Windows Credential Manager" : "Not set. You only need one to upload.";

    [ObservableProperty]
    public partial string NewToken { get; set; } = "";

    // ------------------------------------------------------------------ upload form

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UploadCommand))]
    public partial RepositoryRowViewModel? SelectedRepository { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UploadCommand))]
    public partial UploadGame? SelectedGame { get; set; }

    partial void OnSelectedGameChanged(UploadGame? value)
    {
        var keep = SelectedModlist;
        Modlists.Clear();
        foreach (var m in value?.Modlists ?? [])
        {
            Modlists.Add(m);
        }

        SelectedModlist = Modlists.FirstOrDefault(m => m == keep) ?? Modlists.FirstOrDefault();
        OnPropertyChanged(nameof(HasModlists));
        LoadFileTypes();
    }

    /// <summary>The kinds of file the selected game takes (from its game plugin, e.g. mods, resource packs, shader packs).</summary>
    public ObservableCollection<GameFileType> FileTypes { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileTypeDescription))]
    public partial GameFileType? SelectedFileType { get; set; }

    public string? FileTypeDescription => SelectedFileType?.Description;

    /// <summary>Used when a game names no kinds of file: everything is a mod.</summary>
    private static readonly GameFileType ModsOnly = new("mod", "Mods", null);

    private void LoadFileTypes()
    {
        var keep = SelectedFileType?.Id;
        FileTypes.Clear();
        var types = SelectedGame?.FileTypes ?? [];

        foreach (var t in types.Count > 0 ? types : [ModsOnly])
        {
            FileTypes.Add(t);
        }

        SelectedFileType = FileTypes.FirstOrDefault(t => t.Id == keep) ?? FileTypes.FirstOrDefault();
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UploadCommand))]
    [NotifyPropertyChangedFor(nameof(FileName))]
    public partial string? FilePath { get; set; }

    public string FileName => FilePath is null ? "No file chosen" : Path.GetFileName(FilePath);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UploadCommand))]
    public partial string ModName { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UploadCommand))]
    public partial string Version { get; set; } = "";

    [ObservableProperty]
    public partial string Notes { get; set; } = "";

    [ObservableProperty]
    public partial string? RequiresText { get; set; }

    [ObservableProperty]
    public partial string? ResultText { get; set; }

    [ObservableProperty]
    public partial string? ResultUrl { get; set; }

    public bool HasResultUrl => ResultUrl is not null;

    partial void OnResultUrlChanged(string? value) => OnPropertyChanged(nameof(HasResultUrl));

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UploadCommand))]
    public partial bool IsUploading { get; set; }

    public override async Task LoadAsync()
    {
        var games = await Task.Run(() => UploadGames(Services.Core));
        var keepGame = SelectedGame?.Key;
        Games.Clear();
        foreach (var g in games)
        {
            Games.Add(g);
        }

        SelectedGame = Games.FirstOrDefault(g => g.Key == keepGame) ?? (Games.Count == 1 ? Games[0] : null);
        Refresh();
    }

    /// <summary>Finds the upload source and reads its repositories and token status from the plugin host.</summary>
    private void Refresh()
    {
        _pluginId = null;
        if (Services.Plugins is { } manager && Services.ModSources is { } sources)
        {
            foreach (var source in sources.All.Where(s => s.CanPublish).Select(s => s.PluginId).Distinct())
            {
                var info = manager.Get(source);
                var list = info?.Settings.FirstOrDefault(s => s.List && !s.Secret);
                var token = info?.Settings.FirstOrDefault(s => s.Secret);
                if (list is not null && token is not null)
                {
                    (_pluginId, _listKey, _tokenKey) = (source, list.Key, token.Key);
                    break;
                }
            }
        }

        OnPropertyChanged(nameof(Available));
        OnPropertyChanged(nameof(Unavailable));
        var keep = SelectedRepository?.Name;
        Repositories.Clear();
        if (_pluginId is not null && Services.Plugins is { } plugins)
        {
            HasGeneralToken = plugins.HasSecret(_pluginId, _tokenKey!);
            foreach (var repo in ReadRepositories())
            {
                Repositories.Add(new RepositoryRowViewModel(this, repo, plugins.HasSecret(_pluginId, $"{_tokenKey}:{repo.ToLowerInvariant()}")));
            }
        }

        SelectedRepository = Repositories.FirstOrDefault(r => r.Name == keep) ?? Repositories.FirstOrDefault();
        OnPropertyChanged(nameof(HasRepositories));
    }

    /// <summary>The saved list, plus an older single-repository setting if there was one.</summary>
    private List<string> ReadRepositories()
    {
        var info = Services.Plugins!.Get(_pluginId!)!;
        var text = string.Join('\n', info.Settings.Where(s => !s.Secret && s.Value is not null).Select(s => s.Value));
        return text.Split(['\n', '\r', ',', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(NormalizeRepository).Where(r => r is not null).Select(r => r!)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>"owner/name" from "owner/name", "https://github.com/owner/name" or a link inside the repository.</summary>
    public static string? NormalizeRepository(string text)
    {
        var repo = text.Trim().Trim('/');
        foreach (var prefix in new[] { "https://github.com/", "http://github.com/", "github.com/" })
        {
            if (repo.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                repo = repo[prefix.Length..];
            }
        }

        if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            repo = repo[..^4];
        }

        var parts = repo.Split('/');
        return parts.Length >= 2 && System.Text.RegularExpressions.Regex.IsMatch($"{parts[0]}/{parts[1]}", "^[A-Za-z0-9-]{1,39}/[A-Za-z0-9._-]{1,100}$")
            ? $"{parts[0]}/{parts[1]}"
            : null;
    }

    private async Task SaveRepositoriesAsync(IEnumerable<string> repos)
    {
        var manager = Services.Plugins!;
        var values = new Dictionary<string, string>(StringComparer.Ordinal) { [_listKey!] = string.Join('\n', repos) };
        foreach (var other in manager.Get(_pluginId!)!.Settings.Where(s => !s.Secret && s.Key != _listKey))
        {
            values[other.Key] = ""; // the older single-repository setting is folded into the list
        }

        await Services.Jobs.Run("Save repositories", (_, _, _) => manager.SetSettingsAsync(_pluginId!, values).GetAwaiter().GetResult());
        await Services.RefreshGameTypesAsync();
        Refresh();
    }

    [RelayCommand]
    private async Task AddRepository()
    {
        if (!Available)
        {
            return;
        }

        var repo = NormalizeRepository(NewRepository);
        if (repo is null)
        {
            Services.Notifications.Show(NotificationLevel.Warning, "That isn't a repository", "Enter it as owner/name (e.g. alex/our-mods) or paste its GitHub link.");
            return;
        }

        var repos = ReadRepositories();
        if (!repos.Contains(repo, StringComparer.OrdinalIgnoreCase))
        {
            repos.Add(repo);
            await SaveRepositoriesAsync(repos);
        }

        NewRepository = "";
        SelectedRepository = Repositories.FirstOrDefault(r => r.Name.Equals(repo, StringComparison.OrdinalIgnoreCase));
    }

    [RelayCommand]
    private async Task RemoveRepository(RepositoryRowViewModel row)
    {
        if (!await Services.Dialogs.ConfirmAsync($"Remove {row.Name}?",
                "Its mods stop appearing under Browse. Nothing on GitHub is changed, and mods you already installed stay installed.", "Remove"))
        {
            return;
        }

        await SaveRepositoriesAsync(ReadRepositories().Where(r => !r.Equals(row.Name, StringComparison.OrdinalIgnoreCase)));
        if (row.OwnToken)
        {
            Services.Plugins!.SetSecret(_pluginId!, $"{_tokenKey}:{row.Name.ToLowerInvariant()}", null);
            Refresh();
        }
    }

    [RelayCommand]
    private async Task SaveToken()
    {
        if (!Available || string.IsNullOrWhiteSpace(NewToken))
        {
            return;
        }

        var token = NewToken.Trim();
        NewToken = "";
        await Services.Jobs.Run("Save token", (_, _, _) => Services.Plugins!.SetSecret(_pluginId!, _tokenKey!, token));
        Refresh();
        Services.Notifications.Show(NotificationLevel.Success, "Token saved", "It's kept in Windows Credential Manager and only used to upload.");
    }

    [RelayCommand]
    private async Task RemoveToken()
    {
        if (Available)
        {
            await Services.Jobs.Run("Remove token", (_, _, _) => Services.Plugins!.SetSecret(_pluginId!, _tokenKey!, null));
            Refresh();
        }
    }

    /// <summary>A separate token for one repository (e.g. one owned by a friend who gave you upload access).</summary>
    [RelayCommand]
    private async Task SetRepositoryToken(RepositoryRowViewModel row)
    {
        var token = await Services.Dialogs.PromptAsync($"Token for {row.Name}",
            "Paste a token that can upload to this repository (leave empty to use your general token)", "");
        if (token is null)
        {
            return;
        }

        await Services.Jobs.Run("Save token", (_, _, _) =>
            Services.Plugins!.SetSecret(_pluginId!, $"{_tokenKey}:{row.Name.ToLowerInvariant()}", string.IsNullOrWhiteSpace(token) ? null : token.Trim()));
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

    [RelayCommand]
    private async Task ChooseFile()
    {
        var path = await Services.Dialogs.PickArchiveAsync("Choose the file to upload");
        if (path is null)
        {
            return;
        }

        FilePath = path;
        var info = await Task.Run(() => ReadModFile(path));
        if (info.Name is not null)
        {
            ModName = info.Name;
        }
        else if (ModName.Length == 0)
        {
            ModName = System.Text.RegularExpressions.Regex.Replace(Path.GetFileNameWithoutExtension(path), @"[-_ ]v?\d+(\.\d+)+$", "");
        }

        if (info.Version is not null)
        {
            Version = info.Version;
        }

        RequiresText = info.Requires.Count == 0 ? null : "Friends who install it also get: " + string.Join(", ", info.Requires);
        ResultText = null;
        ResultUrl = null;
    }

    /// <summary>Reads the name, version and requirements a mod declares about itself (manifest.json / fabric.mod.json), if any.</summary>
    public static ModFileInfo ReadModFile(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            foreach (var candidate in new[] { "manifest.json", "fabric.mod.json" })
            {
                var entry = zip.Entries.Where(e => e.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase) && e.FullName.Count(c => c == '/') <= 1)
                    .OrderBy(e => e.FullName.Length).FirstOrDefault();
                if (entry is null || entry.Length > 256 * 1024)
                {
                    continue;
                }

                using var stream = entry.Open();
                using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                var root = doc.RootElement;
                string? Str(string name) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                var requires = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("dependencies", out var deps) && deps.ValueKind == JsonValueKind.Array
                    ? deps.EnumerateArray().Where(d => d.ValueKind == JsonValueKind.String).Select(d => d.GetString()!).ToList()
                    : [];
                return new ModFileInfo(Str("name"), Str("version_number") ?? Str("version"), requires);
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or JsonException or UnauthorizedAccessException)
        {
        }

        return new ModFileInfo(null, null, []);
    }

    /// <summary>The games on the upload page: games whose modlists are setups grouped by type, others one by one.</summary>
    public static List<UploadGame> UploadGames(ModItApp core)
    {
        var result = new List<UploadGame>();
        foreach (var g in core.Library.ListGames())
        {
            var definition = GameDefinition.FromJson(g.DefinitionJson);
            var type = core.Integrations.GameTypes.FirstOrDefault(t => t.PluginId == g.PluginId && t.GameType == definition.GameType);
            var installation = core.Library.ListInstallations(g.Id).FirstOrDefault();
            var profiles = installation is null ? [] : core.Library.ListProfiles(installation.Id);
            var deployed = installation is null ? null : core.Library.FindDeployment(installation.Id)?.ProfileId;
            if (type is { ManagedFolder: not null })
            {
                // A modlist is this setup; its mods go in the profile it shows (the deployed one, else the first).
                var modlist = new UploadModlist(g.GameId, (profiles.FirstOrDefault(p => p.Id == deployed) ?? profiles.FirstOrDefault())?.Name, g.DisplayName);
                if (result.FirstOrDefault(r => r.Key == type.Key) is { } existing)
                {
                    result[result.IndexOf(existing)] = existing with { Modlists = [.. existing.Modlists, modlist] };
                }
                else
                {
                    result.Add(new UploadGame(type.Key, type.DisplayName, core.GameKey(g.GameId), type.FileTypes, [modlist]));
                }
            }
            else
            {
                result.Add(new UploadGame(GameGroupViewModel.SingleGamePrefix + g.GameId, g.DisplayName, core.GameKey(g.GameId), type?.FileTypes ?? [],
                    profiles.Select(p => new UploadModlist(g.GameId, p.Name, p.Name)).ToList()));
            }
        }

        return result.Select(r => r with { Modlists = r.Modlists.OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ToList() })
            .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private bool CanUpload => !IsUploading && SelectedRepository is not null && SelectedGame is not null && FilePath is not null &&
                              ModName.Trim().Length > 0 && Version.Trim().Length > 0;

    [RelayCommand(CanExecute = nameof(CanUpload))]
    private async Task Upload()
    {
        var repo = SelectedRepository!;
        var game = SelectedGame!;
        var modlist = AddToModlist ? SelectedModlist : null;
        var gameKey = game.GameKey;
        if (gameKey is null)
        {
            Services.Notifications.Show(NotificationLevel.Warning, "Can't upload for this game", $"{game.Name} wasn't added through a game plugin.");
            return;
        }

        if (!repo.OwnToken && !HasGeneralToken)
        {
            Services.Notifications.Show(NotificationLevel.Warning, "Add a token first", "Uploading needs a GitHub token. Paste one in the token box above.");
            return;
        }

        IsUploading = true;
        ResultText = null;
        ResultUrl = null;
        var mod = new ModToPublish(FilePath!, ModName.Trim(), Version.Trim(), string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim())
        {
            Target = repo.Name,
            FileType = SelectedFileType is { } kind && !ReferenceEquals(kind, ModsOnly) ? kind.Id : null,
        };
        try
        {
            var outcome = await Services.Jobs.Run($"Upload {mod.Name} {mod.Version}", (core, progress, ct) =>
            {
                var posted = core.Sources.Publish(_pluginId!, gameKey, mod, progress, ct);

                // Into the chosen modlist too, from the group's repository like a friend would get it (so its other
                // versions can be picked later).
                string? added = null;
                if (modlist is { Profile: { } profile })
                {
                    try
                    {
                        core.InstallFromSource(modlist.GameId, _pluginId!, posted.PackageId, posted.Version, profile, progress, ct);
                        added = modlist.Name;
                    }
                    catch (ModItException)
                    {
                        // posted all the same; it can be added from Get mods
                    }
                }

                return (posted, added);
            });
            if (outcome.Succeeded && outcome.Value is ({ } posted, var addedTo))
            {
                ResultText = $"{mod.Name} {posted.Version} is up on {repo.Name}. Friends with ModIt see it in {game.Name} under Get mods."
                             + (addedTo is not null ? $" It's in \"{addedTo}\" too." : modlist is not null ? $" It couldn't be added to \"{modlist.Name}\"; add it from Get mods." : "");
                ResultUrl = posted.Url;
                Services.Notifications.Show(NotificationLevel.Success, "Uploaded", ResultText);
                FilePath = null;
                Notes = "";
                RequiresText = null;
            }
            else
            {
                ResultText = "Upload failed: " + (outcome.Error ?? "unknown error");
            }
        }
        finally
        {
            IsUploading = false;
        }
    }
}

/// <summary>A modlist to upload for: a game (GameId) and, for a game with one folder, which of its profiles (Profile).</summary>
public sealed record UploadModlist(string GameId, string? Profile, string Name);

/// <summary>
/// A game on the upload page: one entry per game, whatever its modlists are (separate setups, or profiles of one
/// folder). GameKey is null for a folder not added through a game plugin, which can't be uploaded for.
/// </summary>
public sealed record UploadGame(string Key, string Name, string? GameKey, IReadOnlyList<GameFileType> FileTypes, IReadOnlyList<UploadModlist> Modlists);
