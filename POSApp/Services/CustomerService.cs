using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using POSApp.Shared.DTOs;
using POSApp.Shared.Enums;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using POSApp.Services.Calculations;

namespace POSApp.Services;

public sealed class CustomerService(IServiceScopeFactory scopes, IConfiguration? configuration = null)
{
    public async Task<IReadOnlyList<CustomerRow>> ListAsync(ClaimsPrincipal actor, string? search = null, CancellationToken ct = default, bool archived = false, string? sort = null)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppRoles.SalesAssociate, ct);
        return await DirectoryQuery(db, search, archived, sort).ToArrayAsync(ct);
    }

    public async Task<IReadOnlyList<CustomerOption>> SearchOptionsAsync(ClaimsPrincipal actor, string? search, int limit = 25, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppRoles.SalesAssociate, ct);
        var cap = Math.Clamp(limit, 1, 50);
        var query = db.Customers.AsNoTracking().Where(c => !c.IsDeleted);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            var normalizedTerm = NameNormalization.Normalize(term);
            var hasId = int.TryParse(term.TrimStart('#'), out var idMatch) && idMatch > 0;
            var digits = new string(term.Where(char.IsDigit).ToArray());
            query = query.Where(c =>
                c.NormalizedName.Contains(normalizedTerm)
                || (c.Phone != null && (c.Phone.Contains(term)
                    || (digits.Length >= 3 && c.Phone.Replace("-", "").Replace(" ", "").Replace("+", "").Contains(digits))))
                || (hasId && c.Id == idMatch));
        }
        return await query
            .OrderBy(c => c.Name)
            .ThenBy(c => c.Id)
            .Take(cap)
            .Select(c => new CustomerOption(c.Id, c.Name, c.Balance == null ? 0m : c.Balance.CurrentBalance)
            {
                Phone = c.Phone,
                Address = c.Address
            })
            .ToArrayAsync(ct);
    }

    public async Task<CustomerOption?> GetOptionAsync(ClaimsPrincipal actor, int id, bool includeDeleted = false, CancellationToken ct = default)
    {
        if (id <= 0)
        {
            return null;
        }
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppRoles.SalesAssociate, ct);
        return await db.Customers.AsNoTracking()
            .Where(c => c.Id == id && (includeDeleted || !c.IsDeleted))
            .Select(c => new CustomerOption(c.Id, c.Name, c.Balance == null ? 0m : c.Balance.CurrentBalance)
            {
                Phone = c.Phone,
                Address = c.Address
            })
            .SingleOrDefaultAsync(ct);
    }

    public async Task<CustomerDirectory> PageAsync(ClaimsPrincipal actor, string? search = null,
        int page = 1, int pageSize = 30, CancellationToken ct = default, bool archived = false, string? sort = null)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppRoles.SalesAssociate, ct);
        var customers = Filter(db, search, archived);
        var summary = await customers.GroupBy(customer => 1).Select(group => new
        {
            Due = group.Sum(customer => customer.Balance != null && customer.Balance.CurrentBalance > 0
                ? customer.Balance.CurrentBalance : 0),
            Credit = group.Sum(customer => customer.Balance != null && customer.Balance.CurrentBalance < 0
                ? -customer.Balance.CurrentBalance : 0)
        }).SingleOrDefaultAsync(ct);
        return new(await DirectoryQuery(db, search, archived, sort).ToPageAsync(page, pageSize, ct), summary?.Due ?? 0, summary?.Credit ?? 0);
    }

    private static IQueryable<Customer> Filter(AppDbContext db, string? search, bool archived = false)
    {
        var query = db.Customers.AsNoTracking().Where(customer => customer.IsDeleted == archived);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            var normalizedTerm = NameNormalization.Normalize(term);
            query = query.Where(customer => customer.NormalizedName.Contains(normalizedTerm)
                || customer.Phone != null && customer.Phone.Contains(term));
        }
        return query;
    }

    private static IQueryable<CustomerRow> DirectoryQuery(AppDbContext db, string? search, bool archived = false, string? sort = null)
    {
        var query = Filter(db, search, archived);
        var ordered = (sort?.Trim().ToLowerInvariant()) switch
        {
            "id" => query.OrderBy(c => c.Id),
            "id-desc" => query.OrderByDescending(c => c.Id),
            "name" => query.OrderBy(c => c.Name).ThenBy(c => c.Id),
            "name-desc" => query.OrderByDescending(c => c.Name).ThenBy(c => c.Id),
            "phone" => query.OrderBy(c => c.Phone).ThenBy(c => c.Id),
            "phone-desc" => query.OrderByDescending(c => c.Phone).ThenBy(c => c.Id),
            "balance" or "due" => query.OrderBy(c => c.Balance == null ? 0m : c.Balance.CurrentBalance).ThenBy(c => c.Id),
            "balance-desc" or "due-desc" => query.OrderByDescending(c => c.Balance == null ? 0m : c.Balance.CurrentBalance).ThenBy(c => c.Id),
            _ => query.OrderBy(c => c.Id)
        };
        return ordered
            .Select(customer => new CustomerRow(customer.Id, customer.Name, customer.Phone,
                customer.Balance == null ? 0 : customer.Balance.OpeningBalance,
                customer.Balance == null ? 0 : customer.Balance.CurrentBalance)
            {
                IsArchived = customer.IsDeleted,
                Address = customer.Address
            });
    }

    public async Task<CustomerAccount?> ReadAsync(ClaimsPrincipal actor, int id, CancellationToken ct = default, int page = 1, int pageSize = 30)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppRoles.SalesAssociate, ct);
        var customer = await db.Customers.AsNoTracking().Where(customer => customer.Id == id && !customer.IsDeleted)
            .Select(customer => new CustomerRow(customer.Id, customer.Name, customer.Phone,
                customer.Balance == null ? 0 : customer.Balance.OpeningBalance,
                customer.Balance == null ? 0 : customer.Balance.CurrentBalance)
            {
                Address = customer.Address
            }).SingleOrDefaultAsync(ct);
        if (customer is null)
        {
            return null;
        }
        var history = await db.CustomerBalanceEntries.AsNoTracking().Where(entry => entry.CustomerBalance!.CustomerId == id)
            .OrderByDescending(entry => entry.Id)
            .Select(entry => new CustomerLedgerRow(entry.OccurredAt, entry.Type.ToString(), entry.Amount, entry.BalanceAfter, entry.Notes))
            .ToPageAsync(page, pageSize, ct);
        return new(customer, history.Items) { Pagination = history.Pagination };
    }

    public async Task<CustomerAnalyticsReport> GetAnalyticsAsync(
        ClaimsPrincipal actor,
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        string? segment = null,
        string? search = null,
        string? sort = null,
        CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppRoles.SalesAssociate, ct);
        var canSeeProfit = await StoreAccess.HasPolicyAsync(db, actor, AppPolicies.ViewCostPrice, ct);

        var zone = AccountingCalendar.Zone(configuration);
        var today = AccountingCalendar.Today(configuration);
        DateTimeOffset Utc(DateOnly date) => new(TimeZoneInfo.ConvertTimeToUtc(
            date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), zone), TimeSpan.Zero);

        var from = startDate is { } sDate ? Utc(sDate) : (DateTimeOffset?)null;
        var through = endDate is { } eDate ? Utc(eDate.AddDays(1)) : (DateTimeOffset?)null;

        var customers = await db.Customers.AsNoTracking()
            .Where(c => !c.IsDeleted)
            .Select(c => new
            {
                c.Id,
                c.Name,
                c.Phone,
                CurrentBalance = c.Balance == null ? 0m : c.Balance.CurrentBalance
            })
            .ToListAsync(ct);

        var salesQuery = db.Sales.AsNoTracking()
            .Where(s => !s.IsDeleted && s.Status == SaleStatus.Completed);
        if (from.HasValue)
        {
            salesQuery = salesQuery.Where(s => s.SoldAt >= from.Value);
        }
        if (through.HasValue)
        {
            salesQuery = salesQuery.Where(s => s.SoldAt < through.Value);
        }

        var sales = await salesQuery
            .Select(s => new
            {
                s.Id,
                s.CustomerId,
                s.SoldAt,
                s.TotalAmount,
                s.DeliveryCharge
            })
            .ToListAsync(ct);

        Dictionary<int, decimal> cogsBySaleId = [];
        if (canSeeProfit && sales.Count > 0)
        {
            var saleIds = sales.Select(s => s.Id).ToList();
            cogsBySaleId = await db.SaleItems.AsNoTracking()
                .Where(item => saleIds.Contains(item.SaleId))
                .GroupBy(item => item.SaleId)
                .ToDictionaryAsync(
                    g => g.Key,
                    g => g.Sum(item => item.UnitCost * item.Quantity),
                    ct);
        }

        var walkInSalesList = sales.Where(s => s.CustomerId == null).ToList();
        var walkInOrders = walkInSalesList.Count;
        var walkInRevenue = decimal.Round(
            walkInSalesList.Sum(s => SaleRevenue.ProductAmount(s.TotalAmount, s.DeliveryCharge)),
            2, MidpointRounding.AwayFromZero);

        var salesByCustomer = sales
            .Where(s => s.CustomerId != null)
            .GroupBy(s => s.CustomerId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var positiveSpends = salesByCustomer.Values
            .Select(list => list.Sum(s => SaleRevenue.ProductAmount(s.TotalAmount, s.DeliveryCharge)))
            .Where(total => total > 0)
            .OrderBy(total => total)
            .ToList();

        var vipThreshold = positiveSpends.Count >= 5
            ? positiveSpends[(int)Math.Floor((positiveSpends.Count - 1) * 0.80)]
            : 0m;

        var allRows = new List<CustomerAnalyticsRow>(customers.Count);
        foreach (var customer in customers)
        {
            salesByCustomer.TryGetValue(customer.Id, out var custSales);
            var orderCount = custSales?.Count ?? 0;
            var totalSpend = custSales is null
                ? 0m
                : decimal.Round(custSales.Sum(s => SaleRevenue.ProductAmount(s.TotalAmount, s.DeliveryCharge)), 2, MidpointRounding.AwayFromZero);

            decimal? estProfit = null;
            if (canSeeProfit)
            {
                var totalCogs = custSales?.Sum(s => cogsBySaleId.GetValueOrDefault(s.Id)) ?? 0m;
                estProfit = decimal.Round(totalSpend - totalCogs, 2, MidpointRounding.AwayFromZero);
            }

            var avgOrder = orderCount > 0
                ? decimal.Round(totalSpend / orderCount, 2, MidpointRounding.AwayFromZero)
                : 0m;
            var firstOrderAt = custSales is { Count: > 0 } ? custSales.Min(s => s.SoldAt) : (DateTimeOffset?)null;
            var lastOrderAt = custSales is { Count: > 0 } ? custSales.Max(s => s.SoldAt) : (DateTimeOffset?)null;
            int? daysSinceLast = null;
            if (lastOrderAt.HasValue)
            {
                var lastLocal = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(lastOrderAt.Value, zone).DateTime);
                daysSinceLast = Math.Max(0, today.DayNumber - lastLocal.DayNumber);
            }

            var rowSegment = ClassifySegment(orderCount, totalSpend, daysSinceLast, vipThreshold);
            allRows.Add(new CustomerAnalyticsRow(
                customer.Id,
                customer.Name,
                customer.Phone,
                orderCount,
                totalSpend,
                estProfit,
                avgOrder,
                firstOrderAt,
                lastOrderAt,
                daysSinceLast,
                customer.CurrentBalance,
                rowSegment));
        }

        var activeCustomers = allRows.Count(r => r.OrderCount > 0);
        var repeatCustomers = allRows.Count(r => r.OrderCount >= 2);
        var repeatBuyerRatePercent = activeCustomers > 0
            ? decimal.Round(repeatCustomers * 100m / activeCustomers, 1, MidpointRounding.AwayFromZero)
            : 0m;
        var namedCustomerSales = decimal.Round(allRows.Sum(r => r.TotalSpend), 2, MidpointRounding.AwayFromZero);
        var combinedSales = namedCustomerSales + walkInRevenue;
        var walkInSharePercent = combinedSales > 0
            ? decimal.Round(walkInRevenue * 100m / combinedSales, 1, MidpointRounding.AwayFromZero)
            : 0m;
        var totalOutstandingDue = decimal.Round(allRows.Where(r => r.CurrentBalance > 0).Sum(r => r.CurrentBalance), 2, MidpointRounding.AwayFromZero);
        var avgLtv = activeCustomers > 0
            ? decimal.Round(namedCustomerSales / activeCustomers, 2, MidpointRounding.AwayFromZero)
            : 0m;

        var segmentOrder = new[]
        {
            CustomerSegment.Vip,
            CustomerSegment.Loyal,
            CustomerSegment.Regular,
            CustomerSegment.New,
            CustomerSegment.AtRisk,
            CustomerSegment.Dormant,
            CustomerSegment.NoOrders
        };
        var segmentSummaries = segmentOrder
            .Select(seg =>
            {
                var matching = allRows.Where(r => r.Segment == seg).ToList();
                var segSpend = decimal.Round(matching.Sum(r => r.TotalSpend), 2, MidpointRounding.AwayFromZero);
                var share = namedCustomerSales > 0
                    ? decimal.Round(segSpend * 100m / namedCustomerSales, 1, MidpointRounding.AwayFromZero)
                    : 0m;
                return new CustomerSegmentSummary(seg, SegmentLabel(seg), matching.Count, segSpend, share);
            })
            .Where(s => s.Segment != CustomerSegment.NoOrders || s.CustomerCount > 0)
            .ToList();

        IEnumerable<CustomerAnalyticsRow> filtered = allRows;
        if (!string.IsNullOrWhiteSpace(segment) && !segment.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            if (Enum.TryParse<CustomerSegment>(segment.Trim(), ignoreCase: true, out var parsedSegment))
            {
                filtered = filtered.Where(r => r.Segment == parsedSegment);
            }
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            filtered = filtered.Where(r =>
                r.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(r.Phone) && r.Phone.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }

        filtered = sort?.Trim().ToLowerInvariant() switch
        {
            "name" => filtered.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase),
            "name-desc" => filtered.OrderByDescending(r => r.Name, StringComparer.OrdinalIgnoreCase),
            "segment" => filtered.OrderBy(r => r.Segment).ThenByDescending(r => r.TotalSpend),
            "segment-desc" => filtered.OrderByDescending(r => r.Segment).ThenByDescending(r => r.TotalSpend),
            "orders" => filtered.OrderBy(r => r.OrderCount).ThenBy(r => r.TotalSpend),
            "orders-desc" => filtered.OrderByDescending(r => r.OrderCount).ThenByDescending(r => r.TotalSpend),
            "spend" => filtered.OrderBy(r => r.TotalSpend).ThenBy(r => r.OrderCount).ThenBy(r => r.Name),
            "avg" => filtered.OrderBy(r => r.AverageOrderValue).ThenBy(r => r.TotalSpend),
            "avg-desc" => filtered.OrderByDescending(r => r.AverageOrderValue).ThenByDescending(r => r.TotalSpend),
            "recent" => filtered.OrderBy(r => r.DaysSinceLastOrder ?? int.MaxValue).ThenByDescending(r => r.TotalSpend),
            "recent-desc" => filtered.OrderByDescending(r => r.DaysSinceLastOrder ?? -1).ThenBy(r => r.TotalSpend),
            "due" => filtered.OrderBy(r => r.CurrentBalance).ThenBy(r => r.TotalSpend),
            "due-desc" => filtered.OrderByDescending(r => r.CurrentBalance).ThenByDescending(r => r.TotalSpend),
            "profit" => filtered.OrderBy(r => r.EstimatedProfit ?? decimal.MaxValue).ThenBy(r => r.TotalSpend),
            "profit-desc" => filtered.OrderByDescending(r => r.EstimatedProfit ?? decimal.MinValue).ThenByDescending(r => r.TotalSpend),
            _ => filtered.OrderByDescending(r => r.TotalSpend).ThenByDescending(r => r.OrderCount).ThenBy(r => r.Name)
        };

        return new CustomerAnalyticsReport
        {
            StartDate = startDate,
            EndDate = endDate,
            CanSeeProfit = canSeeProfit,
            TotalCustomers = allRows.Count,
            ActiveCustomers = activeCustomers,
            RepeatCustomers = repeatCustomers,
            RepeatBuyerRatePercent = repeatBuyerRatePercent,
            NamedCustomerSales = namedCustomerSales,
            WalkInSales = walkInRevenue,
            WalkInOrders = walkInOrders,
            WalkInSharePercent = walkInSharePercent,
            TotalOutstandingDue = totalOutstandingDue,
            AverageCustomerLifetimeValue = avgLtv,
            Segments = segmentSummaries,
            Customers = filtered.ToList()
        };
    }

    public static CustomerSegment ClassifySegment(int orderCount, decimal totalSpend, int? daysSinceLastOrder, decimal vipSpendThreshold)
    {
        if (orderCount <= 0)
        {
            return CustomerSegment.NoOrders;
        }
        if (daysSinceLastOrder > 90)
        {
            return CustomerSegment.Dormant;
        }
        if (daysSinceLastOrder > 45)
        {
            return CustomerSegment.AtRisk;
        }
        if ((vipSpendThreshold > 0 && totalSpend >= vipSpendThreshold) || orderCount >= 8)
        {
            return CustomerSegment.Vip;
        }
        if (orderCount >= 3)
        {
            return CustomerSegment.Loyal;
        }
        if (orderCount == 1 && daysSinceLastOrder <= 30)
        {
            return CustomerSegment.New;
        }
        return CustomerSegment.Regular;
    }

    public static string SegmentLabel(CustomerSegment segment) => segment switch
    {
        CustomerSegment.Vip => "VIP",
        CustomerSegment.Loyal => "Loyal",
        CustomerSegment.Regular => "Regular",
        CustomerSegment.New => "New",
        CustomerSegment.AtRisk => "At Risk",
        CustomerSegment.Dormant => "Dormant",
        _ => "No Orders"
    };
}
