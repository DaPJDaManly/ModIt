using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Core;
using ModIt.Desktop.Services;
using ModIt.Modlists;

namespace ModIt.Desktop.ViewModels;

public sealed partial class ImportRowViewModel(ImportItem item) : ObservableObject
{
    public ImportItem Item { get; } = item;

    public string Key => Item.Mod.Key;

    public string Version => Item.Mod.Version;

    public bool Enabled => Item.Mod.Enabled;

    public string Status => Item.Availability switch
    {
        ImportAvailability.InLibrary => "Already in your library",
        ImportAvailability.Download => "Will be downloaded from its source",
        _ => ProvidedFile is null ? "Needs the file from you" : $"Using {Path.GetFileName(ProvidedFile)}",
    };

    public bool NeedsFile => Item.Availability == ImportAvailability.NeedsFile;

    public string? Detail => Item.Detail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status))]
    public partial string? ProvidedFile { get; set; }
}

public sealed record ResultRow(string Key, string Version, string Outcome, string? Detail);

public sealed record DiffRow(string Key, string What)
{
    /// <summary>"Added" (only in your profile), "Removed" (only in the modlist), "VersionChanged", "EnabledChanged".</summary>
    public string Kind { get; init; } = "";

    public bool IsMissing => Kind == "Removed";

    public bool IsExtra => Kind == "Added";

    public bool IsDifferent => Kind is "VersionChanged" or "EnabledChanged";
}

public sealed record HistoryRow(string Name, int Revision, string Origin, string When, string Hash);

/// <summary>A modlist in the library: its latest revision, what it's for, and how many revisions are kept.</summary>
public sealed record ModlistLibraryItem(string ListUid, string Name, string Game, int ModCount, int Revision, int RevisionCount, string Origin, string Updated, string Document)
{
    public string Summary => $"{Game} · {(ModCount == 1 ? "1 mod" : $"{ModCount} mods")} · revision {Revision}";

    public string RevisionsText => RevisionCount == 1 ? "1 revision" : $"{RevisionCount} revisions";

    public IReadOnlyList<HistoryRow> Revisions { get; init; } = [];
}

/// <summary>Share profiles as .mwlist modlists, import them (or r2modman profiles), compare, and see history.</summary>
public sealed partial class ModlistsViewModel(AppServices services) : PageViewModel(services)
{
    public override string Title => "Modlists";

    public ObservableCollection<GameSummary> Games { get; } = [];

    public ObservableCollection<string> Profiles { get; } = [];

    [ObservableProperty]
    public partial GameSummary? SelectedGame { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand), nameof(CompareCommand))]
    public partial string? SelectedProfile { get; set; }

    partial void OnSelectedGameChanged(GameSummary? value)
    {
        Profiles.Clear();
        if (value is not null)
        {
            var installation = Services.Core.ResolveInstallation(value.GameId);
            foreach (var p in Services.Core.Library.ListProfiles(installation.Id))
            {
                Profiles.Add(p.Name);
            }
        }

        SelectedProfile = Profiles.FirstOrDefault();
        OnPropertyChanged(nameof(CanImportForeign));
        OnPropertyChanged(nameof(ForeignImportLabel));
    }

    public override async Task LoadAsync()
    {
        var (games, history) = await Task.Run(() => (GameQueries.Summaries(Services.Core), Services.Core.Modlists.History()));
        var keep = SelectedGame?.GameId;
        Games.Clear();
        foreach (var g in games)
        {
            Games.Add(g);
        }

        SelectedGame = Games.FirstOrDefault(g => g.GameId == keep) ?? Games.FirstOrDefault();
        History.Clear();
        foreach (var h in history.OrderByDescending(h => h.AddedAt))
        {
            History.Add(new HistoryRow(h.Name, h.Revision, h.Origin == "authored" ? "Shared by you" : "Imported",
                DateTimeOffset.FromUnixTimeMilliseconds(h.AddedAt).ToLocalTime().ToString("g"), h.DocHash[7..19]));
        }

        // The library: one entry per modlist, from its latest revision.
        Library.Clear();
        foreach (var group in history.GroupBy(h => h.ListUid).OrderByDescending(g => g.Max(h => h.AddedAt)))
        {
            var latest = group.OrderByDescending(h => h.Revision).First();
            Modlist? doc = null;
            try
            {
                doc = ModlistFile.Parse(System.Text.Encoding.UTF8.GetBytes(latest.Document));
            }
            catch (ModlistFormatException)
            {
            }

            Library.Add(new ModlistLibraryItem(group.Key, latest.Name, doc?.Game.DisplayName ?? latest.GameKey, doc?.Mods.Count ?? 0, latest.Revision,
                group.Count(), latest.Origin == "authored" ? "Shared by you" : "Imported", Ago.Text(DateTimeOffset.FromUnixTimeMilliseconds(group.Max(h => h.AddedAt))),
                latest.Document)
            {
                Revisions = group.OrderByDescending(h => h.Revision).Select(h => new HistoryRow(h.Name, h.Revision, h.Origin == "authored" ? "Shared by you" : "Imported",
                    DateTimeOffset.FromUnixTimeMilliseconds(h.AddedAt).ToLocalTime().ToString("g"), h.DocHash[7..19])).ToList(),
            });
        }

        OnPropertyChanged(nameof(HasLibrary));
    }

    // ------------------------------------------------------------------ library

    public ObservableCollection<ModlistLibraryItem> Library { get; } = [];

    public bool HasLibrary => Library.Count > 0;

    public override void Invoke(string action)
    {
        if (action == "import")
        {
            _ = OpenModlist();
        }
    }

    /// <summary>Review a saved modlist again and import it as a new profile.</summary>
    [RelayCommand]
    private async Task ImportStored(ModlistLibraryItem item)
    {
        var outcome = await Services.Jobs.Run("Read modlist", (core, _, _) => core.Modlists.Preview(ModlistFile.Parse(System.Text.Encoding.UTF8.GetBytes(item.Document))));
        if (outcome.Succeeded && outcome.Value is { } preview)
        {
            ShowPreview(preview);
        }
    }

    /// <summary>Compare a saved modlist with the selected profile.</summary>
    [RelayCommand]
    private async Task CompareStored(ModlistLibraryItem item)
    {
        if (SelectedGame is not { } game || SelectedProfile is not { } profile)
        {
            Services.Notifications.Show(NotificationLevel.Info, "Choose a profile", "Pick the game and profile to compare with at the top of the page.");
            return;
        }

        var outcome = await Services.Jobs.Run("Compare", (core, _, _) =>
            core.Modlists.CompareWithProfile(ModlistFile.Parse(System.Text.Encoding.UTF8.GetBytes(item.Document)), game.GameId, profile));
        if (outcome.Value is { } diff)
        {
            ShowDiff(diff, profile);
        }
    }

    /// <summary>Removes a modlist (all its revisions) from ModIt after asking. Profiles and mods made from it stay.</summary>
    [RelayCommand]
    private async Task DeleteStored(ModlistLibraryItem item)
    {
        var ok = await Services.Dialogs.ConfirmAsync($"Delete \"{item.Name}\"?",
            $"This removes the modlist and its {item.RevisionsText.ToLowerInvariant()} from ModIt. Profiles you made from it, their mods, and any .mwlist files you saved stay as they are. This can't be undone.",
            "Delete modlist", destructive: true);
        if (!ok)
        {
            return;
        }

        var outcome = await Services.Jobs.Run($"Delete {item.Name}", (core, _, _) => core.Modlists.Delete(item.ListUid));
        if (outcome.Succeeded)
        {
            Services.Notifications.Show(NotificationLevel.Success, "Modlist deleted", $"\"{item.Name}\" was removed from your modlists.");
            await LoadAsync();
        }
    }

    /// <summary>A .mwlist dropped onto the page opens like "Import…".</summary>
    public async Task OpenPathAsync(string path)
    {
        var outcome = await Services.Jobs.Run("Read modlist", (core, _, _) => core.Modlists.Preview(ModlistFile.Read(path)));
        if (outcome.Succeeded && outcome.Value is { } preview)
        {
            ShowPreview(preview);
        }
    }

    // ------------------------------------------------------------------ export

    private bool CanUseProfile => SelectedGame is not null && SelectedProfile is not null;

    [RelayCommand(CanExecute = nameof(CanUseProfile))]
    private async Task Export()
    {
        var game = SelectedGame!;
        var profile = SelectedProfile!;
        var name = await Services.Dialogs.PromptAsync("Share this profile", "Modlist name", $"{game.Name} — {profile}");
        if (name is null)
        {
            return;
        }

        var path = await Services.Dialogs.SaveFileAsync("Save modlist", Safe(name) + ModlistFile.Extension, ModlistFile.Extension);
        if (path is null)
        {
            return;
        }

        var outcome = await Services.Jobs.Run($"Export {name}", (core, _, _) => core.Modlists.Export(game.GameId, profile, path, name));
        if (outcome.Succeeded && outcome.Value is { } list)
        {
            var manual = list.Mods.Count(m => m.Files[0].Sources.Count == 0);
            Services.Notifications.Show(NotificationLevel.Success, "Modlist saved",
                $"{list.Mods.Count} mod(s), revision {list.Revision}. It contains no mod files, only where to get them." +
                (manual > 0 ? $" {manual} came from local files, so whoever imports it must provide those." : ""));
            await LoadAsync();
        }
    }

    // ------------------------------------------------------------------ import (.mwlist)

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreview))]
    public partial ImportPreview? Preview { get; set; }

    public bool HasPreview => Preview is not null;

    public ObservableCollection<ImportRowViewModel> PreviewRows { get; } = [];

    [ObservableProperty]
    public partial string ImportProfileName { get; set; } = "";

    [ObservableProperty]
    public partial string? PreviewSummary { get; set; }

    public ObservableCollection<ResultRow> Results { get; } = [];

    [RelayCommand]
    private async Task OpenModlist()
    {
        var path = await Services.Dialogs.PickFileAsync("Open a modlist", "Modlists", ["*.mwlist", "*.json", "*.zip"]);
        if (path is null)
        {
            return;
        }

        await OpenPathAsync(path);
    }

    private void ShowPreview(ImportPreview preview)
    {
        Preview = preview;
        _foreign = null;
        PreviewRows.Clear();
        foreach (var item in preview.Items)
        {
            PreviewRows.Add(new ImportRowViewModel(item));
        }

        Results.Clear();
        ImportProfileName = UniqueProfileName(preview.TargetGameId, preview.List.Name);
        var counts = preview.Items.GroupBy(i => i.Availability).ToDictionary(g => g.Key, g => g.Count());
        PreviewSummary = preview.GameProblem ??
            $"{preview.List.Name} · revision {preview.List.Revision} · {preview.List.Mode} versions · " +
            $"{counts.GetValueOrDefault(ImportAvailability.InLibrary)} in your library, {counts.GetValueOrDefault(ImportAvailability.Download)} to download, " +
            $"{counts.GetValueOrDefault(ImportAvailability.NeedsFile)} need a file from you";
    }

    [RelayCommand]
    private async Task ProvideFile(ImportRowViewModel row)
    {
        var path = await Services.Dialogs.PickArchiveAsync($"Choose the file for {row.Key} ({row.Item.File.FileName})");
        if (path is not null)
        {
            row.ProvidedFile = path;
        }
    }

    [RelayCommand]
    private void CancelImport()
    {
        Preview = null;
        _foreign = null;
        ForeignVisible = false;
        PreviewRows.Clear();
        Unavailable.Clear();
        OnPropertyChanged(nameof(HasUnavailable));
        OnPropertyChanged(nameof(UnavailableText));
    }

    [RelayCommand]
    private async Task Import()
    {
        if (Preview is not { CanImport: true } preview || string.IsNullOrWhiteSpace(ImportProfileName))
        {
            return;
        }

        var provided = PreviewRows.Where(r => r.ProvidedFile is not null).ToDictionary(r => r.Key, r => r.ProvidedFile!, StringComparer.OrdinalIgnoreCase);
        var profile = ImportProfileName.Trim();
        var outcome = await Services.Jobs.Run($"Import {preview.List.Name}", (core, progress, ct) => core.Modlists.Import(preview, profile, provided, progress, ct));
        ShowResults(outcome.Value);
    }

    private void ShowResults(ModlistImportResult? result)
    {
        if (result is null)
        {
            return;
        }

        Results.Clear();
        foreach (var r in result.Items)
        {
            Results.Add(new ResultRow(r.Key, r.Version, r.Outcome.ToString(), r.Detail));
        }

        var failed = result.Items.Count(i => i.Outcome != ImportOutcome.Installed);
        Services.Notifications.Show(failed == 0 ? NotificationLevel.Success : NotificationLevel.Warning,
            failed == 0 ? "Modlist imported" : "Modlist partly imported",
            $"Profile \"{result.ProfileName}\": {result.Items.Count - failed} of {result.Items.Count} mod(s) installed. Deploy it from the game's page.");
        Preview = null;
        ForeignVisible = false;
        PreviewRows.Clear();
        _ = LoadAsync();
    }

    // ------------------------------------------------------------------ import from another manager

    private (string Plugin, ForeignProfile Profile)? _foreign;

    [ObservableProperty]
    public partial bool ForeignVisible { get; set; }

    public ObservableCollection<string> ForeignRows { get; } = [];

    public bool CanImportForeign => SelectedGame is not null && Services.Core.Modlists.ForeignImporters(SelectedGame.GameId).Count > 0;

    public string ForeignImportLabel => SelectedGame is not null && Services.Core.Modlists.ForeignImporters(SelectedGame.GameId).FirstOrDefault() is { } s
        ? $"Import a {s.ProfileImportLabel}…"
        : "Import from another mod manager…";

    [RelayCommand]
    private async Task OpenForeign()
    {
        if (SelectedGame is not { } game || Services.Core.Modlists.ForeignImporters(game.GameId).FirstOrDefault() is not { } source)
        {
            return;
        }

        var path = await Services.Dialogs.PickFileAsync($"Choose a {source.ProfileImportLabel} for {game.Name}",
            source.ProfileImportLabel!, source.ProfileImportPatterns);
        if (path is null)
        {
            return;
        }

        var outcome = await Services.Jobs.Run("Read profile", (core, _, ct) => core.Modlists.ReadForeignProfile(game.GameId, source.PluginId, path, ct));
        if (outcome.Value is not { } profile)
        {
            return;
        }

        _foreign = (source.PluginId, profile);
        Preview = null;
        ForeignRows.Clear();
        foreach (var m in profile.Mods)
        {
            ForeignRows.Add($"{m.PackageId}{(m.Version is "" ? " (newest compatible)" : " " + m.Version)}{(m.Enabled ? "" : " (disabled)")}");
        }

        ShowUnavailable(profile.Unavailable);
        ImportProfileName = UniqueProfileName(game.GameId, profile.Name ?? "Imported");
        PreviewSummary = $"{profile.Format}: {profile.Mods.Count} mod(s). They'll be downloaded from {source.DisplayName}; your other mod manager isn't changed.";
        ForeignVisible = true;
    }

    /// <summary>Mods in the foreign profile or pack that can't be downloaded automatically.</summary>
    public ObservableCollection<UnavailableRow> Unavailable { get; } = [];

    /// <summary>Shows the mods a profile or pack can't get automatically (replacing any shown before).</summary>
    public void ShowUnavailable(IEnumerable<ModIt.Core.UnavailableMod> mods)
    {
        Unavailable.Clear();
        foreach (var u in mods)
        {
            Unavailable.Add(new UnavailableRow(u.Name, u.Reason, u.Url));
        }

        OnPropertyChanged(nameof(HasUnavailable));
        OnPropertyChanged(nameof(UnavailableText));
        OnPropertyChanged(nameof(UnavailableTitle));
    }

    public bool HasUnavailable => Unavailable.Count > 0;

    /// <summary>The same list as plain text (one mod per line: name — reason — page), to paste anywhere.</summary>
    public string UnavailableText => UnavailableList.Format(Unavailable.Select(u => (u.Name, u.Reason, u.Url)));

    [RelayCommand]
    private async Task CopyUnavailable()
    {
        await Services.Dialogs.CopyTextAsync(UnavailableText);
        Services.Notifications.Show(NotificationLevel.Info, "List copied", $"{Unavailable.Count} mod(s) with their pages, ready to paste.");
    }

    public string UnavailableTitle => Unavailable.Count == 1 ? "1 mod can't be downloaded automatically" : $"{Unavailable.Count} mods can't be downloaded automatically";

    /// <summary>Opens a mod's page (https only) so the user can download it and install it from a file.</summary>
    [RelayCommand]
    private static void OpenPage(UnavailableRow row)
    {
        if (row.Url is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
    }

    [RelayCommand]
    private async Task ImportForeign()
    {
        if (_foreign is not { } foreign || SelectedGame is not { } game || string.IsNullOrWhiteSpace(ImportProfileName))
        {
            return;
        }

        var name = ImportProfileName.Trim();
        var outcome = await Services.Jobs.Run($"Import {name}", (core, progress, ct) =>
            core.Modlists.ImportForeignProfile(game.GameId, foreign.Plugin, foreign.Profile, name, progress, ct));
        _foreign = null;
        ShowResults(outcome.Value);
    }

    // ------------------------------------------------------------------ compare

    public ObservableCollection<DiffRow> Differences { get; } = [];

    [ObservableProperty]
    public partial string? CompareSummary { get; set; }

    [RelayCommand(CanExecute = nameof(CanUseProfile))]
    private async Task Compare()
    {
        var path = await Services.Dialogs.PickFileAsync("Compare with a modlist (e.g. a friend's)", "Modlists", ["*.mwlist", "*.json", "*.zip"]);
        if (path is null)
        {
            return;
        }

        var game = SelectedGame!;
        var profile = SelectedProfile!;
        var outcome = await Services.Jobs.Run("Compare", (core, _, _) => core.Modlists.CompareWithProfile(ModlistFile.Read(path), game.GameId, profile));
        if (outcome.Value is { } diff)
        {
            ShowDiff(diff, profile);
        }
    }

    private void ShowDiff(ModlistDiff diff, string profile)
    {
        Differences.Clear();
        foreach (var d in diff.Changes)
        {
            Differences.Add(new DiffRow(d.Key, d.Change switch
            {
                ModChange.Added => "Only in your profile",
                ModChange.Removed => "Only in the modlist",
                ModChange.VersionChanged => $"Modlist has {d.OldVersion}, you have {d.NewVersion}",
                _ => $"{(d.OldEnabled == true ? "Enabled" : "Disabled")} in the modlist, {(d.NewEnabled == true ? "enabled" : "disabled")} for you",
            }) { Kind = d.Change.ToString() });
        }

        CompareSummary = diff.Identical ? $"\"{profile}\" matches the modlist exactly." :
            $"{diff.Changes.Count} difference(s){(diff.OrderChanged ? "; the priority order also differs" : "")}. For multiplayer, everyone usually needs the same mods that change gameplay.";
    }

    // ------------------------------------------------------------------ history

    public ObservableCollection<HistoryRow> History { get; } = [];

    private string UniqueProfileName(string? gameId, string wanted)
    {
        var name = wanted.Length > 60 ? wanted[..60] : wanted;
        if (gameId is null)
        {
            return name;
        }

        var existing = Services.Core.Library.ListProfiles(Services.Core.ResolveInstallation(gameId).Id).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidate = name;
        for (var i = 2; existing.Contains(candidate); i++)
        {
            candidate = $"{name} ({i})";
        }

        return candidate;
    }

    private static string Safe(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
}

/// <summary>A mod that won't be downloaded, why, and where to get it.</summary>
public sealed record UnavailableRow(string Name, string Reason, string? Url)
{
    public bool HasUrl => Url is not null;

    public string Site => Url is not null && Uri.TryCreate(Url, UriKind.Absolute, out var u) ? u.Host : "";
}
