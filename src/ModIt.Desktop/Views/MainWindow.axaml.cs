using Avalonia.Controls;
using ModIt.Desktop.ViewModels;

namespace ModIt.Desktop.Views;

public partial class MainWindow : Window
{
    /// <summary>Below this width the sidebar shows icons only, so pages keep room to breathe.</summary>
    public const double NarrowWidth = 1120;

    public MainWindow() => InitializeComponent();

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (DataContext is MainWindowViewModel vm)
        {
            vm.IsNarrow = e.NewSize.Width < NarrowWidth;
        }
    }
}
