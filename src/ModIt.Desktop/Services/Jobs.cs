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
    private long _speedBytes;
    private DateTime _speedAt;

    public JobItem(string title, string? source = null)
    {
        Title = title;
        Source = source;
        Started = DateTime.Now;
        _speedAt = DateTime.UtcNow;
    }

    public string Title { get; }

    /// <summary>Where the work came from (a mod source, "Local file"…), when known.</summary>
    public string? Source { get; }

    public bool HasSource => !string.IsNullOrEmpty(Source);

    /// <summary>The game this deploys a modlist for: its pages show the progress.</summary>
    public string? DeploysGame { get; internal set; }

    public DateTime Started { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WhenText))]
    public partial DateTime? Finished { get; set; }

    public CancellationToken Token => _cts.Token;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning), nameof(IsFailed), nameof(IsSucceeded), nameof(IsCancelled), nameof(StateText), nameof(CanRetry))]
    public partial JobState State { get; set; } = JobState.Running;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StageText))]
    public partial string? Stage { get; set; }

    [ObservableProperty]
    public partial double Percent { get; set; }

    [ObservableProperty]
    public partial bool IsIndeterminate { get; set; } = true;

    [ObservableProperty]
    public partial string? Message { get; set; }

    /// <summary>How far the current step is, e.g. "1,200 of 5,000"; null when that isn't known.</summary>
    [ObservableProperty]
    public partial string? CountText { get; set; }

    /// <summary>Size and speed while downloading, e.g. "3.1 MB of 12 MB · 2.4 MB/s".</summary>
    [ObservableProperty]
    public partial string? Transfer { get; set; }

    /// <summary>Starts the same work again (set by the jobs runner).</summary>
    internal Func<Task>? RetryAction { get; set; }

    public bool IsRunning => State == JobState.Running;

    public bool IsFailed => State == JobState.Failed;

    public bool IsSucceeded => State == JobState.Succeeded;

    public bool IsCancelled => State == JobState.Cancelled;

    public bool CanRetry => (IsFailed || IsCancelled) && RetryAction is not null;

    public string StateText => State switch
    {
        JobState.Running => "Running",
        JobState.Succeeded => "Done",
        JobState.Failed => "Failed",
        _ => "Cancelled",
    };

    public string StageText => Stage switch
    {
        "download" => "Downloading",
        "install" => "Installing",
        "resolve" => "Resolving dependencies",
        "upload" => "Uploading",
        "extract" => "Extracting",
        "prepare" => "Checking mods",
        "modlist-folder" => "Making the modlist's game folder",
        "deploy" => "Deploying files",
        "purge" => "Restoring the game's own files",
        "rollback" => "Undoing",
        "finish" => "Finishing",
        null or "" => "Working",
        var s => char.ToUpperInvariant(s[0]) + s[1..],
    };

    public string WhenText => Finished is { } f
        ? $"{Ago(f)} · took {Duration(f - Started)}"
        : $"Started {Started:t}";

    [RelayCommand]
    private void Cancel() => _cts.Cancel();

    [RelayCommand]
    private Task Retry() => RetryAction?.Invoke() ?? Task.CompletedTask;

    internal void Report(JobProgress p)
    {
        if (p.Stage != Stage)
        {
            _speedBytes = 0;
            _speedAt = DateTime.UtcNow;
            Transfer = null;
        }

        Stage = p.Stage;
        IsIndeterminate = p.Total <= 0;
        Percent = p.Total > 0 ? 100.0 * p.Current / p.Total : 0;
        CountText = p.Total > 0 && p.Stage != "download" ? $"{p.Current:N0} of {p.Total:N0}" : null;
        if (p.Stage == "download")
        {
            var now = DateTime.UtcNow;
            var elapsed = (now - _speedAt).TotalSeconds;
            var size = p.Total > 0 ? $"{Bytes(p.Current)} of {Bytes(p.Total)}" : Bytes(p.Current);
            if (elapsed >= 0.5)
            {
                var speed = (p.Current - _speedBytes) / elapsed;
                _speedBytes = p.Current;
                _speedAt = now;
                Transfer = speed > 0 ? $"{size} · {Bytes((long)speed)}/s" : size;
            }
            else if (Transfer is null)
            {
                Transfer = size;
            }

            Message = p.Message;
        }
        else
        {
            Message = p.Total > 0 ? $"{p.Message} ({p.Current:N0} of {p.Total:N0})".TrimStart() : p.Message;
        }
    }

    internal static string Bytes(long n) => n switch
    {
        < 1024 => $"{n} B",
        < 1024 * 1024 => $"{n / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{n / 1024.0 / 1024:0.#} MB",
        _ => $"{n / 1024.0 / 1024 / 1024:0.##} GB",
    };

    private static string Duration(TimeSpan t) =>
        t.TotalSeconds < 1 ? "under a second" : t.TotalMinutes < 1 ? $"{t.TotalSeconds:0}s" : $"{(int)t.TotalMinutes}m {t.Seconds}s";

    private static string Ago(DateTime at)
    {
        var d = DateTime.Now - at;
        return d.TotalMinutes < 1 ? "Just now" : d.TotalHours < 1 ? $"{(int)d.TotalMinutes} min ago" : at.ToString("t");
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

    public int ActiveCount => Active.Count;

    public bool HasHistory => History.Count > 0;

    public IReadOnlyList<JobItem> Completed => History.Where(j => j.IsSucceeded).ToList();

    public IReadOnlyList<JobItem> Problems => History.Where(j => j.IsFailed || j.IsCancelled).ToList();

    public int CompletedCount => History.Count(j => j.IsSucceeded);

    public int ProblemCount => History.Count(j => j.IsFailed || j.IsCancelled);

    [RelayCommand]
    private void ClearHistory()
    {
        History.Clear();
        RaiseCounts();
    }

    private void RaiseCounts()
    {
        OnPropertyChanged(nameof(HasActive));
        OnPropertyChanged(nameof(ActiveCount));
        OnPropertyChanged(nameof(HasHistory));
        OnPropertyChanged(nameof(Completed));
        OnPropertyChanged(nameof(Problems));
        OnPropertyChanged(nameof(CompletedCount));
        OnPropertyChanged(nameof(ProblemCount));
    }

    /// <summary>Deploys a modlist; <paramref name="started"/> gets the job, for a page to show its progress.</summary>
    public Task<JobOutcome<DeploymentReport>> Deploy(string gameId, string modlist, Action<JobItem> started) =>
        Run($"Deploy {modlist}", (app, progress, ct) => app.Deploy(gameId, modlist, progress, ct), started: job =>
        {
            job.DeploysGame = gameId;
            started(job);
        });

    /// <summary>The deploy running for a game, also one started on another page.</summary>
    public JobItem? Deploying(string gameId) => Active.FirstOrDefault(j => j.IsRunning && j.DeploysGame == gameId);

    public async Task<JobOutcome<T>> Run<T>(string title, Func<ModItApp, IProgress<JobProgress>, CancellationToken, T> work, bool notifySuccess = false, string? source = null,
        Action<JobItem>? started = null)
    {
        var job = new JobItem(title, source);
        started?.Invoke(job); // e.g. a page showing the job's progress and a way to cancel it where it happens
        job.RetryAction = async () =>
        {
            History.Remove(job);
            RaiseCounts();
            await Run(title, work, notifySuccess, source);
        };
        Active.Add(job);
        RaiseCounts();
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
            job.Finished = DateTime.Now;
            job.Transfer = null;
            Active.Remove(job);
            History.Insert(0, job);
            while (History.Count > 50)
            {
                History.RemoveAt(History.Count - 1);
            }

            RaiseCounts();
        }
    }

    public Task<JobOutcome<bool>> Run(string title, Action<ModItApp, IProgress<JobProgress>, CancellationToken> work, bool notifySuccess = false, string? source = null,
        Action<JobItem>? started = null) =>
        Run(title, (c, p, t) =>
        {
            work(c, p, t);
            return true;
        }, notifySuccess, source, started);
}
