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

    /// <summary>Whether the current press selected a sidebar item (selection happens on press, the sidebar's own handler on release).</summary>
    private bool _sidebarSelectedByPress;

    public MainWindow()
    {
        InitializeComponent();

        // The INI popup is ready to type in, at the top of the file; keys don't reach the page behind it.
        IniText.DataContextChanged += (_, _) =>
        {
            if (IniText.DataContext is IniEditorViewModel)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    IniText.CaretIndex = 0;
                    IniText.Focus();
                }, Avalonia.Threading.DispatcherPriority.Input);
            }
        };

        // Clicking the selected sidebar item doesn't change the selection, so it's handled here: it returns to that
        // section's main page (e.g. from a game's setups back to My Games).
        AddHandler(TappedEvent, OnTapped, RoutingStrategies.Bubble, handledEventsToo: true);

        // The side tabs' click for selecting anything in the window: buttons (and toggles, checkboxes, switches), menu
        // items, tabs, list items and choices. Only right after the user's own click or key press.
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            _sidebarSelectedByPress = false; // a new press: whatever it selects, it hasn't yet
            OnInput(e.Source);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, e) => OnInput(e.Source), RoutingStrategies.Tunnel, handledEventsToo: true);
        // While the startup identity plays, a key skips it (and doesn't reach the page behind).
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (Splash.IsRunning)
            {
                Splash.Skip();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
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
        // A skin that draws its own frame replaces Windows' title bar (its border stays, for resizing and snapping);
        // the drawn outer frame resizes the window too.
        ActualThemeVariantChanged += (_, _) => ApplyWindowFrame();
        WindowFrame.PointerPressed += OnFramePressed;
        ApplyWindowFrame();

        AddHandler(MenuItem.ClickEvent, (_, _) => _clicks?.Selected(), RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(SelectingItemsControl.SelectionChangedEvent, (_, e) =>
        {
            if (e.AddedItems.Count > 0)
            {
                if (e.Source is ListBox list && list.Classes.Contains("nav"))
                {
                    _sidebarSelectedByPress = true; // the press already clicked: its release mustn't click again
                }

                _clicks?.Selected();
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>Whether the skin draws the window frame (title bar, caption buttons, outer frame) itself.</summary>
    public bool DrawsOwnFrame { get; private set; }

    private void ApplyWindowFrame()
    {
        DrawsOwnFrame = this.TryFindResource("SkinDrawsWindowFrame", ActualThemeVariant, out var value) && value is true;
        WindowDecorations = DrawsOwnFrame ? WindowDecorations.BorderOnly : WindowDecorations.Full;

        // Maximized, a window without Windows' title bar reaches a little past the screen's edges (OffScreenMargin): the
        // frame steps in by that much, so the title bar stays whole, and drops its edges, as a maximized XP window did.
        var maximized = WindowState == WindowState.Maximized;
        var frame = DrawsOwnFrame && !maximized && this.TryFindResource("WindowFrameThickness", ActualThemeVariant, out var t) && t is Thickness thickness ? thickness : default;
        WindowFrame.BorderThickness = frame;
        WindowFrame.Padding = DrawsOwnFrame && maximized ? OffScreenMargin : default;
    }

    /// <summary>The drawn frame's edges and corners resize the window, as Windows' own frame does.</summary>
    private void OnFramePressed(object? sender, PointerPressedEventArgs e)
    {
        if (!DrawsOwnFrame || e.Source != WindowFrame || WindowState != WindowState.Normal || !CanResize ||
            !e.GetCurrentPoint(WindowFrame).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (FrameEdge(e.GetPosition(WindowFrame), WindowFrame.Bounds.Size, WindowFrame.BorderThickness) is { } edge)
        {
            BeginResizeDrag(edge, e);
            e.Handled = true;
        }
    }

    /// <summary>Which edge or corner of a frame a point is on (corners take 16 px along each side), or null inside.</summary>
    public static WindowEdge? FrameEdge(Point p, Size size, Thickness frame)
    {
        const double corner = 16;
        var left = p.X < Math.Max(frame.Left, 1) || (p.X < corner && (p.Y < frame.Top || p.Y > size.Height - frame.Bottom));
        var right = p.X > size.Width - Math.Max(frame.Right, 1) || (p.X > size.Width - corner && (p.Y < frame.Top || p.Y > size.Height - frame.Bottom));
        var top = p.Y < Math.Max(frame.Top, 1) || (p.Y < corner && (p.X < frame.Left || p.X > size.Width - frame.Right));
        var bottom = p.Y > size.Height - Math.Max(frame.Bottom, 1) || (p.Y > size.Height - corner && (p.X < frame.Left || p.X > size.Width - frame.Right));
        return (top, bottom, left, right) switch
        {
            (true, _, true, _) => WindowEdge.NorthWest,
            (true, _, _, true) => WindowEdge.NorthEast,
            (_, true, true, _) => WindowEdge.SouthWest,
            (_, true, _, true) => WindowEdge.SouthEast,
            (true, _, _, _) => WindowEdge.North,
            (_, true, _, _) => WindowEdge.South,
            (_, _, true, _) => WindowEdge.West,
            (_, _, _, true) => WindowEdge.East,
            _ => null,
        };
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
            vm.SidebarClicked(item, selectedByThisClick: _sidebarSelectedByPress);
            _sidebarSelectedByPress = false;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty || change.Property == OffScreenMarginProperty)
        {
            ApplyWindowFrame();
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
