using Avalonia.Controls;
using Avalonia.Input;
using ModIt.Desktop.ViewModels;

namespace ModIt.Desktop.Views;

public partial class GameWorkspaceView : UserControl
{
    private readonly RowListDrag _pluginDrag;
    private readonly RowListDrag _modDrag;

    public GameWorkspaceView()
    {
        InitializeComponent();
        _pluginDrag = new RowListDrag(PluginList, PluginDropLine, () => (DataContext as GameWorkspaceViewModel)?.PluginDrag);
        _modDrag = new RowListDrag(ModList, ModDropLine, () => DataContext as GameWorkspaceViewModel);
    }

    private void OnRowTapped(object? sender, TappedEventArgs e) => RowClick.Toggle(sender, e);

    /// <summary>A plain click opens a mod's or plugin's row; picking several or dragging doesn't.</summary>
    private void OnPickableRowTapped(object? sender, TappedEventArgs e)
    {
        if (!(ReferenceEquals(sender, ModList) ? _modDrag : _pluginDrag).SuppressClick)
        {
            RowClick.Toggle(sender, e);
        }
    }
}
