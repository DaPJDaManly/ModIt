using System.Collections;
using System.Collections.ObjectModel;

namespace ModIt.Desktop.ViewModels;

/// <summary>A row that can be dragged in its list.</summary>
public interface IDraggableRow
{
    bool IsDragged { get; set; }
}

/// <summary>What dragging rows of a list does.</summary>
internal interface IRowDragOwner
{
    /// <summary>Draw a line at the gap rows would go to; otherwise the owner marks the target itself.</summary>
    bool ShowsLine { get; }

    /// <summary>The rows that move with one (none: it can't be dragged).</summary>
    IReadOnlyList<IDraggableRow> MovingWith(IDraggableRow row);

    /// <summary>The row is picked together with others.</summary>
    bool IsOneOfSeveral(IDraggableRow row);

    /// <summary>Where rows would go, from the nearest gap (before that row) and the row under the pointer; -1: nowhere.</summary>
    int TargetFor(int gap, int row);

    void ShowTarget(int target);

    Task DropAsync(IReadOnlyList<IDraggableRow> rows, int target);
}

internal static class RowList
{
    /// <summary>
    /// Makes a shown list hold these rows, changing only what differs so it stays where it's scrolled to. A list control
    /// drops moved rows from the picked ones; they're picked again.
    /// </summary>
    public static void Update<T>(ObservableCollection<T> shown, IReadOnlyList<T> wanted, IList picked) where T : class
    {
        if (shown.SequenceEqual(wanted))
        {
            return;
        }

        var before = picked.Cast<object>().ToList();
        var keep = wanted.ToHashSet<object>(ReferenceEqualityComparer.Instance);
        for (var i = shown.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(shown[i]))
            {
                shown.RemoveAt(i);
            }
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < shown.Count && ReferenceEquals(shown[i], wanted[i]))
            {
                continue;
            }

            if (shown.IndexOf(wanted[i]) is >= 0 and var from)
            {
                shown.RemoveAt(from);
            }

            shown.Insert(i, wanted[i]);
        }

        foreach (var gone in picked.Cast<object>().Where(p => !keep.Contains(p)).ToList())
        {
            picked.Remove(gone);
        }

        foreach (var row in before.Where(p => keep.Contains(p) && !picked.Contains(p)))
        {
            picked.Add(row);
        }
    }
}
