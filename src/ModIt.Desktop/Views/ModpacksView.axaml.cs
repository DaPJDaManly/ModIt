using Avalonia.Controls;
using Avalonia.Input;

namespace ModIt.Desktop.Views;

public partial class ModpacksView : UserControl
{
    public ModpacksView() => InitializeComponent();

    private void OnRowTapped(object? sender, TappedEventArgs e) => RowClick.Toggle(sender, e);
}
