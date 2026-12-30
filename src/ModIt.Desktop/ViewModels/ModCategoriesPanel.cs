using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ModIt.Core;
using ModIt.Desktop.Services;

namespace ModIt.Desktop.ViewModels;

/// <summary>A category's heading in the Mods tab. Name null: the mods in no category, always last.</summary>
public sealed partial class ModCategoryViewModel(GameWorkspaceViewModel owner, string? name) : ObservableObject
{
    public string? Name { get; } = name;

    public string Title => Name ?? "Not in a category";

    public bool CanEdit => Name is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ToggleName))]
    public partial bool IsCollapsed { get; set; }

    public string ToggleName => $"{(IsCollapsed ? "Show" : "Hide")} the mods in {Title}";

    [ObservableProperty]
    public partial string CountText { get; set; } = "";

    /// <summary>Mods being dragged would go in here.</summary>
    [ObservableProperty]
    public partial bool IsDropTarget { get; set; }

    [RelayCommand]
    private void Toggle() => owner.ToggleCategory(this);

    [RelayCommand]
    private Task Rename() => owner.RenameCategoryAsync(this);

    [RelayCommand]
    private Task Delete() => owner.DeleteCategoryAsync(this);

    [RelayCommand]
    private void MoveUp() => owner.MoveCategory(this, -1);

    [RelayCommand]
    private void MoveDown() => owner.MoveCategory(this, +1);
}

/// <summary>
/// The Mods tab's two views: sorted, or by the user's categories. Categories only organize the list on screen; inside one,
/// mods are in load order and show their place in it.
/// </summary>
public sealed partial class GameWorkspaceViewModel : IRowDragOwner
{
    private readonly Dictionary<string, ModCategoryViewModel> _headings = new(StringComparer.Ordinal);
    private ModCategories _categories = ModCategories.None;
    private bool _uncategorizedCollapsed;

    /// <summary>The Mods tab's rows: mods, with their categories' headings in the category view.</summary>
    public ObservableCollection<object> ModItems { get; } = [];

    /// <summary>The rows picked in the Mods tab (Ctrl or Shift and click for several).</summary>
    public ObservableCollection<object> SelectedModItems { get; } = [];


    public ModRowViewModel? SelectedMod
    {
        get => SelectedModItems.OfType<ModRowViewModel>().FirstOrDefault();
        set
        {
            SelectedModItems.Clear();
            if (value is not null)
            {
                SelectedModItems.Add(value);
            }
        }
    }

    public bool IsCategoryView => _categories.Shown;

    public bool IsSortView => !IsCategoryView;

    public string ModViewText => IsCategoryView ? "View: Category" : "View: Sort by";

    /// <summary>Moving up and down by one only makes sense in load order.</summary>
    public bool ShowModArrows => IsSortView && IsLoadOrderSort;

    public bool ShowSortHint => IsSortView && !IsLoadOrderSort;

    public string ModsCaption => IsCategoryView
        ? "Categories only organize this list; each mod's number is its place in the load order. Drag mods to a category, or right-click them."
        : SectionDescription ?? "Lower in the list wins when two mods replace the same file. Alt+↑ / Alt+↓ reorders.";

    public bool NoModItems => ModItems.Count == 0 || (VisibleMods.Count == 0 && ModSearch.Trim().Length > 0);

    /// <summary>The Mods tab's View button: the other view.</summary>
    [RelayCommand]
    private void SwitchModView()
    {
        if (SaveCategories(_categories with { Shown = !_categories.Shown }))
        {
            ShowModView();
        }
    }

    private void ShowModView()
    {
        foreach (var name in new[] { nameof(IsCategoryView), nameof(IsSortView), nameof(ModViewText), nameof(ShowModArrows), nameof(ShowSortHint), nameof(ModsCaption) })
        {
            OnPropertyChanged(name);
        }

        ApplyModFilter();
    }

    private void LoadCategories()
    {
        _categories = SelectedProfile is { } profile ? Services.Core.ModCategoriesOf(_gameId, profile.Name) : ModCategories.None;
        ShowModView();
    }

    private bool SaveCategories(ModCategories changed)
    {
        if (SelectedProfile is not { } profile)
        {
            return false;
        }

        try
        {
            Services.Core.SetModCategories(_gameId, profile.Name, changed);
            _categories = Services.Core.ModCategoriesOf(_gameId, profile.Name);
            return true;
        }
        catch (Exception ex) when (ex is ModItException or IOException or UnauthorizedAccessException)
        {
            Services.Notifications.Show(NotificationLevel.Error, "Couldn't save the categories", ex.Message);
            return false;
        }
    }

    /// <summary>Lays out the rows for the view that's on.</summary>
    private void ShowModItems()
    {
        var items = new List<object>();
        if (!IsCategoryView)
        {
            items.AddRange(VisibleMods);
        }
        else
        {
            var searching = ModSearch.Trim().Length > 0;
            var left = VisibleMods.ToList();
            foreach (var category in _categories.Categories)
            {
                var names = category.Mods.ToHashSet(StringComparer.OrdinalIgnoreCase);
                Add(category.Name, left.Where(m => names.Contains(m.Name)).ToList(), category.Collapsed);
                left.RemoveAll(m => names.Contains(m.Name));
            }

            Add(null, left, _uncategorizedCollapsed);

            void Add(string? name, List<ModRowViewModel> mods, bool collapsed)
            {
                if (searching && mods.Count == 0)
                {
                    return;
                }

                if (!_headings.TryGetValue(name ?? "", out var heading))
                {
                    _headings[name ?? ""] = heading = new ModCategoryViewModel(this, name);
                }

                heading.CountText = mods.Count == 1 ? "1 mod" : $"{mods.Count} mods";
                heading.IsCollapsed = collapsed && !searching; // what's found is always in sight
                items.Add(heading);
                if (!heading.IsCollapsed)
                {
                    items.AddRange(mods);
                }
            }
        }

        RowList.Update(ModItems, items, SelectedModItems);
        OnPropertyChanged(nameof(NoModItems));
    }

    /// <summary>What an action on a row is for: every picked mod when it's among them, else only itself.</summary>
    private List<ModRowViewModel> PickedWith(ModRowViewModel row) => SelectedModItems.Contains(row) ? ModItems.OfType<ModRowViewModel>().Where(SelectedModItems.Contains).ToList() : [row];

    // ------------------------------------------------------------------ changing categories

    [RelayCommand]
    private async Task AddCategory() => await NewCategoryAsync([]);

    private async Task<bool> NewCategoryAsync(IReadOnlyList<ModRowViewModel> mods)
    {
        if ((await Services.Dialogs.PromptAsync("New category", "Name"))?.Trim() is not { } name || !IsGoodName(name, null))
        {
            return false;
        }

        if (!SaveCategories(_categories with { Categories = [.. Without(mods), new ModCategory(name, mods.Select(m => m.Name).ToList())] }))
        {
            return false;
        }

        ApplyModFilter();
        return true;
    }

    private bool IsGoodName(string name, string? instead)
    {
        if (ModItApp.CategoryNameProblem(name, _categories.Categories.Select(c => c.Name).Where(n => n != instead)) is not { } problem)
        {
            return true;
        }

        Services.Notifications.Show(NotificationLevel.Warning, "Pick another name", problem);
        return false;
    }

    private List<ModCategory> Without(IReadOnlyList<ModRowViewModel> mods)
    {
        var names = mods.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _categories.Categories.Select(c => c with { Mods = c.Mods.Where(m => !names.Contains(m)).ToList() }).ToList();
    }

    private void PutIn(IReadOnlyList<ModRowViewModel> mods, string? category)
    {
        var changed = Without(mods).Select(c => c.Name == category ? c with { Mods = [.. c.Mods, .. mods.Select(m => m.Name)] } : c).ToList();
        if (SaveCategories(_categories with { Categories = changed }))
        {
            ApplyModFilter();
        }
    }

    /// <summary>Right-click → Move to category: asks which one, for every picked mod.</summary>
    [RelayCommand]
    private async Task MoveToCategory(ModRowViewModel mod)
    {
        var mods = PickedWith(mod);
        var names = _categories.Categories.Select(c => c.Name).ToList();
        var what = mods.Count == 1 ? mod.Title : $"{mods.Count} mods";
        var choice = names.Count == 0 ? 0 : await Services.Dialogs.ChooseAsync($"Move {what} to a category", "This only changes where it's listed, not the load order.", [.. names, "New category…", "Not in a category"]);
        if (choice is not { } picked)
        {
            return;
        }

        if (names.Count == 0 || picked == names.Count)
        {
            if (!await NewCategoryAsync(mods))
            {
                return;
            }
        }
        else
        {
            PutIn(mods, picked < names.Count ? names[picked] : null);
        }

        if (!IsCategoryView)
        {
            SwitchModView(); // shows where it went
        }
    }

    internal void ToggleCategory(ModCategoryViewModel heading)
    {
        if (ModSearch.Trim().Length > 0)
        {
            return;
        }

        if (heading.Name is null)
        {
            _uncategorizedCollapsed = !_uncategorizedCollapsed;
        }
        else if (!SaveCategories(_categories with { Categories = _categories.Categories.Select(c => c.Name == heading.Name ? c with { Collapsed = !c.Collapsed } : c).ToList() }))
        {
            return;
        }

        ShowModItems();
    }

    internal async Task RenameCategoryAsync(ModCategoryViewModel heading)
    {
        if (heading.Name is { } old && (await Services.Dialogs.PromptAsync("Rename category", "Name", old))?.Trim() is { } name && name != old && IsGoodName(name, old)
            && SaveCategories(_categories with { Categories = _categories.Categories.Select(c => c.Name == old ? c with { Name = name } : c).ToList() }))
        {
            ShowModItems();
        }
    }

    internal async Task DeleteCategoryAsync(ModCategoryViewModel heading)
    {
        var mods = _categories.Categories.FirstOrDefault(c => c.Name == heading.Name)?.Mods.Count ?? 0;
        if (heading.Name is not { } name || (mods > 0 && !await Services.Dialogs.ConfirmAsync($"Delete the category {name}?", "Its mods stay in the modlist, under \"Not in a category\". The load order doesn't change.", "Delete category", destructive: true)))
        {
            return;
        }

        if (SaveCategories(_categories with { Categories = _categories.Categories.Where(c => c.Name != name).ToList() }))
        {
            ShowModItems();
        }
    }

    internal void MoveCategory(ModCategoryViewModel heading, int step)
    {
        var order = _categories.Categories.ToList();
        var from = order.FindIndex(c => c.Name == heading.Name);
        var to = from + step;
        if (from < 0 || to < 0 || to >= order.Count)
        {
            return;
        }

        (order[from], order[to]) = (order[to], order[from]);
        if (SaveCategories(_categories with { Categories = order }))
        {
            ShowModItems();
        }
    }

    // ------------------------------------------------------------------ load order by number

    /// <summary>Right-click → Change load order: asks for the mod's new place. Works in both views.</summary>
    [RelayCommand]
    private async Task ChangeModPlace(ModRowViewModel mod)
    {
        if (SelectedProfile is not { } profile
            || await Services.Dialogs.PromptAsync("Change load order", $"New place for {mod.Title}, from 1 to {Mods.Count}. The higher number wins when two mods replace the same file.",
                mod.Position.ToString(System.Globalization.CultureInfo.CurrentCulture)) is not { } answer)
        {
            return;
        }

        if (!int.TryParse(answer, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.CurrentCulture, out var place) || place < 1 || place > Mods.Count)
        {
            Services.Notifications.Show(NotificationLevel.Warning, "The load order didn't change", $"Enter a whole number from 1 to {Mods.Count}.");
            return;
        }

        if (place != mod.Position)
        {
            await MoveToAsync(profile.Name, mod, place - 1);
        }
    }

    // ------------------------------------------------------------------ dragging mods to a category

    bool IRowDragOwner.ShowsLine => false;

    IReadOnlyList<IDraggableRow> IRowDragOwner.MovingWith(IDraggableRow row) => IsCategoryView && row is ModRowViewModel mod ? PickedWith(mod) : [];

    bool IRowDragOwner.IsOneOfSeveral(IDraggableRow row) => SelectedModItems.Count > 1 && SelectedModItems.Contains(row);

    int IRowDragOwner.TargetFor(int gap, int row) => HeadingAt(row) is { } heading ? ModItems.IndexOf(heading) : -1;

    void IRowDragOwner.ShowTarget(int target)
    {
        foreach (var heading in _headings.Values)
        {
            heading.IsDropTarget = target >= 0 && target < ModItems.Count && ReferenceEquals(ModItems[target], heading);
        }
    }

    Task IRowDragOwner.DropAsync(IReadOnlyList<IDraggableRow> rows, int target)
    {
        if (HeadingAt(target) is { } heading)
        {
            var inside = _categories.Categories.FirstOrDefault(c => c.Name == heading.Name)?.Mods ?? [];
            var mods = rows.OfType<ModRowViewModel>().Where(m => !inside.Contains(m.Name, StringComparer.OrdinalIgnoreCase)).ToList();
            if (mods.Count > 0)
            {
                PutIn(mods, heading.Name);
            }
        }

        return Task.CompletedTask;
    }

    private ModCategoryViewModel? HeadingAt(int row) => row < 0 ? null : ModItems.Take(row + 1).OfType<ModCategoryViewModel>().LastOrDefault();
}
