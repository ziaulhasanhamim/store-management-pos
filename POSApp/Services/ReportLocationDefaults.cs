using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using POSApp.Persistence;

namespace POSApp.Services;

internal sealed class ReportLocationDefaults(RequestDelegate next)
{
    private static readonly HashSet<string> LocationReports = new(StringComparer.OrdinalIgnoreCase)
    {
        "/reports/sales", "/reports/items", "/reports/receiving", "/reports/inventory",
        "/reports/inventory-velocity", "/reports/stock-intelligence", "/reports/stock-loss", "/reports/waste",
        "/reports/categories", "/reports/suppliers-sales", "/reports/margin-matrix",
        "/reports/expenses", "/reports/sales-timing", "/reports/statements/stock",
        "/finance/day", "/finance/month", "/finance/month-range", "/finance/report", "/finance/summary", "/finance/closing"
    };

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
            var selectedLocation = await db.Users.AsNoTracking()
                .Where(user => user.Id == userId && user.CashLocation != null && !user.CashLocation.IsDeleted)
                .Select(user => user.CashLocationId)
                .SingleOrDefaultAsync(context.RequestAborted);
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
}
