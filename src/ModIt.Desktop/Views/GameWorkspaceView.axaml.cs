using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using ModIt.Desktop.ViewModels;

namespace ModIt.Desktop.Views;

public partial class GameWorkspaceView : UserControl
{
    public GameWorkspaceView() => InitializeComponent();

    /// <summary>A click anywhere on a mod's row, other than on its buttons and switch, shows or hides its details.</summary>
    private void OnModRowTapped(object? sender, TappedEventArgs e)
    {
        foreach (var visual in (e.Source as Avalonia.Visual)?.GetSelfAndVisualAncestors() ?? [])
        {
            if (visual is Button or ToggleSwitch)
            {
                return;
            }

            if (visual is ListBoxItem row)
            {
                (row.DataContext as ModRowViewModel)?.ToggleDetailsCommand.Execute(null);
                return;
            }
        }
    }
}
