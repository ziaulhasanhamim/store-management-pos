using Microsoft.ML;
using Microsoft.ML.Data;
using POSApp.Client.DTOs;
using POSApp.Persistence.Entities;

namespace POSApp.Services.ML;

public sealed record HistoricalDayMetric(
    DateOnly Date,
    decimal Sales,
    decimal Cogs,
    decimal ServicingProfit = 0m,
    decimal DeliveryIncome = 0m,
    decimal DeliveryFines = 0m,
    decimal Expenses = 0m,
    decimal Payroll = 0m);

public sealed record PriorMonthTotal(
    DateOnly MonthStart,
    decimal Sales,
    decimal NetProfit,
    decimal Expenses,
    decimal Payroll,
    decimal Cogs = 0m,
    decimal ServicingProfit = 0m,
    decimal DeliveryContribution = 0m,
    int TradingDays = 0);

public sealed record MonthlyCategorySpend(DateOnly MonthStart, decimal Amount);

public sealed record ExpenseCategoryPaceInput(
    string CategoryName,
    ExpenseCategory CategoryKind,
    decimal MtdAmount,
    int MtdEntryCount,
    decimal Trailing3MonthMonthlyAverage,
    IReadOnlyList<MonthlyCategorySpend>? MonthlyHistory = null);

public sealed record MonthlyForecastRequest
{
    public required DateOnly MonthStart { get; init; }
    public required DateOnly Today { get; init; }
    public required IReadOnlyList<HistoricalDayMetric> HistoryDays { get; init; }
    public required IReadOnlySet<DateOnly> ClosedDates { get; init; }
    public required IReadOnlyList<ExpenseCategoryPaceInput> CategoryPaces { get; init; }
    public required IReadOnlyList<PriorMonthTotal> PriorMonths { get; init; }
    public decimal ScheduledSalariesTotal { get; init; }
    public decimal ActualExpensesToDate { get; init; }
    public decimal ActualPayrollToDate { get; init; }
    public decimal ActualStockVarianceToDate { get; init; }
    public decimal ActualCashVarianceToDate { get; init; }
    public bool IncludeDelivery { get; init; } = true;
}

public sealed class DailySalesRegressionInput
{
    public float IsSun { get; set; }
    public float IsMon { get; set; }
    public float IsTue { get; set; }
    public float IsWed { get; set; }
    public float IsThu { get; set; }
    public float IsFri { get; set; }
    public float IsSat { get; set; }
    public float DayOfMonthRatio { get; set; }
    public float IsPaydayWindow { get; set; }
    public float IsMonthEnd { get; set; }
    public float Rolling7DayAvg { get; set; }
    public float Rolling28DayAvg { get; set; }
    public float RecencyWeightedDailyBaseline { get; set; }
    public float SameMonthLastYearDailyAvg { get; set; }
    public float TrendIndex { get; set; }
    public float SampleWeight { get; set; } = 1f;
    public float Label { get; set; }
}

public sealed class DailySalesRegressionPrediction
{
    [ColumnName("Score")]
    public float PredictedSales { get; set; }
}

/// <summary>
/// On-demand ML.NET regression and seasonal pace analyzer for monthly business performance
/// and end-of-month projections with recency + year-over-year importance weighting.
/// </summary>
public static class MonthlyForecastMLService
{
    private const int MinimumTrainingDays = 14;

    private static readonly string[] RecurringBillKeywords =
    [
        "rent", "electric", "electricity", "power", "internet", "wifi",
        "water", "gas", "utility", "utilities", "bill", "security",
        "software", "subscription", "lease", "service charge", "maintenance"
    ];

    /// <summary>
    /// Scores how much importance a prior month carries when predicting the target month:
    /// recent months receive stronger weights than distant months (e.g. Sept &gt; July when
    /// predicting Nov), while the same calendar month last year receives a seasonal boost.
    /// </summary>
    public static decimal MonthImportanceWeight(int monthsAgo) => monthsAgo switch
    {
        <= 0 => 0m,
        1 => 1.00m,
        2 => 0.78m,
        3 => 0.58m,
        4 => 0.42m,
        5 => 0.28m,
        6 => 0.18m,
        12 => 0.55m,
        11 or 13 => 0.20m,
        >= 7 and <= 10 => 0.10m,
        _ => 0.05m
    };

    private static int MonthsBetween(DateOnly earlierMonth, DateOnly targetMonth) =>
        (targetMonth.Year - earlierMonth.Year) * 12 + (targetMonth.Month - earlierMonth.Month);

    public static MonthlyProjectionSummary BuildForecast(MonthlyForecastRequest request)
    {
        var monthStart = new DateOnly(request.MonthStart.Year, request.MonthStart.Month, 1);
        var totalCalendarDays = DateTime.DaysInMonth(monthStart.Year, monthStart.Month);
        var monthEnd = new DateOnly(monthStart.Year, monthStart.Month, totalCalendarDays);
        var currentMonthStart = new DateOnly(request.Today.Year, request.Today.Month, 1);

        var isCurrentMonth = monthStart == currentMonthStart;
        var isFutureMonth = monthStart > currentMonthStart;

        if (isFutureMonth)
        {
            return new MonthlyProjectionSummary
            {
                IsCurrentMonth = false,
                IsFutureMonth = true,
                TotalCalendarDays = totalCalendarDays,
                RemainingCalendarDays = totalCalendarDays,
                HealthStatus = "Early",
                HealthLabel = "Upcoming Month",
                ForecastMethod = "Not Started",
                ConfidenceLabel = "N/A",
                Insights = ["This accounting month has not started yet."]
            };
        }

        var asOfDate = isCurrentMonth
            ? (request.Today < monthStart ? monthStart : request.Today > monthEnd ? monthEnd : request.Today)
            : monthEnd;

        var elapsedCalendarDays = asOfDate.Day;
        var remainingCalendarDays = isCurrentMonth ? Math.Max(0, totalCalendarDays - elapsedCalendarDays) : 0;

        var historyByDate = request.HistoryDays
            .GroupBy(h => h.Date)
            .ToDictionary(g => g.Key, g => new HistoricalDayMetric(
                g.Key,
                g.Sum(x => x.Sales),
                g.Sum(x => x.Cogs),
                g.Sum(x => x.ServicingProfit),
                request.IncludeDelivery ? g.Sum(x => x.DeliveryIncome) : 0m,
                request.IncludeDelivery ? g.Sum(x => x.DeliveryFines) : 0m,
                g.Sum(x => x.Expenses),
                g.Sum(x => x.Payroll)));

        var earliestActivityDate = historyByDate.Values
            .Where(HasTradingActivity)
            .Select(h => (DateOnly?)h.Date)
            .Min();

        var effectiveClosedDates = BuildEffectiveClosedDates(
            request.ClosedDates,
            historyByDate,
            monthStart,
            monthEnd,
            asOfDate,
            earliestActivityDate);

        var mtdDays = Enumerable.Range(0, elapsedCalendarDays)
            .Select(i => monthStart.AddDays(i))
            .Select(d => historyByDate.TryGetValue(d, out var m) ? m : new HistoricalDayMetric(d, 0m, 0m))
            .ToList();

        var actualSales = mtdDays.Sum(d => d.Sales);
        var actualCogs = mtdDays.Sum(d => d.Cogs);
        var actualGrossProfit = actualSales - actualCogs;
        var actualServicing = mtdDays.Sum(d => d.ServicingProfit);
        var actualDelivery = mtdDays.Sum(d => d.DeliveryIncome + d.DeliveryFines);

        var openElapsedDates = Enumerable.Range(0, elapsedCalendarDays)
            .Select(i => monthStart.AddDays(i))
            .Where(d => !effectiveClosedDates.Contains(d))
            .ToList();
        var elapsedTradingDays = openElapsedDates.Count;
        var elapsedOffDays = Math.Max(0, elapsedCalendarDays - elapsedTradingDays);

        var remainingOpenDates = isCurrentMonth
            ? Enumerable.Range(elapsedCalendarDays, remainingCalendarDays)
                .Select(i => monthStart.AddDays(i))
                .Where(d => !effectiveClosedDates.Contains(d))
                .ToList()
            : [];
        var remainingTradingDays = remainingOpenDates.Count;
        var remainingOffDays = isCurrentMonth ? Math.Max(0, remainingCalendarDays - remainingTradingDays) : 0;
        var totalTradingDays = elapsedTradingDays + remainingTradingDays;

        // Prior month and YoY/recency benchmark calculations
        var lastMonthStart = monthStart.AddMonths(-1);
        var lastMonthTotalDays = DateTime.DaysInMonth(lastMonthStart.Year, lastMonthStart.Month);
        var mtdMatchDays = Math.Min(elapsedCalendarDays, lastMonthTotalDays);
        var lastMonthMtdSales = Enumerable.Range(0, mtdMatchDays)
            .Select(i => lastMonthStart.AddDays(i))
            .Sum(d => historyByDate.TryGetValue(d, out var m) ? m.Sales : 0m);

        var allPriorMonths = request.PriorMonths
            .Where(p => p.MonthStart < monthStart)
            .Select(p =>
            {
                var monthsAgo = MonthsBetween(p.MonthStart, monthStart);
                var calDays = DateTime.DaysInMonth(p.MonthStart.Year, p.MonthStart.Month);
                var pmEnd = new DateOnly(p.MonthStart.Year, p.MonthStart.Month, calDays);
                var baseTd = p.TradingDays > 0 ? p.TradingDays : calDays;
                var effectiveTd = earliestActivityDate.HasValue && pmEnd >= earliestActivityDate.Value
                    ? Math.Min(baseTd, Math.Max(1, calDays - effectiveClosedDates.Count(d => d >= p.MonthStart && d <= pmEnd)))
                    : baseTd;
                return (Month: p, MonthsAgo: monthsAgo, Weight: MonthImportanceWeight(monthsAgo), TradingDays: Math.Max(1, effectiveTd));
            })
            .Where(x => x.MonthsAgo >= 1 && x.Weight > 0m)
            .OrderBy(x => x.MonthsAgo)
            .ToList();

        var priorLastMonth = allPriorMonths.FirstOrDefault(p => p.MonthsAgo == 1).Month;
        var lastMonthFullSales = priorLastMonth?.Sales
            ?? Enumerable.Range(0, lastMonthTotalDays)
                .Select(i => lastMonthStart.AddDays(i))
                .Sum(d => historyByDate.TryGetValue(d, out var m) ? m.Sales : 0m);
        var lastMonthFullGrossProfit = priorLastMonth is not null
            ? priorLastMonth.Sales - priorLastMonth.Cogs
            : Enumerable.Range(0, lastMonthTotalDays)
                .Select(i => lastMonthStart.AddDays(i))
                .Sum(d => historyByDate.TryGetValue(d, out var m) ? m.Sales - m.Cogs : 0m);
        var lastMonthFullServicingProfit = priorLastMonth?.ServicingProfit
            ?? Enumerable.Range(0, lastMonthTotalDays)
                .Select(i => lastMonthStart.AddDays(i))
                .Sum(d => historyByDate.TryGetValue(d, out var m) ? m.ServicingProfit : 0m);
        var lastMonthFullDeliveryContribution = request.IncludeDelivery
            ? (priorLastMonth?.DeliveryContribution
                ?? Enumerable.Range(0, lastMonthTotalDays)
                    .Select(i => lastMonthStart.AddDays(i))
                    .Sum(d => historyByDate.TryGetValue(d, out var m) ? m.DeliveryIncome + m.DeliveryFines : 0m))
            : 0m;
        var lastMonthFullExpenses = priorLastMonth?.Expenses
            ?? Enumerable.Range(0, lastMonthTotalDays)
                .Select(i => lastMonthStart.AddDays(i))
                .Sum(d => historyByDate.TryGetValue(d, out var m) ? m.Expenses : 0m);
        var lastMonthFullPayroll = priorLastMonth?.Payroll
            ?? Enumerable.Range(0, lastMonthTotalDays)
                .Select(i => lastMonthStart.AddDays(i))
                .Sum(d => historyByDate.TryGetValue(d, out var m) ? m.Payroll : 0m);
        var lastMonthFullNetProfit = priorLastMonth?.NetProfit
            ?? (lastMonthFullGrossProfit + lastMonthFullServicingProfit + lastMonthFullDeliveryContribution - lastMonthFullExpenses - lastMonthFullPayroll);

        var lastMonthMtdGrossAndService = Enumerable.Range(0, mtdMatchDays)
            .Select(i => lastMonthStart.AddDays(i))
            .Sum(d => historyByDate.TryGetValue(d, out var m)
                ? (m.Sales - m.Cogs + m.ServicingProfit + m.DeliveryIncome + m.DeliveryFines)
                : 0m);
        var lastMonthMtdExpensesAndPayroll = Enumerable.Range(0, mtdMatchDays)
            .Select(i => lastMonthStart.AddDays(i))
            .Sum(d => historyByDate.TryGetValue(d, out var m) ? (m.Expenses + m.Payroll) : 0m);
        var lastMonthMtdNetProfit = lastMonthMtdGrossAndService - lastMonthMtdExpensesAndPayroll;

        var trailingPriorMonths = allPriorMonths
            .Where(p => p.MonthsAgo <= 3 && (p.Month.Sales != 0 || p.Month.Expenses != 0 || p.Month.Payroll != 0 || p.Month.NetProfit != 0 || p.Month.ServicingProfit != 0))
            .Select(p => p.Month)
            .ToList();
        var trailing3MonthAvgSales = trailingPriorMonths.Count > 0 ? Math.Round(trailingPriorMonths.Average(p => p.Sales), 2, MidpointRounding.AwayFromZero) : 0m;
        var trailing3MonthAvgGrossProfit = trailingPriorMonths.Count > 0 ? Math.Round(trailingPriorMonths.Average(p => p.Sales - p.Cogs), 2, MidpointRounding.AwayFromZero) : 0m;
        var trailing3MonthAvgServicingProfit = trailingPriorMonths.Count > 0 ? Math.Round(trailingPriorMonths.Average(p => p.ServicingProfit), 2, MidpointRounding.AwayFromZero) : 0m;
        var trailing3MonthAvgDeliveryContribution = request.IncludeDelivery && trailingPriorMonths.Count > 0 ? Math.Round(trailingPriorMonths.Average(p => p.DeliveryContribution), 2, MidpointRounding.AwayFromZero) : 0m;
        var trailing3MonthAvgExpenses = trailingPriorMonths.Count > 0 ? Math.Round(trailingPriorMonths.Average(p => p.Expenses), 2, MidpointRounding.AwayFromZero) : 0m;
        var trailing3MonthAvgNetProfit = trailingPriorMonths.Count > 0 ? Math.Round(trailingPriorMonths.Average(p => p.NetProfit), 2, MidpointRounding.AwayFromZero) : 0m;
        var trailing3MonthAvgPayroll = trailingPriorMonths.Count > 0 ? Math.Round(trailingPriorMonths.Average(p => p.Payroll), 2, MidpointRounding.AwayFromZero) : 0m;

        // Year-over-year growth factor & recency-weighted prior monthly sales benchmark
        var activeSalesPriors = allPriorMonths.Where(p => p.Month.Sales > 0).ToList();
        var sameMonthLastYearEntry = activeSalesPriors.FirstOrDefault(p => p.MonthsAgo == 12);
        var sameMonthLastYearSales = sameMonthLastYearEntry.Month is not null
            ? decimal.Round(sameMonthLastYearEntry.Month.Sales, 2, MidpointRounding.AwayFromZero)
            : (decimal?)null;

        var recent3Sales = activeSalesPriors.Where(p => p.MonthsAgo <= 3).Select(p => p.Month.Sales).ToList();
        var lastYearAdjSales = activeSalesPriors.Where(p => p.MonthsAgo is >= 11 and <= 13).Select(p => p.Month.Sales).ToList();
        var yoyGrowthFactor = 1m;
        if (recent3Sales.Count > 0 && lastYearAdjSales.Count > 0 && lastYearAdjSales.Average() > 0m)
        {
            yoyGrowthFactor = Math.Clamp(recent3Sales.Average() / lastYearAdjSales.Average(), 0.65m, 1.60m);
        }

        decimal weightedBaselineMonthlySales = 0m;
        decimal weightedDailySalesRate = 0m;
        if (activeSalesPriors.Count > 0)
        {
            decimal wSum = 0m;
            decimal weightedSalesSum = 0m;
            decimal weightedDailySum = 0m;
            foreach (var p in activeSalesPriors)
            {
                var effectiveSales = p.MonthsAgo is >= 11 and <= 13 ? p.Month.Sales * yoyGrowthFactor : p.Month.Sales;
                weightedSalesSum += p.Weight * effectiveSales;
                weightedDailySum += p.Weight * (effectiveSales / p.TradingDays);
                wSum += p.Weight;
            }
            if (wSum > 0m)
            {
                weightedBaselineMonthlySales = decimal.Round(weightedSalesSum / wSum, 2, MidpointRounding.AwayFromZero);
                weightedDailySalesRate = weightedDailySum / wSum;
            }
        }

        var usedYoySeasonality = sameMonthLastYearEntry.Month is not null || activeSalesPriors.Any(p => p.MonthsAgo is 11 or 13);
        var sameMonthLastYearDailyAvg = sameMonthLastYearEntry.Month is not null
            ? (sameMonthLastYearEntry.Month.Sales * yoyGrowthFactor) / sameMonthLastYearEntry.TradingDays
            : weightedDailySalesRate;

        // Build cumulative series for Last Month (Day 1..DaysInMonth)
        var lastMonthCumByDay = new decimal[totalCalendarDays];
        decimal runningLast = 0m;
        for (var i = 0; i < totalCalendarDays; i++)
        {
            if (i < lastMonthTotalDays)
            {
                var d = lastMonthStart.AddDays(i);
                if (historyByDate.TryGetValue(d, out var m))
                {
                    runningLast += m.Sales;
                }
            }
            lastMonthCumByDay[i] = runningLast;
        }

        var avgDailySales = elapsedTradingDays > 0
            ? decimal.Round(actualSales / elapsedTradingDays, 2, MidpointRounding.AwayFromZero)
            : 0m;

        // Historical open training days across the lookback window up to asOfDate
        var earliestHistory = historyByDate.Count > 0 ? historyByDate.Keys.Min() : monthStart.AddMonths(-14);
        var trainingStart = earliestHistory < monthStart.AddMonths(-14) ? monthStart.AddMonths(-14) : earliestHistory;
        var trainingDates = new List<DateOnly>();
        for (var d = trainingStart; d <= asOfDate; d = d.AddDays(1))
        {
            if (!effectiveClosedDates.Contains(d))
            {
                trainingDates.Add(d);
            }
        }
        var nonZeroTrainingDays = trainingDates.Count(d => historyByDate.TryGetValue(d, out var m) && m.Sales > 0);
        // Use only days since first recorded sale so empty pre-launch calendar days don't skew ML down to zero
        var firstSaleDate = historyByDate.Values.Where(h => h.Sales > 0 && h.Date <= asOfDate).Select(h => (DateOnly?)h.Date).Min();
        var activeTrainingDates = firstSaleDate.HasValue
            ? trainingDates.Where(d => d >= firstSaleDate.Value).ToList()
            : [];

        // Predict remaining daily sales & compute range
        Dictionary<DateOnly, decimal> predictedByDate = [];
        var forecastMethod = "Completed Month";
        var confidenceLabel = "Actual";
        decimal sigma = 0m;

        if (isCurrentMonth)
        {
            if (remainingOpenDates.Count == 0)
            {
                forecastMethod = "Month Closing";
                confidenceLabel = "High";
            }
            else if (activeTrainingDates.Count >= MinimumTrainingDays && nonZeroTrainingDays >= 7)
            {
                (predictedByDate, sigma, var usedMl) = PredictRemainingWithMl(
                    activeTrainingDates, remainingOpenDates, historyByDate, monthStart, asOfDate,
                    weightedDailySalesRate, sameMonthLastYearDailyAvg);
                if (usedMl)
                {
                    forecastMethod = usedYoySeasonality || activeSalesPriors.Count > 0
                        ? "ML.NET Seasonal Regression"
                        : "ML.NET Regression";
                    confidenceLabel = activeTrainingDates.Count >= 60 ? "High" : "Medium";
                }
                else
                {
                    (predictedByDate, sigma, forecastMethod, confidenceLabel) = PredictWithSeasonalOrRunRate(
                        activeTrainingDates, openElapsedDates, remainingOpenDates, historyByDate, actualSales, weightedDailySalesRate, usedYoySeasonality);
                }
            }
            else
            {
                (predictedByDate, sigma, forecastMethod, confidenceLabel) = PredictWithSeasonalOrRunRate(
                    activeTrainingDates, openElapsedDates, remainingOpenDates, historyByDate, actualSales, weightedDailySalesRate, usedYoySeasonality);
            }

            // Smoothly anchor daily predictions with importance-weighted prior monthly daily pace early in the month
            if (weightedDailySalesRate > 0m && predictedByDate.Count > 0)
            {
                var mtdFraction = totalTradingDays > 0 ? (decimal)elapsedTradingDays / totalTradingDays : 0m;
                var priorAnchorWeight = Math.Clamp(0.45m * (1m - mtdFraction), 0.10m, 0.45m);
                foreach (var d in remainingOpenDates)
                {
                    if (predictedByDate.TryGetValue(d, out var mlVal))
                    {
                        var blendedDay = mlVal * (1m - priorAnchorWeight) + weightedDailySalesRate * priorAnchorWeight;
                        predictedByDate[d] = decimal.Round(Math.Max(0m, blendedDay), 2, MidpointRounding.AwayFromZero);
                    }
                }
            }
        }

        var predictedRemainingSales = predictedByDate.Values.Sum();
        var projectedSales = isCurrentMonth
            ? decimal.Round(actualSales + predictedRemainingSales, 2, MidpointRounding.AwayFromZero)
            : actualSales;

        var spread = isCurrentMonth && remainingTradingDays > 0
            ? decimal.Round(sigma * 0.85m * (decimal)Math.Sqrt(remainingTradingDays), 2, MidpointRounding.AwayFromZero)
            : 0m;
        if (isCurrentMonth && remainingTradingDays > 0 && spread == 0m && predictedRemainingSales > 0m)
        {
            spread = decimal.Round(predictedRemainingSales * 0.15m, 2, MidpointRounding.AwayFromZero);
        }

        var projectedSalesLow = isCurrentMonth
            ? Math.Max(actualSales, decimal.Round(projectedSales - spread, 2, MidpointRounding.AwayFromZero))
            : actualSales;
        var projectedSalesHigh = isCurrentMonth
            ? decimal.Round(projectedSales + spread, 2, MidpointRounding.AwayFromZero)
            : actualSales;

        // Margin ratio: blend MTD product margin with recency/YoY importance-weighted historical margin
        decimal weightedPriorSales = 0m;
        decimal weightedPriorGross = 0m;
        foreach (var p in activeSalesPriors)
        {
            var gross = p.Month.Sales - p.Month.Cogs;
            weightedPriorSales += p.Weight * p.Month.Sales;
            weightedPriorGross += p.Weight * gross;
        }

        var trailing60From = asOfDate.AddDays(-60);
        var trailing60Sales = historyByDate.Values.Where(h => h.Date >= trailing60From && h.Date <= asOfDate).Sum(h => h.Sales);
        var trailing60Cogs = historyByDate.Values.Where(h => h.Date >= trailing60From && h.Date <= asOfDate).Sum(h => h.Cogs);
        var fallbackDayMargin = trailing60Sales > 0 ? (trailing60Sales - trailing60Cogs) / trailing60Sales : 0m;
        var weightedHistoricalMargin = weightedPriorSales > 0
            ? weightedPriorGross / weightedPriorSales
            : fallbackDayMargin;
        var mtdMargin = actualSales > 0 ? (actualSales - actualCogs) / actualSales : weightedHistoricalMargin;

        decimal blendedMargin;
        if (actualSales <= 0)
        {
            blendedMargin = weightedHistoricalMargin;
        }
        else if (weightedPriorSales > 0 || trailing60Sales > 0)
        {
            var mtdMarginWeight = Math.Clamp(elapsedTradingDays / 12m, 0m, 1m);
            blendedMargin = mtdMargin * mtdMarginWeight + weightedHistoricalMargin * (1m - mtdMarginWeight);
        }
        else
        {
            blendedMargin = mtdMargin;
        }
        blendedMargin = Math.Clamp(blendedMargin, -0.5m, 0.95m);

        var projectedGrossProfit = isCurrentMonth
            ? decimal.Round(actualGrossProfit + predictedRemainingSales * blendedMargin, 2, MidpointRounding.AwayFromZero)
            : actualGrossProfit;
        var projectedGrossMarginPercent = projectedSales > 0
            ? decimal.Round((projectedGrossProfit / projectedSales) * 100m, 1, MidpointRounding.AwayFromZero)
            : decimal.Round(blendedMargin * 100m, 1, MidpointRounding.AwayFromZero);

        // Servicing gross profit: blend MTD daily rate with importance-weighted prior months' servicing rate
        var avgDailyServicing = elapsedTradingDays > 0 ? actualServicing / elapsedTradingDays : 0m;
        var activeServicingPriors = allPriorMonths.Where(p => p.Month.ServicingProfit > 0).ToList();
        decimal weightedDailyServicing = 0m;
        if (activeServicingPriors.Count > 0)
        {
            var swSum = activeServicingPriors.Sum(p => p.Weight);
            weightedDailyServicing = swSum > 0
                ? activeServicingPriors.Sum(p => p.Weight * (p.Month.ServicingProfit / p.TradingDays)) / swSum
                : 0m;
        }

        decimal dailyServicingPace;
        if (activeServicingPriors.Count > 0 && elapsedTradingDays == 0)
        {
            dailyServicingPace = weightedDailyServicing;
        }
        else if (activeServicingPriors.Count > 0 && elapsedTradingDays > 0)
        {
            var svcMtdWeight = Math.Min(0.85m, elapsedTradingDays / 12m);
            dailyServicingPace = avgDailyServicing * svcMtdWeight + weightedDailyServicing * (1m - svcMtdWeight);
        }
        else
        {
            dailyServicingPace = avgDailyServicing;
        }

        var avgDailyDelivery = elapsedTradingDays > 0 ? actualDelivery / elapsedTradingDays : 0m;
        var projectedServicing = isCurrentMonth
            ? decimal.Round(actualServicing + dailyServicingPace * remainingTradingDays, 2, MidpointRounding.AwayFromZero)
            : actualServicing;
        var projectedDelivery = request.IncludeDelivery
            ? (isCurrentMonth
                ? decimal.Round(actualDelivery + avgDailyDelivery * remainingTradingDays, 2, MidpointRounding.AwayFromZero)
                : actualDelivery)
            : 0m;

        // Fixed vs Variable Expenses & Payroll
        var (projectedExpenses, projectedFixedExpenses, projectedVariableExpenses) = isCurrentMonth
            ? ProjectExpensesDetailed(monthStart, request.ActualExpensesToDate, request.CategoryPaces, elapsedTradingDays, remainingTradingDays)
            : (request.ActualExpensesToDate, 0m, request.ActualExpensesToDate);

        var unpaidScheduledSalaries = isCurrentMonth
            ? Math.Max(0m, request.ScheduledSalariesTotal - request.ActualPayrollToDate)
            : 0m;
        decimal projectedPayroll;
        if (!isCurrentMonth)
        {
            projectedPayroll = request.ActualPayrollToDate;
        }
        else if (request.ScheduledSalariesTotal > 0)
        {
            projectedPayroll = Math.Max(request.ActualPayrollToDate, request.ScheduledSalariesTotal);
        }
        else if (trailing3MonthAvgPayroll > 0 && remainingCalendarDays > 0)
        {
            projectedPayroll = Math.Max(request.ActualPayrollToDate, trailing3MonthAvgPayroll);
        }
        else
        {
            projectedPayroll = request.ActualPayrollToDate;
        }
        projectedPayroll = decimal.Round(projectedPayroll, 2, MidpointRounding.AwayFromZero);

        var projectedNetProfit = decimal.Round(
            projectedGrossProfit + projectedServicing + projectedDelivery
            - projectedExpenses - projectedPayroll
            + request.ActualStockVarianceToDate + request.ActualCashVarianceToDate,
            2, MidpointRounding.AwayFromZero);

        var profitSpread = decimal.Round(spread * Math.Abs(blendedMargin), 2, MidpointRounding.AwayFromZero);
        var projectedNetProfitLow = isCurrentMonth ? projectedNetProfit - profitSpread : projectedNetProfit;
        var projectedNetProfitHigh = isCurrentMonth ? projectedNetProfit + profitSpread : projectedNetProfit;

        // Break-even calculations
        var fixedCostsEstimate = decimal.Round(projectedExpenses + projectedPayroll, 2, MidpointRounding.AwayFromZero);
        var contributionToDate = decimal.Round(actualGrossProfit + actualServicing + actualDelivery, 2, MidpointRounding.AwayFromZero);
        var breakEvenCoveragePercent = fixedCostsEstimate > 0
            ? Math.Max(0m, decimal.Round((contributionToDate / fixedCostsEstimate) * 100m, 1, MidpointRounding.AwayFromZero))
            : (contributionToDate > 0 ? 100m : 0m);
        var breakEvenReached = fixedCostsEstimate <= 0 ? contributionToDate > 0 : contributionToDate >= fixedCostsEstimate;

        DateOnly? estimatedBreakEvenDate = null;
        if (fixedCostsEstimate > 0)
        {
            decimal cumContrib = 0m;
            for (var i = 0; i < totalCalendarDays; i++)
            {
                var d = monthStart.AddDays(i);
                if (d <= asOfDate)
                {
                    if (historyByDate.TryGetValue(d, out var m))
                    {
                        cumContrib += (m.Sales - m.Cogs) + m.ServicingProfit + m.DeliveryIncome + m.DeliveryFines;
                    }
                }
                else if (isCurrentMonth && !effectiveClosedDates.Contains(d))
                {
                    var predSalesDay = predictedByDate.GetValueOrDefault(d, 0m);
                    cumContrib += predSalesDay * blendedMargin + dailyServicingPace + (request.IncludeDelivery ? avgDailyDelivery : 0m);
                }

                if (cumContrib >= fixedCostsEstimate)
                {
                    estimatedBreakEvenDate = d;
                    break;
                }
            }
        }

        // Cumulative chart series
        var cumulativeSeries = new List<MonthlyForecastPoint>(totalCalendarDays);
        decimal runningActual = 0m;
        decimal runningProjected = 0m;
        for (var i = 0; i < totalCalendarDays; i++)
        {
            var d = monthStart.AddDays(i);
            decimal? actualCum = null;
            decimal? projectedCum = null;

            if (d <= asOfDate)
            {
                if (historyByDate.TryGetValue(d, out var m))
                {
                    runningActual += m.Sales;
                }
                actualCum = decimal.Round(runningActual, 2, MidpointRounding.AwayFromZero);
                if (isCurrentMonth && d == asOfDate)
                {
                    runningProjected = runningActual;
                    projectedCum = actualCum;
                }
            }
            else if (isCurrentMonth)
            {
                runningProjected += predictedByDate.GetValueOrDefault(d, 0m);
                projectedCum = decimal.Round(runningProjected, 2, MidpointRounding.AwayFromZero);
            }

            cumulativeSeries.Add(new MonthlyForecastPoint(
                d,
                actualCum,
                projectedCum,
                lastMonthCumByDay[i] > 0 || lastMonthFullSales > 0 ? decimal.Round(lastMonthCumByDay[i], 2, MidpointRounding.AwayFromZero) : null));
        }

        var salesVsLastMtdPct = PctDelta(actualSales, lastMonthMtdSales);
        var projectedVsLastPct = PctDelta(projectedSales, lastMonthFullSales);
        var projectedVs3MoPct = PctDelta(projectedSales, trailing3MonthAvgSales);
        var projectedProfitVsLastPct = lastMonthFullNetProfit > 0
            ? PctDelta(projectedNetProfit, lastMonthFullNetProfit)
            : null;

        var requiredDailyToBeatLast = isCurrentMonth && remainingTradingDays > 0 && lastMonthFullSales > actualSales
            ? decimal.Round((lastMonthFullSales - actualSales) / remainingTradingDays, 2, MidpointRounding.AwayFromZero)
            : 0m;

        var (healthStatus, healthLabel) = DetermineHealth(
            isCurrentMonth, elapsedTradingDays, actualSales, projectedNetProfit,
            salesVsLastMtdPct, projectedVsLastPct, projectedVs3MoPct);

        var insights = BuildInsights(
            isCurrentMonth,
            projectedSales,
            projectedGrossProfit,
            projectedGrossMarginPercent,
            projectedServicing,
            projectedExpenses,
            projectedFixedExpenses,
            projectedVariableExpenses,
            projectedNetProfit,
            actualSales,
            lastMonthMtdSales,
            lastMonthFullSales,
            sameMonthLastYearSales,
            salesVsLastMtdPct,
            projectedVsLastPct,
            projectedVs3MoPct,
            breakEvenReached,
            breakEvenCoveragePercent,
            estimatedBreakEvenDate,
            unpaidScheduledSalaries,
            requiredDailyToBeatLast,
            remainingTradingDays,
            elapsedOffDays,
            remainingOffDays,
            forecastMethod);

        return new MonthlyProjectionSummary
        {
            IsCurrentMonth = isCurrentMonth,
            IsFutureMonth = false,
            ElapsedCalendarDays = elapsedCalendarDays,
            TotalCalendarDays = totalCalendarDays,
            RemainingCalendarDays = remainingCalendarDays,
            ElapsedTradingDays = elapsedTradingDays,
            RemainingTradingDays = remainingTradingDays,
            ElapsedOffDays = elapsedOffDays,
            RemainingOffDays = remainingOffDays,
            HealthStatus = healthStatus,
            HealthLabel = healthLabel,
            ForecastMethod = forecastMethod,
            ConfidenceLabel = confidenceLabel,
            HistoricalDaysAnalyzed = activeTrainingDates.Count,
            ActualMtdSales = decimal.Round(actualSales, 2, MidpointRounding.AwayFromZero),
            ActualMtdNetProfit = decimal.Round(actualGrossProfit + actualServicing + actualDelivery - request.ActualExpensesToDate - request.ActualPayrollToDate + request.ActualStockVarianceToDate + request.ActualCashVarianceToDate, 2, MidpointRounding.AwayFromZero),
            ProjectedSales = projectedSales,
            ProjectedSalesLow = projectedSalesLow,
            ProjectedSalesHigh = projectedSalesHigh,
            ProjectedGrossProfit = projectedGrossProfit,
            ProjectedGrossMarginPercent = projectedGrossMarginPercent,
            ProjectedServicingProfit = projectedServicing,
            ProjectedDeliveryContribution = projectedDelivery,
            ProjectedExpenses = projectedExpenses,
            ProjectedFixedExpenses = projectedFixedExpenses,
            ProjectedVariableExpenses = projectedVariableExpenses,
            ProjectedPayroll = projectedPayroll,
            UnpaidScheduledSalaries = decimal.Round(unpaidScheduledSalaries, 2, MidpointRounding.AwayFromZero),
            ProjectedNetProfit = projectedNetProfit,
            ProjectedNetProfitLow = projectedNetProfitLow,
            ProjectedNetProfitHigh = projectedNetProfitHigh,
            LastMonthMtdSales = decimal.Round(lastMonthMtdSales, 2, MidpointRounding.AwayFromZero),
            LastMonthMtdNetProfit = decimal.Round(lastMonthMtdNetProfit, 2, MidpointRounding.AwayFromZero),
            LastMonthFullSales = decimal.Round(lastMonthFullSales, 2, MidpointRounding.AwayFromZero),
            LastMonthFullGrossProfit = decimal.Round(lastMonthFullGrossProfit, 2, MidpointRounding.AwayFromZero),
            LastMonthFullServicingProfit = decimal.Round(lastMonthFullServicingProfit, 2, MidpointRounding.AwayFromZero),
            LastMonthFullDeliveryContribution = decimal.Round(lastMonthFullDeliveryContribution, 2, MidpointRounding.AwayFromZero),
            LastMonthFullExpenses = decimal.Round(lastMonthFullExpenses, 2, MidpointRounding.AwayFromZero),
            LastMonthFullPayroll = decimal.Round(lastMonthFullPayroll, 2, MidpointRounding.AwayFromZero),
            LastMonthFullNetProfit = decimal.Round(lastMonthFullNetProfit, 2, MidpointRounding.AwayFromZero),
            SameMonthLastYearSales = sameMonthLastYearSales,
            WeightedBaselineMonthlySales = weightedBaselineMonthlySales,
            PriorMonthsUsedCount = activeSalesPriors.Count,
            UsedYearOverYearSeasonality = usedYoySeasonality,
            Trailing3MonthAvgSales = trailing3MonthAvgSales,
            Trailing3MonthAvgGrossProfit = trailing3MonthAvgGrossProfit,
            Trailing3MonthAvgServicingProfit = trailing3MonthAvgServicingProfit,
            Trailing3MonthAvgDeliveryContribution = trailing3MonthAvgDeliveryContribution,
            Trailing3MonthAvgExpenses = trailing3MonthAvgExpenses,
            Trailing3MonthAvgPayroll = trailing3MonthAvgPayroll,
            Trailing3MonthAvgNetProfit = trailing3MonthAvgNetProfit,
            SalesVsLastMonthMtdPercent = salesVsLastMtdPct,
            ProjectedSalesVsLastMonthPercent = projectedVsLastPct,
            ProjectedSalesVs3MonthAvgPercent = projectedVs3MoPct,
            ProjectedProfitVsLastMonthPercent = projectedProfitVsLastPct,
            AverageDailySales = avgDailySales,
            RequiredDailySalesToBeatLastMonth = requiredDailyToBeatLast,
            FixedCostsEstimate = fixedCostsEstimate,
            ContributionToDate = contributionToDate,
            BreakEvenCoveragePercent = breakEvenCoveragePercent,
            BreakEvenReached = breakEvenReached,
            EstimatedBreakEvenDate = estimatedBreakEvenDate,
            CumulativeSeries = cumulativeSeries,
            Insights = insights
        };
    }

    private static (Dictionary<DateOnly, decimal> Predictions, decimal Sigma, bool Succeeded) PredictRemainingWithMl(
        List<DateOnly> trainingDates,
        List<DateOnly> remainingOpenDates,
        Dictionary<DateOnly, HistoricalDayMetric> historyByDate,
        DateOnly targetMonthStart,
        DateOnly asOfDate,
        decimal recencyWeightedDailyBaseline,
        decimal sameMonthLastYearDailyAvg)
    {
        try
        {
            var ordered = trainingDates.OrderBy(d => d).ToList();
            var salesHistory = ordered
                .Select(d => historyByDate.TryGetValue(d, out var m) ? Math.Max(0m, m.Sales) : 0m)
                .ToList();

            var inputs = new List<DailySalesRegressionInput>(ordered.Count);
            for (var i = 0; i < ordered.Count; i++)
            {
                var date = ordered[i];
                var r7 = TrailingAvg(salesHistory, i, 7);
                var r28 = TrailingAvg(salesHistory, i, 28);
                var sampleWeight = ComputeSampleWeight(date, targetMonthStart, asOfDate);
                inputs.Add(BuildFeatureRow(
                    date, r7, r28, recencyWeightedDailyBaseline, sameMonthLastYearDailyAvg,
                    i, sampleWeight, salesHistory[i]));
            }

            var mlContext = new MLContext(seed: 42);
            var dataView = mlContext.Data.LoadFromEnumerable(inputs);

            var pipeline = mlContext.Transforms.Concatenate(
                    "Features",
                    nameof(DailySalesRegressionInput.IsSun),
                    nameof(DailySalesRegressionInput.IsMon),
                    nameof(DailySalesRegressionInput.IsTue),
                    nameof(DailySalesRegressionInput.IsWed),
                    nameof(DailySalesRegressionInput.IsThu),
                    nameof(DailySalesRegressionInput.IsFri),
                    nameof(DailySalesRegressionInput.IsSat),
                    nameof(DailySalesRegressionInput.DayOfMonthRatio),
                    nameof(DailySalesRegressionInput.IsPaydayWindow),
                    nameof(DailySalesRegressionInput.IsMonthEnd),
                    nameof(DailySalesRegressionInput.Rolling7DayAvg),
                    nameof(DailySalesRegressionInput.Rolling28DayAvg),
                    nameof(DailySalesRegressionInput.RecencyWeightedDailyBaseline),
                    nameof(DailySalesRegressionInput.SameMonthLastYearDailyAvg),
                    nameof(DailySalesRegressionInput.TrendIndex))
                .Append(mlContext.Transforms.NormalizeMinMax("Features"))
                .Append(mlContext.Regression.Trainers.Sdca(
                    labelColumnName: nameof(DailySalesRegressionInput.Label),
                    featureColumnName: "Features",
                    exampleWeightColumnName: nameof(DailySalesRegressionInput.SampleWeight),
                    maximumNumberOfIterations: 120));

            var model = pipeline.Fit(dataView);
            var predEngine = mlContext.Model.CreatePredictionEngine<DailySalesRegressionInput, DailySalesRegressionPrediction>(model);

            // Compute weighted residual standard deviation from training window
            double weightedSqSum = 0d;
            double totalW = 0d;
            foreach (var row in inputs)
            {
                var pred = Math.Max(0f, predEngine.Predict(row).PredictedSales);
                var diff = (double)row.Label - pred;
                var w = Math.Max(0.05, row.SampleWeight);
                weightedSqSum += w * diff * diff;
                totalW += w;
            }
            var sigma = totalW > 0d ? (decimal)Math.Sqrt(weightedSqSum / totalW) : 0m;

            var sortedSales = salesHistory.OrderBy(s => s).ToList();
            var p95 = sortedSales.Count > 0 ? sortedSales[(int)Math.Min(sortedSales.Count - 1, Math.Floor((sortedSales.Count - 1) * 0.95))] : 0m;
            var mean = salesHistory.Count > 0 ? salesHistory.Average() : 0m;
            var clampMax = Math.Max(Math.Max(p95 * 2.2m, mean * 3m), recencyWeightedDailyBaseline * 3m);

            var rollingSeries = new List<decimal>(salesHistory);
            var result = new Dictionary<DateOnly, decimal>(remainingOpenDates.Count);
            var trendIdx = ordered.Count;

            foreach (var futureDate in remainingOpenDates)
            {
                var idx = rollingSeries.Count;
                var r7 = TrailingAvg(rollingSeries, idx, 7);
                var r28 = TrailingAvg(rollingSeries, idx, 28);
                var row = BuildFeatureRow(
                    futureDate, r7, r28, recencyWeightedDailyBaseline, sameMonthLastYearDailyAvg,
                    trendIdx++, 1f, 0m);
                var rawPred = (decimal)predEngine.Predict(row).PredictedSales;
                var clamped = decimal.Round(Math.Clamp(rawPred, 0m, clampMax), 2, MidpointRounding.AwayFromZero);
                result[futureDate] = clamped;
                rollingSeries.Add(clamped);
            }

            return (result, decimal.Round(sigma, 2, MidpointRounding.AwayFromZero), true);
        }
        catch
        {
            return ([], 0m, false);
        }
    }

    private static float ComputeSampleWeight(DateOnly sampleDate, DateOnly targetMonthStart, DateOnly asOfDate)
    {
        var ageDays = Math.Max(0, asOfDate.DayNumber - sampleDate.DayNumber);
        var recency = MathF.Exp(-0.012f * ageDays);
        var isSameMonthLastYear = sampleDate.Month == targetMonthStart.Month && sampleDate.Year == targetMonthStart.Year - 1;
        return Math.Max(0.05f, recency + (isSameMonthLastYear ? 0.55f : 0f));
    }

    private static (Dictionary<DateOnly, decimal> Predictions, decimal Sigma, string Method, string Confidence) PredictWithSeasonalOrRunRate(
        List<DateOnly> activeTrainingDates,
        List<DateOnly> openElapsedDates,
        List<DateOnly> remainingOpenDates,
        Dictionary<DateOnly, HistoricalDayMetric> historyByDate,
        decimal actualSales,
        decimal weightedDailySalesRate,
        bool usedYoySeasonality)
    {
        if (remainingOpenDates.Count == 0)
        {
            return ([], 0m, "Run-Rate Estimate", "High");
        }

        var trainingSales = activeTrainingDates
            .Select(d => historyByDate.TryGetValue(d, out var m) ? m.Sales : 0m)
            .ToList();
        var sigma = StdDev(trainingSales);

        if (activeTrainingDates.Count >= 7)
        {
            var overallAvg = trainingSales.Average();
            var byDow = activeTrainingDates
                .GroupBy(d => d.DayOfWeek)
                .ToDictionary(
                    g => g.Key,
                    g => g.Average(d => historyByDate.TryGetValue(d, out var m) ? m.Sales : 0m));

            var pred = remainingOpenDates.ToDictionary(
                d => d,
                d => decimal.Round(Math.Max(0m, byDow.GetValueOrDefault(d.DayOfWeek, overallAvg)), 2, MidpointRounding.AwayFromZero));

            var method = usedYoySeasonality || weightedDailySalesRate > 0 ? "Weighted Seasonal Pace" : "Weekday Pace";
            return (pred, sigma, method, "Medium");
        }

        var mtdRunRate = openElapsedDates.Count > 0 ? actualSales / openElapsedDates.Count : 0m;
        var runRate = weightedDailySalesRate > 0 && openElapsedDates.Count < 7
            ? (mtdRunRate * 0.5m + weightedDailySalesRate * 0.5m)
            : (mtdRunRate > 0 ? mtdRunRate : weightedDailySalesRate);

        var flat = remainingOpenDates.ToDictionary(
            d => d,
            _ => decimal.Round(Math.Max(0m, runRate), 2, MidpointRounding.AwayFromZero));
        var fallbackMethod = weightedDailySalesRate > 0 ? "Weighted Seasonal Pace" : "Run-Rate Estimate";
        return (flat, decimal.Round(runRate * 0.25m, 2, MidpointRounding.AwayFromZero), fallbackMethod, weightedDailySalesRate > 0 ? "Medium" : "Early Estimate");
    }

    private static (decimal Total, decimal Fixed, decimal Variable) ProjectExpensesDetailed(
        DateOnly targetMonthStart,
        decimal actualExpensesToDate,
        IReadOnlyList<ExpenseCategoryPaceInput> categoryPaces,
        int elapsedTradingDays,
        int remainingTradingDays)
    {
        if (remainingTradingDays <= 0)
        {
            return (actualExpensesToDate, 0m, actualExpensesToDate);
        }
        if (categoryPaces.Count == 0)
        {
            var avgDaily = elapsedTradingDays > 0 ? actualExpensesToDate / elapsedTradingDays : 0m;
            var total = decimal.Round(actualExpensesToDate + avgDaily * remainingTradingDays, 2, MidpointRounding.AwayFromZero);
            return (total, 0m, total);
        }

        decimal fixedProjected = 0m;
        decimal variableProjected = 0m;
        var recent3Cutoff = targetMonthStart.AddMonths(-3);

        foreach (var cat in categoryPaces)
        {
            var weightedAvg = ComputeWeightedMonthlySpend(cat.MonthlyHistory, targetMonthStart, cat.Trailing3MonthMonthlyAverage);
            var isFixedMonthly = IsRecurringFixedExpense(cat, targetMonthStart, recent3Cutoff);

            if (isFixedMonthly)
            {
                fixedProjected += Math.Max(cat.MtdAmount, weightedAvg);
            }
            else
            {
                var dailyPace = elapsedTradingDays > 0 ? cat.MtdAmount / elapsedTradingDays : 0m;
                var mtdRunRate = cat.MtdAmount + dailyPace * remainingTradingDays;
                if (weightedAvg > 0m)
                {
                    var mtdWeight = elapsedTradingDays > 0 ? Math.Min(0.80m, elapsedTradingDays / 14m) : 0m;
                    var blended = mtdRunRate * mtdWeight + Math.Max(cat.MtdAmount, weightedAvg) * (1m - mtdWeight);
                    variableProjected += Math.Max(cat.MtdAmount, blended);
                }
                else
                {
                    variableProjected += Math.Max(cat.MtdAmount, mtdRunRate);
                }
            }
        }

        fixedProjected = decimal.Round(fixedProjected, 2, MidpointRounding.AwayFromZero);
        variableProjected = decimal.Round(variableProjected, 2, MidpointRounding.AwayFromZero);
        var totalProjected = decimal.Round(Math.Max(actualExpensesToDate, fixedProjected + variableProjected), 2, MidpointRounding.AwayFromZero);
        return (totalProjected, fixedProjected, variableProjected);
    }

    private static decimal ComputeWeightedMonthlySpend(
        IReadOnlyList<MonthlyCategorySpend>? history,
        DateOnly targetMonthStart,
        decimal fallbackAverage)
    {
        if (history is null || history.Count == 0)
        {
            return Math.Max(0m, fallbackAverage);
        }

        decimal weightedSum = 0m;
        decimal weightTotal = 0m;
        foreach (var entry in history)
        {
            if (entry.MonthStart >= targetMonthStart || entry.Amount <= 0m) continue;
            var monthsAgo = MonthsBetween(entry.MonthStart, targetMonthStart);
            var w = MonthImportanceWeight(monthsAgo);
            if (w <= 0m) continue;
            weightedSum += w * entry.Amount;
            weightTotal += w;
        }

        return weightTotal > 0m
            ? decimal.Round(weightedSum / weightTotal, 2, MidpointRounding.AwayFromZero)
            : Math.Max(0m, fallbackAverage);
    }

    private static bool IsRecurringFixedExpense(ExpenseCategoryPaceInput cat, DateOnly targetMonthStart, DateOnly recent3Cutoff)
    {
        if (cat.CategoryKind is ExpenseCategory.Rent or ExpenseCategory.Utilities)
        {
            return true;
        }

        var lowerName = (cat.CategoryName ?? "").Trim().ToLowerInvariant();
        if (RecurringBillKeywords.Any(lowerName.Contains))
        {
            return true;
        }

        if (cat.MonthlyHistory is { Count: >= 2 } history)
        {
            var recentAmounts = history
                .Where(h => h.MonthStart >= recent3Cutoff && h.MonthStart < targetMonthStart && h.Amount > 0m)
                .Select(h => h.Amount)
                .ToList();
            if (recentAmounts.Count >= 2 && cat.MtdEntryCount <= 3)
            {
                var mean = recentAmounts.Average();
                if (mean > 0m && StdDev(recentAmounts) / mean <= 0.30m)
                {
                    return true;
                }
            }
        }

        return cat.MtdEntryCount <= 2 && cat.Trailing3MonthMonthlyAverage > 0 && cat.MtdAmount >= cat.Trailing3MonthMonthlyAverage * 0.75m;
    }

    private static DailySalesRegressionInput BuildFeatureRow(
        DateOnly date,
        decimal rolling7,
        decimal rolling28,
        decimal recencyWeightedDailyBaseline,
        decimal sameMonthLastYearDailyAvg,
        int trendIndex,
        float sampleWeight,
        decimal label)
    {
        var daysInMonth = DateTime.DaysInMonth(date.Year, date.Month);
        return new DailySalesRegressionInput
        {
            IsSun = date.DayOfWeek == DayOfWeek.Sunday ? 1f : 0f,
            IsMon = date.DayOfWeek == DayOfWeek.Monday ? 1f : 0f,
            IsTue = date.DayOfWeek == DayOfWeek.Tuesday ? 1f : 0f,
            IsWed = date.DayOfWeek == DayOfWeek.Wednesday ? 1f : 0f,
            IsThu = date.DayOfWeek == DayOfWeek.Thursday ? 1f : 0f,
            IsFri = date.DayOfWeek == DayOfWeek.Friday ? 1f : 0f,
            IsSat = date.DayOfWeek == DayOfWeek.Saturday ? 1f : 0f,
            DayOfMonthRatio = (float)date.Day / Math.Max(1, daysInMonth),
            IsPaydayWindow = date.Day <= 7 ? 1f : 0f,
            IsMonthEnd = date.Day > daysInMonth - 5 ? 1f : 0f,
            Rolling7DayAvg = (float)rolling7,
            Rolling28DayAvg = (float)rolling28,
            RecencyWeightedDailyBaseline = (float)recencyWeightedDailyBaseline,
            SameMonthLastYearDailyAvg = (float)sameMonthLastYearDailyAvg,
            TrendIndex = trendIndex,
            SampleWeight = sampleWeight,
            Label = (float)label
        };
    }

    private static decimal TrailingAvg(List<decimal> series, int exclusiveEnd, int window)
    {
        if (exclusiveEnd <= 0 || series.Count == 0)
        {
            return 0m;
        }
        var start = Math.Max(0, exclusiveEnd - window);
        var count = exclusiveEnd - start;
        if (count <= 0) return 0m;
        decimal sum = 0m;
        for (var i = start; i < exclusiveEnd; i++)
        {
            sum += series[i];
        }
        return sum / count;
    }

    private static decimal StdDev(IReadOnlyList<decimal> values)
    {
        if (values.Count < 2) return 0m;
        var avg = values.Average();
        var variance = values.Average(v => (double)(v - avg) * (double)(v - avg));
        return decimal.Round((decimal)Math.Sqrt(variance), 2, MidpointRounding.AwayFromZero);
    }

    private static decimal? PctDelta(decimal current, decimal baseline) =>
        baseline > 0 ? decimal.Round(((current - baseline) / baseline) * 100m, 1, MidpointRounding.AwayFromZero) : null;

    private static (string Status, string Label) DetermineHealth(
        bool isCurrentMonth,
        int elapsedTradingDays,
        decimal actualSales,
        decimal projectedNetProfit,
        decimal? mtdVsLastPct,
        decimal? projectedVsLastPct,
        decimal? projectedVs3MoPct)
    {
        if (isCurrentMonth && elapsedTradingDays < 3 && actualSales == 0)
        {
            return ("Early", "Early in Month");
        }

        if (projectedNetProfit < 0)
        {
            return ("NeedsAttention", "Needs Attention");
        }

        var signal = projectedVsLastPct ?? mtdVsLastPct ?? projectedVs3MoPct;
        if (!signal.HasValue)
        {
            return projectedNetProfit > 0 ? ("OnTrack", "On Track") : ("Early", "Building Baseline");
        }

        return signal.Value switch
        {
            >= 5m => ("Ahead", "Ahead of Pace"),
            >= -5m => ("OnTrack", "On Track"),
            >= -15m => ("SlightlyBehind", "Slightly Behind"),
            _ => ("NeedsAttention", "Needs Attention")
        };
    }

    private static IReadOnlyList<string> BuildInsights(
        bool isCurrentMonth,
        decimal projectedSales,
        decimal projectedGrossProfit,
        decimal projectedGrossMarginPercent,
        decimal projectedServicing,
        decimal projectedExpenses,
        decimal projectedFixedExpenses,
        decimal projectedVariableExpenses,
        decimal projectedNetProfit,
        decimal actualSales,
        decimal lastMonthMtdSales,
        decimal lastMonthFullSales,
        decimal? sameMonthLastYearSales,
        decimal? salesVsLastMtdPct,
        decimal? projectedVsLastPct,
        decimal? projectedVs3MoPct,
        bool breakEvenReached,
        decimal breakEvenCoveragePercent,
        DateOnly? estimatedBreakEvenDate,
        decimal unpaidScheduledSalaries,
        decimal requiredDailyToBeatLast,
        int remainingTradingDays,
        int elapsedOffDays,
        int remainingOffDays,
        string forecastMethod)
    {
        var list = new List<string>();

        if (isCurrentMonth)
        {
            if (salesVsLastMtdPct.HasValue)
            {
                var dir = salesVsLastMtdPct.Value >= 0 ? "ahead of" : "behind";
                list.Add($"Month-to-date sales are {Math.Abs(salesVsLastMtdPct.Value):N1}% {dir} the same point last month ({actualSales:N0} vs {lastMonthMtdSales:N0}).");
            }
            if (projectedVsLastPct.HasValue)
            {
                var dir = projectedVsLastPct.Value >= 0 ? "up" : "down";
                list.Add($"{forecastMethod} projects {projectedSales:N0} sales ({Math.Abs(projectedVsLastPct.Value):N1}% {dir} vs last month's {lastMonthFullSales:N0}) and {projectedGrossProfit:N0} product gross profit ({projectedGrossMarginPercent:N1}% margin).");
            }
            if (sameMonthLastYearSales is > 0m)
            {
                var yoyPct = PctDelta(projectedSales, sameMonthLastYearSales.Value);
                var yoyText = yoyPct.HasValue ? $" ({(yoyPct.Value >= 0 ? "+" : "")}{yoyPct.Value:N1}% YoY)" : "";
                list.Add($"Same month last year closed at {sameMonthLastYearSales.Value:N0}{yoyText}, factored into seasonal weights.");
            }
            if (projectedServicing > 0)
            {
                list.Add($"Servicing gross profit is projected at {projectedServicing:N0} for the month.");
            }
            if (projectedExpenses > 0)
            {
                list.Add($"Projected total operating expenses: {projectedExpenses:N0} (recurring/fixed bills: {projectedFixedExpenses:N0}; variable: {projectedVariableExpenses:N0}).");
            }
            if (projectedVs3MoPct.HasValue)
            {
                var dir = projectedVs3MoPct.Value >= 0 ? "above" : "below";
                list.Add($"Projected revenue is trending {Math.Abs(projectedVs3MoPct.Value):N1}% {dir} your 3-month average.");
            }

            if (breakEvenReached)
            {
                var dateNote = estimatedBreakEvenDate.HasValue ? $" (crossed on {estimatedBreakEvenDate.Value:dd MMM})" : "";
                list.Add($"Monthly expenses & payroll are already covered{dateNote}; additional margin flows directly into net profit.");
            }
            else if (estimatedBreakEvenDate.HasValue)
            {
                list.Add($"Fixed costs are {breakEvenCoveragePercent:N0}% covered so far; break-even is projected around {estimatedBreakEvenDate.Value:dd MMM}.");
            }
            else
            {
                list.Add($"Fixed costs are {breakEvenCoveragePercent:N0}% covered so far toward projected expenses and payroll.");
            }

            if (unpaidScheduledSalaries > 0)
            {
                list.Add($"Includes {unpaidScheduledSalaries:N0} in remaining scheduled staff salaries not yet paid out this month.");
            }

            if (requiredDailyToBeatLast > 0 && remainingTradingDays > 0)
            {
                list.Add($"Need an average of {requiredDailyToBeatLast:N0}/day over the remaining {remainingTradingDays} open trading {(remainingTradingDays == 1 ? "day" : "days")} to beat last month's total sales.");
            }

            var totalOffDays = elapsedOffDays + remainingOffDays;
            if (totalOffDays > 0)
            {
                list.Add($"Accounts for {totalOffDays} off {(totalOffDays == 1 ? "day" : "days")} this month ({elapsedOffDays} past, {remainingOffDays} upcoming) across sales, profit, and variable costs; fixed bills and payroll remain full month.");
            }
        }
        else
        {
            if (projectedVsLastPct.HasValue)
            {
                var dir = projectedVsLastPct.Value >= 0 ? "grew" : "declined";
                list.Add($"Total sales {dir} {Math.Abs(projectedVsLastPct.Value):N1}% compared to the prior month ({actualSales:N0} vs {lastMonthFullSales:N0}).");
            }
            if (sameMonthLastYearSales is > 0m)
            {
                var yoyPct = PctDelta(actualSales, sameMonthLastYearSales.Value);
                if (yoyPct.HasValue)
                {
                    list.Add($"Finished {(yoyPct.Value >= 0 ? "+" : "")}{yoyPct.Value:N1}% compared to the same month last year ({sameMonthLastYearSales.Value:N0}).");
                }
            }
            if (projectedVs3MoPct.HasValue)
            {
                var dir = projectedVs3MoPct.Value >= 0 ? "above" : "below";
                list.Add($"Finished {Math.Abs(projectedVs3MoPct.Value):N1}% {dir} the trailing 3-month sales average.");
            }
            if (projectedNetProfit < 0)
            {
                list.Add($"Month closed with a net loss of {Math.Abs(projectedNetProfit):N0}.");
            }
        }

        return list;
    }

    private static bool HasTradingActivity(HistoricalDayMetric metric) =>
        metric.Sales != 0m || metric.ServicingProfit != 0m || metric.DeliveryIncome != 0m || metric.DeliveryFines != 0m;

    private static HashSet<DateOnly> BuildEffectiveClosedDates(
        IReadOnlySet<DateOnly> explicitClosedDates,
        Dictionary<DateOnly, HistoricalDayMetric> historyByDate,
        DateOnly monthStart,
        DateOnly monthEnd,
        DateOnly asOfDate,
        DateOnly? earliestActivityDate)
    {
        var effective = new HashSet<DateOnly>(explicitClosedDates);
        var recurringOffWeekdays = DetectRecurringOffWeekdays(explicitClosedDates, historyByDate, asOfDate, earliestActivityDate);
        if (recurringOffWeekdays.Count == 0)
        {
            return effective;
        }

        var lookbackFloor = monthStart.AddMonths(-14);
        var historicalStart = earliestActivityDate.HasValue && earliestActivityDate.Value > lookbackFloor
            ? earliestActivityDate.Value
            : lookbackFloor;

        for (var d = historicalStart; d <= asOfDate; d = d.AddDays(1))
        {
            if (recurringOffWeekdays.Contains(d.DayOfWeek)
                && (!historyByDate.TryGetValue(d, out var metric) || !HasTradingActivity(metric)))
            {
                effective.Add(d);
            }
        }

        for (var d = asOfDate.AddDays(1); d <= monthEnd; d = d.AddDays(1))
        {
            if (recurringOffWeekdays.Contains(d.DayOfWeek))
            {
                effective.Add(d);
            }
        }

        return effective;
    }

    private static HashSet<DayOfWeek> DetectRecurringOffWeekdays(
        IReadOnlySet<DateOnly> explicitClosedDates,
        Dictionary<DateOnly, HistoricalDayMetric> historyByDate,
        DateOnly asOfDate,
        DateOnly? earliestActivityDate)
    {
        var result = new HashSet<DayOfWeek>();
        var windowFloor = asOfDate.AddDays(-55);
        var windowStart = earliestActivityDate.HasValue && earliestActivityDate.Value > windowFloor
            ? earliestActivityDate.Value
            : windowFloor;

        var totalActiveInWindow = 0;
        var datesByDow = new Dictionary<DayOfWeek, List<DateOnly>>();
        for (var d = windowStart; d <= asOfDate; d = d.AddDays(1))
        {
            if (!datesByDow.TryGetValue(d.DayOfWeek, out var list))
            {
                list = [];
                datesByDow[d.DayOfWeek] = list;
            }
            list.Add(d);

            if (historyByDate.TryGetValue(d, out var metric) && HasTradingActivity(metric))
            {
                totalActiveInWindow++;
            }
        }

        if (totalActiveInWindow < 6)
        {
            return result;
        }

        var calendarMatched = new HashSet<DayOfWeek>();
        var zeroActivityCandidates = new HashSet<DayOfWeek>();

        foreach (var (dow, dates) in datesByDow)
        {
            // Explicit calendar closures pattern: last 2 consecutive occurrences closed, or >= 60% of recent >= 3 occurrences
            if (dates.Count >= 2)
            {
                var recent = dates.TakeLast(6).ToList();
                var closedCount = recent.Count(d => explicitClosedDates.Contains(d));
                var lastTwoClosed = recent.TakeLast(2).All(d => explicitClosedDates.Contains(d));
                if (lastTwoClosed || (recent.Count >= 3 && closedCount * 1.0 / recent.Count >= 0.6))
                {
                    calendarMatched.Add(dow);
                    continue;
                }
            }

            // Historical zero-activity pattern (4+ weeks, >= 85% inactive while other weekdays actively trade)
            if (dates.Count >= 4 && totalActiveInWindow >= 12)
            {
                var activeThisDow = dates.Count(d => historyByDate.TryGetValue(d, out var m) && HasTradingActivity(m));
                var activeOtherDays = totalActiveInWindow - activeThisDow;
                var inactiveRate = (dates.Count - activeThisDow) / (double)dates.Count;
                if (activeOtherDays >= 10 && inactiveRate >= 0.85)
                {
                    zeroActivityCandidates.Add(dow);
                }
            }
        }

        if (calendarMatched.Count <= 3)
        {
            result.UnionWith(calendarMatched);
        }
        if (zeroActivityCandidates.Count <= 2)
        {
            result.UnionWith(zeroActivityCandidates);
        }

        return result;
    }
}
