using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Core;
using ModIt.Desktop.Services;
using ModIt.Installation;
using ModIt.Storage;

namespace ModIt.Desktop.ViewModels;

public sealed record WorkspaceSection(string Id, string Title, string IconKey);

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
public sealed partial class BrowseItemViewModel(ModIt.Core.SourcePackage package, bool installed) : ObservableObject
{
    public string PackageId => package.PackageId;

    public string Name => package.Name.Replace('_', ' ');

    public string Owner => package.Owner;

    public string? Summary => package.Summary;

    public string Version => package.LatestVersion;

    public string DownloadsText => package.Downloads switch
    {
        >= 1_000_000 => $"{package.Downloads / 1_000_000.0:0.#}M downloads",
        >= 1_000 => $"{package.Downloads / 1_000.0:0.#}k downloads",
        _ => $"{package.Downloads} downloads",
    };

    /// <summary>Only categories the community itself assigned; ModIt doesn't guess client/server compatibility.</summary>
    public bool IsClientSide => package.Categories.Contains("Client-side", StringComparer.OrdinalIgnoreCase);

    public bool IsServerSide => package.Categories.Contains("Server-side", StringComparer.OrdinalIgnoreCase);

    public bool Deprecated => package.Deprecated;

    public string? WebsiteUrl => package.WebsiteUrl;

    [ObservableProperty]
    public partial bool Installed { get; set; } = installed;
}

/// <summary>One mod in the selected profile, in priority order (later rows win file conflicts).</summary>
public sealed partial class ModRowViewModel : ObservableObject
{
    private readonly GameWorkspaceViewModel _owner;
    private bool _loading = true;

    public ModRowViewModel(GameWorkspaceViewModel owner, ProfileModRow row, int index)
    {
        _owner = owner;
        Name = row.ModName;
        Version = row.Version;
        Position = index + 1;
        Enabled = row.Enabled;
        _loading = false;
    }

    public string Name { get; }

    public string Version { get; }

    public int Position { get; }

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

    public GameWorkspaceViewModel(AppServices services, string gameId) : base(services)
    {
        _gameId = gameId;
        SelectedSection = Sections[0];
    }

    public override string Title => DisplayName;

    public string GameId => _gameId;

    [ObservableProperty]
    public partial string DisplayName { get; set; } = "";

    [ObservableProperty]
    public partial string InstallPath { get; set; } = "";

    [ObservableProperty]
    public partial string Kind { get; set; } = "";

    private static readonly WorkspaceSection BrowseSection = new("browse", "Browse", "IconDownloads");

    public ObservableCollection<WorkspaceSection> Sections { get; } =
    [
        new("overview", "Overview", "IconHome"),
        new("mods", "Mods", "IconLayers"),
        new("files", "Files & conflicts", "IconModlists"),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOverview), nameof(IsMods), nameof(IsFiles), nameof(IsBrowse), nameof(IsLoadOrder))]
    public partial WorkspaceSection SelectedSection { get; set; }

    public bool IsOverview => SelectedSection.Id == "overview";

    public bool IsMods => SelectedSection.Id == "mods";

    public bool IsFiles => SelectedSection.Id == "files";

    public bool IsBrowse => SelectedSection.Id == "browse";

    public bool IsLoadOrder => SelectedSection.Id == "loadorder";

    private static readonly WorkspaceSection LoadOrderSection = new("loadorder", "Load order", "IconLayers");

    /// <summary>Load order decided by the game plugin (for games that have one), lowest first.</summary>
    public ObservableCollection<string> LoadOrder { get; } = [];

    /// <summary>Problems and notes reported by the game plugin for the selected profile.</summary>
    public ObservableCollection<Services.NotificationItem> Diagnostics { get; } = [];

    public bool HasDiagnostics => Diagnostics.Count > 0;

    partial void OnSelectedSectionChanged(WorkspaceSection value)
    {
        if (value.Id == "browse" && BrowseResults.Count == 0 && !IsSearching)
        {
            _ = SearchAsync();
        }
    }

    // ------------------------------------------------------------------ launch

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPlay))]
    public partial string? LaunchUri { get; set; }

    public bool CanPlay => LaunchUri is not null;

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

    private void RefreshSettings()
    {
        var type = GameType();
        var values = Services.Core.SettingsOf(_gameId);
        SettingsSummary = type is { Settings.Count: > 0 }
            ? string.Join(" · ", type.Settings.Select(s => $"{s.Label}: {values.GetValueOrDefault(s.Key, "not set")}"))
            : null;
    }

    [RelayCommand]
    private async Task ChangeSettings()
    {
        if (GameType() is not { } type)
        {
            return;
        }

        var settings = await GamesViewModel.AskSettingsAsync(Services, type, Services.Core.SettingsOf(_gameId));
        if (settings is null)
        {
            return;
        }

        var outcome = await Services.Jobs.Run("Change game settings", (core, _, _) =>
        {
            core.UpdateGameSettings(_gameId, settings);
            return true;
        });
        if (outcome.Succeeded)
        {
            RefreshSettings();
            BrowseResults.Clear();
            Services.Notifications.Show(NotificationLevel.Success, "Settings saved", "New searches and installs use the new settings. Mods you already have aren't changed.");
        }
    }

    [RelayCommand]
    private async Task Play()
    {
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
                if (HasPendingChanges)
                {
                    return; // deploy failed; its error is already shown
                }
            }
        }

        var outcome = await Services.Jobs.Run($"Start {DisplayName}", (core, _, _) => core.Launch(_gameId));
        if (outcome.Succeeded)
        {
            Services.Notifications.Show(NotificationLevel.Info, $"Starting {DisplayName}", "The game is starting through Steam.");
        }
    }

    // ------------------------------------------------------------------ browse (mod sources)

    private ModIt.Core.ModSourceInfo? _source => SelectedSource;

    /// <summary>Mod sources for this game: game-specific ones first, then ones that serve every game (e.g. group mods).</summary>
    public ObservableCollection<ModIt.Core.ModSourceInfo> BrowseSources { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SourceName), nameof(CanPostMod), nameof(HasSeveralSources))]
    public partial ModIt.Core.ModSourceInfo? SelectedSource { get; set; }

    public bool HasSeveralSources => BrowseSources.Count > 1;

    public bool CanPostMod => SelectedSource?.CanPublish == true;

    partial void OnSelectedSourceChanged(ModIt.Core.ModSourceInfo? value)
    {
        BrowseResults.Clear();
        if (value is not null && IsBrowse)
        {
            _ = SearchAsync();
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

    private async Task SearchAsync()
    {
        if (_source is not { } source || Services.Core.GameKey(_gameId) is not { } gameKey)
        {
            return;
        }

        IsSearching = true;
        BrowseStatus = BrowseResults.Count == 0 && SearchText.Length == 0 ? $"Loading {source.DisplayName}…" : "Searching…";
        var query = SearchText;
        try
        {
            var (packages, installed) = await Task.Run(() =>
            {
                var found = Services.Core.Sources.Search(source.PluginId, gameKey, query, 100, CancellationToken.None, Services.Core.SettingsOf(_gameId));
                var game = Services.Core.ResolveGame(_gameId);
                var names = Services.Core.Library.ListMods(game.Id).Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                return (found, names);
            });
            BrowseResults.Clear();
            foreach (var p in packages.Where(p => !p.Nsfw))
            {
                BrowseResults.Add(new BrowseItemViewModel(p, installed.Contains(p.PackageId)));
            }

            BrowseStatus = BrowseResults.Count == 0 ? "No mods found." : null;
        }
        catch (Exception ex)
        {
            BrowseStatus = $"Couldn't load {source.DisplayName}: {ex.Message}";
        }
        finally
        {
            IsSearching = false;
        }
    }

    /// <summary>Posts a mod file to the selected source (e.g. the group's GitHub repository). It becomes visible to everyone who can see that source.</summary>
    [RelayCommand]
    private async Task PostMod()
    {
        if (SelectedSource is not { CanPublish: true } source || Services.Core.GameKey(_gameId) is not { } gameKey)
        {
            return;
        }

        var file = await Services.Dialogs.PickArchiveAsync($"Choose the mod file to post to {source.DisplayName}");
        if (file is null)
        {
            return;
        }

        var name = await Services.Dialogs.PromptAsync("Post a mod", "Mod name", Path.GetFileNameWithoutExtension(file));
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var version = await Services.Dialogs.PromptAsync("Post a mod", $"Version of {name} (e.g. 1.0.0)", "1.0.0");
        if (string.IsNullOrWhiteSpace(version))
        {
            return;
        }

        var notes = await Services.Dialogs.PromptAsync("Post a mod", "What's in this version? (optional)", "");
        if (notes is null)
        {
            return;
        }

        if (!await Services.Dialogs.ConfirmAsync("Post this mod?",
                $"{name} {version} ({Path.GetFileName(file)}) will be posted to {source.DisplayName} for {DisplayName}. " +
                "Anyone who can see that place can download it. Only post mods you made or may share.", "Post"))
        {
            return;
        }

        var outcome = await Services.Jobs.Run($"Post {name} {version}", (core, progress, ct) =>
            core.Sources.Publish(source.PluginId, gameKey, new ModIt.Core.ModToPublish(file, name.Trim(), version.Trim(), string.IsNullOrWhiteSpace(notes) ? null : notes.Trim()), progress, ct));
        if (outcome.Succeeded && outcome.Value is { } posted)
        {
            Services.Notifications.Show(NotificationLevel.Success, "Mod posted", $"{name} {posted.Version} is posted{(posted.Url is null ? "" : $" at {posted.Url}")}.");
            await SearchAsync();
        }
    }

    [RelayCommand]
    private async Task InstallPackage(BrowseItemViewModel item)
    {
        if (_source is not { } source)
        {
            return;
        }

        if (SelectedProfile is null)
        {
            var created = await Services.Jobs.Run("Create profile", (core, _, _) => core.CreateProfile(_gameId, "Default"));
            if (!created.Succeeded)
            {
                return;
            }

            await LoadAsync();
        }

        var profile = SelectedProfile!.Name;
        var outcome = await Services.Jobs.Run($"Install {item.Name}", (core, progress, ct) =>
            core.InstallFromSource(_gameId, source.PluginId, item.PackageId, null, profile, progress, ct));
        if (outcome.Succeeded && outcome.Value is { } result)
        {
            var deps = result.Steps.Count(s => s.Dependency);
            var downloaded = result.Steps.Count(s => !s.AlreadyInstalled);
            Services.Notifications.Show(NotificationLevel.Success, $"Installed {item.Name}",
                $"{downloaded} download(s){(deps > 0 ? $", including {deps} required mod(s)" : "")}. Added to \"{profile}\" — deploy to apply.");
            item.Installed = true;
            await RefreshProfileAsync();
        }
    }

    public ObservableCollection<ProfileRow> Profiles { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProfile), nameof(SelectedProfileIsDeployed))]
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
    public partial ModRowViewModel? SelectedMod { get; set; }

    [ObservableProperty]
    public partial int EnabledCount { get; set; }

    [ObservableProperty]
    public partial int DeployedFileCount { get; set; }

    [ObservableProperty]
    public partial int OriginalsBackedUp { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingChanges), nameof(StatusText))]
    public partial int PendingCount { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial int UnchangedCount { get; set; }

    public bool HasPendingChanges => PendingCount > 0;

    public string StatusText => SelectedProfile is null
        ? "Create a profile to start managing mods."
        : HasPendingChanges
            ? $"{PendingCount:N0} change(s) not deployed yet — the game folder doesn't match \"{SelectedProfile.Name}\"."
            : SelectedProfileIsDeployed ? $"Up to date. {UnchangedCount:N0} file(s) deployed." : "Nothing to deploy.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeployCommand), nameof(PurgeCommand), nameof(VerifyCommand))]
    public partial bool IsBusy { get; set; }

    private bool _suppressProfileReload;

    partial void OnSelectedProfileChanged(ProfileRow? value)
    {
        if (!_suppressProfileReload)
        {
            _ = RefreshProfileAsync();
        }
    }

    public override async Task LoadAsync()
    {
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
        RefreshSettings();

        // Sections contributed by available mod sources.
        var available = Services.Core.GameKey(_gameId) is { } key
            ? Services.Core.Sources.SourcesFor(key).OrderBy(s => s.GameKey == "*").ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        var keepSource = SelectedSource?.PluginId;
        BrowseSources.Clear();
        foreach (var s in available)
        {
            BrowseSources.Add(s);
        }

        SelectedSource = available.FirstOrDefault(s => s.PluginId == keepSource) ?? available.FirstOrDefault();
        OnPropertyChanged(nameof(HasSeveralSources));
        if (_source is not null && !Sections.Contains(BrowseSection))
        {
            Sections.Insert(2, BrowseSection);
        }
        else if (_source is null && Sections.Contains(BrowseSection))
        {
            if (SelectedSection == BrowseSection)
            {
                SelectedSection = Sections[0];
            }

            Sections.Remove(BrowseSection);
        }

        var keep = SelectedProfile?.Name ?? data.deployedName;
        _suppressProfileReload = true;
        Profiles.Clear();
        foreach (var p in data.profiles)
        {
            Profiles.Add(p);
        }

        SelectedProfile = Profiles.FirstOrDefault(p => p.Name == keep) ?? Profiles.FirstOrDefault();
        _suppressProfileReload = false;
        await RefreshProfileAsync();
    }

    /// <summary>Reloads the selected profile's mods, the installed-but-unused mods, and the pending deployment plan.</summary>
    public async Task RefreshProfileAsync()
    {
        var profile = SelectedProfile;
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
            var deployedFiles = core.Library.GetDeployedFiles(inst.Id).Count;
            var originals = core.Library.GetBaselines(inst.Id).Count;
            var names = rows.ToDictionary(r => r.StagingUid, r => r.ModName);
            return (rows, available, preview, deployedFiles, originals, names);
        });

        if (!ReferenceEquals(profile, SelectedProfile))
        {
            return; // selection changed while loading; a newer refresh is on its way
        }

        Mods.Clear();
        for (var i = 0; i < data.rows.Count; i++)
        {
            Mods.Add(new ModRowViewModel(this, data.rows[i], i));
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
        LoadOrder.Clear();
        Diagnostics.Clear();
        foreach (var (plugin, index) in (data.preview?.Generated?.Order ?? []).Select((p, i) => (p, i)))
        {
            LoadOrder.Add($"{index:X2}  {plugin}");
        }

        foreach (var d in data.preview?.Generated?.Diagnostics ?? [])
        {
            var level = d.Severity switch { "error" => NotificationLevel.Error, "warning" => NotificationLevel.Warning, _ => NotificationLevel.Info };
            Diagnostics.Add(new NotificationItem(level, d.Code, d.Message, DateTimeOffset.Now));
        }

        OnPropertyChanged(nameof(HasDiagnostics));
        if (LoadOrder.Count > 0 && !Sections.Contains(LoadOrderSection))
        {
            Sections.Insert(Math.Min(2, Sections.Count), LoadOrderSection);
        }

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

        var outcome = await Services.Jobs.Run("Create profile", (core, _, _) => core.CreateProfile(_gameId, name));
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

        var result = await ModActions.InstallArchive(Services, _gameId, file);
        if (result is not null)
        {
            await Services.Jobs.Run("Add to profile", (core, _, _) => core.AddModToProfile(_gameId, profile.Name, result.Mod.Name));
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

        await Services.Jobs.Run($"Reorder {mod.Name}", (core, _, _) => core.MoveMod(_gameId, profile.Name, mod.Name, target));
        await RefreshProfileAsync();
        SelectedMod = Mods.FirstOrDefault(m => m.Name == mod.Name);
    }

    internal async Task SetEnabledAsync(ModRowViewModel mod, bool enabled)
    {
        if (SelectedProfile is not { } profile)
        {
            return;
        }

        await Services.Jobs.Run($"{(enabled ? "Enable" : "Disable")} {mod.Name}", (core, _, _) => core.SetModEnabled(_gameId, profile.Name, mod.Name, enabled));
        await RefreshProfileAsync();
    }

    // ------------------------------------------------------------------ deployment commands

    private bool CanDeploy => SelectedProfile is not null && !IsBusy;

    private bool CanRunMaintenance => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanDeploy))]
    private async Task Deploy()
    {
        if (SelectedProfile is not { } profile)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var outcome = await Services.Jobs.Run($"Deploy {profile.Name}", (core, progress, ct) => core.Deploy(_gameId, profile.Name, progress, ct));
            if (outcome.Succeeded && outcome.Value is { } r)
            {
                ReportDeployment($"Deployed \"{profile.Name}\"", r);
            }

            await LoadAsync();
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
            $"Every file ModIt deployed into {InstallPath} will be removed and every original file it replaced will be restored. " +
            "Your profiles and installed mods are kept, so you can deploy again at any time.",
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

    [RelayCommand]
    private void Back() => Services.Navigator.GoToGames();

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
