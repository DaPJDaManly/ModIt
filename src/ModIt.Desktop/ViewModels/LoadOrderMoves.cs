using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Desktop.Services;

namespace ModIt.Desktop.ViewModels;

/// <summary>Moving plugins in the load order: by a row's arrows, by dragging, one or several at once.</summary>
public sealed partial class GameWorkspaceViewModel
{
    private int _pluginMoves;

    /// <summary>Finishes when the last move is saved and shown (for tests).</summary>
    internal Task PluginMove { get; private set; } = Task.CompletedTask;

    /// <summary>The rows picked in the list (Ctrl or Shift and click for several); they move together.</summary>
    public ObservableCollection<PluginRowViewModel> SelectedPlugins { get; } = [];

    /// <summary>The user ordered this modlist's plugins by hand.</summary>
    public bool HasPluginOrder { get; private set; }

    public bool CanMovePlugins => _plugins.Any(p => p.CanMove);

    /// <summary>What moves with a row: every picked one when it's among them, else only itself. In list order.</summary>
    public IReadOnlyList<PluginRowViewModel> MovingWith(PluginRowViewModel row) =>
        SelectedPlugins.Contains(row) ? VisiblePlugins.Where(p => p.CanMove && SelectedPlugins.Contains(p)).ToList() : row.CanMove ? [row] : [];

    [RelayCommand]
    private Task MovePluginUp(PluginRowViewModel? row) => StepAsync(row, -1);

    [RelayCommand]
    private Task MovePluginDown(PluginRowViewModel? row) => StepAsync(row, +1);

    /// <summary>One place up or down among the rows in sight; without a row, the picked ones.</summary>
    private Task StepAsync(PluginRowViewModel? row, int step)
    {
        if ((row ?? SelectedPlugins.FirstOrDefault()) is not { } first)
        {
            return Task.CompletedTask;
        }

        var moving = MovingWith(first).ToHashSet();
        var order = _plugins.ToList();
        var visible = VisiblePlugins.ToList();
        for (var i = step < 0 ? 0 : visible.Count - 1; i >= 0 && i < visible.Count; i -= step)
        {
            var next = i + step;
            if (!moving.Contains(visible[i]) || next < 0 || next >= visible.Count || moving.Contains(visible[next]) || !visible[next].CanMove)
            {
                continue; // at the end, or behind another picked one that's there
            }

            order.Remove(visible[i]);
            order.Insert(order.IndexOf(visible[next]) + (step < 0 ? 0 : 1), visible[i]);
            (visible[i], visible[next]) = (visible[next], visible[i]);
        }

        return PluginMove = ReorderPluginsAsync(moving, order);
    }

    /// <summary>Dragging in the plugin list.</summary>
    internal IRowDragOwner PluginDrag => new PluginDragOwner(this);

    private sealed class PluginDragOwner(GameWorkspaceViewModel workspace) : IRowDragOwner
    {
        public bool ShowsLine => true;

        public IReadOnlyList<IDraggableRow> MovingWith(IDraggableRow row) => row is PluginRowViewModel plugin ? workspace.MovingWith(plugin) : [];

        public bool IsOneOfSeveral(IDraggableRow row) => row is PluginRowViewModel plugin && workspace.SelectedPlugins.Count > 1 && workspace.SelectedPlugins.Contains(plugin);

        public int TargetFor(int gap, int row) => workspace.NearestDrop(gap);

        public void ShowTarget(int target)
        {
        }

        public Task DropAsync(IReadOnlyList<IDraggableRow> rows, int target) => workspace.DropPluginsAsync(rows.OfType<PluginRowViewModel>().ToList(), target);
    }

    /// <summary>The nearest gap in the list a dragged row can go to: after the game's own files, before broken ones.</summary>
    public int NearestDrop(int index)
    {
        var first = VisiblePlugins.TakeWhile(p => !p.CanMove).Count();
        var last = VisiblePlugins.Count - VisiblePlugins.Reverse().TakeWhile(p => !p.CanMove).Count();
        return first >= last ? index : Math.Clamp(index, first, last);
    }

    /// <summary>Puts rows together in front of the visible row at <paramref name="index"/> (past the last: after it).</summary>
    public Task DropPluginsAsync(IReadOnlyList<PluginRowViewModel> rows, int index)
    {
        var moving = rows.Where(r => r.CanMove).ToHashSet();
        var rest = _plugins.Where(p => !moving.Contains(p)).ToList();
        var first = rest.FindIndex(p => p.CanMove);
        if (moving.Count == 0 || first < 0)
        {
            return Task.CompletedTask;
        }

        // The game's own files stay first and broken ones last, wherever the rows were let go.
        var before = VisiblePlugins.Skip(index).FirstOrDefault(p => !moving.Contains(p));
        var after = VisiblePlugins.Take(index).LastOrDefault(p => !moving.Contains(p));
        var at = before is not null ? rest.IndexOf(before) : after is not null ? rest.IndexOf(after) + 1 : first;
        rest.InsertRange(Math.Clamp(at, first, rest.FindLastIndex(p => p.CanMove) + 1), _plugins.Where(moving.Contains));
        return PluginMove = ReorderPluginsAsync(moving, rest);
    }

    private async Task ReorderPluginsAsync(IReadOnlySet<PluginRowViewModel> moved, List<PluginRowViewModel> order)
    {
        if (SelectedProfile is not { } profile || moved.Count == 0 || order.SequenceEqual(_plugins))
        {
            return;
        }

        // Shown at once; the game's plugin then says what the order really becomes.
        var run = ++_pluginMoves;
        var wanted = order.Where(p => p.CanMove).Select(p => p.Name).ToList();
        _plugins.Clear();
        _plugins.AddRange(order);
        ApplyPluginFilter();
        var what = moved.Count == 1 ? moved.First().Name : $"{moved.Count} plugins";
        await Services.Jobs.Run($"Move {what}", (core, _, _) => core.SetPluginOrder(_gameId, profile.Name, wanted));
        if (run != _pluginMoves)
        {
            return; // moved again meanwhile: that move shows the result
        }

        await RefreshProfileAsync();
        if (run == _pluginMoves && ReferenceEquals(profile, SelectedProfile) && !_plugins.Where(p => p.CanMove).Select(p => p.Name).SequenceEqual(wanted, StringComparer.OrdinalIgnoreCase))
        {
            Services.Notifications.Show(NotificationLevel.Info, "Some plugins stayed in place", "The game loads masters first, and a plugin has to load after the ones it needs.");
        }
    }

    /// <summary>Forgets the order set by hand.</summary>
    [RelayCommand]
    private async Task ResetPluginOrder()
    {
        if (SelectedProfile is not { } profile)
        {
            return;
        }

        _pluginMoves++;
        await Services.Jobs.Run("Use the automatic plugin order", (core, _, _) => core.SetPluginOrder(_gameId, profile.Name, []));
        await RefreshProfileAsync();
    }
}
