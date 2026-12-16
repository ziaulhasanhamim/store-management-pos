using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using POSApp.Client.DTOs;
using POSApp.Persistence;

namespace POSApp.Services;

/// <summary>
/// Provides live configuration values backed by the database AppSettings table so admin
/// customization changes override environment variables and appsettings.json without restarting.
/// </summary>
public sealed class AppSettingsConfigurationSource(AppSettingsConfigurationProvider provider) : IConfigurationSource
{
    public IConfigurationProvider Build(IConfigurationBuilder builder) => provider;
}

public sealed class AppSettingsConfigurationProvider : ConfigurationProvider
{
    private readonly Lock _sync = new();
    private volatile AppCustomizationSettings? _cachedSettings;

    public AppCustomizationSettings? TryGetCachedSettings() => _cachedSettings;

    public void SetCachedSettings(AppCustomizationSettings? settings) => _cachedSettings = settings;

    public override void Load()
    {
        // Loaded asynchronously once EF Core migrations have completed (and updated live on Admin Save/Reset).
    }

    public void Apply(IReadOnlyDictionary<string, string?> values)
    {
        var next = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in values)
        {
            if (AppSettingsService.ConfigOverrideKeys.Contains(pair.Key))
            {
                next[pair.Key] = pair.Value;
            }
        }

        lock (_sync)
        {
            Data = next;
            _cachedSettings = null;
        }
        OnReload();
    }

    public void Reset()
    {
        lock (_sync)
        {
            Data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            _cachedSettings = null;
        }
        OnReload();
    }

    public async Task LoadFromDatabaseAsync(IServiceProvider services, CancellationToken ct = default)
    {
        try
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetService<AppDbContext>();
            if (db is null)
            {
                return;
            }

            var rows = await db.AppSettings.AsNoTracking()
                .ToDictionaryAsync(s => s.Key, s => (string?)s.Value, StringComparer.OrdinalIgnoreCase, ct);
            Apply(rows);
        }
        catch
        {
            // Ignore when starting before database creation or during design-time tooling (e.g. dotnet ef).
        }
    }
}
