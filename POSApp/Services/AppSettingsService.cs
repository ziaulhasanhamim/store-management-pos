using System.Collections.Frozen;
using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using POSApp.Client.DTOs;
using POSApp.Client.Services;
using POSApp.Persistence;
using POSApp.Persistence.Entities;

namespace POSApp.Services;

/// <summary>
/// Manages persistent store-level customization toggles, branding, localization, and defaults
/// with per-request caching and live IConfiguration override propagation.
/// </summary>
public sealed class AppSettingsService(
    IServiceScopeFactory scopes,
    IConfiguration? configuration = null,
    AppSettingsConfigurationProvider? configProvider = null)
{
    public const string OnlineDeliveryEnabledKey = "Features:OnlineDeliveryEnabled";
    public const string ShowPaymentBreakdownOnBillKey = "Features:ShowPaymentBreakdownOnBill";
    public const string DefaultDeliveryChargeKey = "Delivery:DefaultCharge";
    public const string StoreNameKey = "StoreName";
    public const string StoreSubtitleKey = "StoreSubtitle";
    public const string StoreAddressKey = "Store:Address";
    public const string StoreCityKey = "Store:City";
    public const string StorePhoneKey = "Store:Phone";
    public const string StoreEmailKey = "Store:Email";
    public const string StoreWebsiteKey = "Store:Website";
    public const string InvoiceFooterKey = "Store:InvoiceFooter";
    public const string CurrencyCodeKey = "CurrencyCode";
    public const string BusinessTimeZoneKey = "BusinessTimeZone";

    public const string DefaultInvoiceFooter = "There is no return, exchange or refund policy. Goods must be checked for official defects here.";

    public static readonly FrozenSet<string> ConfigOverrideKeys = FrozenSet.ToFrozenSet(
    [
        OnlineDeliveryEnabledKey,
        ShowPaymentBreakdownOnBillKey,
        DefaultDeliveryChargeKey,
        StoreNameKey,
        StoreSubtitleKey,
        StoreAddressKey,
        StoreCityKey,
        StorePhoneKey,
        StoreEmailKey,
        StoreWebsiteKey,
        InvoiceFooterKey,
        CurrencyCodeKey,
        BusinessTimeZoneKey
    ], StringComparer.OrdinalIgnoreCase);

    private static readonly string[] ConfigOverrideKeyList = [.. ConfigOverrideKeys];

    public static readonly IReadOnlyList<(string Id, string Label)> CommonTimeZones =
    [
        ("Asia/Dhaka", "Asia/Dhaka (UTC+06:00 · Bangladesh)"),
        ("Asia/Kolkata", "Asia/Kolkata (UTC+05:30 · India)"),
        ("Asia/Dubai", "Asia/Dubai (UTC+04:00 · UAE)"),
        ("Asia/Riyadh", "Asia/Riyadh (UTC+03:00 · Saudi Arabia)"),
        ("Asia/Singapore", "Asia/Singapore (UTC+08:00 · Singapore)"),
        ("Europe/London", "Europe/London (UTC+00:00 · UK)"),
        ("America/New_York", "America/New_York (UTC-05:00 · US Eastern)"),
        ("America/Chicago", "America/Chicago (UTC-06:00 · US Central)"),
        ("America/Los_Angeles", "America/Los_Angeles (UTC-08:00 · US Pacific)"),
        ("Australia/Sydney", "Australia/Sydney (UTC+10:00 · Australia)"),
        ("UTC", "UTC (Coordinated Universal Time)")
    ];

    private AppCustomizationSettings? _cached;

    public async Task<AppCustomizationSettings> GetAsync(CancellationToken ct = default)
    {
        if (_cached is not null)
        {
            return _cached;
        }

        if (configProvider?.TryGetCachedSettings() is { } shared)
        {
            _cached = shared;
            return shared;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        _cached = await ReadAsync(db, configuration, ct);
        configProvider?.SetCachedSettings(_cached);
        return _cached;
    }

    public static async Task<AppCustomizationSettings> ReadAsync(
        AppDbContext db, IConfiguration? configuration = null, CancellationToken ct = default)
    {
        var rows = await db.AppSettings.AsNoTracking()
            .ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.OrdinalIgnoreCase, ct);

        return MapSettings(rows, configuration);
    }

    public async Task<AppCustomizationSettings> SaveAsync(
        ClaimsPrincipal actor, AppCustomizationInput input, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(input);

        var (saved, liveRows) = await StoreOperation.RunAsync<(AppCustomizationSettings Settings, Dictionary<string, string?> LiveRows)>(async () =>
        {
            StoreAccess.Money(input.DefaultDeliveryCharge, "Default delivery charge");

            string? normalizedStoreName = null;
            if (input.StoreName is not null)
            {
                normalizedStoreName = input.StoreName.Trim();
                if (normalizedStoreName.Length == 0 || normalizedStoreName.Length > 120)
                {
                    throw new ValidationException("Store name is required (up to 120 characters).");
                }
            }

            var normalizedSubtitle = NormalizeOptional(input.StoreSubtitle, 120, "Store subtitle");
            var normalizedAddress = NormalizeOptional(input.StoreAddress, 250, "Store address");
            var normalizedCity = NormalizeOptional(input.StoreCity, 150, "Store city");
            var normalizedPhone = NormalizeOptional(input.StorePhone, 64, "Store phone");
            var normalizedEmail = NormalizeOptional(input.StoreEmail, 150, "Store email");
            var normalizedWebsite = NormalizeOptional(input.StoreWebsite, 150, "Website URL");
            var normalizedInvoiceFooter = NormalizeOptional(input.InvoiceFooter, 400, "Invoice footer");

            string? normalizedCurrency = null;
            if (input.CurrencyCode is not null)
            {
                normalizedCurrency = input.CurrencyCode.Trim().ToUpperInvariant();
                if (normalizedCurrency.Length == 0 || normalizedCurrency.Length > 10 || normalizedCurrency.Any(char.IsWhiteSpace))
                {
                    throw new ValidationException("Currency code must be 1 to 10 characters (e.g. BDT, USD).");
                }
            }

            string? normalizedTimeZone = null;
            if (input.BusinessTimeZone is not null)
            {
                normalizedTimeZone = input.BusinessTimeZone.Trim();
                if (normalizedTimeZone.Length == 0 || normalizedTimeZone.Length > 100
                    || !TimeZoneInfo.TryFindSystemTimeZoneById(normalizedTimeZone, out _))
                {
                    throw new ValidationException("Select a valid business time zone.");
                }
            }

            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var actorId = await StoreAccess.RequireAsync(db, actor, AppPolicies.ManageUsers, ct);

            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

            var existing = await db.AppSettings
                .Where(s => ConfigOverrideKeyList.Contains(s.Key))
                .ToDictionaryAsync(s => s.Key, StringComparer.OrdinalIgnoreCase, ct);

            var before = MapSettings(
                existing.ToDictionary(k => k.Key, v => v.Value.Value, StringComparer.OrdinalIgnoreCase),
                configuration);

            var roundedCharge = decimal.Round(input.DefaultDeliveryCharge, 2, MidpointRounding.AwayFromZero);
            var now = DateTimeOffset.UtcNow;

            Upsert(db, existing, OnlineDeliveryEnabledKey, input.OnlineDeliveryEnabled ? "true" : "false", actorId, now);
            Upsert(db, existing, ShowPaymentBreakdownOnBillKey, input.ShowPaymentBreakdownOnBill ? "true" : "false", actorId, now);
            Upsert(db, existing, DefaultDeliveryChargeKey, roundedCharge.ToString("0.00", CultureInfo.InvariantCulture), actorId, now);

            if (normalizedStoreName is not null) Upsert(db, existing, StoreNameKey, normalizedStoreName, actorId, now);
            if (normalizedSubtitle is not null) Upsert(db, existing, StoreSubtitleKey, normalizedSubtitle, actorId, now);
            if (normalizedAddress is not null) Upsert(db, existing, StoreAddressKey, normalizedAddress, actorId, now);
            if (normalizedCity is not null) Upsert(db, existing, StoreCityKey, normalizedCity, actorId, now);
            if (normalizedPhone is not null) Upsert(db, existing, StorePhoneKey, normalizedPhone, actorId, now);
            if (normalizedEmail is not null) Upsert(db, existing, StoreEmailKey, normalizedEmail, actorId, now);
            if (normalizedWebsite is not null) Upsert(db, existing, StoreWebsiteKey, normalizedWebsite, actorId, now);
            if (normalizedInvoiceFooter is not null) Upsert(db, existing, InvoiceFooterKey, normalizedInvoiceFooter, actorId, now);
            if (normalizedCurrency is not null) Upsert(db, existing, CurrencyCodeKey, normalizedCurrency, actorId, now);
            if (normalizedTimeZone is not null) Upsert(db, existing, BusinessTimeZoneKey, normalizedTimeZone, actorId, now);

            var afterMap = existing.ToDictionary(k => k.Key, v => v.Value.Value, StringComparer.OrdinalIgnoreCase);
            var after = MapSettings(afterMap, configuration);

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

            var live = afterMap.ToDictionary(k => k.Key, v => (string?)v.Value, StringComparer.OrdinalIgnoreCase);
            return (after, live);
        }, ct);

        configProvider?.Apply(liveRows);
        configProvider?.SetCachedSettings(saved);
        _cached = saved;
        return saved;
    }

    public async Task<AppCustomizationSettings> ResetToDefaultsAsync(ClaimsPrincipal actor, CancellationToken ct = default)
    {
        await StoreOperation.RunAsync(async () =>
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var actorId = await StoreAccess.RequireAsync(db, actor, AppPolicies.ManageUsers, ct);

            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

            var existing = await db.AppSettings
                .Where(s => ConfigOverrideKeyList.Contains(s.Key))
                .ToListAsync(ct);

            var before = MapSettings(
                existing.ToDictionary(s => s.Key, s => s.Value, StringComparer.OrdinalIgnoreCase),
                configuration);

            if (existing.Count > 0)
            {
                db.AppSettings.RemoveRange(existing);
            }

            db.RecordChanges.Add(new RecordChange
            {
                RecordType = "AppSetting",
                RecordId = 1,
                Action = "Reset",
                Reason = "Reset app customization settings to environment defaults",
                Before = JsonSerializer.Serialize(before),
                After = "{}",
                CreatedByUserId = actorId
            });

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }, ct);

        configProvider?.Reset();
        _cached = null;
        return await GetAsync(ct);
    }

    private static AppCustomizationSettings MapSettings(
        IReadOnlyDictionary<string, string> rows,
        IConfiguration? configuration)
    {
        var onlineDeliveryEnabled = rows.TryGetValue(OnlineDeliveryEnabledKey, out var rawEnabled)
            && bool.TryParse(rawEnabled, out var parsedEnabled)
            && parsedEnabled;

        var showPaymentBreakdownOnBill = rows.TryGetValue(ShowPaymentBreakdownOnBillKey, out var rawBreakdown)
            ? (bool.TryParse(rawBreakdown, out var parsedBreakdown) && parsedBreakdown)
            : (configuration?.GetValue<bool>(ShowPaymentBreakdownOnBillKey) ?? false);

        decimal defaultCharge;
        if (rows.TryGetValue(DefaultDeliveryChargeKey, out var rawCharge)
            && decimal.TryParse(rawCharge, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedCharge))
        {
            defaultCharge = Math.Max(0m, parsedCharge);
        }
        else
        {
            defaultCharge = Math.Max(0m, configuration?.GetValue<decimal>(DefaultDeliveryChargeKey) ?? 0m);
        }

        string Resolve(string key, string fallback) =>
            rows.TryGetValue(key, out var dbVal) ? dbVal : (configuration?[key] ?? fallback);

        var timeZoneId = Resolve(BusinessTimeZoneKey, "Asia/Dhaka");
        var resolvedZone = UserTimeZone.ResolveZone(timeZoneId, "Asia/Dhaka");

        return new AppCustomizationSettings
        {
            OnlineDeliveryEnabled = onlineDeliveryEnabled,
            ShowPaymentBreakdownOnBill = showPaymentBreakdownOnBill,
            DefaultDeliveryCharge = decimal.Round(defaultCharge, 2, MidpointRounding.AwayFromZero),
            StoreName = Resolve(StoreNameKey, "RetailPOS"),
            StoreSubtitle = Resolve(StoreSubtitleKey, "Store Management"),
            StoreAddress = Resolve(StoreAddressKey, "Khulna Shopping Complex, 41/42, 2nd Floor"),
            StoreCity = Resolve(StoreCityKey, "Khulna 9100, Bangladesh"),
            StorePhone = Resolve(StorePhoneKey, "01711465078"),
            StoreEmail = Resolve(StoreEmailKey, "info@jasinternational.com.bd"),
            StoreWebsite = Resolve(StoreWebsiteKey, ""),
            InvoiceFooter = Resolve(InvoiceFooterKey, DefaultInvoiceFooter),
            CurrencyCode = Resolve(CurrencyCodeKey, "BDT"),
            BusinessTimeZone = resolvedZone.Id,
            HasCustomOverrides = rows.Keys.Any(k => ConfigOverrideKeys.Contains(k))
        };
    }

    private static string? NormalizeOptional(string? value, int maxLength, string fieldLabel)
    {
        if (value is null)
        {
            return null;
        }
        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
        {
            throw new ValidationException($"{fieldLabel} must be up to {maxLength} characters.");
        }
        return trimmed;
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
            row = new AppSetting
            {
                Key = key,
                Value = value,
                UpdatedAt = now,
                UpdatedByUserId = actorId
            };
            db.AppSettings.Add(row);
            existing[key] = row;
        }
    }
}
