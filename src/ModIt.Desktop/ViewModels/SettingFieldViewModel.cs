using CommunityToolkit.Mvvm.ComponentModel;
using ModIt.Core;

namespace ModIt.Desktop.ViewModels;

/// <summary>
/// One game setting in a settings form: a list to pick from (memory amounts are shown as "8 GB" and limited to what
/// this PC has), a text box, or, for settings chosen only when the game was added (locked), just its value.
/// </summary>
public sealed partial class SettingFieldViewModel : ObservableObject
{
    private IReadOnlyList<string> _values;

    public SettingFieldViewModel(GameSetting setting, string? current, bool lockedNow, long? memoryBytes = null)
    {
        Key = setting.Key;
        Label = setting.Kind == "memory" ? "Memory (RAM)" : setting.Label;
        Description = setting.Description;
        IsLocked = lockedNow;
        var value = current is { Length: > 0 } ? current : setting.Default ?? "";
        var values = setting.Options.ToList();
        if (setting.Kind == "memory" && memoryBytes is long total and > 0)
        {
            // Only amounts this PC has (leaving at least 2 GB for Windows), plus whatever is set now.
            var gb = total / (1024.0 * 1024 * 1024);
            values = values.Where(v => !double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) || n <= gb - 2 || v == value).ToList();
            Note = $"This PC has {gb:0} GB of memory.";
        }

        if (values.Count > 0 && !values.Contains(value, StringComparer.Ordinal) && value.Length > 0)
        {
            values.Insert(0, value);
        }

        _values = values;
        DependsOn = setting.OptionsFrom;
        IsDynamic = setting.OptionsFrom.Count > 0;
        Choices = values.Select(v => setting.Kind == "memory" ? $"{v} GB" : v).ToList();
        SelectedIndex = Math.Max(0, values.IndexOf(value));
        Text = value;
        ValueText = setting.Kind == "memory" && value.Length > 0 ? $"{value} GB" : value.Length > 0 ? value : "not set";
    }

    public string Key { get; }

    public string Label { get; }

    public string? Description { get; }

    public string? Note { get; }

    public bool HasNote => Note is not null || Status is not null;

    public string? NoteText => Status ?? Note;

    /// <summary>Shown, not editable (e.g. a modlist's mod loader after it was made).</summary>
    public bool IsLocked { get; }

    public bool IsChoice => !IsLocked && !IsCheck && (_values.Count > 0 || IsDynamic);

    public bool IsText => !IsLocked && !IsCheck && _values.Count == 0 && !IsDynamic;

    /// <summary>A yes/no choice (only ModIt's own forms use it), e.g. a file to include when sharing.</summary>
    public bool IsCheck { get; init; }

    /// <summary>Shown beside the checkbox (e.g. the file's size).</summary>
    public string? CheckText { get; init; }

    [ObservableProperty]
    public partial bool IsChecked { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChoice), nameof(IsText))]
    public partial IReadOnlyList<string> Choices { get; set; }

    /// <summary>The options come from the game plugin and depend on these settings (e.g. loader versions for the chosen loader).</summary>
    public IReadOnlyList<string> DependsOn { get; }

    public bool IsDynamic { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNote), nameof(NoteText))]
    public partial string? Status { get; set; }

    /// <summary>
    /// Replaces a dependent setting's options (newest first). <paramref name="keep"/> stays selected (listed first if the
    /// plugin no longer lists it); otherwise the first is selected.
    /// </summary>
    public void SetOptions(IReadOnlyList<(string Value, string Label)> options, string? keep = null)
    {
        var list = options.ToList();
        if (keep is { Length: > 0 } && !list.Any(o => o.Value == keep))
        {
            list.Insert(0, (keep, keep));
        }

        _values = list.Select(o => o.Value).ToList();
        Choices = list.Select(o => o.Label).ToList();
        SelectedIndex = keep is { Length: > 0 } ? Math.Max(0, list.FindIndex(o => o.Value == keep)) : 0;
        Status = list.Count == 0 ? "No versions found for this choice; ModIt will install the newest it can." : null;
    }

    /// <summary>
    /// Loads the choices of fields that depend on others (e.g. the mod loader version on the loader and game version),
    /// now and whenever those change. <paramref name="keepCurrent"/>: keep each field's present value selected at first.
    /// </summary>
    public static void WireDynamic(IReadOnlyList<SettingFieldViewModel> fields, Func<string, IReadOnlyDictionary<string, string>, IReadOnlyList<(string Value, string Label)>> load,
        bool keepCurrent)
    {
        foreach (var dynamic in fields.Where(f => f.IsDynamic && !f.IsLocked))
        {
            var version = 0;
            var keep = keepCurrent ? dynamic.Value : null;
            async Task ReloadAsync()
            {
                var mine = ++version;
                dynamic.Status = "Looking up versions…";
                var current = fields.ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
                IReadOnlyList<(string Value, string Label)> options;
                try
                {
                    options = await Task.Run(() => load(dynamic.Key, current));
                }
                catch (Exception ex) when (ex is ModItException or IOException or InvalidOperationException)
                {
                    options = [];
                }

                if (mine == version)
                {
                    dynamic.SetOptions(options, keep);
                    keep = null; // after a dependency changes, the newest fits again
                }
            }

            foreach (var source in fields.Where(f => dynamic.DependsOn.Contains(f.Key)))
            {
                source.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName is nameof(SelectedIndex) or nameof(Text))
                    {
                        _ = ReloadAsync();
                    }
                };
            }

            _ = ReloadAsync();
        }
    }

    /// <summary>The current value as shown (e.g. "8 GB").</summary>
    public string ValueText { get; }

    [ObservableProperty]
    public partial int SelectedIndex { get; set; }

    [ObservableProperty]
    public partial string Text { get; set; }

    /// <summary>The value to save.</summary>
    public string Value => IsCheck ? (IsChecked ? "true" : "false") : _values.Count > 0 ? _values[Math.Clamp(SelectedIndex, 0, _values.Count - 1)] : (Text ?? "").Trim();

    /// <summary>The PC's total memory, for limiting memory choices.</summary>
    public static long? MachineMemoryBytes()
    {
        var total = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return total > 0 ? total : null;
    }
}
