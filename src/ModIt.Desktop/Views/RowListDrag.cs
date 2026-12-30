using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ModIt.Desktop.ViewModels;

namespace ModIt.Desktop.Views;

/// <summary>
/// Dragging rows of a list: press on a row, move, and let go. The picked rows move together; the owner says where they can go.
/// Escape cancels. Near the top or bottom edge, the list scrolls.
/// </summary>
internal sealed class RowListDrag
{
    private const double Threshold = 6;
    private const double ScrollEdge = 36;

    private readonly ListBox _list;
    private readonly Control _line;
    private readonly Func<IRowDragOwner?> _owner;
    private readonly DispatcherTimer _scroll;
    private TopLevel? _keys;
    private IDraggableRow? _pressed;
    private bool _pickOnRelease;
    private Point _start;
    private Point _last;
    private IReadOnlyList<IDraggableRow> _moving = [];
    private int _target = -1;

    public RowListDrag(ListBox list, Control line, Func<IRowDragOwner?> owner)
    {
        _list = list;
        _owner = owner;
        _line = line;
        _scroll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _scroll.Tick += (_, _) => ScrollAtEdge();
        list.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel);
        list.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => Stop(), RoutingStrategies.Bubble | RoutingStrategies.Direct, handledEventsToo: true);
        list.DetachedFromVisualTree += (_, _) => Stop();
    }

    private bool Dragging => _moving.Count > 0;

    /// <summary>The last press became a drag, or only picked a row: not a click that opens the row.</summary>
    public bool SuppressClick { get; private set; }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        Stop();
        SuppressClick = false;
        if (!e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed || e.Pointer.Type == PointerType.Touch || RowAt(e.Source) is not { } row)
        {
            return; // touch scrolls the list
        }

        _pressed = row;
        _start = e.GetPosition(_list);
        if (e.KeyModifiers != KeyModifiers.None)
        {
            SuppressClick = true;
        }
        else if (_owner()?.IsOneOfSeveral(row) == true)
        {
            // Several are picked: keep them, as they may be about to be dragged. Without a drag, letting go picks this one.
            _pickOnRelease = SuppressClick = true;
            e.Handled = true;
            _list.Focus();
        }
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_pressed is null || _owner() is not { } owner)
        {
            return;
        }

        if (!e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed)
        {
            Stop();
            return;
        }

        _last = e.GetPosition(_list);
        if (!Dragging)
        {
            if (Math.Abs(_last.X - _start.X) < Threshold && Math.Abs(_last.Y - _start.Y) < Threshold)
            {
                return;
            }

            _moving = owner.MovingWith(_pressed);
            if (!Dragging)
            {
                Stop(); // this one stays where it is
                return;
            }

            SuppressClick = true;
            _pickOnRelease = false;
            foreach (var row in _moving)
            {
                row.IsDragged = true;
            }

            e.Pointer.Capture(_list);
            _list.Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
            _scroll.Start();
            _keys = TopLevel.GetTopLevel(_list); // Escape counts wherever the keyboard is, also when a page shortcut took it
            _keys?.AddHandler(InputElement.KeyDownEvent, OnKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        }

        ShowTarget();
        e.Handled = true;
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        var (moving, target, row, pick) = (_moving, _target, _pressed, _pickOnRelease);
        if (row is null)
        {
            return;
        }

        var dragged = Dragging;
        Stop();
        if (dragged)
        {
            e.Pointer.Capture(null);
            e.Handled = true;
            if (target >= 0)
            {
                _ = _owner()?.DropAsync(moving, target);
            }
        }
        else if (pick)
        {
            _list.SelectedItem = null;
            _list.SelectedItem = row;
            e.Handled = true;
        }
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (Dragging && e.Key == Key.Escape)
        {
            Stop();
            e.Handled = true;
        }
    }

    private void Stop()
    {
        foreach (var row in _moving)
        {
            row.IsDragged = false;
        }

        _scroll.Stop();
        _keys?.RemoveHandler(InputElement.KeyDownEvent, OnKey);
        _keys = null;
        _moving = [];
        _pressed = null;
        _pickOnRelease = false;
        if (_target >= 0)
        {
            _target = -1;
            _owner()?.ShowTarget(-1);
        }

        _line.IsVisible = false;
        _list.Cursor = null;
    }

    /// <summary>The row under a press, unless it's on one of the row's own controls.</summary>
    private IDraggableRow? RowAt(object? source)
    {
        foreach (var visual in (source as Visual)?.GetSelfAndVisualAncestors() ?? [])
        {
            if (visual is Button or ToggleSwitch || ReferenceEquals(visual, _list))
            {
                return null;
            }

            if (visual is ListBoxItem item)
            {
                return item.DataContext as IDraggableRow;
            }
        }

        return null;
    }

    /// <summary>Finds the gap nearest to the pointer and the row under it, and shows where the rows would go.</summary>
    private void ShowTarget()
    {
        var rows = _list.GetRealizedContainers()
            .Select(c => (Index: _list.IndexFromContainer(c), Top: c.TranslatePoint(default, _list)?.Y ?? 0, c.Bounds.Height)).Where(r => r.Index >= 0).OrderBy(r => r.Index).ToList();
        double? line = null;
        _target = -1;
        if (rows.Count > 0 && _owner() is { } owner)
        {
            var gap = rows.FindIndex(r => _last.Y < r.Top + r.Height / 2);
            var under = rows.FindIndex(r => _last.Y < r.Top + r.Height);
            _target = owner.TargetFor(gap >= 0 ? rows[gap].Index : rows[^1].Index + 1, rows[under >= 0 ? under : ^1].Index);
            owner.ShowTarget(_target);
            if (owner.ShowsLine)
            {
                var next = rows.FindIndex(r => r.Index >= _target);
                line = next >= 0 ? rows[next].Top : rows[^1].Top + rows[^1].Height;
            }
        }

        _line.IsVisible = line is not null;
        _line.Margin = new Thickness(8, Math.Clamp((line ?? 0) - 1, 0, Math.Max(0, _list.Bounds.Height - 2)), 8, 0);
    }

    private void ScrollAtEdge()
    {
        if (!Dragging || _list.FindDescendantOfType<ScrollViewer>() is not { } viewer)
        {
            return;
        }

        var step = _last.Y < ScrollEdge ? -14 : _last.Y > _list.Bounds.Height - ScrollEdge ? 14 : 0;
        if (step != 0)
        {
            viewer.Offset = viewer.Offset.WithY(Math.Clamp(viewer.Offset.Y + step, 0, Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height)));
            ShowTarget();
        }
    }
}
