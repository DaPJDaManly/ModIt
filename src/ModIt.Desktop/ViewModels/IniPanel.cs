using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Core;
using ModIt.Desktop.Services;

namespace ModIt.Desktop.ViewModels;

/// <summary>An INI file in the Mods tab's list. <see cref="ShowsFolder"/>: its mod has another of the same name.</summary>
public sealed record IniRowViewModel(ModIni Ini, ModRowViewModel Mod, bool ShowsFolder)
{
    public string FileName => Path.GetFileName(Ini.RelPath);

    public string Folder => Path.GetDirectoryName(Ini.RelPath)?.Replace('\\', '/') is { Length: > 0 } folder ? folder : Ini.RootId;

    public string EditName => $"Edit {FileName} of {Mod.Title}";
}

/// <summary>The Mods tab's Edit INI file panel: every INI file of the modlist's mods, a search, and a popup to edit one.</summary>
public sealed partial class GameWorkspaceViewModel
{
    private IReadOnlyList<IniRowViewModel> _inis = [];

    public ObservableCollection<IniRowViewModel> VisibleInis { get; } = [];

    [ObservableProperty]
    public partial string IniSearch { get; set; } = "";

    partial void OnIniSearchChanged(string value) => ShowInis();

    public bool HasInis => _inis.Count > 0;

    public bool NoVisibleInis => VisibleInis.Count == 0;

    public string NoInisText => HasInis ? "No INI files match your search."
        : Services.Core.CanEditInis(_gameId) ? "The mods in this modlist have no INI files."
        : "INI files can't be edited here for this game.";

    private void SetInis(IReadOnlyList<ModIni> inis)
    {
        var mods = Mods.ToDictionary(m => m.Name, StringComparer.Ordinal);
        _inis = inis.Where(i => mods.ContainsKey(i.Mod)).GroupBy(i => (i.Mod, File: Path.GetFileName(i.RelPath).ToUpperInvariant()))
            .SelectMany(g => g.Select(i => new IniRowViewModel(i, mods[i.Mod], g.Count() > 1))).ToList();
        ShowInis();
    }

    private void ShowInis()
    {
        var terms = IniSearch.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = _inis.Where(i => terms.All(t => i.Ini.RelPath.Contains(t, StringComparison.OrdinalIgnoreCase)
                                                    || i.Mod.Title.Contains(t, StringComparison.OrdinalIgnoreCase) || i.Mod.Name.Contains(t, StringComparison.OrdinalIgnoreCase))).ToList();

        // Replaced in place, so the list stays where it's scrolled to after a save.
        for (var i = 0; i < shown.Count; i++)
        {
            if (i == VisibleInis.Count)
            {
                VisibleInis.Add(shown[i]);
            }
            else if (!ReferenceEquals(VisibleInis[i], shown[i]))
            {
                VisibleInis[i] = shown[i];
            }
        }

        while (VisibleInis.Count > shown.Count)
        {
            VisibleInis.RemoveAt(VisibleInis.Count - 1);
        }

        OnPropertyChanged(nameof(HasInis));
        OnPropertyChanged(nameof(NoVisibleInis));
        OnPropertyChanged(nameof(NoInisText));
    }

    [RelayCommand]
    private async Task EditIni(IniRowViewModel row)
    {
        if (SelectedProfile is not { Name: var profile })
        {
            return;
        }

        OpenedIni opened;
        try
        {
            opened = await Task.Run(() => Services.Core.OpenIni(_gameId, profile, row.Ini));
        }
        catch (Exception ex) when (ex is ModItException or IOException or UnauthorizedAccessException)
        {
            Services.Notifications.Show(NotificationLevel.Error, $"Couldn't open {row.FileName}", ex.Message);
            return;
        }

        var editor = new IniEditorViewModel(row.FileName, row.Mod.Title, opened, (from, text) => Task.Run(() => Services.Core.SaveIni(_gameId, profile, from, text)));
        await Services.Dialogs.EditIniAsync(editor);
        if (editor.WasSaved)
        {
            await RefreshProfileAsync();
            Services.Notifications.Show(NotificationLevel.Success, $"Saved {row.FileName}",
                HasPendingChanges ? "Deploy to put it in the game. Play offers that too." : "");
        }
    }

    /// <summary>Puts a mod that's in ModIt, but not in this modlist, (back) in it.</summary>
    [RelayCommand]
    private async Task AddInstalledMod()
    {
        var mods = AvailableMods.ToList();
        if (mods.Count == 0)
        {
            Services.Notifications.Show(NotificationLevel.Info, "Nothing to add", "Every installed mod is already in this modlist.");
            return;
        }

        if (await Services.Dialogs.ChooseAsync("Add an installed mod", "These mods are in ModIt, but not in this modlist.", mods.Select(m => $"{m.Name} ({m.Versions})").ToList()) is { } choice)
        {
            await AddToProfile(mods[choice]);
        }
    }
}

/// <summary>The popup that edits one INI file as plain text. Closing it with unsaved changes asks first.</summary>
public sealed partial class IniEditorViewModel(string fileName, string mod, OpenedIni opened, Func<OpenedIni, string, Task<OpenedIni>> save) : ObservableObject
{
    private readonly TaskCompletionSource _closed = new();
    private OpenedIni _opened = opened;

    public string FileName { get; } = fileName;

    public string Mod { get; } = mod;

    public string FilePath => _opened.Path;

    public string? Note { get; } = opened.Note;

    public bool HasNote => Note is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasChanges))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(SaveAndCloseCommand))]
    public partial string Text { get; set; } = opened.Text;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; set; }

    public bool HasError => Error is not null;

    /// <summary>Asking whether to close without saving.</summary>
    [ObservableProperty]
    public partial bool IsConfirming { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(SaveAndCloseCommand))]
    public partial bool IsSaving { get; set; }

    /// <summary>Line endings don't count: the text box writes its own.</summary>
    public bool HasChanges => Lines(Text) != Lines(_opened.Text);

    public bool WasSaved { get; private set; }

    public Task Closed => _closed.Task;

    private bool CanSave => HasChanges && !IsSaving;

    /// <summary>Ctrl+S: saves and stays open.</summary>
    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task Save()
    {
        IsSaving = true;
        Error = null;
        try
        {
            _opened = await save(_opened, Text);
            WasSaved = true;
        }
        catch (Exception ex) when (ex is ModItException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Error = ex.Message; // the popup stays open, so nothing typed is lost
        }
        finally
        {
            IsSaving = false;
            OnPropertyChanged(nameof(HasChanges));
            SaveCommand.NotifyCanExecuteChanged();
            SaveAndCloseCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAndClose()
    {
        await Save();
        if (!HasError && !HasChanges)
        {
            _closed.TrySetResult();
        }
    }

    [RelayCommand]
    private void Close()
    {
        if (IsSaving)
        {
            return;
        }

        if (HasChanges)
        {
            IsConfirming = true;
            return;
        }

        _closed.TrySetResult();
    }

    [RelayCommand]
    private void Discard() => _closed.TrySetResult();

    [RelayCommand]
    private void KeepEditing() => IsConfirming = false;

    private static string Lines(string? text) => (text ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
}
