using System.Text.Json;
using ModIt.Storage;

namespace ModIt.Core;

/// <summary>A category of a modlist's Mods tab and the names of the mods in it.</summary>
public sealed record ModCategory(string Name, IReadOnlyList<string> Mods)
{
    /// <summary>Its mods are hidden in the list.</summary>
    public bool Collapsed { get; init; }
}

/// <summary>How a modlist's Mods tab is arranged. Shown: by category instead of sorted.</summary>
public sealed record ModCategories(bool Shown, IReadOnlyList<ModCategory> Categories)
{
    public static ModCategories None { get; } = new(false, []);
}

/// <summary>Categories the user made to organize a modlist's mods on screen. They never change the load order.</summary>
public sealed partial class ModItApp
{
    public const int MaxCategoryName = 60;
    private const int MaxCategories = 200;

    private readonly Lock _categoriesLock = new();

    private string CategoriesFile => Path.Combine(Paths.Home, "mod-categories.json");

    /// <summary>By modlist (its uid).</summary>
    private Dictionary<string, ModCategories> ReadCategories()
    {
        try
        {
            return File.Exists(CategoriesFile) ? JsonSerializer.Deserialize<Dictionary<string, ModCategories>>(File.ReadAllText(CategoriesFile)) ?? [] : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return [];
        }
    }

    public ModCategories ModCategoriesOf(string gameId, string profile) => CategoriesOf(ResolveProfile(gameId, profile));

    private ModCategories CategoriesOf(ProfileRow profile)
    {
        lock (_categoriesLock)
        {
            return ReadCategories().GetValueOrDefault(profile.Uid) is { Categories: not null } mine ? mine : ModCategories.None;
        }
    }

    /// <summary>What's wrong with a category's name, or null.</summary>
    public static string? CategoryNameProblem(string name, IEnumerable<string> others) =>
        name.Trim().Length is 0 or > MaxCategoryName || name.Any(char.IsControl) ? $"A category's name has 1 to {MaxCategoryName} characters."
        : others.Contains(name.Trim(), StringComparer.OrdinalIgnoreCase) ? $"There's already a category named {name.Trim()}."
        : null;

    /// <summary>Saves how the Mods tab is arranged. A mod named in several categories stays in the first.</summary>
    public void SetModCategories(string gameId, string profile, ModCategories arrangement)
    {
        if (arrangement.Categories.Count > MaxCategories)
        {
            throw new ModItException($"A modlist can have up to {MaxCategories} categories.");
        }

        var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var categories = new List<ModCategory>();
        foreach (var category in arrangement.Categories)
        {
            if (CategoryNameProblem(category.Name, categories.Select(c => c.Name)) is { } problem)
            {
                throw new ModItException(problem);
            }

            categories.Add(category with { Name = category.Name.Trim(), Mods = category.Mods.Where(placed.Add).ToList() });
        }

        SaveCategories(ResolveProfile(gameId, profile), arrangement with { Categories = categories });
    }

    private void SaveCategories(ProfileRow profile, ModCategories? arrangement)
    {
        lock (_categoriesLock)
        {
            var all = ReadCategories();
            if (!all.Remove(profile.Uid) && arrangement is null)
            {
                return;
            }

            if (arrangement is not null)
            {
                all[profile.Uid] = arrangement;
            }

            var temp = CategoriesFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(all));
            File.Move(temp, CategoriesFile, overwrite: true);
        }
    }
}
