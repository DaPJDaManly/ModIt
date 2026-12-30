using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModIt.Storage;

namespace ModIt.Core;

/// <summary>
/// The order the user put a game's load order entries (e.g. plugin files) in, for each modlist. The game's plugin follows
/// it as far as the game allows (masters first), and puts entries the user hasn't placed after the others.
/// </summary>
public sealed partial class ModItApp
{
    /// <summary>Order: every entry's name, first loaded first. Kept: which load order file the modlist had then.</summary>
    private sealed record PluginOrder(IReadOnlyList<string> Order, string Kept);

    private readonly Lock _pluginOrderLock = new();

    private string PluginOrderFile => Path.Combine(Paths.Home, "plugin-order.json");

    /// <summary>By modlist (its uid).</summary>
    private Dictionary<string, PluginOrder> ReadPluginOrders()
    {
        try
        {
            return File.Exists(PluginOrderFile) ? JsonSerializer.Deserialize<Dictionary<string, PluginOrder>>(File.ReadAllText(PluginOrderFile)) ?? [] : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return [];
        }
    }

    private PluginOrder? PluginOrderOf(ProfileRow profile)
    {
        lock (_pluginOrderLock)
        {
            return ReadPluginOrders().GetValueOrDefault(profile.Uid) is { Order.Count: > 0 } order ? order : null;
        }
    }

    private void SavePluginOrder(ProfileRow profile, IReadOnlyList<string> order)
    {
        lock (_pluginOrderLock)
        {
            var all = ReadPluginOrders();
            if (!all.Remove(profile.Uid) && order.Count == 0)
            {
                return;
            }

            if (order.Count > 0)
            {
                var installation = Library.GetInstallation(profile.InstallationId);
                all[profile.Uid] = new PluginOrder(order, FingerprintOf(KeptProfileFiles(Library.GetGame(installation.GameId), installation, profile)));
            }

            var temp = PluginOrderFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(all));
            File.Move(temp, PluginOrderFile, overwrite: true);
        }
    }

    private static string FingerprintOf(IReadOnlyList<GeneratedFile> kept) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0', kept.Select(k => $"{k.RootId}/{k.RelPath}\0{k.Content}")))));

    /// <summary>Whether the user ordered the modlist's plugins by hand.</summary>
    public bool HasPluginOrder(string gameId, string profile) => PluginOrderOf(ResolveProfile(gameId, profile)) is not null;

    /// <summary>
    /// Sets the order of the modlist's load order entries, from the next deploy on; none: ModIt works it out again.
    /// </summary>
    public void SetPluginOrder(string gameId, string profile, IReadOnlyList<string> order)
    {
        if (order.Count > MaxPluginStates || !order.All(IsPluginName))
        {
            throw new ModItException("That isn't a list of plugins.");
        }

        SavePluginOrder(ResolveProfile(gameId, profile), order.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>The order, for a shared modlist; null when the user didn't set one.</summary>
    internal JsonArray? ExportPluginOrder(ProfileRow profile) =>
        PluginOrderOf(profile) is { } mine ? new JsonArray(mine.Order.Select(n => (JsonNode?)JsonValue.Create(n)).ToArray()) : null;

    /// <summary>Takes over the order of a shared modlist (nothing: the modlist has none).</summary>
    internal void ImportPluginOrder(ProfileRow profile, JsonNode? shared) => SavePluginOrder(profile,
        ((shared as JsonArray)?.Take(MaxPluginStates) ?? []).Select(n => n is JsonValue v && v.TryGetValue<string>(out var name) && IsPluginName(name) ? name : null)
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList());
}
