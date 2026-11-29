using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Core;
using ModIt.Installation;

namespace ModIt.Desktop.Services;

public enum JobState
{
    Running,
    Succeeded,
    Failed,
    Cancelled,
}

public sealed partial class JobItem : ObservableObject
{
    private readonly CancellationTokenSource _cts = new();

    public JobItem(string title) => Title = title;

    public string Title { get; }

    public CancellationToken Token => _cts.Token;

    [ObservableProperty]
    public partial JobState State { get; set; } = JobState.Running;

    [ObservableProperty]
    public partial string? Stage { get; set; }

    [ObservableProperty]
    public partial double Percent { get; set; }

    [ObservableProperty]
    public partial bool IsIndeterminate { get; set; } = true;

    [ObservableProperty]
    public partial string? Message { get; set; }

    public bool IsRunning => State == JobState.Running;

    partial void OnStateChanged(JobState value) => OnPropertyChanged(nameof(IsRunning));

    [RelayCommand]
    private void Cancel() => _cts.Cancel();

    internal void Report(JobProgress p)
    {
        Stage = p.Stage;
        IsIndeterminate = p.Total <= 0;
        Percent = p.Total > 0 ? 100.0 * p.Current / p.Total : 0;
        Message = p.Total > 0 ? $"{p.Current:N0} / {p.Total:N0}" : p.Message;
    }
}

/// <summary>Result of a background job: either a value or a user-presentable error.</summary>
public readonly record struct JobOutcome<T>(bool Succeeded, T? Value, string? Error);

/// <summary>
/// Runs core operations off the UI thread with progress, cancellation and error notification.
/// Every disk-touching operation the UI starts goes through here, so the Jobs indicator is always truthful.
/// </summary>
public sealed partial class JobsViewModel(ModItApp core, NotificationsViewModel notifications) : ObservableObject
{
    public ObservableCollection<JobItem> Active { get; } = [];

    public ObservableCollection<JobItem> History { get; } = [];

    public bool HasActive => Active.Count > 0;

    public bool HasHistory => History.Count > 0;

    public async Task<JobOutcome<T>> Run<T>(string title, Func<ModItApp, IProgress<JobProgress>, CancellationToken, T> work, bool notifySuccess = false)
    {
        var job = new JobItem(title);
        Active.Add(job);
        OnPropertyChanged(nameof(HasActive));
        var progress = new Progress<JobProgress>(job.Report);
        try
        {
            var value = await Task.Run(() => work(core, progress, job.Token), job.Token);
            job.State = JobState.Succeeded;
            if (notifySuccess)
            {
                notifications.Show(NotificationLevel.Success, title, "Completed.");
            }

            return new JobOutcome<T>(true, value, null);
        }
        catch (OperationCanceledException)
        {
            job.State = JobState.Cancelled;
            notifications.Show(NotificationLevel.Info, title, "Cancelled.");
            return new JobOutcome<T>(false, default, "Cancelled.");
        }
        catch (Exception ex)
        {
            job.State = JobState.Failed;
            job.Message = ex.Message;
            notifications.Show(NotificationLevel.Error, title, ex.Message);
            return new JobOutcome<T>(false, default, ex.Message);
        }
        finally
        {
            Active.Remove(job);
            History.Insert(0, job);
            while (History.Count > 50)
            {
                History.RemoveAt(History.Count - 1);
            }

            OnPropertyChanged(nameof(HasActive));
            OnPropertyChanged(nameof(HasHistory));
        }
    }

    public Task<JobOutcome<bool>> Run(string title, Action<ModItApp, IProgress<JobProgress>, CancellationToken> work, bool notifySuccess = false) =>
        Run(title, (c, p, t) =>
        {
            work(c, p, t);
            return true;
        }, notifySuccess);
}
