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

    private static string ResolveDraftPath(string key)
    {
        var safe = new string(key.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        if (string.IsNullOrWhiteSpace(safe))
        {
            safe = "draft";
        }
        return Path.Combine(FileSystem.AppDataDirectory, "drafts", $"{safe}.json");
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
        lock (_sync)
        {
            try
            {
                var path = ResolveDraftPath(key);
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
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

    public void Delete(string key)
    {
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
}
