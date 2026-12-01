using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Desktop.Services;

namespace ModIt.Desktop.ViewModels;

/// <summary>A change as shown: its title, what it does, and (as small tags) the games it concerns.</summary>
public sealed record WhatsNewEntryViewModel(ReleaseEntry Entry, bool IsMajor)
{
    public string Title => Entry.Title;

    public bool HasTitle => Entry.Title.Length > 0;

    public string Description => Entry.Description;

    public IReadOnlyList<string> Games => Entry.Games;

    public bool HasGames => Entry.Games.Count > 0;

    public bool IsMinor => !IsMajor;

    /// <summary>Between the title and the description of a compact entry.</summary>
    public string Separator => HasTitle ? " — " : "";
}

/// <summary>A category of changes as shown, with its icon; major categories show each entry's title above its description.</summary>
public sealed record WhatsNewSectionViewModel(ReleaseSection Section)
{
    public string Category => Section.Category;

    public bool IsMajor => WhatsNew.MajorCategories.Contains(Section.Category, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<WhatsNewEntryViewModel> Entries { get; } = Section.Entries.Select(e => new WhatsNewEntryViewModel(e, WhatsNew.MajorCategories.Contains(Section.Category, StringComparer.OrdinalIgnoreCase))).ToList();

    /// <summary>The icon resource for the category.</summary>
    public string IconKey => Section.Category.ToLowerInvariant() switch
    {
        "new features" => "IconSparkle",
        "game integrations" => "IconGames",
        "improvements" => "IconUp",
        "performance" => "IconClock",
        "fixes" => "IconCheck",
        _ => "IconInfo",
    };
}

/// <summary>One update in the window: the newest is the window's own (its title and date are in the header); earlier ones get a heading.</summary>
public sealed record WhatsNewUpdateViewModel(ReleaseNotes Notes, bool IsLatest)
{
    public string Title => Notes.Title;

    public string DateText => WhatsNewViewModel.FormatDate(Notes.Date);

    public string Heading => DateText.Length > 0 ? $"{Title} · {DateText}" : Title;

    public bool IsEarlier => !IsLatest;

    public string? Summary => Notes.Summary;

    public bool HasSummary => Notes.Summary is { Length: > 0 };

    public IReadOnlyList<WhatsNewSectionViewModel> Sections { get; } = Notes.Sections.Select(s => new WhatsNewSectionViewModel(s)).ToList();
}

/// <summary>
/// The What's New window: the installed version and the newest update's date and summary in the header, its changes by
/// category (major ones prominent), then any earlier updates not seen yet. Closing it (Got it, the close button or Esc)
/// returns to ModIt; it never has to be read through.
/// </summary>
public sealed partial class WhatsNewViewModel : ObservableObject
{
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public WhatsNewViewModel(IReadOnlyList<ReleaseNotes> updates, string installedVersion)
    {
        Updates = updates.Select((u, i) => new WhatsNewUpdateViewModel(u, i == 0)).ToList();
        Version = installedVersion;
        var latest = updates.FirstOrDefault();
        DateText = FormatDate(latest?.Date);
        Link = latest?.Link;
    }

    public IReadOnlyList<WhatsNewUpdateViewModel> Updates { get; }

    public string Version { get; }

    public string DateText { get; }

    /// <summary>"Version 0.8.0-alpha · 1 December 2026".</summary>
    public string VersionLine => DateText.Length > 0 ? $"Version {Version} · {DateText}" : $"Version {Version}";

    public string? Link { get; }

    public bool HasLink => Link is not null;

    public int EarlierCount => Math.Max(0, Updates.Count - 1);

    public bool HasEarlier => EarlierCount > 0;

    /// <summary>Footer note when several updates are shown.</summary>
    public string EarlierText => EarlierCount == 1 ? "Includes 1 earlier update" : $"Includes {EarlierCount} earlier updates";

    public Task Closed => _closed.Task;

    [RelayCommand]
    private void Close() => _closed.TrySetResult();

    [RelayCommand]
    private void OpenLink()
    {
        if (Link is { } url && url.StartsWith("https://", StringComparison.Ordinal))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
    }

    /// <summary>"1 December 2026".</summary>
    public static string FormatDate(DateOnly? date) => date?.ToString("d MMMM yyyy", CultureInfo.InvariantCulture) ?? "";
}
