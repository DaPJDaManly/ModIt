using System.Text.Json;
using System.Text.Json.Nodes;
using ModIt.Storage;

namespace ModIt.Core;

/// <summary>
/// Entries of a game's load order (e.g. plugin files) the user turned on or off, for each modlist. The game's plugin
/// decides what loads otherwise, and leaves out the ones turned off when it writes the load order.
/// </summary>
public sealed partial class ModItApp
{
    private const int MaxPluginStates = 10_000;

    private readonly Lock _pluginStatesLock = new();

    private string PluginStatesFile => Path.Combine(Paths.Home, "plugin-states.json");

    /// <summary>By modlist (its uid), then by file name.</summary>
    private Dictionary<string, Dictionary<string, bool>> ReadPluginStates()
    {
        try
        {
            return File.Exists(PluginStatesFile) ? JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, bool>>>(File.ReadAllText(PluginStatesFile)) ?? [] : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return [];
        }
    }

    private Dictionary<string, bool> PluginStatesOf(ProfileRow profile)
    {
        lock (_pluginStatesLock)
        {
            return new(ReadPluginStates().GetValueOrDefault(profile.Uid) ?? [], StringComparer.OrdinalIgnoreCase);
        }
    }

    private void ChangePluginStates(ProfileRow profile, Action<Dictionary<string, bool>> change)
    {
        lock (_pluginStatesLock)
        {
            var all = ReadPluginStates();
            var mine = new Dictionary<string, bool>(all.GetValueOrDefault(profile.Uid) ?? [], StringComparer.OrdinalIgnoreCase);
            change(mine);
            if (!all.Remove(profile.Uid) && mine.Count == 0)
            {
                return;
            }

            if (mine.Count > 0)
            {
                all[profile.Uid] = mine;
            }

            var temp = PluginStatesFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(all));
            File.Move(temp, PluginStatesFile, overwrite: true);
        }
    }

    private static bool IsPluginName(string name) => name.Length is > 0 and <= 260 && !name.Any(c => char.IsControl(c) || c is '/' or '\\' or ':');

    /// <summary>Turns an entry of the modlist's load order on or off, from the next deploy on. Its mod's other files stay.</summary>
    public void SetPluginEnabled(string gameId, string profile, string plugin, bool enabled)
    {
        if (!IsPluginName(plugin))
        {
            throw new ModItException("That isn't the name of a plugin.");
        }

        ChangePluginStates(ResolveProfile(gameId, profile), mine => mine[plugin] = enabled);
    }

    /// <summary>The choices, for a shared modlist; null when there are none.</summary>
    internal JsonObject? ExportPluginStates(ProfileRow profile)
    {
        var states = PluginStatesOf(profile);
        return states.Count == 0 ? null : new JsonObject(states.OrderBy(s => s.Key, StringComparer.OrdinalIgnoreCase).Select(s => KeyValuePair.Create(s.Key, (JsonNode?)JsonValue.Create(s.Value))));
    }

    /// <summary>Takes over the choices of a shared modlist (nothing: the modlist has none).</summary>
    internal void ImportPluginStates(ProfileRow profile, JsonNode? shared) => ChangePluginStates(profile, mine =>
    {
        mine.Clear();
        foreach (var (name, value) in (shared as JsonObject)?.Take(MaxPluginStates) ?? [])
        {
            if (IsPluginName(name) && value is JsonValue v && v.TryGetValue<bool>(out var on))
            {
                mine[name] = on;
            }
        }
    });
}
