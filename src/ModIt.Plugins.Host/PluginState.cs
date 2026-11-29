using System.Collections.Concurrent;
using System.Text.Json;

namespace ModIt.Plugins.Host;

/// <summary>User decisions about plugins (enabled, permission grants), persisted as JSON in the plugins folder.</summary>
public sealed class PluginStateStore
{
    private readonly string _path;
    private readonly object _gate = new();
    private Dictionary<string, PluginUserState> _state;

    public PluginStateStore(string path)
    {
        _path = path;
        _state = Load(path);
    }

    public PluginUserState Get(string pluginId)
    {
        lock (_gate)
        {
            return _state.TryGetValue(pluginId, out var s) ? s : new PluginUserState();
        }
    }

    public bool Has(string pluginId)
    {
        lock (_gate)
        {
            return _state.ContainsKey(pluginId);
        }
    }

    public void Set(string pluginId, PluginUserState state)
    {
        lock (_gate)
        {
            _state[pluginId] = state;
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_state, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, _path, overwrite: true);
        }
    }

    private static Dictionary<string, PluginUserState> Load(string path)
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<Dictionary<string, PluginUserState>>(File.ReadAllText(path)) ?? []
                : [];
        }
        catch (JsonException)
        {
            // Corrupt state: start safe (everything disabled until the user decides again).
            return [];
        }
    }
}

public sealed record PluginUserState
{
    public bool Enabled { get; init; }

    /// <summary>Granted permission names. Never more than the manifest requests.</summary>
    public IReadOnlyList<string> Granted { get; init; } = [];

    /// <summary>The plugin version these decisions were made for (re-approval needed if permissions expand).</summary>
    public string? DecidedForVersion { get; init; }

    /// <summary>Values of the plugin's non-secret settings. Secret ones live in the OS credential store, never here.</summary>
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();
}

public sealed record AuditEntry(DateTimeOffset At, string PluginId, string Method, string Outcome, string? Detail);

/// <summary>Records what plugins asked the host to do (always denials; allowed file access too). Kept in memory and on disk.</summary>
public sealed class PluginAuditLog(string directory)
{
    private const int MaxInMemory = 500;
    private readonly ConcurrentQueue<AuditEntry> _recent = new();
    private readonly object _fileGate = new();

    public void Record(string pluginId, string method, string outcome, string? detail = null)
    {
        var entry = new AuditEntry(DateTimeOffset.Now, pluginId, method, outcome, detail);
        _recent.Enqueue(entry);
        while (_recent.Count > MaxInMemory && _recent.TryDequeue(out _))
        {
        }

        lock (_fileGate)
        {
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, "audit.log"), $"{entry.At:O}\t{pluginId}\t{method}\t{outcome}\t{detail}{Environment.NewLine}");
        }
    }

    public IReadOnlyList<AuditEntry> Recent(string pluginId, int count = 50) =>
        _recent.Where(e => e.PluginId == pluginId).Reverse().Take(count).ToList();
}
