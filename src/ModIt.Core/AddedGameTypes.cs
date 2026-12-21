using System.Text.Json;

namespace ModIt.Core;

public sealed partial class ModItApp
{
    private string AddedGameTypesFile => Path.Combine(Paths.Home, "added-game-types.json");

    /// <summary>
    /// Game types added to My Games whose setups ModIt makes (one folder per modlist, e.g. instances): added like any
    /// other game, before any setup exists. Keys are "gamePluginId:gameType".
    /// </summary>
    public IReadOnlySet<string> AddedGameTypes()
    {
        try
        {
            return File.Exists(AddedGameTypesFile)
                ? (JsonSerializer.Deserialize<List<string>>(File.ReadAllText(AddedGameTypesFile)) ?? []).ToHashSet(StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    /// <summary>Adds a game type to My Games without creating a setup of it.</summary>
    public void AddGameType(string typeKey)
    {
        var all = AddedGameTypes().ToHashSet(StringComparer.Ordinal);
        if (all.Add(typeKey))
        {
            SaveAddedGameTypes(all);
        }
    }

    /// <summary>Takes a game type off My Games (its setups are removed separately).</summary>
    public void RemoveGameType(string typeKey)
    {
        var all = AddedGameTypes().ToHashSet(StringComparer.Ordinal);
        if (all.Remove(typeKey))
        {
            SaveAddedGameTypes(all);
        }
    }

    private void SaveAddedGameTypes(IEnumerable<string> keys)
    {
        var temp = AddedGameTypesFile + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(keys.Order(StringComparer.Ordinal).ToList()));
        File.Move(temp, AddedGameTypesFile, overwrite: true);
    }
}
