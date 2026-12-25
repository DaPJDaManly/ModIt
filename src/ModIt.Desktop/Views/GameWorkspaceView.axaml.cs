using Avalonia.Controls;
using Avalonia.Input;

namespace ModIt.Desktop.Views;

public partial class GameWorkspaceView : UserControl
{
    public GameWorkspaceView() => InitializeComponent();

    private void OnRowTapped(object? sender, TappedEventArgs e) => RowClick.Toggle(sender, e);
}
