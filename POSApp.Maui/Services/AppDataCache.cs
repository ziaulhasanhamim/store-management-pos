using System.Collections.Concurrent;

namespace POSApp.Maui.Services;

public sealed class AppDataCache
{
    private const int MaxEntries = 128;
    private const int EvictBatchSize = 32;

    private sealed record CacheEntry(object? Value, DateTimeOffset StoredAtUtc);

    private readonly ConcurrentDictionary<string, CacheEntry> _entries = new(StringComparer.Ordinal);

    public T? Get<T>(string key)
    {
        if (_entries.TryGetValue(key, out var entry) && entry.Value is T typed)
        {
            return typed;
        }
        return default;
    }

    public DateTimeOffset? GetTimestamp(string key) =>
        _entries.TryGetValue(key, out var entry) ? entry.StoredAtUtc : null;

    public void Set<T>(string key, T value)
    {
        _entries[key] = new CacheEntry(value, DateTimeOffset.UtcNow);
        if (_entries.Count > MaxEntries)
        {
            TrimOldest();
        }
    }

    public void Remove(string key) => _entries.TryRemove(key, out _);

    public void RemoveByPrefix(string prefix)
    {
        if (string.IsNullOrEmpty(prefix))
        {
            return;
        }

        foreach (var key in _entries.Keys)
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal))
            {
                _entries.TryRemove(key, out _);
            }
        }
    }

    public void Clear() => _entries.Clear();

    private void TrimOldest()
    {
        var oldestKeys = _entries
            .OrderBy(kv => kv.Value.StoredAtUtc)
            .Take(EvictBatchSize)
            .Select(kv => kv.Key)
            .ToArray();

        foreach (var key in oldestKeys)
        {
            _entries.TryRemove(key, out _);
        }
    }
}
