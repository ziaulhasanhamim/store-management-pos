using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using POSApp.Client.DTOs;
using POSApp.Persistence;
using POSApp.Persistence.Entities;

namespace POSApp.Services;

/// <summary>
/// Manages persistent store-level customization toggles and defaults with per-request caching.
/// </summary>
public sealed class AppSettingsService(IServiceScopeFactory scopes, IConfiguration? configuration = null)
{
    public const string OnlineDeliveryEnabledKey = "Features:OnlineDeliveryEnabled";
    public const string DefaultDeliveryChargeKey = "Delivery:DefaultCharge";

    private AppCustomizationSettings? _cached;

    public async Task<AppCustomizationSettings> GetAsync(CancellationToken ct = default)
    {
        if (_cached is not null)
        {
            return _cached;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        _cached = await ReadAsync(db, configuration, ct);
        return _cached;
    }

    public static async Task<AppCustomizationSettings> ReadAsync(
        AppDbContext db, IConfiguration? configuration = null, CancellationToken ct = default)
    {
        var rows = await db.AppSettings.AsNoTracking()
            .ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.OrdinalIgnoreCase, ct);

        var onlineDeliveryEnabled = rows.TryGetValue(OnlineDeliveryEnabledKey, out var rawEnabled)
            && bool.TryParse(rawEnabled, out var parsedEnabled)
            && parsedEnabled;

        decimal defaultCharge;
        if (rows.TryGetValue(DefaultDeliveryChargeKey, out var rawCharge)
            && decimal.TryParse(rawCharge, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedCharge))
        {
            defaultCharge = Math.Max(0m, parsedCharge);
        }
        else
        {
            defaultCharge = Math.Max(0m, configuration?.GetValue<decimal>("Delivery:DefaultCharge") ?? 0m);
        }

        return new AppCustomizationSettings
        {
            OnlineDeliveryEnabled = onlineDeliveryEnabled,
            DefaultDeliveryCharge = decimal.Round(defaultCharge, 2, MidpointRounding.AwayFromZero)
        };
    }

    public async Task<AppCustomizationSettings> SaveAsync(
        ClaimsPrincipal actor, AppCustomizationInput input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var saved = await StoreOperation.RunAsync<AppCustomizationSettings>(async () =>
        {
            StoreAccess.Money(input.DefaultDeliveryCharge, "Default delivery charge");

            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var actorId = await StoreAccess.RequireAsync(db, actor, AppPolicies.ManageUsers, ct);

            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

            var before = await ReadAsync(db, configuration, ct);
            var roundedCharge = decimal.Round(input.DefaultDeliveryCharge, 2, MidpointRounding.AwayFromZero);
            var now = DateTimeOffset.UtcNow;

            var existing = await db.AppSettings
                .Where(s => s.Key == OnlineDeliveryEnabledKey || s.Key == DefaultDeliveryChargeKey)
                .ToDictionaryAsync(s => s.Key, StringComparer.OrdinalIgnoreCase, ct);

            Upsert(db, existing, OnlineDeliveryEnabledKey, input.OnlineDeliveryEnabled ? "true" : "false", actorId, now);
            Upsert(db, existing, DefaultDeliveryChargeKey, roundedCharge.ToString("0.00", CultureInfo.InvariantCulture), actorId, now);

            var after = new AppCustomizationSettings
            {
                OnlineDeliveryEnabled = input.OnlineDeliveryEnabled,
                DefaultDeliveryCharge = roundedCharge
            };

            db.RecordChanges.Add(new RecordChange
            {
                RecordType = "AppSetting",
                RecordId = 1,
                Action = "Update",
                Reason = "Updated app customization settings",
                Before = JsonSerializer.Serialize(before),
                After = JsonSerializer.Serialize(after),
                CreatedByUserId = actorId
            });

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return after;
        }, ct);

        _cached = saved;
        return saved;
    }

    private static void Upsert(
        AppDbContext db,
        Dictionary<string, AppSetting> existing,
        string key,
        string value,
        int actorId,
        DateTimeOffset now)
    {
        if (existing.TryGetValue(key, out var row))
        {
            row.Value = value;
            row.UpdatedAt = now;
            row.UpdatedByUserId = actorId;
        }
        else
        {
            db.AppSettings.Add(new AppSetting
            {
                Key = key,
                Value = value,
                UpdatedAt = now,
                UpdatedByUserId = actorId
            });
        }
    }
}
