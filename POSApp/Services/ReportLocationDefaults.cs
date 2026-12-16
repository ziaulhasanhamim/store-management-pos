using System.Collections.Frozen;
using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using POSApp.Persistence;

namespace POSApp.Services;

internal sealed class ReportLocationDefaults(RequestDelegate next)
{
    private static readonly TimeSpan LocationCacheDuration = TimeSpan.FromMinutes(2);

    private static readonly FrozenSet<string> LocationReports = FrozenSet.ToFrozenSet(
    [
        "/reports/sales", "/reports/items", "/reports/receiving", "/reports/inventory",
        "/reports/inventory-velocity", "/reports/stock-intelligence", "/reports/stock-loss", "/reports/waste",
        "/reports/categories", "/reports/suppliers-sales", "/reports/margin-matrix",
        "/reports/expenses", "/reports/sales-timing", "/reports/statements/stock",
        "/finance/day", "/finance/month", "/finance/month-range", "/finance/report", "/finance/summary", "/finance/closing"
    ], StringComparer.OrdinalIgnoreCase);

    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        if (HttpMethods.IsGet(request.Method)
            && context.User.Identity?.IsAuthenticated == true
            && LocationReports.Contains(request.Path.Value?.TrimEnd('/') ?? "")
            && !request.Query.ContainsKey("locationId")
            && int.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            var db = context.RequestServices.GetRequiredService<AppDbContext>();
            var cache = context.RequestServices.GetService<HybridCache>();
            int? selectedLocation;
            if (cache is not null)
            {
                var options = new HybridCacheEntryOptions
                {
                    Expiration = LocationCacheDuration,
                    LocalCacheExpiration = LocationCacheDuration
                };
                selectedLocation = await cache.GetOrCreateAsync(
                    $"user-default-loc:{userId}",
                    async token => await ReadUserLocationAsync(db, userId, token),
                    options,
                    ["user-locations"],
                    context.RequestAborted);
            }
            else
            {
                selectedLocation = await ReadUserLocationAsync(db, userId, context.RequestAborted);
            }

            if (selectedLocation is { } id)
            {
                // An explicit empty locationId selects All locations and prevents this redirect.
                context.Response.Headers.CacheControl = "private, no-store";
                context.Response.Redirect(QueryHelpers.AddQueryString(request.GetEncodedPathAndQuery(),
                    "locationId", id.ToString(CultureInfo.InvariantCulture)));
                return;
            }
        }

        await next(context);
    }

    private static Task<int?> ReadUserLocationAsync(AppDbContext db, int userId, CancellationToken ct) =>
        db.Users.AsNoTracking()
            .Where(user => user.Id == userId && user.CashLocation != null && !user.CashLocation.IsDeleted)
            .Select(user => user.CashLocationId)
            .SingleOrDefaultAsync(ct);
}
