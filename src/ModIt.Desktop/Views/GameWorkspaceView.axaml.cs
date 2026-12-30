using Avalonia.Controls;
using ModIt.Desktop.ViewModels;

namespace ModIt.Desktop.Views;

public partial class GameWorkspaceView : UserControl
{
    public GameWorkspaceView()
    {
        InitializeComponent();
        _ = new RowListDrag(PluginList, PluginDropLine, () => (DataContext as GameWorkspaceViewModel)?.PluginDrag);
        _ = new RowListDrag(ModList, ModDropLine, () => DataContext as GameWorkspaceViewModel);
    }
}
