using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using ModIt.Desktop.ViewModels;

namespace ModIt.Desktop.Views;

public partial class DownloadsView : UserControl
{
    public DownloadsView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, (_, e) =>
            e.DragEffects = FirstPath(e) is null ? DragDropEffects.None : DragDropEffects.Copy);
        AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (FirstPath(e) is { } path && DataContext is DownloadsViewModel vm)
            {
                vm.Drop(path);
            }
        });
    }

    private static string? FirstPath(DragEventArgs e) =>
        e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).FirstOrDefault(p => p is not null && File.Exists(p));
}
