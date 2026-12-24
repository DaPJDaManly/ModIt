using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using ModIt.Desktop.Services;
using ModIt.Desktop.ViewModels;

namespace ModIt.Desktop.Views;

public partial class MainWindow : Window
{
    /// <summary>Below this width the sidebar shows icons only, so pages keep room to breathe.</summary>
    public const double NarrowWidth = 1120;

    private ClickFeedback? _clicks;

    public MainWindow()
    {
        InitializeComponent();

        // Clicking the selected sidebar item doesn't change the selection, so it's handled here: it returns to that
        // section's main page (e.g. from a game's setups back to My Games).
        AddHandler(TappedEvent, OnTapped, RoutingStrategies.Bubble, handledEventsToo: true);

        // The side tabs' click for selecting anything in the window: buttons (and toggles, checkboxes, switches), menu
        // items, tabs, list items and choices. Only right after the user's own click or key press.
        AddHandler(PointerPressedEvent, (_, e) => OnInput(e.Source), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, e) => OnInput(e.Source), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Space or Key.Up or Key.Down or Key.Left or Key.Right)
            {
                OnInput(e.Source);
            }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is not RepeatButton && (e.Source as Visual)?.FindAncestorOfType<ScrollBar>() is null)
            {
                _clicks?.Selected();
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(MenuItem.ClickEvent, (_, _) => _clicks?.Selected(), RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(SelectingItemsControl.SelectionChangedEvent, (_, e) =>
        {
            if (e.AddedItems.Count > 0)
            {
                _clicks?.Selected();
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>A click or key press counts as the user's, except in text boxes (typing isn't selecting).</summary>
    private void OnInput(object? source)
    {
        if (source is Visual visual && (visual is TextBox || visual.FindAncestorOfType<TextBox>() is not null))
        {
            return;
        }

        _clicks?.Input();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _clicks = DataContext is MainWindowViewModel vm ? new ClickFeedback(vm.Services.Sounds) : null;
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
