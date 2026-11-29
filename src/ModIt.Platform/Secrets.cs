namespace ModIt.Platform;

/// <summary>
/// Credentials the user saves in ModIt (e.g. a plugin's access token), kept in the OS credential store
/// (SECURITY_MODEL.md §5). Values never go to plugins, logs, the database, modlists or diagnostics.
/// </summary>
public interface ISecretStore
{
    string? Get(string key);

    void Set(string key, string value);

    void Delete(string key);
}

/// <summary>For tests and platforms without a credential store: kept in memory only, gone when ModIt exits.</summary>
public sealed class InMemorySecretStore : ISecretStore
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public string? Get(string key)
    {
        lock (_gate)
        {
            return _values.GetValueOrDefault(key);
        }
    }

    public void Set(string key, string value)
    {
        lock (_gate)
        {
            _values[key] = value;
        }
    }

    public void Delete(string key)
    {
        lock (_gate)
        {
            _values.Remove(key);
        }
    }
}
