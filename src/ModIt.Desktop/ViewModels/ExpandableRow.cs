using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ModIt.Desktop.ViewModels;

/// <summary>
/// A mod or pack in a list: just its icon, name and main action until it's clicked, then its description, details and
/// other buttons until it's clicked again. Rows start collapsed.
/// </summary>
public abstract partial class ExpandableRow : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IconSize), nameof(ExpandTip), nameof(ExpandName))]
    public partial bool IsExpanded { get; set; }

    /// <summary>What the row is called on screen.</summary>
    protected abstract string RowName { get; }

    protected virtual double ExpandedIconSize => 56;

    public double IconSize => IsExpanded ? ExpandedIconSize : 32;

    public string ExpandTip => IsExpanded ? "Hide details" : "Show details";

    public string ExpandName => $"{ExpandTip} of {RowName}";

    [RelayCommand]
    private void ToggleDetails() => IsExpanded = !IsExpanded;
}
