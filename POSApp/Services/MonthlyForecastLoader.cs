using Microsoft.EntityFrameworkCore;
using POSApp.Client.DTOs;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using POSApp.Services.ML;

namespace POSApp.Services;

internal static class MonthlyForecastLoader
{
    public static async Task<MonthlyProjectionSummary> LoadAsync(
        AppDbContext db, IConfiguration? configuration, DateOnly monthStart, DateOnly today,
        int? locationId, bool includeDelivery, CancellationToken ct, decimal stockVariance = 0m, decimal cashVariance = 0m)
    {
        var month = new DateOnly(monthStart.Year, monthStart.Month, 1);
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

        var lineCosts = await db.SaleItems.AsNoTracking()
            .Where(i => !i.Sale!.IsDeleted
                && i.Sale.Status == SaleStatus.Completed
                && i.Sale.SoldAt >= fromUtc && i.Sale.SoldAt < throughUtc
                && (locationId == null || i.Sale.StockLocationId == locationId.Value))
            .Select(i => new { i.SaleId, Cost = i.UnitCost * i.Quantity })
            .ToArrayAsync(ct);

        var cogsBySaleId = lineCosts
            .GroupBy(x => x.SaleId)
            .ToDictionary(g => g.Key, g => g.Sum(x => decimal.Round(x.Cost, 2, MidpointRounding.AwayFromZero)));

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
        var expenses = await db.Expenses.AsNoTracking()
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

        var payrollEntries = await db.PayrollEntries.AsNoTracking()
            .Where(e => !e.IsVoided && e.OccurredAt >= expenseFromUtc && e.OccurredAt < throughUtc)
            .Select(e => new { e.OccurredAt, e.PaidAmount })
            .ToArrayAsync(ct);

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

        var expensesByDate = expenses.GroupBy(e => LocalDate(e.OccurredAt))
            .ToDictionary(g => g.Key, g => g.Sum(e => e.Amount));

        var payrollByDate = payrollEntries.GroupBy(e => LocalDate(e.OccurredAt))
            .ToDictionary(g => g.Key, g => g.Sum(e => e.PaidAmount));

        var allDates = salesByDate.Keys
            .Concat(dailyFines.Keys)
            .Concat(expensesByDate.Keys)
            .Concat(payrollByDate.Keys)
            .Distinct()
            .ToList();

        var historyDays = allDates.Select(d =>
        {
            var s = salesByDate.GetValueOrDefault(d);
            return new HistoricalDayMetric(
                d,
                s.Sales,
                s.Cogs,
                0m,
                includeDelivery ? s.Delivery : 0m,
                includeDelivery ? dailyFines.GetValueOrDefault(d) : 0m,
                expensesByDate.GetValueOrDefault(d),
                payrollByDate.GetValueOrDefault(d));
        }).ToList();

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
            var mtdExpenses = expenses.Where(e => LocalDate(e.OccurredAt) >= mtdFromDate && LocalDate(e.OccurredAt) <= asOfDate).ToList();
            var priorExpenses = expenses.Where(e => LocalDate(e.OccurredAt) < lastCompleteMonthEnd).ToList();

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
                    var recent3Avg = g.Where(x => LocalDate(x.OccurredAt) >= recent3FromDate).Sum(x => x.Amount) / 3m;
                    var monthlyHistory = g
                        .GroupBy(x =>
                        {
                            var ld = LocalDate(x.OccurredAt);
                            return new DateOnly(ld.Year, ld.Month, 1);
                        })
                        .Select(mg => new MonthlyCategorySpend(mg.Key, mg.Sum(x => x.Amount)))
                        .OrderBy(m => m.MonthStart)
                        .ToList();
                    return (Name: CatName(first.Category, first.Name), Kind: first.Category, Avg: recent3Avg, History: (IReadOnlyList<MonthlyCategorySpend>)monthlyHistory);
                });

            var allCatIds = mtdCatGroups.Keys.Concat(priorCatTotals.Keys).Distinct();
            var categoryPaces = allCatIds.Select(catId =>
            {
                var hasMtd = mtdCatGroups.TryGetValue(catId, out var mtd);
                var hasPrior = priorCatTotals.TryGetValue(catId, out var prior);
                return new ExpenseCategoryPaceInput(
                    hasMtd ? mtd.Name : prior.Name,
                    hasMtd ? mtd.Kind : prior.Kind,
                    hasMtd ? mtd.Amount : 0m,
                    hasMtd ? mtd.Count : 0,
                    hasPrior ? prior.Avg : 0m,
                    hasPrior ? prior.History : null);
            }).ToList();

            var priorMonths = Enumerable.Range(1, 14).Select(offset =>
            {
                var pmStart = lastCompleteMonthEnd.AddMonths(-offset);
                var pmCalDays = DateTime.DaysInMonth(pmStart.Year, pmStart.Month);
                var pmEnd = new DateOnly(pmStart.Year, pmStart.Month, pmCalDays);
                var pmDays = historyDays.Where(d => d.Date >= pmStart && d.Date <= pmEnd).ToList();
                var pmSales = pmDays.Sum(d => d.Sales);
                var pmCogs = pmDays.Sum(d => d.Cogs);
                var pmGross = pmSales - pmCogs;
                var pmDelivery = includeDelivery ? pmDays.Sum(d => d.DeliveryIncome + d.DeliveryFines) : 0m;
                var pmExpenses = pmDays.Sum(d => d.Expenses);
                var pmPayroll = pmDays.Sum(d => d.Payroll);
                var pmNet = pmGross + pmDelivery - pmExpenses - pmPayroll;
                var pmClosed = closedDates.Count(d => d >= pmStart && d <= pmEnd);
                var pmTradingDays = Math.Max(1, pmCalDays - pmClosed);
                return new PriorMonthTotal(pmStart, pmSales, pmNet, pmExpenses, pmPayroll, pmCogs, 0m, pmDelivery, pmTradingDays);
            }).Where(pm => pm.MonthStart < lastCompleteMonthEnd).Where(pm => pm.Sales != 0 || pm.Expenses != 0 || pm.Payroll != 0 || pm.NetProfit != 0).ToList();

            var actualExpensesMtd = mtdExpenses.Sum(e => e.Amount);
            var actualPayrollMtd = payrollEntries
                .Where(p => LocalDate(p.OccurredAt) >= monthStart && LocalDate(p.OccurredAt) <= asOfDate)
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
