using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using POSApp.Client.DTOs;
using POSApp.Persistence;
using POSApp.Persistence.Entities;

namespace POSApp.Services;

public sealed partial class ReportService
{
    public async Task<SalesTimingReport> SalesTimingAsync(ClaimsPrincipal actor, DateOnly? start, DateOnly? end,
        int? locationId, CancellationToken ct)
    {
        var zone = AccountingCalendar.Zone(configuration);
        var today = AccountingCalendar.Today(configuration);
        var range = ResolveRange("custom", start ?? today.AddDays(-29), end ?? today, zone, DateTimeOffset.UtcNow);
        if (range.End.DayNumber - range.Start.DayNumber > 365)
        {
            throw new ValidationException("Choose a range of up to 366 days.");
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppPolicies.ViewFinancialReports, ct);
        var locations = await LocationsAsync(db, locationId, ct);
        var sales = db.Sales.AsNoTracking().Where(sale => !sale.IsDeleted && sale.Status == SaleStatus.Completed
                && sale.SoldAt >= range.FromUtc && sale.SoldAt < range.ToUtc
                && (locationId == null || sale.StockLocationId == locationId))
            .Select(sale => new { sale.SoldAt, ProductTotal = sale.TotalAmount - sale.DeliveryCharge, IsReturn = sale.OriginalSaleId != null || sale.TotalAmount < 0 });
        var weekdays = new SalesTimingBucket[7];
        var hours = new SalesTimingBucket[24];
        await foreach (var sale in sales.AsAsyncEnumerable().WithCancellation(ct))
        {
            var local = TimeZoneInfo.ConvertTime(sale.SoldAt, zone);
            var weekday = ((int)local.DayOfWeek + 6) % 7;
            weekdays[weekday] = weekdays[weekday].Add(sale.ProductTotal, sale.IsReturn);
            hours[local.Hour] = hours[local.Hour].Add(sale.ProductTotal, sale.IsReturn);
        }
        return new(range, zone.Id, locations, weekdays, hours);
    }

    public async Task<OutstandingAccountsReport> OutstandingAccountsAsync(ClaimsPrincipal actor, bool suppliers, bool credits,
        string? search, int page, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppPolicies.ViewFinancialReports, ct);

        var term = NameNormalization.Normalize((search ?? "").Trim());
        var hasTerm = term.Length > 0;
        var balances = suppliers
            ? db.Suppliers.AsNoTracking().Where(row => !row.IsDeleted && row.Balance != null && (!hasTerm || row.NormalizedName.Contains(term)))
                .Select(row => new { row.Id, row.Name, Balance = row.Balance!.CurrentBalance })
            : db.Customers.AsNoTracking().Where(row => !row.IsDeleted && row.Balance != null && (!hasTerm || row.NormalizedName.Contains(term)))
                .Select(row => new { row.Id, row.Name, Balance = row.Balance!.CurrentBalance });
        var totals = await balances.GroupBy(_ => 1).Select(group => new
        {
            Due = group.Sum(row => row.Balance > 0 ? row.Balance : 0),
            Credit = group.Sum(row => row.Balance < 0 ? -row.Balance : 0)
        }).SingleOrDefaultAsync(ct);
        var rows = await balances.Where(row => credits ? row.Balance < 0 : row.Balance > 0)
            .OrderByDescending(row => credits ? -row.Balance : row.Balance).ThenBy(row => row.Name).ThenBy(row => row.Id)
            .Select(row => new OutstandingAccount(row.Id, row.Name, row.Balance))
            .ToPageAsync(page, 30, ct);
        return new(rows, totals?.Due ?? 0m, totals?.Credit ?? 0m);
    }
}

public sealed record SalesTimingReport(ReportRange Range, string TimeZone, IReadOnlyList<Lookup> Locations,
    IReadOnlyList<SalesTimingBucket> Weekdays, IReadOnlyList<SalesTimingBucket> Hours);

public readonly record struct SalesTimingBucket(int Sales, int Returns, decimal NetSales)
{
    internal SalesTimingBucket Add(decimal amount, bool isReturn) =>
        new(Sales + (isReturn ? 0 : 1), Returns + (isReturn ? 1 : 0), NetSales + amount);
}

public sealed record OutstandingAccount(int Id, string Name, decimal Balance);
public sealed record OutstandingAccountsReport(PagedResult<OutstandingAccount> Rows, decimal Due, decimal Credit);
