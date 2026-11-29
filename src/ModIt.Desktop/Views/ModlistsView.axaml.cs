using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using ModIt.Desktop.ViewModels;

namespace ModIt.Desktop.Views;

public partial class ModlistsView : UserControl
{
    public ModlistsView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private static string? DroppedModlist(DragEventArgs e) =>
        e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).FirstOrDefault(p =>
            p is not null && (p.EndsWith(".mwlist", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)));

    private void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = DroppedModlist(e) is null ? DragDropEffects.None : DragDropEffects.Copy;

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (DroppedModlist(e) is { } path && DataContext is ModlistsViewModel vm)
        {
            await vm.OpenPathAsync(path);
        }
    }
}
