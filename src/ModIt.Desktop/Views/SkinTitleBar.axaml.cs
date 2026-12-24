using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace ModIt.Desktop.Views;

/// <summary>
/// A skin's own title bar (see SkinTitleBar.axaml). The buttons act on the window they're in; the bar moves it with
/// Windows' own move (so snapping works) and double-click maximizes or restores, as a native title bar would.
/// </summary>
public partial class SkinTitleBar : UserControl
{
    private Window? _window;

    public SkinTitleBar()
    {
        InitializeComponent();
        MinimizeButton.Click += (_, _) => Minimize();
        MaximizeButton.Click += (_, _) => ToggleMaximize();
        CloseButton.Click += (_, _) => _window?.Close();
        Bar.PointerPressed += OnBarPressed;
    }

    public void Minimize()
    {
        if (_window is { CanMinimize: true } window)
        {
            window.WindowState = WindowState.Minimized;
        }
    }

    public void ToggleMaximize()
    {
        if (_window is { CanMaximize: true } window)
        {
            window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is { } window)
        {
            window.PropertyChanged += OnWindowPropertyChanged;
            Update();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_window is { } window)
        {
            window.PropertyChanged -= OnWindowPropertyChanged;
        }

        _window = null;
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty || e.Property == Window.TitleProperty || e.Property == WindowBase.IsActiveProperty)
        {
            Update();
        }
    }

    private void Update()
    {
        if (_window is not { } window)
        {
            return;
        }

        TitleText.Text = window.Title;
        var maximized = window.WindowState == WindowState.Maximized;
        MaximizeGlyph.IsVisible = !maximized;
        RestoreGlyph.IsVisible = maximized;
        var name = maximized ? "Restore" : "Maximize";
        AutomationProperties.SetName(MaximizeButton, name);
        ToolTip.SetTip(MaximizeButton, name);
        Bar.Classes.Set("inactive", !window.IsActive);
    }

    private void OnBarPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_window is not { } window || !e.GetCurrentPoint(Bar).Properties.IsLeftButtonPressed ||
            e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            ToggleMaximize();
        }
        else
        {
            window.BeginMoveDrag(e);
        }

        e.Handled = true;
    }
}
