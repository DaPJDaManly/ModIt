using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ModIt.Desktop.Services;

public enum NotificationLevel
{
    Info,
    Success,
    Warning,
    Error,
}

public sealed record NotificationItem(NotificationLevel Level, string Title, string Message, DateTimeOffset At)
{
    public bool IsError => Level == NotificationLevel.Error;

    public bool IsWarning => Level == NotificationLevel.Warning;

    public bool IsSuccess => Level == NotificationLevel.Success;

    public bool IsInfo => Level == NotificationLevel.Info;
}

/// <summary>Toasts plus a notification history. Errors and warnings stay until dismissed.</summary>
public sealed partial class NotificationsViewModel : ObservableObject
{
    private readonly TimeSpan _autoDismiss;

    public NotificationsViewModel(TimeSpan? autoDismiss = null) => _autoDismiss = autoDismiss ?? TimeSpan.FromSeconds(6);

    public ObservableCollection<NotificationItem> Toasts { get; } = [];

    public ObservableCollection<NotificationItem> History { get; } = [];

    public void Show(NotificationLevel level, string title, string message)
    {
        var item = new NotificationItem(level, title, message, DateTimeOffset.Now);
        Toasts.Add(item);
        History.Insert(0, item);
        while (Toasts.Count > 4)
        {
            Toasts.RemoveAt(0);
        }

        if (level is NotificationLevel.Info or NotificationLevel.Success)
        {
            _ = DismissLater(item);
        }
    }

    [RelayCommand]
    private void Dismiss(NotificationItem item) => Toasts.Remove(item);

    private async Task DismissLater(NotificationItem item)
    {
        await Task.Delay(_autoDismiss);
        Toasts.Remove(item);
    }
}
