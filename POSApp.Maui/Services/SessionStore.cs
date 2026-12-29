using System.Net;
using System.Text.Json;
using Microsoft.Maui.Storage;
using POSApp.Shared.DTOs;

namespace POSApp.Maui.Services;

public sealed record PersistedCookie(
    string Name,
    string Value,
    string Path,
    string Domain,
    bool Secure,
    bool HttpOnly,
    DateTimeOffset? ExpiresUtc);

public sealed record PersistedSessionEnvelope(
    string ServerUrl,
    AuthSessionDto? Session,
    IReadOnlyList<PersistedCookie> Cookies);

public sealed class SessionStore
{
    private const string StorageKey = "native.session.v1";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly object _gate = new();
    private readonly string _fallbackPath;
    private PersistedSessionEnvelope? _cached;
    private bool _loaded;

    public SessionStore()
    {
        _fallbackPath = Path.Combine(FileSystem.AppDataDirectory, "native-session.json");
    }

    public AuthSessionDto? LoadSession()
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            return _cached?.Session;
        }
    }

    public IReadOnlyList<PersistedCookie> LoadCookies()
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            return _cached?.Cookies ?? [];
        }
    }

    public void SaveSession(AuthSessionDto? session)
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            var cookies = _cached?.Cookies ?? [];
            _cached = new PersistedSessionEnvelope(BuildConfig.ServerUrl, session, cookies);
            PersistLocked(_cached);
        }
    }

    public void SaveCookies(IEnumerable<Cookie> cookies)
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            var list = cookies
                .Where(c => !c.Expired && !string.IsNullOrEmpty(c.Name))
                .Select(c => new PersistedCookie(
                    c.Name,
                    c.Value,
                    string.IsNullOrWhiteSpace(c.Path) ? "/" : c.Path,
                    c.Domain ?? string.Empty,
                    c.Secure,
                    c.HttpOnly,
                    c.Expires == DateTime.MinValue ? null : new DateTimeOffset(DateTime.SpecifyKind(c.Expires, DateTimeKind.Utc))))
                .ToList();

            _cached = new PersistedSessionEnvelope(BuildConfig.ServerUrl, _cached?.Session, list);
            PersistLocked(_cached);
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _cached = new PersistedSessionEnvelope(BuildConfig.ServerUrl, null, []);
            _loaded = true;

            try
            {
                SecureStorage.Default.Remove(StorageKey);
            }
            catch
            {
                // Ignore SecureStorage errors on ad-hoc signed builds.
            }

            try
            {
                if (File.Exists(_fallbackPath))
                {
                    File.Delete(_fallbackPath);
                }
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }

    private void EnsureLoadedLocked()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        string? raw = null;

        try
        {
            raw = SecureStorage.Default.GetAsync(StorageKey).GetAwaiter().GetResult();
        }
        catch
        {
            // Ad-hoc signed macOS builds lack keychain entitlements; fall through to app-data file.
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                if (File.Exists(_fallbackPath))
                {
                    raw = File.ReadAllText(_fallbackPath);
                }
            }
            catch
            {
                raw = null;
            }
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            _cached = new PersistedSessionEnvelope(BuildConfig.ServerUrl, null, []);
            return;
        }

        try
        {
            var envelope = JsonSerializer.Deserialize<PersistedSessionEnvelope>(raw, JsonOptions);
            if (envelope is null || !string.Equals(envelope.ServerUrl, BuildConfig.ServerUrl, StringComparison.OrdinalIgnoreCase))
            {
                _cached = new PersistedSessionEnvelope(BuildConfig.ServerUrl, null, []);
                return;
            }

            _cached = envelope;
        }
        catch
        {
            _cached = new PersistedSessionEnvelope(BuildConfig.ServerUrl, null, []);
        }
    }

    private void PersistLocked(PersistedSessionEnvelope envelope)
    {
        var json = JsonSerializer.Serialize(envelope, JsonOptions);
        var savedSecure = false;

        try
        {
            SecureStorage.Default.SetAsync(StorageKey, json).GetAwaiter().GetResult();
            savedSecure = true;
        }
        catch
        {
            savedSecure = false;
        }

        if (savedSecure)
        {
            try
            {
                if (File.Exists(_fallbackPath))
                {
                    File.Delete(_fallbackPath);
                }
            }
            catch
            {
                // Ignore cleanup error.
            }

            return;
        }

        try
        {
            var dir = Path.GetDirectoryName(_fallbackPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(_fallbackPath, json);

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(_fallbackPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        catch
        {
            // Keep running in-memory if filesystem write fails.
        }
    }
}
