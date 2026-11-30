using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Core;
using ModIt.Desktop.Services;

namespace ModIt.Desktop.ViewModels;

/// <summary>One row of an editable game document (e.g. a server's name and address, or an option and its value).</summary>
public sealed partial class DocumentRowViewModel(string a, string b, IReadOnlyDictionary<string, string> extra) : ObservableObject
{
    [ObservableProperty]
    public partial string A { get; set; } = a;

    [ObservableProperty]
    public partial string B { get; set; } = b;

    /// <summary>The game plugin's own data for the row, kept as is.</summary>
    public IReadOnlyDictionary<string, string> Extra { get; } = extra;
}

/// <summary>
/// An editable file in the game folder, shown on the Overview: rows of two columns that can be searched, added,
/// removed and saved. The game plugin reads and writes the file's format; ModIt saves only while the game is closed.
/// </summary>
public sealed partial class DocumentEditorViewModel(AppServices services, string gameId, GameDocument document) : ObservableObject
{
    public string Id => document.Id;

    public string Label => document.Label;

    public string? Description => document.Description;

    public string ColumnA => document.ColumnA;

    public string ColumnB => document.ColumnB;

    public ObservableCollection<DocumentRowViewModel> Rows { get; } = [];

    /// <summary>The rows matching the search (all of them when it's empty).</summary>
    public ObservableCollection<DocumentRowViewModel> VisibleRows { get; } = [];

    [ObservableProperty]
    public partial string Search { get; set; } = "";

    partial void OnSearchChanged(string value) => Filter();

    /// <summary>Long documents get a search box.</summary>
    public bool HasSearch => Rows.Count > 12;

    public bool IsEmpty => Rows.Count == 0;

    public string EmptyText => $"Nothing here yet. Use Add to add one{(Id == "options" ? ", or start the game once so it creates its options" : "")}.";

    [ObservableProperty]
    public partial string? Status { get; set; }

    /// <summary>The card is open on the Overview.</summary>
    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SaveText))]
    public partial bool HasChanges { get; set; }

    public string SaveText => HasChanges ? "Save changes" : "Saved";

    public async Task LoadAsync()
    {
        var outcome = await services.Jobs.Run($"Read {Label}", (core, _, ct) => core.ReadDocument(gameId, Id, ct));
        if (!outcome.Succeeded || outcome.Value is not { } rows)
        {
            Status = "Couldn't read this file.";
            return;
        }

        Rows.Clear();
        foreach (var r in rows)
        {
            Track(new DocumentRowViewModel(r.A, r.B, r.Extra));
        }

        HasChanges = false;
        Status = null;
        Filter();
    }

    private void Track(DocumentRowViewModel row)
    {
        row.PropertyChanged += (_, _) => HasChanges = true;
        Rows.Add(row);
    }

    private void Filter()
    {
        var terms = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        VisibleRows.Clear();
        foreach (var r in Rows.Where(r => terms.All(t => r.A.Contains(t, StringComparison.OrdinalIgnoreCase) || r.B.Contains(t, StringComparison.OrdinalIgnoreCase))))
        {
            VisibleRows.Add(r);
        }

        OnPropertyChanged(nameof(HasSearch));
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private void AddRow()
    {
        var row = new DocumentRowViewModel("", "", new Dictionary<string, string>());
        Track(row);
        Search = "";
        Filter();
        HasChanges = true;
    }

    [RelayCommand]
    private void RemoveRow(DocumentRowViewModel row)
    {
        Rows.Remove(row);
        Filter();
        HasChanges = true;
    }

    [RelayCommand]
    private async Task Save()
    {
        var rows = Rows.Select(r => new DocumentRow(r.A, r.B) { Extra = r.Extra }).ToList();
        var outcome = await services.Jobs.Run($"Save {Label}", (core, _, ct) =>
        {
            core.WriteDocument(gameId, Id, rows, ct);
            return true;
        });
        if (outcome.Succeeded)
        {
            services.Notifications.Show(NotificationLevel.Success, $"{Label} saved", "Used the next time the game starts.");
            await LoadAsync(); // shows what was written (e.g. addresses without stray spaces)
        }
    }
}
