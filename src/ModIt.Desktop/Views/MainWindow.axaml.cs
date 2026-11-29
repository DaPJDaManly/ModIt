using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ModIt.Desktop.ViewModels;

namespace ModIt.Desktop.Views;

public partial class MainWindow : Window
{
    /// <summary>Below this width the sidebar shows icons only, so pages keep room to breathe.</summary>
    public const double NarrowWidth = 1120;

    public MainWindow()
    {
        InitializeComponent();

        // Clicking the selected sidebar item doesn't change the selection, so it's handled here: it returns to that
        // section's main page (e.g. from a game's setups back to My Games).
        AddHandler(TappedEvent, OnTapped, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Visual source && source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { DataContext: NavItem item } &&
            source.FindAncestorOfType<ListBox>() is { } list && list.Classes.Contains("nav") && DataContext is MainWindowViewModel vm)
        {
            vm.SidebarClicked(item);
        }
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (DataContext is MainWindowViewModel vm)
        {
            vm.IsNarrow = e.NewSize.Width < NarrowWidth;
        }
    }
}
