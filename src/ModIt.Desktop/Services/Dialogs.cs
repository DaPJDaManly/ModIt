using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ModIt.Desktop.Services;

/// <summary>Everything view models need from the user interactively. Faked in tests.</summary>
public interface IDialogService
{
    Task<string?> PickArchiveAsync(string title);

    Task<string?> PickFolderAsync(string title);

    Task<bool> ConfirmAsync(string title, string message, string confirmText, bool destructive = false);

    Task<string?> PromptAsync(string title, string label, string initialValue = "");

    /// <summary>Lets the user pick one of several options. Returns the index, or null if cancelled.</summary>
    Task<int?> ChooseAsync(string title, string message, IReadOnlyList<string> options, int selected = 0);

    Task<string?> PickFileAsync(string title, string filterName, IReadOnlyList<string> patterns);

    Task<string?> SaveFileAsync(string title, string suggestedName, string extension);

    /// <summary>Puts text on the clipboard.</summary>
    Task CopyTextAsync(string text) => Task.CompletedTask;

    /// <summary>Reads the clipboard's text. Only called when the user clicks a button that says it pastes (e.g. Paste code).</summary>
    Task<string?> PasteTextAsync() => Task.FromResult<string?>(null);

    /// <summary>Shows the What's New window; returns when it's closed.</summary>
    Task ShowWhatsNewAsync(ViewModels.WhatsNewViewModel whatsNew) => Task.CompletedTask;

    /// <summary>Shows the popup that edits an INI file; returns when it's closed.</summary>
    Task EditIniAsync(ViewModels.IniEditorViewModel editor) => Task.CompletedTask;

    /// <summary>Shows information with one button (e.g. "Got it"); returns when it's closed.</summary>
    Task ShowInfoAsync(string title, string message, string buttonText) => Task.CompletedTask;

    /// <summary>Starts a program (a tool the person chose to run).</summary>
    void StartProgram(ModIt.Core.ToolCommand command)
    {
    }

    /// <summary>Opens an https page in the browser.</summary>
    void OpenWebPage(string url)
    {
    }

    /// <summary>Shows a folder in File Explorer.</summary>
    void OpenFolder(string path)
    {
    }

    /// <summary>Shows a form with several settings at once; true when the user saves (the fields then hold the new values).</summary>
    Task<bool> EditSettingsAsync(string title, string? message, IReadOnlyList<ViewModels.SettingFieldViewModel> fields) => Task.FromResult(true);
}

/// <summary>A modal dialog shown as an overlay inside the main window.</summary>
public sealed partial class DialogViewModel : ObservableObject
{
    private readonly TaskCompletionSource<string?> _result = new();

    public required string Title { get; init; }

    public string? Message { get; init; }

    public string? InputLabel { get; init; }

    public bool HasInput => InputLabel is not null;

    public required string ConfirmText { get; init; }

    public bool Destructive { get; init; }

    [ObservableProperty]
    public partial string Input { get; set; } = "";

    /// <summary>A form of settings, edited in place.</summary>
    public IReadOnlyList<ViewModels.SettingFieldViewModel> Fields { get; init; } = [];

    public bool HasFields => Fields.Count > 0;

    /// <summary>A wider dialog for forms.</summary>
    public double Width => HasFields ? 640 : 500;

    public IReadOnlyList<string> Options { get; init; } = [];

    public bool HasOptions => Options.Count > 0;

    /// <summary>Just information (e.g. what's new): one button, no Cancel.</summary>
    public bool InfoOnly { get; init; }

    [ObservableProperty]
    public partial int SelectedOption { get; set; }

    public Task<string?> Result => _result.Task;

    [RelayCommand]
    private void Confirm()
    {
        if (HasInput && string.IsNullOrWhiteSpace(Input))
        {
            return;
        }

        if (HasOptions)
        {
            _result.TrySetResult(SelectedOption >= 0 ? SelectedOption.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
            return;
        }

        _result.TrySetResult(HasInput ? Input.Trim() : "ok");
    }

    [RelayCommand]
    private void Cancel() => _result.TrySetResult(null);
}

/// <summary>Hosts at most one overlay dialog at a time (queued if several are requested).</summary>
public sealed partial class DialogHost : ObservableObject
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    [ObservableProperty]
    public partial DialogViewModel? Current { get; set; }

    public async Task<string?> ShowAsync(DialogViewModel dialog)
    {
        await _gate.WaitAsync();
        try
        {
            Current = dialog;
            return await dialog.Result;
        }
        finally
        {
            Current = null;
            _gate.Release();
        }
    }

    /// <summary>A mod's FOMOD installer wizard, while it's open (one dialog at a time, like the others).</summary>
    [ObservableProperty]
    public partial ViewModels.FomodWizardViewModel? Fomod { get; set; }

    /// <summary>Shows an installer wizard; true when the user chose Install.</summary>
    public async Task<bool> ShowFomodAsync(ViewModels.FomodWizardViewModel wizard)
    {
        await _gate.WaitAsync();
        try
        {
            Fomod = wizard;
            return await wizard.Result;
        }
        finally
        {
            Fomod = null;
            _gate.Release();
        }
    }

    /// <summary>The popup that edits an INI file, while it's open (one dialog at a time, like the others).</summary>
    [ObservableProperty]
    public partial ViewModels.IniEditorViewModel? Ini { get; set; }

    public async Task EditIniAsync(ViewModels.IniEditorViewModel editor)
    {
        await _gate.WaitAsync();
        try
        {
            Ini = editor;
            await editor.Closed;
        }
        finally
        {
            Ini = null;
            _gate.Release();
        }
    }

    /// <summary>The What's New window, while it's open (one dialog at a time, like the others).</summary>
    [ObservableProperty]
    public partial ViewModels.WhatsNewViewModel? WhatsNew { get; set; }

    public async Task ShowWhatsNewAsync(ViewModels.WhatsNewViewModel whatsNew)
    {
        await _gate.WaitAsync();
        try
        {
            WhatsNew = whatsNew;
            await whatsNew.Closed;
        }
        finally
        {
            WhatsNew = null;
            _gate.Release();
        }
    }
}
