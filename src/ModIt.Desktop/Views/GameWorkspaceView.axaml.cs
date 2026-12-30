using Avalonia.Controls;
using Avalonia.Input;

namespace ModIt.Desktop.Views;

public partial class GameWorkspaceView : UserControl
{
    private readonly PluginListDrag _pluginDrag;

    public GameWorkspaceView()
    {
        InitializeComponent();
        _pluginDrag = new PluginListDrag(PluginList, PluginDropLine);
    }

    private void OnRowTapped(object? sender, TappedEventArgs e) => RowClick.Toggle(sender, e);

    /// <summary>A plain click opens a plugin's row; picking several or dragging doesn't.</summary>
    private void OnPluginTapped(object? sender, TappedEventArgs e)
    {
        if (!_pluginDrag.SuppressClick)
        {
            RowClick.Toggle(sender, e);
        }
    }
}
