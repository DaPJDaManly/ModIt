using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Core;

namespace ModIt.Desktop.ViewModels;

/// <summary>One thing to tick in a filter; a tag can also be excluded.</summary>
public sealed partial class FilterChoiceViewModel(BrowseChoice choice, bool canExclude) : ObservableObject
{
    public string Id => choice.Id;

    public string Label => choice.Label;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TagText), nameof(IsChosen), nameof(Spoken))]
    public partial bool Included { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TagText), nameof(IsChosen), nameof(Spoken))]
    public partial bool Excluded { get; set; }

    public bool IsChosen => Included || Excluded;

    /// <summary>Said in words too, not by colour alone.</summary>
    public string TagText => Included ? $"+ {Label}" : Excluded ? $"− {Label}" : Label;

    public string Spoken => Included ? $"{Label}, included" : Excluded ? $"{Label}, left out" : Label;

    /// <summary>A tag's next state: not used, included, left out.</summary>
    [RelayCommand]
    private void Cycle()
    {
        (Included, Excluded) = (Included, Excluded, canExclude) switch
        {
            (false, false, _) => (true, false),
            (true, _, true) => (false, true),
            _ => (false, false),
        };
    }
}

/// <summary>One of a site's search filters and what the user set.</summary>
public sealed partial class BrowseFilterViewModel(BrowseFilter filter) : ObservableObject
{
    /// <summary>Lists longer than this get a box to find a choice.</summary>
    private const int FindAbove = 15;

    private readonly List<FilterChoiceViewModel> _all = [];

    public BrowseFilter Filter => filter;

    public string Label => filter.Label;

    public string? Hint => filter.Hint;

    public bool HasHint => filter.Hint is not null;

    public bool IsChoices => filter.Kind == "choices";

    public bool IsTags => filter.Kind == "tags";

    public bool IsText => filter.Kind == "text";

    public bool IsToggle => filter.Kind == "toggle";

    public bool IsRange => filter.Kind == "range";

    /// <summary>Lists fold away; the first is open.</summary>
    public bool IsList => IsChoices || IsTags;

    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    /// <summary>The choices matching <see cref="Find"/>; chosen ones always show.</summary>
    public ObservableCollection<FilterChoiceViewModel> Shown { get; } = [];

    public bool HasNoChoices => _all.Count == 0;

    public bool HasFind => _all.Count > FindAbove;

    public string FindHint => $"Find in {filter.Label.ToLowerInvariant()}";

    [ObservableProperty]
    public partial string Find { get; set; } = "";

    [ObservableProperty]
    public partial string Text { get; set; } = "";

    [ObservableProperty]
    public partial bool IsOn { get; set; }

    [ObservableProperty]
    public partial string Min { get; set; } = "";

    [ObservableProperty]
    public partial string Max { get; set; } = "";

    public string RangeLabel => filter.Unit is { } unit ? $"{filter.Label} ({unit})" : filter.Label;

    public string MinName => $"{RangeLabel}, at least";

    public string MaxName => $"{RangeLabel}, at most";

    /// <summary>How many choices are set here, next to the heading.</summary>
    public string ChosenText => _all.Count(c => c.IsChosen) is > 0 and var n ? $"{n} chosen" : "";

    public bool IsActive => Context().Any();

    partial void OnFindChanged(string value) => ShowChoices();

    /// <summary>What the site offers now; what the user chose stays chosen.</summary>
    public void Fill(IReadOnlyList<BrowseChoice> choices)
    {
        var before = _all.Where(c => c.IsChosen).ToDictionary(c => c.Id, StringComparer.Ordinal);
        _all.Clear();
        foreach (var choice in choices.Concat(before.Values.Where(c => choices.All(n => n.Id != c.Id)).Select(c => new BrowseChoice(c.Id, c.Label))))
        {
            var item = before.GetValueOrDefault(choice.Id) ?? new FilterChoiceViewModel(choice, IsTags);
            item.PropertyChanged -= OnChoiceChanged;
            item.PropertyChanged += OnChoiceChanged;
            _all.Add(item);
        }

        ShowChoices();
        OnPropertyChanged(nameof(HasFind));
        OnPropertyChanged(nameof(HasNoChoices));
    }

    private void OnChoiceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => OnPropertyChanged(nameof(ChosenText));

    private void ShowChoices()
    {
        Shown.Clear();
        foreach (var c in _all.Where(c => c.IsChosen || c.Label.Contains(Find.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            Shown.Add(c);
        }
    }

    public void Clear()
    {
        foreach (var c in _all)
        {
            (c.Included, c.Excluded) = (false, false);
        }

        (Find, Text, Min, Max, IsOn) = ("", "", "", "", false);
    }

    /// <summary>What the search is told (see BrowseFilterDto).</summary>
    public IEnumerable<KeyValuePair<string, string>> Context()
    {
        var key = "filter." + filter.Id;
        var values = filter.Kind switch
        {
            "choices" or "tags" => [(key, string.Join('\n', _all.Where(c => c.Included).Select(c => c.Id))), (key + ".not", string.Join('\n', _all.Where(c => c.Excluded).Select(c => c.Id)))],
            "text" => [(key, Text.Trim())],
            "toggle" => [(key, IsOn ? "1" : "")],
            "range" => new[] { (key + ".min", Number(Min)), (key + ".max", Number(Max)) },
            _ => [],
        };
        return values.Where(v => v.Item2.Length > 0).Select(v => KeyValuePair.Create(v.Item1, v.Item2));
    }

    /// <summary>"10,000" or "10 000" as 10000; nothing when it isn't a whole number.</summary>
    private static string Number(string typed) =>
        long.TryParse(new string(typed.Where(c => !char.IsWhiteSpace(c) && c is not (',' or '.' or '\'')).ToArray()), NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            ? n.ToString(CultureInfo.InvariantCulture) : "";
}

/// <summary>Get mods' Filters panel: everything the site lets a search be narrowed by.</summary>
public sealed class BrowseFiltersPanel
{
    public BrowseFiltersPanel(IEnumerable<BrowseFilter> filters)
    {
        Filters = filters.Select(f => new BrowseFilterViewModel(f)).ToList();
        if (Filters.FirstOrDefault(f => f.IsList) is { } first)
        {
            first.IsOpen = true;
        }
    }

    public IReadOnlyList<BrowseFilterViewModel> Filters { get; }

    public IEnumerable<BrowseFilterViewModel> Lists => Filters.Where(f => f.IsList);

    public IEnumerable<BrowseFilterViewModel> Ranges => Filters.Where(f => f.IsRange);

    public IEnumerable<BrowseFilterViewModel> Texts => Filters.Where(f => f.IsText);

    public IEnumerable<BrowseFilterViewModel> Toggles => Filters.Where(f => f.IsToggle);

    public bool Has(string id) => Filters.Any(f => f.Filter.Id == id);

    public int Active => Filters.Count(f => f.IsActive);
}

public sealed partial class GameWorkspaceViewModel
{
    /// <summary>The chosen source's filters for this tab; null when it has none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFilters), nameof(FiltersText), nameof(HasActiveFilters), nameof(HasBrowseCategories))]
    public partial BrowseFiltersPanel? Filters { get; set; }

    [ObservableProperty]
    public partial bool IsFiltering { get; set; }

    public bool HasFilters => Filters is { Filters.Count: > 0 };

    public bool HasActiveFilters => Filters?.Active > 0;

    public string FiltersText => Filters?.Active is > 0 and var n ? $"Filters ({n})" : "Filters";

    private void FillFilters(ModSourceInfo? source)
    {
        var adult = Services.Core.AllowAdultMods;
        var offered = (source?.BrowseOptions.GetValueOrDefault(BrowseContent)?.Filters ?? []).Where(f => adult || !f.Adult).ToList();
        IsFiltering = false;
        Filters = offered.Count > 0 ? new BrowseFiltersPanel(offered) : null;
    }

    [RelayCommand]
    private void OpenFilters() => IsFiltering = HasFilters;

    /// <summary>Closes the panel and searches with what's set.</summary>
    [RelayCommand]
    private Task ApplyFilters()
    {
        IsFiltering = false;
        return SearchAsync();
    }

    [RelayCommand]
    private Task ClearFilters()
    {
        foreach (var f in Filters?.Filters ?? [])
        {
            f.Clear();
        }

        return ApplyFilters();
    }

    private void FiltersChanged()
    {
        OnPropertyChanged(nameof(FiltersText));
        OnPropertyChanged(nameof(HasActiveFilters));
    }
}
