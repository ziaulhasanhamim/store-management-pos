using Microsoft.EntityFrameworkCore;
using POSApp.Client.DTOs;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using POSApp.Services.ML;

namespace POSApp.Services;

internal static class MonthlyForecastLoader
{
    public static async Task<MonthlyProjectionSummary> LoadAsync(
        AppDbContext db,
        IConfiguration? configuration,
        DateOnly monthStart,
        DateOnly today,
        int? locationId,
        bool includeDelivery,
        CancellationToken ct,
        decimal? actualExpensesOverride = null,
        decimal? actualPayrollOverride = null,
        decimal stockVariance = 0m,
        decimal cashVariance = 0m)
    {
        var zone = AccountingCalendar.Zone(configuration);
        DateTimeOffset Utc(DateOnly date) => new(TimeZoneInfo.ConvertTimeToUtc(
            date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), zone), TimeSpan.Zero);
        DateOnly LocalDate(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

        monthStart = new DateOnly(monthStart.Year, monthStart.Month, 1);
        var monthEnd = new DateOnly(monthStart.Year, monthStart.Month, DateTime.DaysInMonth(monthStart.Year, monthStart.Month));
        var currentMonthStart = new DateOnly(today.Year, today.Month, 1);
        if (monthStart > currentMonthStart)
        {
            return MonthlyForecastMLService.BuildForecast(new MonthlyForecastRequest
            {
                MonthStart = monthStart,
                Today = today,
                HistoryDays = [],
                ClosedDates = new HashSet<DateOnly>(),
                CategoryPaces = [],
                PriorMonths = [],
                IncludeDelivery = includeDelivery
            });
        }

        var asOfDate = monthStart == currentMonthStart ? today : monthEnd;
        var prior14Start = monthStart.AddMonths(-14);
        var lookbackStart = prior14Start;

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

        var monthSalariesRaw = await db.MonthlySalaries.AsNoTracking()
            .Where(s => s.Month == monthStart)
            .Select(s => new { s.Id, s.EmployeeId, s.Amount })
            .ToArrayAsync(ct);
        var monthSalaries = monthSalariesRaw
            .GroupBy(s => s.EmployeeId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Id).First().Amount);

        var employees = await db.Employees.AsNoTracking()
            .Where(e => !e.IsDeleted)
            .Select(e => new { e.Id, e.MonthlySalary })
            .ToArrayAsync(ct);

        var scheduledSalariesTotal = employees.Sum(e =>
            monthSalaries.TryGetValue(e.Id, out var explicitSalary) ? explicitSalary : e.MonthlySalary);

        var closedDates = (await db.NonTradingDays.AsNoTracking()
                .Where(d => d.Date >= lookbackStart && d.Date <= monthEnd
                    && (d.StockLocationId == null || locationId == null || d.StockLocationId == locationId.Value))
                .Select(d => d.Date)
                .ToArrayAsync(ct))
            .ToHashSet();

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

        var mtdFromDate = monthStart;
        var recent3FromDate = monthStart.AddMonths(-3);
        var mtdExpenses = expenses.Where(e => LocalDate(e.OccurredAt) >= mtdFromDate && LocalDate(e.OccurredAt) <= asOfDate).ToList();
        var priorExpenses = expenses.Where(e => LocalDate(e.OccurredAt) < monthStart).ToList();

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
            var pmStart = monthStart.AddMonths(-offset);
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
        }).Where(pm => pm.Sales != 0 || pm.Expenses != 0 || pm.Payroll != 0 || pm.NetProfit != 0).ToList();

        var actualExpensesMtd = actualExpensesOverride ?? mtdExpenses.Sum(e => e.Amount);
        var actualPayrollMtd = actualPayrollOverride ?? payrollEntries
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
            ActualExpensesToDate = actualExpensesMtd,
            ActualPayrollToDate = actualPayrollMtd,
            ActualStockVarianceToDate = stockVariance,
            ActualCashVarianceToDate = cashVariance,
            IncludeDelivery = includeDelivery
        });
    }
}
