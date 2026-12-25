using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using ModIt.Desktop.ViewModels;

namespace ModIt.Desktop.Views;

/// <summary>A click anywhere on an expandable row, other than on its own controls, shows or hides its details.</summary>
internal static class RowClick
{
    /// <summary>Handles Tapped and DoubleTapped (a quick second click) on the list that holds the rows.</summary>
    public static void Toggle(object? list, TappedEventArgs e)
    {
        if (e.Source is not Visual source)
        {
            return;
        }

        foreach (var visual in source.GetSelfAndVisualAncestors())
        {
            if (visual is Button or ToggleSwitch or ComboBox)
            {
                return;
            }

            if (ReferenceEquals(visual, list))
            {
                var row = (source as StyledElement)?.DataContext switch
                {
                    ExpandableRow r => r,
                    PackItemViewModel pack => pack.Item,
                    _ => null,
                };
                row?.ToggleDetailsCommand.Execute(null);
                return;
            }
        }
    }
}
