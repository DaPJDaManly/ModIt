using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Core;
using ModIt.Desktop.Services;

namespace ModIt.Desktop.ViewModels;

/// <summary>A crash log in the reader.</summary>
public sealed record CrashLogItem(CrashReport Report)
{
    public string Label => $"{Report.Time.ToLocalTime():d MMM yyyy, HH:mm} · {Report.Title}";
}

/// <summary>The crash log reader: what a log says in short, and its full text.</summary>
public sealed partial class CrashLogPanel : ObservableObject
{
    private readonly Func<string, Task<string>> _read;

    public CrashLogPanel(IReadOnlyList<CrashLogItem> logs, Func<string, Task<string>> read)
    {
        _read = read;
        Logs = logs;
        Selected = logs[0];
    }

    public IReadOnlyList<CrashLogItem> Logs { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    public partial CrashLogItem? Selected { get; set; }

    public string? Summary => Selected?.Report.Summary;

    [ObservableProperty]
    public partial string Text { get; set; } = "";

    async partial void OnSelectedChanged(CrashLogItem? value)
    {
        Text = "Loading…";
        var text = value is null ? "" : await _read(value.Report.File);
        if (ReferenceEquals(value, Selected))
        {
            Text = text;
        }
    }
}

/// <summary>A mod another one needs that ModIt couldn't add, and where to get it.</summary>
public sealed class RequirementRowViewModel(RequirementNotInstalled missing)
{
    public PageNeed Need => missing.Need;

    public string Name => missing.Need.Name;

    public bool HasPage => missing.Need.Url is not null;

    public bool CanGet => missing.Need.PackageId is not null;
}

/// <summary>Shown after installing a mod when some mods it needs couldn't be added.</summary>
public sealed record RequirementsPanel(string Mod, ModSourceInfo Source, ObservableCollection<RequirementRowViewModel> Rows)
{
    public string Title => $"{Mod} needs {(Rows.Count == 1 ? "another mod" : $"{Rows.Count} more mods")}";

    public required string Note { get; init; }
}

/// <summary>The Overview's advice beyond deploying: tools to run again, required mods to get, and the game's crash logs.</summary>
public sealed partial class GameWorkspaceViewModel
{
    /// <summary>Counts loads of the page, so background work only touches the load it belongs to.</summary>
    private int _loadRun;

    private static DiagnosticItemViewModel Item(GameDiagnostic d, IEnumerable<GameDiagnosticAction> doable) =>
        new(d.Severity switch { "error" => NotificationLevel.Error, "warning" => NotificationLevel.Warning, _ => NotificationLevel.Info }, d.Message, d.Details,
            doable.Select((a, i) => new DiagnosticActionViewModel(a, i == 0)).ToList()) { Problem = d };

    private List<DiagnosticItemViewModel> Items(string profile, IEnumerable<GameDiagnostic> problems) =>
        problems.Where(p => !Services.Core.IsDismissed(_gameId, profile, p))
            .Select(p => Item(p, p.Actions.Where(a => Services.Core.CanApply(_gameId, profile, a)).ToList())).ToList();

    /// <summary>
    /// Once the mods' pages were read (they say what each mod needs): the reminders and missing mods again, in place of
    /// those shown when the page loaded.
    /// </summary>
    private async Task RefreshAdviceAsync(string profile)
    {
        var run = _loadRun;
        var items = await Task.Run(() => Items(profile, Services.Core.ModlistAdvice(_gameId, profile)));
        if (run != _loadRun || SelectedProfile?.Name != profile)
        {
            return;
        }

        var shown = Diagnostics.Where(d => d.Problem is { } p && ModItApp.IsAdvice(p.Code)).ToList();
        if (!shown.Select(d => (d.Message, d.Details)).SequenceEqual(items.Select(d => (d.Message, d.Details))))
        {
            var at = shown.Count > 0 ? Diagnostics.IndexOf(shown[0]) : Diagnostics.Count(d => d.IsError || d.Problem?.Code == ModItApp.LaunchProgramMissing);
            foreach (var old in shown)
            {
                Diagnostics.Remove(old);
            }

            foreach (var item in items)
            {
                Diagnostics.Insert(at++, item);
            }

            OnPropertyChanged(nameof(HasDiagnostics));
        }

        TellAboutTools(profile);
    }

    private (string Profile, HashSet<string> Messages)? _toolReminders;

    /// <summary>
    /// A new reminder to run a tool the mods can't do without (they were just installed, changed or removed) also shows as
    /// a notification, wherever the user is; opening the page only lists it.
    /// </summary>
    private void TellAboutTools(string profile)
    {
        var now = Diagnostics.Where(d => d.IsWarning && d.Problem?.Code.StartsWith(ModItApp.ToolRerunCode, StringComparison.Ordinal) == true).Select(d => d.Message).ToHashSet(StringComparer.Ordinal);
        if (_toolReminders is { } before && before.Profile == profile)
        {
            foreach (var message in now.Where(m => !before.Messages.Contains(m)))
            {
                Services.Notifications.Show(NotificationLevel.Warning, "Run a tool before you play", message);
            }
        }

        _toolReminders = (profile, now);
    }

    // ------------------------------------------------------------------ dismissed notices

    /// <summary>What the user hid in this modlist (Settings lists it, to bring back).</summary>
    public ObservableCollection<DismissedNotice> Dismissals { get; } = [];

    public bool HasDismissals => Dismissals.Count > 0;

    private void ShowDismissals()
    {
        Dismissals.Clear();
        foreach (var notice in SelectedProfile is { } p ? Services.Core.Dismissed(_gameId, p.Name) : [])
        {
            Dismissals.Add(notice);
        }

        OnPropertyChanged(nameof(HasDismissals));
    }

    [RelayCommand]
    private async Task RestoreDismissal(DismissedNotice notice)
    {
        if (SelectedProfile is { } selected
            && (await Services.Jobs.Run("Show notice again", (core, _, _) => { core.RestoreDismissed(_gameId, selected.Name, notice); return true; })).Succeeded)
        {
            await RefreshProfileAsync();
        }
    }

    // ------------------------------------------------------------------ required mods that couldn't be added

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShowingRequirements))]
    public partial RequirementsPanel? Requirements { get; set; }

    public bool IsShowingRequirements => Requirements is not null;

    private void ShowRequirements(string mod, ModSourceInfo source, RequirementsResult result)
    {
        if (result.NotInstalled.Count == 0)
        {
            return;
        }

        var siteOnly = result.NotInstalled.Any(r => r.SiteOnly);
        Requirements = new RequirementsPanel(mod, source, new ObservableCollection<RequirementRowViewModel>(result.NotInstalled.Select(r => new RequirementRowViewModel(r))))
        {
            Note = siteOnly
                ? $"{source.DisplayName} only lets your account download from its own pages. Open each page and use its download button there. The Overview keeps this list until you have them."
                : "ModIt couldn't add these by itself. The Overview keeps this list until you have them.",
        };
    }

    [RelayCommand]
    private void CloseRequirements() => Requirements = null;

    [RelayCommand]
    private void OpenRequirementPage(RequirementRowViewModel row) => OpenPage(row.Need.Url);

    [RelayCommand]
    private async Task GetRequirement(RequirementRowViewModel row)
    {
        if (Requirements is { } panel && row.Need.PackageId is { } id && await GetFromSiteAsync(row.Name, row.Need.Source, id, row.Need.Url))
        {
            panel.Rows.Remove(row);
            if (panel.Rows.Count == 0)
            {
                Requirements = null;
            }
        }
    }

    /// <summary>Adds a required mod from its site; when the site only allows downloads from its page, opens that page instead.</summary>
    private async Task<bool> GetFromSiteAsync(string name, string sourcePluginId, string packageId, string? url)
    {
        if (SelectedProfile is not { } selected)
        {
            return false;
        }

        var profile = selected.Name;
        var outcome = await Services.Jobs.Run($"Install {name}", (core, progress, ct) =>
        {
            try
            {
                core.InstallWithRequirements(_gameId, sourcePluginId, packageId, null, profile, progress, ct);
                return "";
            }
            catch (ModItException ex) when (ex.SiteOnly && url is not null)
            {
                return ex.Message;
            }
        });
        if (!outcome.Succeeded)
        {
            return false;
        }

        if (outcome.Value is { Length: > 0 } reason)
        {
            Services.Notifications.Show(NotificationLevel.Info, $"Get {name} from its page", reason);
            OpenPage(url);
            return false;
        }

        Services.Sounds.Play(UiSound.ModDownloaded);
        Services.Notifications.Show(NotificationLevel.Success, $"Installed {name}", $"Added to \"{profile}\". Deploy to apply.");
        await RefreshProfileAsync();
        return true;
    }

    private void OpenPage(string? url)
    {
        if (url is not null && url.StartsWith("https://", StringComparison.Ordinal) && Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            Services.Dialogs.OpenWebPage(url);
        }
    }

    // ------------------------------------------------------------------ crash logs

    private IReadOnlyList<CrashLogItem> _crashLogs = [];

    /// <summary>The installed crash logger's mod, when there is one: the Overview then shows its logs.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCrashLogger))]
    public partial string? CrashLogger { get; set; }

    public bool HasCrashLogger => CrashLogger is not null;

    public bool HasCrashLogs => _crashLogs.Count > 0;

    public string CrashText => _crashLogs.Count == 0 ? "No crashes logged. If the game crashes, its log shows here."
        : $"Last crash: {_crashLogs[0].Label}{(_crashLogs.Count > 1 ? $" ({_crashLogs.Count} logs)" : "")}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReadingCrash))]
    public partial CrashLogPanel? CrashPanel { get; set; }

    public bool IsReadingCrash => CrashPanel is not null;

    /// <summary>Reads the game's logs after the page has loaded: crash logs, and libraries that didn't load at the last start.</summary>
    private async Task LoadLogsAsync(string profile)
    {
        var run = _loadRun;
        GameLogs logs;
        List<DiagnosticItemViewModel> items;
        try
        {
            (logs, items) = await Task.Run(() =>
            {
                var read = Services.Core.ReadGameLogs(_gameId, profile);
                return (read, Items(profile, read.Diagnostics));
            });
        }
        catch (Exception ex) when (ex is ModItException or IOException or UnauthorizedAccessException)
        {
            return; // the logs are a help; the page works without them
        }

        if (run != _loadRun)
        {
            return;
        }

        _crashLogs = logs.Reports.Select(r => new CrashLogItem(r)).ToList();
        CrashLogger = logs.CrashLogger;
        OnPropertyChanged(nameof(HasCrashLogs));
        OnPropertyChanged(nameof(CrashText));
        // What the mods' files already say (a plugin for another game version) isn't repeated from the log.
        var shown = Diagnostics.Select(d => d.Message).ToHashSet(StringComparer.Ordinal);
        var at = 0;
        foreach (var item in items.Where(i => !shown.Contains(i.Message)))
        {
            Diagnostics.Insert(at++, item);
        }

        OnPropertyChanged(nameof(HasDiagnostics));
    }

    [RelayCommand]
    private void ReadCrashLog()
    {
        if (_crashLogs.Count > 0)
        {
            CrashPanel = new CrashLogPanel(_crashLogs, async file =>
            {
                try
                {
                    return await Task.Run(() => Services.Core.ReadGameLog(_gameId, file));
                }
                catch (Exception ex) when (ex is ModItException or IOException or UnauthorizedAccessException)
                {
                    return $"Couldn't read this log: {ex.Message}";
                }
            });
        }
    }

    [RelayCommand]
    private void CloseCrashLog() => CrashPanel = null;

    [RelayCommand]
    private async Task CopyCrashLog()
    {
        if (CrashPanel is { } panel)
        {
            await Services.Dialogs.CopyTextAsync(panel.Text);
            Services.Notifications.Show(NotificationLevel.Success, "Copied", "The crash log is on the clipboard.");
        }
    }
}
