using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Maui.Storage;

namespace POSApp.Maui.Services;

/// <summary>
/// Atomic local JSON draft storage under <c>FileSystem.AppDataDirectory/drafts</c>
/// for resilient offline resume of Receiving and Stock Transfer editors.
/// </summary>
public sealed class LocalDraftStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    private readonly object _sync = new();
    private readonly string _draftsDirectory = Path.Combine(FileSystem.AppDataDirectory, "drafts");
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _pendingSaves = new(StringComparer.Ordinal);

    private string ResolveDraftPath(string key)
    {
        var safe = SanitizeKey(key);
        return Path.Combine(_draftsDirectory, $"{safe}.json");
    }

    private static string SanitizeKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return "draft";
        }

        return string.Create(key.Length, key, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
            {
                var c = source[i];
                span[i] = char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_';
            }
        });
    }

    public T? Load<T>(string key) where T : class
    {
        lock (_sync)
        {
            try
            {
                var path = ResolveDraftPath(key);
                if (!File.Exists(path))
                {
                    return null;
                }
                var json = File.ReadAllText(path);
                return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<T>(json, JsonOptions);
            }
            catch
            {
                return null;
            }
        }
    }

    public void Save<T>(string key, T draft) where T : class
    {
        CancelPendingSave(key);
        WriteDraftAtomic(key, draft);
    }

    public void ScheduleSave<T>(string key, T draft, int delayMs = 350) where T : class
    {
        var cts = new CancellationTokenSource();
        var prev = _pendingSaves.AddOrUpdate(key, cts, (_, existing) =>
        {
            CancelAndDispose(existing);
            return cts;
        });
        if (!ReferenceEquals(prev, cts))
        {
            CancelAndDispose(prev);
        }

        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                if (delayMs > 0)
                {
                    await Task.Delay(delayMs, token).ConfigureAwait(false);
                }
                if (!token.IsCancellationRequested)
                {
                    WriteDraftAtomic(key, draft);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            finally
            {
                if (_pendingSaves.TryGetValue(key, out var current) && ReferenceEquals(current, cts))
                {
                    _pendingSaves.TryRemove(key, out _);
                }
                CancelAndDispose(cts);
            }
        }, CancellationToken.None);
    }

    public void Delete(string key)
    {
        CancelPendingSave(key);
        lock (_sync)
        {
            try
            {
                var path = ResolveDraftPath(key);
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
            }
        }
    }

    private void WriteDraftAtomic<T>(string key, T draft) where T : class
    {
        lock (_sync)
        {
            try
            {
                var path = ResolveDraftPath(key);
                Directory.CreateDirectory(_draftsDirectory);
                var tmp = path + ".tmp";
                var json = JsonSerializer.Serialize(draft, JsonOptions);
                File.WriteAllText(tmp, json);
                File.Move(tmp, path, overwrite: true);
            }
            catch
            {
                // Local draft persistence is best-effort and must never crash an editor.
            }
        }
    }

    private void CancelPendingSave(string key)
    {
        if (_pendingSaves.TryRemove(key, out var pending))
        {
            CancelAndDispose(pending);
        }
    }

    private static void CancelAndDispose(CancellationTokenSource cts)
    {
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        try { cts.Dispose(); } catch (ObjectDisposedException) { }
    }
}
