using CommunityToolkit.Mvvm.ComponentModel;
using ModIt.Core;

namespace ModIt.Desktop.ViewModels;

/// <summary>
/// One game setting in a settings form: a list to pick from (memory amounts are shown as "8 GB" and limited to what
/// this PC has), a text box, or, for settings chosen only when the game was added (locked), just its value.
/// </summary>
public sealed partial class SettingFieldViewModel : ObservableObject
{
    private readonly IReadOnlyList<string> _values;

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
        Choices = values.Select(v => setting.Kind == "memory" ? $"{v} GB" : v).ToList();
        SelectedIndex = Math.Max(0, values.IndexOf(value));
        Text = value;
        ValueText = setting.Kind == "memory" && value.Length > 0 ? $"{value} GB" : value.Length > 0 ? value : "not set";
    }

    public string Key { get; }

    public string Label { get; }

    public string? Description { get; }

    public string? Note { get; }

    public bool HasNote => Note is not null;

    /// <summary>Shown, not editable (e.g. a modlist's mod loader after it was made).</summary>
    public bool IsLocked { get; }

    public bool IsChoice => !IsLocked && _values.Count > 0;

    public bool IsText => !IsLocked && _values.Count == 0;

    public IReadOnlyList<string> Choices { get; }

    /// <summary>The current value as shown (e.g. "8 GB").</summary>
    public string ValueText { get; }

    [ObservableProperty]
    public partial int SelectedIndex { get; set; }

    [ObservableProperty]
    public partial string Text { get; set; }

    /// <summary>The value to save.</summary>
    public string Value => _values.Count > 0 ? _values[Math.Clamp(SelectedIndex, 0, _values.Count - 1)] : (Text ?? "").Trim();

    /// <summary>The PC's total memory, for limiting memory choices.</summary>
    public static long? MachineMemoryBytes()
    {
        var total = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return total > 0 ? total : null;
    }
}
