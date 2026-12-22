using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using POSApp.Client.DTOs;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using POSApp.Services.ML;

namespace POSApp.Services;

internal static class MonthlyForecastLoader
{
    private static readonly TimeSpan ForecastCacheDuration = TimeSpan.FromMinutes(10);

    public static async Task<MonthlyProjectionSummary> LoadAsync(
        AppDbContext db, IConfiguration? configuration, DateOnly monthStart, DateOnly today,
        int? locationId, bool includeDelivery, CancellationToken ct,
        decimal stockVariance = 0m, decimal cashVariance = 0m, HybridCache? cache = null)
    {
        var month = new DateOnly(monthStart.Year, monthStart.Month, 1);
        if (cache is not null)
        {
            var cacheKey = $"monthly-forecast:v3:{month:yyyy-MM}:{locationId?.ToString() ?? "all"}:{includeDelivery}:{today:yyyy-MM-dd}:{stockVariance:0.00}:{cashVariance:0.00}";
            var options = new HybridCacheEntryOptions
            {
                Expiration = ForecastCacheDuration,
                LocalCacheExpiration = ForecastCacheDuration
            };
            return await cache.GetOrCreateAsync(
                cacheKey,
                async token =>
                {
                    var res = await LoadMonthsAsync(db, configuration, [month], today, locationId, includeDelivery,
                        new Dictionary<DateOnly, decimal> { [month] = stockVariance + cashVariance }, token);
                    return res[month];
                },
                options,
                ["monthly-forecast"],
                ct);
        }

        var projections = await LoadMonthsAsync(db, configuration, [month], today, locationId, includeDelivery,
            new Dictionary<DateOnly, decimal> { [month] = stockVariance + cashVariance }, ct);
        return projections[month];
    }

    // A range only requests predictions for the current and future months, and can share one historical extract.
    internal static async Task<IReadOnlyDictionary<DateOnly, MonthlyProjectionSummary>> LoadMonthsAsync(
        AppDbContext db, IConfiguration? configuration, IReadOnlyList<DateOnly> months, DateOnly today,
        int? locationId, bool includeDelivery, IReadOnlyDictionary<DateOnly, decimal> variances, CancellationToken ct)
    {
        if (months.Count == 0)
        {
            return new Dictionary<DateOnly, MonthlyProjectionSummary>();
        }

        var zone = AccountingCalendar.Zone(configuration);
        DateTimeOffset Utc(DateOnly date) => new(TimeZoneInfo.ConvertTimeToUtc(
            date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), zone), TimeSpan.Zero);
        DateOnly LocalDate(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

        var firstMonth = months[0];
        var end = months[^1].AddMonths(1).AddDays(-1);
        var currentMonthStart = new DateOnly(today.Year, today.Month, 1);
        var asOfDate = today < end ? today : end;
        var lookbackStart = (firstMonth > currentMonthStart ? currentMonthStart : firstMonth).AddMonths(-14);

        var fromUtc = Utc(lookbackStart);
        var throughUtc = Utc(asOfDate.AddDays(1));

        var sales = await db.Sales.AsNoTracking()
            .Where(s => !s.IsDeleted
                && s.Status == SaleStatus.Completed
                && s.SoldAt >= fromUtc && s.SoldAt < throughUtc
                && (locationId == null || s.StockLocationId == locationId.Value))
            .Select(s => new { s.Id, s.SoldAt, s.TotalAmount, s.DeliveryCharge })
            .ToArrayAsync(ct);

        var cogsBySaleId = await db.SaleItems.AsNoTracking()
            .Where(i => !i.Sale!.IsDeleted
                && i.Sale.Status == SaleStatus.Completed
                && i.Sale.SoldAt >= fromUtc && i.Sale.SoldAt < throughUtc
                && (locationId == null || i.Sale.StockLocationId == locationId.Value))
            .GroupBy(i => i.SaleId)
            .Select(g => new { SaleId = g.Key, Cost = g.Sum(x => Math.Round(x.UnitCost * x.Quantity, 2)) })
            .ToDictionaryAsync(x => x.SaleId, x => x.Cost, ct);

        var dailyFines = includeDelivery
            ? (await db.Sales.AsNoTracking()
                .Where(s => !s.IsDeleted
                    && s.Status == SaleStatus.DeliveryReturned
                    && s.DeliveryReturnFine > 0
                    && (s.DeliveryReturnedAt ?? s.SoldAt) >= fromUtc && (s.DeliveryReturnedAt ?? s.SoldAt) < throughUtc
                    && (locationId == null || s.StockLocationId == locationId.Value))
                .Select(s => new { At = s.DeliveryReturnedAt ?? s.SoldAt, s.DeliveryReturnFine })
                .ToArrayAsync(ct))
                .GroupBy(x => LocalDate(x.At))
                .ToDictionary(g => g.Key, g => g.Sum(x => x.DeliveryReturnFine))
            : [];

        var expenseFromUtc = fromUtc;
        var expensesRaw = await db.Expenses.AsNoTracking()
            .Where(e => !e.IsVoided
                && e.OccurredAt >= expenseFromUtc && e.OccurredAt < throughUtc
                && (locationId == null || e.StockLocationId == locationId.Value))
            .Select(e => new
            {
                e.OccurredAt,
                e.Category,
                e.CategoryDefinitionId,
                Name = e.CategoryDefinition == null ? null : e.CategoryDefinition.Name,
                e.Amount
            })
            .ToArrayAsync(ct);

        var expenses = expensesRaw
            .Select(e =>
            {
                var date = LocalDate(e.OccurredAt);
                return (Date: date, MonthStart: new DateOnly(date.Year, date.Month, 1), e.Category, e.CategoryDefinitionId, e.Name, e.Amount);
            })
            .ToArray();

        var payrollRaw = await db.PayrollEntries.AsNoTracking()
            .Where(e => !e.IsVoided && e.OccurredAt >= expenseFromUtc && e.OccurredAt < throughUtc)
            .Select(e => new { e.OccurredAt, e.PaidAmount })
            .ToArrayAsync(ct);

        var payrollEntries = payrollRaw
            .Select(p => (Date: LocalDate(p.OccurredAt), p.PaidAmount))
            .ToArray();

        var lastMonth = months[^1];
        var salaries = await db.MonthlySalaries.AsNoTracking()
            .Where(s => s.Month >= firstMonth && s.Month <= lastMonth)
            .Select(s => new { s.Month, s.EmployeeId, s.Amount, s.SettledAmount, s.CarriedToMonth })
            .ToArrayAsync(ct);
        var salariesByMonth = salaries.ToLookup(s => s.Month);
        var employees = await db.Employees.AsNoTracking().Where(e => !e.IsDeleted)
            .Select(e => new { e.Id, e.MonthlySalary, Advance = e.StaffAccount == null ? 0m : e.StaffAccount.OutstandingAdvance })
            .ToArrayAsync(ct);
        var advances = employees.ToDictionary(e => e.Id, e => e.Advance);

        var locationClosures = await db.NonTradingDays.AsNoTracking()
            .Where(d => d.Date >= lookbackStart && d.Date <= end
                && (d.StockLocationId == null || locationId == null || d.StockLocationId == locationId.Value))
            .Select(d => new { d.Date, d.StockLocationId })
            .ToArrayAsync(ct);
        var sellingLocations = locationId is null
            ? await db.StockLocations.AsNoTracking().Where(l => !l.IsDeleted && l.CanSell).Select(l => l.Id).ToArrayAsync(ct)
            : [];
        // A location-specific closure only shuts the business-wide forecast if every selling location is closed.
        var closedDates = locationClosures.GroupBy(d => d.Date)
            .Where(group => locationId.HasValue || group.Any(d => d.StockLocationId == null)
                || (sellingLocations.Length > 0 && sellingLocations.All(id => group.Any(d => d.StockLocationId == id))))
            .Select(group => group.Key).ToHashSet();

        var salesByDate = sales.GroupBy(s => LocalDate(s.SoldAt))
            .ToDictionary(g => g.Key, g => (
                Sales: g.Sum(s => Calculations.SaleRevenue.ProductAmount(s.TotalAmount, s.DeliveryCharge)),
                Delivery: g.Sum(s => Calculations.SaleRevenue.DeliveryAmount(s.DeliveryCharge)),
                Cogs: g.Sum(s => cogsBySaleId.GetValueOrDefault(s.Id))));

        var expensesByDate = expenses.GroupBy(e => e.Date)
            .ToDictionary(g => g.Key, g => g.Sum(e => e.Amount));

        var payrollByDate = payrollEntries.GroupBy(e => e.Date)
            .ToDictionary(g => g.Key, g => g.Sum(e => e.PaidAmount));

        var allDates = new HashSet<DateOnly>(salesByDate.Keys);
        allDates.UnionWith(dailyFines.Keys);
        allDates.UnionWith(expensesByDate.Keys);
        allDates.UnionWith(payrollByDate.Keys);

        var historyDays = new List<HistoricalDayMetric>(allDates.Count);
        foreach (var d in allDates)
        {
            var s = salesByDate.GetValueOrDefault(d);
            historyDays.Add(new HistoricalDayMetric(
                d,
                s.Sales,
                s.Cogs,
                0m,
                includeDelivery ? s.Delivery : 0m,
                includeDelivery ? dailyFines.GetValueOrDefault(d) : 0m,
                expensesByDate.GetValueOrDefault(d),
                payrollByDate.GetValueOrDefault(d)));
        }

        // Pre-index historyDays and closedDates by (Year, Month) in O(N)
        var historyByMonth = historyDays.ToLookup(d => new DateOnly(d.Date.Year, d.Date.Month, 1));
        var closedCountByMonth = closedDates
            .GroupBy(d => new DateOnly(d.Year, d.Month, 1))
            .ToDictionary(g => g.Key, g => g.Count());

        var results = new Dictionary<DateOnly, MonthlyProjectionSummary>(months.Count);
        foreach (var month in months)
        {
            ct.ThrowIfCancellationRequested();
            results[month] = Build(month);
        }
        return results;

        MonthlyProjectionSummary Build(DateOnly monthStart)
        {
            var monthSalaries = salariesByMonth[monthStart].ToDictionary(s => s.EmployeeId);
            var useAdvanceCredit = monthStart == currentMonthStart;
            var scheduledSalariesTotal = monthSalaries.Values.Sum(s => s.Amount)
                + employees.Where(e => !monthSalaries.ContainsKey(e.Id)).Sum(e => e.MonthlySalary);
            var outstandingSalaryCash = monthSalaries.Values.Where(s => s.CarriedToMonth == null).Sum(s =>
                    Math.Max(0m, s.Amount - s.SettledAmount - (useAdvanceCredit ? advances.GetValueOrDefault(s.EmployeeId) : 0m)))
                + employees.Where(e => !monthSalaries.ContainsKey(e.Id)).Sum(e =>
                    Math.Max(0m, e.MonthlySalary - (useAdvanceCredit ? e.Advance : 0m)));

            var mtdFromDate = monthStart;
            var lastCompleteMonthEnd = monthStart > currentMonthStart ? currentMonthStart : monthStart;
            var recent3FromDate = lastCompleteMonthEnd.AddMonths(-3);
            var mtdExpenses = expenses.Where(e => e.Date >= mtdFromDate && e.Date <= asOfDate).ToList();
            var priorExpenses = expenses.Where(e => e.Date < lastCompleteMonthEnd).ToList();

            string CatName(ExpenseCategory cat, string? defName) =>
                string.IsNullOrWhiteSpace(defName)
                    ? (cat == ExpenseCategory.Refreshments ? "Snacks / refreshments" : cat.ToString())
                    : defName;

            var mtdCatGroups = mtdExpenses
                .GroupBy(e => e.CategoryDefinitionId ?? -(int)e.Category)
                .ToDictionary(g => g.Key, g =>
                {
                    var first = g.First();
                    return (Name: CatName(first.Category, first.Name), Kind: first.Category, Amount: g.Sum(x => x.Amount), Count: g.Count());
                });

            var priorCatTotals = priorExpenses
                .GroupBy(e => e.CategoryDefinitionId ?? -(int)e.Category)
                .ToDictionary(g => g.Key, g =>
                {
                    var first = g.First();
                    var recent3Avg = g.Where(x => x.Date >= recent3FromDate).Sum(x => x.Amount) / 3m;
                    var monthlyHistory = g
                        .GroupBy(x => x.MonthStart)
                        .Select(mg => new MonthlyCategorySpend(mg.Key, mg.Sum(x => x.Amount)))
                        .OrderBy(m => m.MonthStart)
                        .ToList();
                    return (Name: CatName(first.Category, first.Name), Kind: first.Category, Avg: recent3Avg, History: (IReadOnlyList<MonthlyCategorySpend>)monthlyHistory);
                });

            var allCatIds = mtdCatGroups.Keys.Concat(priorCatTotals.Keys).Distinct();
            var isFutureProjection = monthStart > currentMonthStart;
            var currentMonthRentByCat = isFutureProjection
                ? expenses
                    .Where(e => e.MonthStart == currentMonthStart && e.Date <= asOfDate)
                    .GroupBy(e => e.CategoryDefinitionId ?? -(int)e.Category)
                    .Select(g => new { CatId = g.Key, First = g.First(), Amount = g.Sum(x => x.Amount) })
                    .Where(x => x.Amount > 0m && MonthlyForecastMLService.IsStepFixedRentExpense(
                        new ExpenseCategoryPaceInput(CatName(x.First.Category, x.First.Name), x.First.Category, x.Amount, 1, 0m)))
                    .ToDictionary(x => x.CatId, x => (Name: CatName(x.First.Category, x.First.Name), Kind: x.First.Category, Amount: x.Amount))
                : [];

            var categoryPaces = allCatIds.Concat(currentMonthRentByCat.Keys).Distinct().Select(catId =>
            {
                var hasMtd = mtdCatGroups.TryGetValue(catId, out var mtd);
                var hasPrior = priorCatTotals.TryGetValue(catId, out var prior);
                var name = hasMtd ? mtd.Name : (hasPrior ? prior.Name : currentMonthRentByCat[catId].Name);
                var kind = hasMtd ? mtd.Kind : (hasPrior ? prior.Kind : currentMonthRentByCat[catId].Kind);
                var history = hasPrior ? prior.History : null;
                if (isFutureProjection && currentMonthRentByCat.TryGetValue(catId, out var curRent))
                {
                    var priorLatest = history is { Count: > 0 } ? history[^1].Amount : 0m;
                    if (priorLatest <= 0m || curRent.Amount >= priorLatest * 0.70m)
                    {
                        var augmented = history is not null
                            ? new List<MonthlyCategorySpend>(history.Count + 1)
                            : new List<MonthlyCategorySpend>(1);
                        if (history is not null) augmented.AddRange(history);
                        augmented.Add(new MonthlyCategorySpend(currentMonthStart, curRent.Amount));
                        history = augmented;
                    }
                }
                return new ExpenseCategoryPaceInput(
                    name,
                    kind,
                    hasMtd ? mtd.Amount : 0m,
                    hasMtd ? mtd.Count : 0,
                    hasPrior ? prior.Avg : 0m,
                    history);
            }).ToList();

            var priorMonths = new List<PriorMonthTotal>(14);
            for (var offset = 1; offset <= 14; offset++)
            {
                var pmStart = lastCompleteMonthEnd.AddMonths(-offset);
                if (pmStart >= lastCompleteMonthEnd) continue;
                var pmCalDays = DateTime.DaysInMonth(pmStart.Year, pmStart.Month);

                decimal pmSales = 0m, pmCogs = 0m, pmDelivery = 0m, pmExpenses = 0m, pmPayroll = 0m;
                foreach (var d in historyByMonth[pmStart])
                {
                    pmSales += d.Sales;
                    pmCogs += d.Cogs;
                    if (includeDelivery) pmDelivery += d.DeliveryIncome + d.DeliveryFines;
                    pmExpenses += d.Expenses;
                    pmPayroll += d.Payroll;
                }
                if (pmSales == 0m && pmExpenses == 0m && pmPayroll == 0m && pmCogs == 0m && pmDelivery == 0m)
                    continue;

                var pmGross = pmSales - pmCogs;
                var pmNet = pmGross + pmDelivery - pmExpenses - pmPayroll;
                if (pmSales == 0m && pmExpenses == 0m && pmPayroll == 0m && pmNet == 0m)
                    continue;

                var pmClosed = closedCountByMonth.GetValueOrDefault(pmStart);
                var pmTradingDays = Math.Max(1, pmCalDays - pmClosed);
                priorMonths.Add(new PriorMonthTotal(pmStart, pmSales, pmNet, pmExpenses, pmPayroll, pmCogs, 0m, pmDelivery, pmTradingDays));
            }

            var actualExpensesMtd = mtdExpenses.Sum(e => e.Amount);
            var actualPayrollMtd = payrollEntries
                .Where(p => p.Date >= monthStart && p.Date <= asOfDate)
                .Sum(p => p.PaidAmount);

            return MonthlyForecastMLService.BuildForecast(new MonthlyForecastRequest
            {
                MonthStart = monthStart,
                Today = today,
                HistoryDays = historyDays,
                ClosedDates = closedDates,
                CategoryPaces = categoryPaces,
                PriorMonths = priorMonths,
                ScheduledSalariesTotal = scheduledSalariesTotal,
                OutstandingSalaryCash = outstandingSalaryCash,
                ActualExpensesToDate = actualExpensesMtd,
                ActualPayrollToDate = actualPayrollMtd,
                ActualStockVarianceToDate = variances.GetValueOrDefault(monthStart),
                IncludeDelivery = includeDelivery
            });
        }
    }
}
