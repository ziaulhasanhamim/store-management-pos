namespace POSApp.Maui.Services;

public sealed class AppDataCache
{
    private readonly object _gate = new();
    private readonly Dictionary<string, object?> _entries = new(StringComparer.Ordinal);

    public T? Get<T>(string key)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var value) && value is T typed)
            {
                return typed;
            }

            return default;
        }
    }

    public void Set<T>(string key, T value)
    {
        lock (_gate)
        {
            _entries[key] = value;
        }
    }

    public void Remove(string key)
    {
        lock (_gate)
        {
            _entries.Remove(key);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
        }
    }
}
