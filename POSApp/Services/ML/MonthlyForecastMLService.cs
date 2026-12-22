using System.Buffers;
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
    public decimal? OutstandingSalaryCash { get; init; }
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

    private static readonly SearchValues<string> RecurringBillKeywords = SearchValues.Create(
    [
        "rent", "electric", "electricity", "power", "internet", "wifi",
        "water", "gas", "utility", "utilities", "bill", "security",
        "software", "subscription", "lease", "service charge", "maintenance"
    ], StringComparison.OrdinalIgnoreCase);

    private static readonly SearchValues<string> StepFixedRentKeywords = SearchValues.Create(
    [
        "rent", "lease"
    ], StringComparison.OrdinalIgnoreCase);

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

        var projectsMonth = isCurrentMonth || isFutureMonth;
        var asOfDate = projectsMonth ? request.Today : monthEnd;
        var trainingThrough = projectsMonth ? asOfDate.AddDays(-1) : asOfDate;
        var elapsedCalendarDays = isFutureMonth ? 0 : asOfDate.Day;
        var remainingCalendarDays = totalCalendarDays - elapsedCalendarDays;

        var historyByDate = request.HistoryDays
            .Where(h => h.Date <= asOfDate)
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
            trainingThrough,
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

        var remainingOpenDates = projectsMonth
            ? Enumerable.Range(elapsedCalendarDays, remainingCalendarDays)
                .Select(i => monthStart.AddDays(i))
                .Where(d => !effectiveClosedDates.Contains(d))
                .ToList()
            : [];
        var remainingTradingDays = remainingOpenDates.Count;
        var remainingOffDays = projectsMonth ? Math.Max(0, remainingCalendarDays - remainingTradingDays) : 0;
        var totalTradingDays = elapsedTradingDays + remainingTradingDays;

        // Prior month and YoY/recency benchmark calculations
        var lastMonthStart = monthStart.AddMonths(-1);
        var lastMonthTotalDays = DateTime.DaysInMonth(lastMonthStart.Year, lastMonthStart.Month);
        var mtdMatchDays = Math.Min(elapsedCalendarDays, lastMonthTotalDays);
        var lastMonthMtdSales = Enumerable.Range(0, mtdMatchDays)
            .Select(i => lastMonthStart.AddDays(i))
            .Sum(d => historyByDate.TryGetValue(d, out var m) ? m.Sales : 0m);

        var allPriorMonths = request.PriorMonths
            .Where(p => p.MonthStart < monthStart && p.MonthStart < currentMonthStart)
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

        var baselineMonth = isFutureMonth ? currentMonthStart : monthStart;
        var trailingPriorMonths = allPriorMonths
            .Where(p => p.Month.MonthStart >= baselineMonth.AddMonths(-3) && (p.Month.Sales != 0 || p.Month.Expenses != 0 || p.Month.Payroll != 0 || p.Month.NetProfit != 0 || p.Month.ServicingProfit != 0))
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

        var recent3Sales = activeSalesPriors.Where(p => p.Month.MonthStart >= baselineMonth.AddMonths(-3)).Select(p => p.Month.Sales).ToList();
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
        var historyFloor = baselineMonth.AddMonths(-14);
        var trainingStart = earliestHistory < historyFloor ? historyFloor : earliestHistory;
        var trainingDates = new List<DateOnly>();
        for (var d = trainingStart; d <= trainingThrough; d = d.AddDays(1))
        {
            if (!effectiveClosedDates.Contains(d))
            {
                trainingDates.Add(d);
            }
        }
        var nonZeroTrainingDays = trainingDates.Count(d => historyByDate.TryGetValue(d, out var m) && m.Sales > 0);
        // Use only days since first recorded sale so empty pre-launch calendar days don't skew ML down to zero
        var firstSaleDate = historyByDate.Values.Where(h => h.Sales > 0 && h.Date <= trainingThrough).Select(h => (DateOnly?)h.Date).Min();
        var activeTrainingDates = firstSaleDate.HasValue
            ? trainingDates.Where(d => d >= firstSaleDate.Value).ToList()
            : [];

        // Predict remaining daily sales & compute range
        Dictionary<DateOnly, decimal> predictedByDate = [];
        var forecastMethod = "Completed Month";
        var confidenceLabel = "Actual";
        decimal sigma = 0m;
        ForecastValidation? validation = null;

        if (projectsMonth)
        {
            if (remainingOpenDates.Count == 0)
            {
                forecastMethod = "No trading days remaining";
            }
            else
            {
                var (baseline, baselineSigma, method, confidence) = PredictWithSeasonalOrRunRate(
                    activeTrainingDates, openElapsedDates, remainingOpenDates, historyByDate, actualSales, weightedDailySalesRate, usedYoySeasonality);
                predictedByDate = baseline;
                sigma = baselineSigma;
                forecastMethod = method;
                confidenceLabel = confidence;

                // Hold out the latest complete trading weeks and forecast them recursively, exactly
                // as a future sequence. The weekday baseline gets the same cutoff and inputs.
                const int validationDays = 21;
                if (activeTrainingDates.Count >= MinimumTrainingDays + validationDays && nonZeroTrainingDays >= 14)
                {
                    var validationCalendar = Enumerable.Range(0, trainingThrough.DayNumber - firstSaleDate!.Value.DayNumber + 1)
                        .Select(firstSaleDate.Value.AddDays).ToList();
                    var heldOut = validationCalendar.TakeLast(validationDays).ToList();
                    var cutoff = heldOut[0].AddDays(-1);
                    var knownOffWeekdays = DetectRecurringOffWeekdays(request.ClosedDates, historyByDate, cutoff, firstSaleDate);
                    var training = validationCalendar.Where(date => date <= cutoff
                        && ((!request.ClosedDates.Contains(date) && !knownOffWeekdays.Contains(date.DayOfWeek))
                            || HasRecordedActivity(date))).ToList();
                    var validationOpen = heldOut.Where(date => !request.ClosedDates.Contains(date)
                        && !knownOffWeekdays.Contains(date.DayOfWeek)).ToList();
                    var (baselineTest, _, _, _) = PredictWithSeasonalOrRunRate(
                        training, [], validationOpen, historyByDate, 0m, 0m, false);
                    var baselineScore = Score(heldOut, baselineTest, historyByDate);
                    validation = baselineScore with { BaselineWeeklyError = baselineScore.WeeklyMeanAbsoluteError };

                    // Validate and blend diverse ML + Deep Learning candidates for current-month forecasting.
                    // Future months keep the seasonal weekday baseline so recursive daily lags never drift across months.
                    if (isCurrentMonth && baselineScore.WeeklyMeanAbsoluteError > 0m && validationOpen.Count > 0)
                    {
                        var (mlPredictions, mlValidation, mlMethod) = SelectAndRefitBestForecast(
                            training,
                            validationOpen,
                            heldOut,
                            validationCalendar,
                            firstSaleDate.Value,
                            baselineTest,
                            baselineScore,
                            activeTrainingDates,
                            remainingOpenDates,
                            historyByDate,
                            request.ClosedDates,
                            knownOffWeekdays,
                            effectiveClosedDates,
                            monthStart,
                            cutoff,
                            trainingThrough);

                        if (mlPredictions is not null && mlValidation is not null && mlMethod is not null)
                        {
                            predictedByDate = mlPredictions;
                            validation = mlValidation with { BaselineWeeklyError = baselineScore.WeeklyMeanAbsoluteError };
                            forecastMethod = mlMethod;
                        }
                    }

                    sigma = validation.DailyRootMeanSquareError;
                    confidenceLabel = isFutureMonth ? "Planning estimate" : validation.RelativeWeekError switch
                    {
                        <= 0.15m => "High",
                        <= 0.30m => "Medium",
                        _ => "Low"
                    };
                }
            }
        }

        bool HasRecordedActivity(DateOnly date) =>
            historyByDate.TryGetValue(date, out var day) && HasTradingActivity(day);

        var predictedRemainingSales = predictedByDate.Values.Sum();
        var projectedSales = projectsMonth
            ? decimal.Round(actualSales + predictedRemainingSales, 2, MidpointRounding.AwayFromZero)
            : actualSales;

        var spread = projectsMonth && remainingTradingDays > 0
            ? decimal.Round(Math.Max(sigma * (decimal)Math.Sqrt(remainingTradingDays),
                (validation?.WeeklyMeanAbsoluteError ?? 0m) * remainingTradingDays / 7m)
                * (isFutureMonth ? 1m + 0.12m * MonthsBetween(currentMonthStart, monthStart) : 1m), 2, MidpointRounding.AwayFromZero)
            : 0m;
        if (projectsMonth && remainingTradingDays > 0 && spread == 0m && predictedRemainingSales > 0m)
        {
            spread = decimal.Round(predictedRemainingSales * 0.15m, 2, MidpointRounding.AwayFromZero);
        }

        var projectedSalesLow = projectsMonth
            ? Math.Max(actualSales, decimal.Round(projectedSales - spread, 2, MidpointRounding.AwayFromZero))
            : actualSales;
        var projectedSalesHigh = projectsMonth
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

        var projectedGrossProfit = projectsMonth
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

        var historicalDelivery = allPriorMonths.Where(p => p.Month.MonthStart >= baselineMonth.AddMonths(-3)).ToArray();
        var historicalDeliveryRate = historicalDelivery.Length == 0 ? 0m
            : historicalDelivery.Sum(p => p.Month.DeliveryContribution) / historicalDelivery.Sum(p => p.TradingDays);
        var deliveryWeight = Math.Min(1m, elapsedTradingDays / 14m);
        var avgDailyDelivery = elapsedTradingDays > 0
            ? (historicalDelivery.Length == 0 ? actualDelivery / elapsedTradingDays
                : deliveryWeight * actualDelivery / elapsedTradingDays + (1m - deliveryWeight) * historicalDeliveryRate)
            : historicalDeliveryRate;
        var projectedServicing = projectsMonth
            ? decimal.Round(actualServicing + dailyServicingPace * remainingTradingDays, 2, MidpointRounding.AwayFromZero)
            : actualServicing;
        var projectedDelivery = request.IncludeDelivery
            ? (projectsMonth
                ? decimal.Round(actualDelivery + avgDailyDelivery * remainingTradingDays, 2, MidpointRounding.AwayFromZero)
                : actualDelivery)
            : 0m;

        // Fixed vs Variable Expenses & Payroll
        var hasRentCategory = request.CategoryPaces.Any(IsStepFixedRentExpense);
        var (projectedExpenses, projectedFixedExpenses, projectedVariableExpenses) = projectsMonth
            ? ProjectExpensesDetailed(monthStart, baselineMonth, request.ActualExpensesToDate, request.CategoryPaces,
                elapsedTradingDays, remainingTradingDays, allPriorMonths.ToDictionary(p => p.Month.MonthStart, p => p.TradingDays))
            : (request.ActualExpensesToDate, 0m, request.ActualExpensesToDate);

        var unpaidScheduledSalaries = projectsMonth
            ? request.OutstandingSalaryCash ?? Math.Max(0m, request.ScheduledSalariesTotal - request.ActualPayrollToDate)
            : 0m;
        decimal projectedPayroll;
        if (!projectsMonth)
        {
            projectedPayroll = request.ActualPayrollToDate;
        }
        else if (request.ScheduledSalariesTotal > 0 || unpaidScheduledSalaries > 0)
        {
            projectedPayroll = request.ActualPayrollToDate + unpaidScheduledSalaries;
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
        var projectedNetProfitLow = projectsMonth ? projectedNetProfit - profitSpread : projectedNetProfit;
        var projectedNetProfitHigh = projectsMonth ? projectedNetProfit + profitSpread : projectedNetProfit;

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
                else if (projectsMonth && !effectiveClosedDates.Contains(d))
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
                if (projectsMonth && d == asOfDate)
                {
                    runningProjected = runningActual;
                    projectedCum = actualCum;
                }
            }
            else if (projectsMonth)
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

        var requiredDailyToBeatLast = projectsMonth && remainingTradingDays > 0 && lastMonthFullSales > actualSales
            ? decimal.Round((lastMonthFullSales - actualSales) / remainingTradingDays, 2, MidpointRounding.AwayFromZero)
            : 0m;

        var (healthStatus, healthLabel) = isFutureMonth ? ("Early", "Upcoming Month") : DetermineHealth(
            projectsMonth, elapsedTradingDays, actualSales, projectedNetProfit,
            salesVsLastMtdPct, projectedVsLastPct, projectedVs3MoPct);

        var insights = isFutureMonth ? ["Projected from recorded history, planned closures and scheduled payroll."] : BuildInsights(
            projectsMonth,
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
            forecastMethod,
            hasRentCategory);

        return new MonthlyProjectionSummary
        {
            IsCurrentMonth = isCurrentMonth,
            IsFutureMonth = isFutureMonth,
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
            BacktestCalendarDays = validation?.Days ?? 0,
            BacktestWeeklySalesError = validation?.WeeklyMeanAbsoluteError,
            BacktestBaselineWeeklySalesError = validation?.BaselineWeeklyError,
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

    private enum ForecastCandidateKind
    {
        Baseline,
        MlNetSdca,
        RidgeTimeSeries,
        GradientBoostedTrees,
        DeepResidualNeuralNet
    }

    private sealed record RichTrainingSet(
        List<DateOnly> OrderedDates,
        List<decimal> SalesHistory,
        float[][] Features,
        float[] LogTargets,
        float[] Weights,
        decimal ClampMax,
        DateOnly FirstDate,
        Dictionary<(int Year, int Month), (decimal Sum, int Count)> CausalMonthlyTotals);

    private static (Dictionary<DateOnly, decimal>? Predictions, ForecastValidation? Validation, string? Method) SelectAndRefitBestForecast(
        List<DateOnly> training,
        List<DateOnly> validationOpen,
        List<DateOnly> heldOut,
        List<DateOnly> validationCalendar,
        DateOnly firstSaleDate,
        Dictionary<DateOnly, decimal> baselineTest,
        ForecastValidation baselineScore,
        List<DateOnly> fullTrainingDates,
        List<DateOnly> remainingOpenDates,
        Dictionary<DateOnly, HistoricalDayMetric> historyByDate,
        IReadOnlySet<DateOnly> explicitClosedDates,
        HashSet<DayOfWeek> backtestOffWeekdays,
        HashSet<DateOnly> fullEffectiveClosedDates,
        DateOnly monthStart,
        DateOnly backtestCutoff,
        DateOnly trainingThrough)
    {
        var backtestClosed = new HashSet<DateOnly>(explicitClosedDates);
        foreach (var d in heldOut)
        {
            if (backtestOffWeekdays.Contains(d.DayOfWeek))
            {
                backtestClosed.Add(d);
            }
        }
        foreach (var d in training)
        {
            if (backtestOffWeekdays.Contains(d.DayOfWeek) && !historyByDate.ContainsKey(d))
            {
                backtestClosed.Add(d);
            }
        }

        Dictionary<DateOnly, decimal> PredictCandidate(
            ForecastCandidateKind kind,
            List<DateOnly> trainDates,
            List<DateOnly> predDates,
            HashSet<DateOnly> closedSet,
            DateOnly cutoff,
            RichTrainingSet? preparedRich,
            out bool ok)
        {
            switch (kind)
            {
                case ForecastCandidateKind.MlNetSdca:
                    var mlRes = PredictRemainingWithMl(trainDates, predDates, historyByDate, monthStart, cutoff);
                    ok = mlRes.Succeeded;
                    return mlRes.Predictions;
                case ForecastCandidateKind.RidgeTimeSeries:
                case ForecastCandidateKind.GradientBoostedTrees:
                case ForecastCandidateKind.DeepResidualNeuralNet:
                    var richRes = PredictRemainingWithPreparedRichModel(
                        kind, preparedRich, predDates, closedSet, cutoff);
                    ok = richRes.Succeeded;
                    return richRes.Predictions;
                default:
                    ok = false;
                    return [];
            }
        }

        ForecastCandidateKind[] mlKinds =
        [
            ForecastCandidateKind.GradientBoostedTrees,
            ForecastCandidateKind.DeepResidualNeuralNet,
            ForecastCandidateKind.RidgeTimeSeries,
            ForecastCandidateKind.MlNetSdca
        ];

        // Hoist feature extraction ONCE per fold so Ridge, GBDT, and DeepMLP share the same feature matrix
        var preparedFold1 = PrepareRichTrainingSet(training, historyByDate, backtestClosed, monthStart, backtestCutoff);

        var evaluated = new List<(ForecastCandidateKind Kind, string Label, Dictionary<DateOnly, decimal> Pred, ForecastValidation Score, decimal StabilityError)>();
        foreach (var kind in mlKinds)
        {
            var pred = PredictCandidate(kind, training, validationOpen, backtestClosed, backtestCutoff, preparedFold1, out var ok);
            if (!ok || pred.Count == 0) continue;
            var score = Score(heldOut, pred, historyByDate);
            evaluated.Add((kind, CandidateDisplayName(kind), pred, score, score.WeeklyMeanAbsoluteError));
        }

        if (evaluated.Count == 0)
        {
            return (null, null, null);
        }

        // Optional earlier rolling-origin fold (14 days before backtestCutoff) to stabilize ensemble weights when history >= 63 days
        if (validationCalendar.Count >= 63)
        {
            var earlierHeldOut = validationCalendar.SkipLast(21).TakeLast(14).ToList();
            if (earlierHeldOut.Count == 14)
            {
                var cutoff2 = earlierHeldOut[0].AddDays(-1);
                var off2 = DetectRecurringOffWeekdays(explicitClosedDates, historyByDate, cutoff2, firstSaleDate);
                var train2 = validationCalendar.Where(d => d <= cutoff2
                    && ((!explicitClosedDates.Contains(d) && !off2.Contains(d.DayOfWeek))
                        || (historyByDate.TryGetValue(d, out var m) && HasTradingActivity(m)))).ToList();
                var open2 = earlierHeldOut.Where(d => !explicitClosedDates.Contains(d) && !off2.Contains(d.DayOfWeek)).ToList();
                if (train2.Count >= MinimumTrainingDays && open2.Count > 0)
                {
                    var closed2 = new HashSet<DateOnly>(explicitClosedDates);
                    foreach (var d in earlierHeldOut)
                    {
                        if (off2.Contains(d.DayOfWeek)) closed2.Add(d);
                    }
                    var preparedFold2 = PrepareRichTrainingSet(train2, historyByDate, closed2, monthStart, cutoff2);
                    for (var idx = 0; idx < evaluated.Count; idx++)
                    {
                        var item = evaluated[idx];
                        if (item.Score.WeeklyMeanAbsoluteError > baselineScore.WeeklyMeanAbsoluteError * 1.25m) continue;
                        var p2 = PredictCandidate(item.Kind, train2, open2, closed2, cutoff2, preparedFold2, out var ok2);
                        if (ok2 && p2.Count > 0)
                        {
                            var s2 = Score(earlierHeldOut, p2, historyByDate);
                            evaluated[idx] = item with
                            {
                                StabilityError = 0.65m * item.Score.WeeklyMeanAbsoluteError + 0.35m * s2.WeeklyMeanAbsoluteError
                            };
                        }
                    }
                }
            }
        }

        // Build Ensemble 1: Pure ML + Deep Learning Stacking Ensemble from top diverse models
        var eligibleMl = evaluated
            .Where(e => e.Score.WeeklyMeanAbsoluteError <= baselineScore.WeeklyMeanAbsoluteError * 1.15m)
            .OrderBy(e => e.StabilityError)
            .Take(3)
            .ToList();

        var winnerWeights = new List<(ForecastCandidateKind Kind, decimal Weight)>();
        ForecastValidation? bestValidation = null;
        string? bestName = null;
        var bestIsEnsemble = false;

        void ConsiderSingle(ForecastCandidateKind kind, string name, ForecastValidation score)
        {
            if (score.WeeklyMeanAbsoluteError >= baselineScore.WeeklyMeanAbsoluteError * 0.995m) return;
            if (bestValidation is null
                || score.WeeklyMeanAbsoluteError < bestValidation.WeeklyMeanAbsoluteError
                || (score.WeeklyMeanAbsoluteError == bestValidation.WeeklyMeanAbsoluteError
                    && score.DailyRootMeanSquareError < bestValidation.DailyRootMeanSquareError))
            {
                bestValidation = score;
                bestName = name;
                bestIsEnsemble = false;
                winnerWeights = [(kind, 1m)];
            }
        }

        void ConsiderEnsemble(List<(ForecastCandidateKind Kind, Dictionary<DateOnly, decimal> Pred, decimal Err)> members, string name)
        {
            if (members.Count < 2) return;
            var rawWeights = members.Select(m => 1m / (m.Err * m.Err + 1m)).ToArray();
            var sumW = rawWeights.Sum();
            if (sumW <= 0m) return;
            var normWeights = rawWeights.Select(w => w / sumW).ToArray();

            var blendedPred = new Dictionary<DateOnly, decimal>(validationOpen.Count);
            foreach (var d in validationOpen)
            {
                decimal total = 0m;
                for (var k = 0; k < members.Count; k++)
                {
                    total += normWeights[k] * members[k].Pred.GetValueOrDefault(d, 0m);
                }
                blendedPred[d] = decimal.Round(Math.Max(0m, total), 2, MidpointRounding.AwayFromZero);
            }

            var ensScore = Score(heldOut, blendedPred, historyByDate);
            if (ensScore.WeeklyMeanAbsoluteError >= baselineScore.WeeklyMeanAbsoluteError * 0.995m) return;

            var beatsCurrent = bestValidation is null
                || ensScore.WeeklyMeanAbsoluteError <= bestValidation.WeeklyMeanAbsoluteError * (bestIsEnsemble ? 1.000m : 1.002m);
            if (beatsCurrent)
            {
                bestValidation = ensScore;
                bestName = name;
                bestIsEnsemble = true;
                winnerWeights = members.Select((m, idx) => (m.Kind, normWeights[idx])).ToList();
            }
        }

        foreach (var candidate in evaluated)
        {
            ConsiderSingle(candidate.Kind, candidate.Label, candidate.Score);
        }

        if (eligibleMl.Count >= 2)
        {
            ConsiderEnsemble(
                eligibleMl.Select(e => (e.Kind, e.Pred, e.StabilityError)).ToList(),
                BuildEnsembleDisplayName(eligibleMl.Select(e => e.Kind)));
        }

        // Build Ensemble 2: Hybrid blend of top 2 ML/DL models + seasonal baseline (stabilizes small/noisy datasets)
        var hybridMl = evaluated.OrderBy(e => e.StabilityError).Take(2)
            .Where(e => e.Score.WeeklyMeanAbsoluteError <= baselineScore.WeeklyMeanAbsoluteError * 1.12m)
            .ToList();
        if (hybridMl.Count >= 1)
        {
            var hybridMembers = hybridMl.Select(e => (e.Kind, e.Pred, e.StabilityError)).ToList();
            hybridMembers.Add((ForecastCandidateKind.Baseline, baselineTest, baselineScore.WeeklyMeanAbsoluteError));
            ConsiderEnsemble(hybridMembers, "ML + Deep Learning Hybrid Ensemble");
        }

        if (bestValidation is null || winnerWeights.Count == 0 || bestName is null)
        {
            return (null, null, null);
        }

        // Refit winning model(s) on full active training history through trainingThrough
        var refitted = new Dictionary<DateOnly, decimal>(remainingOpenDates.Count);
        foreach (var d in remainingOpenDates) refitted[d] = 0m;

        Dictionary<DateOnly, decimal>? fullBaseline = null;
        RichTrainingSet? preparedFull = null;
        decimal weightUsed = 0m;
        foreach (var (kind, weight) in winnerWeights)
        {
            if (kind == ForecastCandidateKind.Baseline)
            {
                fullBaseline ??= PredictWithSeasonalOrRunRate(
                    fullTrainingDates, [], remainingOpenDates, historyByDate, 0m, 0m, false).Predictions;
                foreach (var d in remainingOpenDates)
                {
                    refitted[d] += weight * fullBaseline.GetValueOrDefault(d, 0m);
                }
                weightUsed += weight;
                continue;
            }

            if (kind is ForecastCandidateKind.RidgeTimeSeries or ForecastCandidateKind.GradientBoostedTrees or ForecastCandidateKind.DeepResidualNeuralNet)
            {
                preparedFull ??= PrepareRichTrainingSet(fullTrainingDates, historyByDate, fullEffectiveClosedDates, monthStart, trainingThrough);
            }

            var fullPred = PredictCandidate(kind, fullTrainingDates, remainingOpenDates, fullEffectiveClosedDates, trainingThrough, preparedFull, out var refitOk);
            if (!refitOk || fullPred.Count == 0)
            {
                return (null, null, null);
            }
            foreach (var d in remainingOpenDates)
            {
                refitted[d] += weight * fullPred.GetValueOrDefault(d, 0m);
            }
            weightUsed += weight;
        }

        if (weightUsed <= 0m)
        {
            return (null, null, null);
        }

        foreach (var d in remainingOpenDates)
        {
            refitted[d] = decimal.Round(Math.Max(0m, refitted[d] / weightUsed), 2, MidpointRounding.AwayFromZero);
        }

        return (refitted, bestValidation, bestName);
    }

    private static string CandidateDisplayName(ForecastCandidateKind kind) => kind switch
    {
        ForecastCandidateKind.GradientBoostedTrees => "Gradient Boosted Trees (GBDT)",
        ForecastCandidateKind.DeepResidualNeuralNet => "Deep Residual Neural Network",
        ForecastCandidateKind.RidgeTimeSeries => "Ridge Time-Series Regression",
        ForecastCandidateKind.MlNetSdca => "ML.NET Regression",
        _ => "Weighted Seasonal Pace"
    };

    private static string BuildEnsembleDisplayName(IEnumerable<ForecastCandidateKind> kinds)
    {
        var set = kinds.ToHashSet();
        if (set.Contains(ForecastCandidateKind.GradientBoostedTrees) && set.Contains(ForecastCandidateKind.DeepResidualNeuralNet))
        {
            return "ML + Deep Learning Ensemble (GBDT + Neural Net)";
        }
        return "ML + Deep Learning Ensemble";
    }

    private static (Dictionary<DateOnly, decimal> Predictions, bool Succeeded) PredictRemainingWithPreparedRichModel(
        ForecastCandidateKind kind,
        RichTrainingSet? preparedTraining,
        List<DateOnly> remainingOpenDates,
        IReadOnlySet<DateOnly> closedDates,
        DateOnly cutoffDate)
    {
        try
        {
            if (preparedTraining is not { } training || training.OrderedDates.Count < MinimumTrainingDays || remainingOpenDates.Count == 0)
            {
                return ([], false);
            }

            Func<float[], float> predictLog = kind switch
            {
                ForecastCandidateKind.RidgeTimeSeries =>
                    RidgeLinearModel.Fit(training.Features, training.LogTargets, training.Weights).Predict,
                ForecastCandidateKind.GradientBoostedTrees =>
                    GradientBoostedTrees.Fit(training.Features, training.LogTargets, training.Weights, seed: 42).Predict,
                ForecastCandidateKind.DeepResidualNeuralNet =>
                    NeuralNetBag.Fit(training.Features, training.LogTargets, training.Weights, seed: 137, bagSize: 3).Predict,
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };

            var predictions = RolloutRichModel(predictLog, training, remainingOpenDates, closedDates, cutoffDate);
            return (predictions, true);
        }
        catch
        {
            return ([], false);
        }
    }

    private static RichTrainingSet PrepareRichTrainingSet(
        List<DateOnly> trainingDates,
        Dictionary<DateOnly, HistoricalDayMetric> historyByDate,
        IReadOnlySet<DateOnly> closedDates,
        DateOnly targetMonthStart,
        DateOnly cutoffDate)
    {
        var ordered = trainingDates.OrderBy(d => d).ToList();
        var n = ordered.Count;
        var salesHistory = ordered
            .Select(d => historyByDate.TryGetValue(d, out var m) ? Math.Max(0m, m.Sales) : 0m)
            .ToList();

        // Pre-index history <= cutoffDate by (Year, Month) once so YoY lookups are O(1) instead of O(N^2)
        var monthlyTotals = new Dictionary<(int Year, int Month), (decimal Sum, int Count)>();
        foreach (var kv in historyByDate)
        {
            if (kv.Key > cutoffDate || kv.Value.Sales <= 0m) continue;
            var ym = (kv.Key.Year, kv.Key.Month);
            var existing = monthlyTotals.GetValueOrDefault(ym);
            monthlyTotals[ym] = (existing.Sum + kv.Value.Sales, existing.Count + 1);
        }

        var features = new float[n][];
        var targets = new float[n];
        var weights = new float[n];
        var firstDate = n > 0 ? ordered[0] : cutoffDate;

        var dowQueues = new Queue<decimal>[7];
        for (var d = 0; d < 7; d++) dowQueues[d] = new Queue<decimal>();
        var lastSalesWindow14 = new Queue<decimal>();
        double ewma7 = n > 0 ? (double)salesHistory[0] : 0d;
        double ewma21 = ewma7;

        for (var i = 0; i < n; i++)
        {
            var date = ordered[i];
            var sales = salesHistory[i];
            var prevOpen = i > 0 ? salesHistory[i - 1] : sales;

            features[i] = BuildRichFeatureVector(
                date,
                firstDate,
                i,
                prevOpen,
                ewma7,
                ewma21,
                dowQueues[(int)date.DayOfWeek],
                lastSalesWindow14,
                monthlyTotals,
                closedDates,
                cutoffDate);

            targets[i] = MathF.Log(1f + Math.Max(0f, (float)sales));
            weights[i] = ComputeSampleWeight(date, targetMonthStart, cutoffDate);

            // Causal state update AFTER building row i
            if (i == 0)
            {
                ewma7 = (double)sales;
                ewma21 = (double)sales;
            }
            else
            {
                ewma7 = 0.25d * (double)sales + 0.75d * ewma7;
                ewma21 = 0.09d * (double)sales + 0.91d * ewma21;
            }

            var dow = (int)date.DayOfWeek;
            dowQueues[dow].Enqueue(sales);
            if (dowQueues[dow].Count > 4) dowQueues[dow].Dequeue();

            lastSalesWindow14.Enqueue(sales);
            if (lastSalesWindow14.Count > 14) lastSalesWindow14.Dequeue();
        }

        var sortedSales = salesHistory.OrderBy(s => s).ToList();
        var p95 = sortedSales.Count > 0 ? sortedSales[(int)Math.Min(sortedSales.Count - 1, Math.Floor((sortedSales.Count - 1) * 0.95))] : 0m;
        var mean = salesHistory.Count > 0 ? salesHistory.Average() : 0m;
        var clampMax = Math.Max(p95 * 2.2m, mean * 3m);

        return new RichTrainingSet(ordered, salesHistory, features, targets, weights, clampMax, firstDate, monthlyTotals);
    }

    private static Dictionary<DateOnly, decimal> RolloutRichModel(
        Func<float[], float> predictLog,
        RichTrainingSet training,
        List<DateOnly> remainingOpenDates,
        IReadOnlySet<DateOnly> closedDates,
        DateOnly cutoffDate)
    {
        var dowQueues = new Queue<decimal>[7];
        for (var d = 0; d < 7; d++) dowQueues[d] = new Queue<decimal>();
        var lastSalesWindow14 = new Queue<decimal>();
        double ewma7 = 0d;
        double ewma21 = 0d;
        decimal lastOpen = 0m;

        for (var i = 0; i < training.OrderedDates.Count; i++)
        {
            var sales = training.SalesHistory[i];
            if (i == 0)
            {
                ewma7 = (double)sales;
                ewma21 = (double)sales;
            }
            else
            {
                ewma7 = 0.25d * (double)sales + 0.75d * ewma7;
                ewma21 = 0.09d * (double)sales + 0.91d * ewma21;
            }
            lastOpen = sales;

            var dow = (int)training.OrderedDates[i].DayOfWeek;
            dowQueues[dow].Enqueue(sales);
            if (dowQueues[dow].Count > 4) dowQueues[dow].Dequeue();

            lastSalesWindow14.Enqueue(sales);
            if (lastSalesWindow14.Count > 14) lastSalesWindow14.Dequeue();
        }

        var result = new Dictionary<DateOnly, decimal>(remainingOpenDates.Count);
        var trendIdx = training.OrderedDates.Count;
        foreach (var futureDate in remainingOpenDates.OrderBy(d => d))
        {
            var row = BuildRichFeatureVector(
                futureDate,
                training.FirstDate,
                trendIdx++,
                lastOpen,
                ewma7,
                ewma21,
                dowQueues[(int)futureDate.DayOfWeek],
                lastSalesWindow14,
                training.CausalMonthlyTotals,
                closedDates,
                cutoffDate);

            var predLog = predictLog(row);
            var raw = double.IsFinite(predLog)
                ? (decimal)(Math.Exp(Math.Clamp((double)predLog, -2.0, 22.0)) - 1.0)
                : (decimal)ewma21;
            var clamped = decimal.Round(Math.Clamp(raw, 0m, training.ClampMax), 2, MidpointRounding.AwayFromZero);
            result[futureDate] = clamped;

            lastOpen = clamped;
            ewma7 = 0.25d * (double)clamped + 0.75d * ewma7;
            ewma21 = 0.09d * (double)clamped + 0.91d * ewma21;

            var dow = (int)futureDate.DayOfWeek;
            dowQueues[dow].Enqueue(clamped);
            if (dowQueues[dow].Count > 4) dowQueues[dow].Dequeue();

            lastSalesWindow14.Enqueue(clamped);
            if (lastSalesWindow14.Count > 14) lastSalesWindow14.Dequeue();
        }

        return result;
    }

    private static float[] BuildRichFeatureVector(
        DateOnly date,
        DateOnly firstDate,
        int index,
        decimal prevOpenSales,
        double ewma7,
        double ewma21,
        Queue<decimal> sameDowRecent,
        Queue<decimal> window14,
        Dictionary<(int Year, int Month), (decimal Sum, int Count)> causalMonthlyTotals,
        IReadOnlySet<DateOnly> closedDates,
        DateOnly cutoffDate)
    {
        var daysInMonth = Math.Max(1, DateTime.DaysInMonth(date.Year, date.Month));
        var dow = (int)date.DayOfWeek;

        var dowAngle = 2.0 * Math.PI * dow / 7.0;
        var domAngle = 2.0 * Math.PI * (date.Day - 1) / daysInMonth;
        var doyAngle = 2.0 * Math.PI * (date.DayOfYear - 1) / 365.25;

        var wasPrevClosed = closedDates.Contains(date.AddDays(-1)) ? 1f : 0f;
        var isNextClosed = closedDates.Contains(date.AddDays(1)) ? 1f : 0f;

        decimal sameDowLast = (decimal)ewma7;
        decimal sameDowAvg4 = (decimal)ewma21;
        if (sameDowRecent.Count > 0)
        {
            decimal sum = 0m;
            decimal last = 0m;
            foreach (var v in sameDowRecent)
            {
                sum += v;
                last = v;
            }
            sameDowLast = last;
            sameDowAvg4 = sum / sameDowRecent.Count;
        }

        var volatility14 = 0f;
        if (window14.Count >= 3)
        {
            var mean14 = window14.Average();
            if (mean14 > 1m)
            {
                var std14 = StdDev(window14.ToArray());
                volatility14 = (float)Math.Clamp(std14 / mean14, 0m, 2m);
            }
        }

        // Strict causal YoY ratio: O(1) lookup from pre-indexed monthly totals strictly <= cutoffDate
        var yoyRatio = 0f;
        var lyStart = new DateOnly(date.Year - 1, date.Month, 1);
        var lyEnd = lyStart.AddMonths(1);
        if (lyEnd.AddDays(-1) <= cutoffDate)
        {
            var lyStats = causalMonthlyTotals.GetValueOrDefault((lyStart.Year, lyStart.Month));
            if (lyStats.Count >= 10)
            {
                var prevMonth = lyStart.AddMonths(-1);
                var nextMonth = lyEnd;
                var prevStats = causalMonthlyTotals.GetValueOrDefault((prevMonth.Year, prevMonth.Month));
                var nextStats = causalMonthlyTotals.GetValueOrDefault((nextMonth.Year, nextMonth.Month));
                var adjSum = prevStats.Sum + nextStats.Sum;
                var adjCount = prevStats.Count + nextStats.Count;
                if (adjCount >= 10)
                {
                    var lyAvg = lyStats.Sum / lyStats.Count;
                    var adjAvg = adjSum / adjCount;
                    if (adjAvg > 0m)
                    {
                        yoyRatio = (float)(Math.Clamp(lyAvg / adjAvg, 0.5m, 1.6m) - 1m);
                    }
                }
            }
        }

        var momentum = (float)(Math.Clamp((ewma7 + 1d) / (ewma21 + 1d), 0.4d, 2.5d) - 1d);
        var daysElapsed = Math.Max(0, date.DayNumber - firstDate.DayNumber);
        var dampedTrend = MathF.Tanh(Math.Max(index, daysElapsed) / 90f);

        return
        [
            dow == 0 ? 1f : 0f,
            dow == 1 ? 1f : 0f,
            dow == 2 ? 1f : 0f,
            dow == 3 ? 1f : 0f,
            dow == 4 ? 1f : 0f,
            dow == 5 ? 1f : 0f,
            dow == 6 ? 1f : 0f,
            (float)Math.Sin(dowAngle),
            (float)Math.Cos(dowAngle),
            (float)Math.Sin(domAngle),
            (float)Math.Cos(domAngle),
            (float)Math.Sin(doyAngle),
            (float)Math.Cos(doyAngle),
            (float)date.Day / daysInMonth,
            date.Day <= 7 ? 1f : 0f,
            date.Day is >= 13 and <= 17 ? 1f : 0f,
            date.Day > daysInMonth - 5 ? 1f : 0f,
            wasPrevClosed,
            isNextClosed,
            MathF.Log(1f + Math.Max(0f, (float)prevOpenSales)),
            MathF.Log(1f + Math.Max(0f, (float)sameDowLast)),
            MathF.Log(1f + Math.Max(0f, (float)ewma7)),
            MathF.Log(1f + Math.Max(0f, (float)ewma21)),
            MathF.Log(1f + Math.Max(0f, (float)sameDowAvg4)),
            momentum,
            volatility14,
            yoyRatio,
            dampedTrend
        ];
    }

    private static (Dictionary<DateOnly, decimal> Predictions, bool Succeeded) PredictRemainingWithMl(
        List<DateOnly> trainingDates,
        List<DateOnly> remainingOpenDates,
        Dictionary<DateOnly, HistoricalDayMetric> historyByDate,
        DateOnly targetMonthStart,
        DateOnly asOfDate)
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
                    date, r7, r28, i, sampleWeight, salesHistory[i]));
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
                    nameof(DailySalesRegressionInput.TrendIndex))
                .Append(mlContext.Transforms.NormalizeMinMax("Features"))
                .Append(mlContext.Regression.Trainers.Sdca(
                    labelColumnName: nameof(DailySalesRegressionInput.Label),
                    featureColumnName: "Features",
                    exampleWeightColumnName: nameof(DailySalesRegressionInput.SampleWeight),
                    maximumNumberOfIterations: 120));

            var model = pipeline.Fit(dataView);
            using var predEngine = mlContext.Model.CreatePredictionEngine<DailySalesRegressionInput, DailySalesRegressionPrediction>(model);

            var sortedSales = salesHistory.OrderBy(s => s).ToList();
            var p95 = sortedSales.Count > 0 ? sortedSales[(int)Math.Min(sortedSales.Count - 1, Math.Floor((sortedSales.Count - 1) * 0.95))] : 0m;
            var mean = salesHistory.Count > 0 ? salesHistory.Average() : 0m;
            var clampMax = Math.Max(p95 * 2.2m, mean * 3m);

            var rollingSeries = new List<decimal>(salesHistory);
            var result = new Dictionary<DateOnly, decimal>(remainingOpenDates.Count);
            var trendIdx = ordered.Count;

            foreach (var futureDate in remainingOpenDates)
            {
                var idx = rollingSeries.Count;
                var r7 = TrailingAvg(rollingSeries, idx, 7);
                var r28 = TrailingAvg(rollingSeries, idx, 28);
                var row = BuildFeatureRow(
                    futureDate, r7, r28, trendIdx++, 1f, 0m);
                var rawPred = (decimal)predEngine.Predict(row).PredictedSales;
                var clamped = decimal.Round(Math.Clamp(rawPred, 0m, clampMax), 2, MidpointRounding.AwayFromZero);
                result[futureDate] = clamped;
                rollingSeries.Add(clamped);
            }

            return (result, true);
        }
        catch
        {
            return ([], false);
        }
    }

    private sealed record ForecastValidation(int Days, decimal WeeklyMeanAbsoluteError,
        decimal DailyRootMeanSquareError, decimal? RelativeWeekError, decimal? BaselineWeeklyError = null);

    private static ForecastValidation Score(List<DateOnly> dates, Dictionary<DateOnly, decimal> predictions,
        Dictionary<DateOnly, HistoricalDayMetric> history)
    {
        var actual = dates.Select(date => history.GetValueOrDefault(date)?.Sales ?? 0m).ToArray();
        var differences = dates.Select((date, index) => predictions.GetValueOrDefault(date) - actual[index]).ToArray();
        var weeklyErrors = differences.Chunk(7).Select(week => Math.Abs(week.Sum())).ToArray();
        var volume = actual.Chunk(7).Sum(week => Math.Abs(week.Sum()));
        var rmse = (decimal)Math.Sqrt((double)differences.Average(error => error * error));
        return new(dates.Count, weeklyErrors.Average(), rmse, volume > 0m ? weeklyErrors.Sum() / volume : null);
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
            var recent = activeTrainingDates.TakeLast(56).ToArray();
            var overallAvg = recent.TakeLast(21).Average(d => historyByDate.GetValueOrDefault(d)?.Sales ?? 0m);
            var recentAvg = recent.Average(d => historyByDate.GetValueOrDefault(d)?.Sales ?? 0m);
            var byDow = recent.GroupBy(d => d.DayOfWeek).ToDictionary(g => g.Key, g =>
            {
                var ratio = recentAvg > 0m ? g.Average(d => historyByDate.GetValueOrDefault(d)?.Sales ?? 0m) / recentAvg : 1m;
                return (ratio * g.Count() + 2m) / (g.Count() + 2m);
            });
            var pred = remainingOpenDates.GroupBy(d => new DateOnly(d.Year, d.Month, 1))
                .SelectMany(group =>
                {
                    var lastYear = group.Key.AddYears(-1);
                    var seasonal = activeTrainingDates.Where(d => d.Year == lastYear.Year && d.Month == lastYear.Month).ToArray();
                    var seasonReference = activeTrainingDates.Where(d => d >= lastYear.AddMonths(-1)
                        && d < lastYear.AddMonths(2) && d.Month != lastYear.Month).ToArray();
                    var seasonalRate = seasonal.Length >= 10 ? seasonal.Average(d => historyByDate.GetValueOrDefault(d)?.Sales ?? 0m) : 0m;
                    var referenceRate = seasonReference.Length >= 10
                        ? seasonReference.Average(d => historyByDate.GetValueOrDefault(d)?.Sales ?? 0m) : 0m;
                    var seasonalFactor = seasonalRate > 0m && referenceRate > 0m
                        ? 0.65m + 0.35m * Math.Clamp(seasonalRate / referenceRate, 0.5m, 1.5m) : 1m;
                    return group.Select(d => (Date: d, Sales: decimal.Round(
                        Math.Max(0m, byDow.GetValueOrDefault(d.DayOfWeek, 1m) * overallAvg * seasonalFactor), 2,
                        MidpointRounding.AwayFromZero)));
                }).ToDictionary(row => row.Date, row => row.Sales);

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
        DateOnly baselineMonth,
        decimal actualExpensesToDate,
        IReadOnlyList<ExpenseCategoryPaceInput> categoryPaces,
        int elapsedTradingDays,
        int remainingTradingDays,
        IReadOnlyDictionary<DateOnly, int> tradingDaysByMonth)
    {
        if (categoryPaces.Count == 0)
        {
            var avgDaily = elapsedTradingDays > 0 ? actualExpensesToDate / elapsedTradingDays : 0m;
            var total = decimal.Round(actualExpensesToDate + avgDaily * remainingTradingDays, 2, MidpointRounding.AwayFromZero);
            return (total, 0m, total);
        }

        decimal fixedProjected = 0m;
        decimal variableProjected = 0m;
        var recent3Cutoff = baselineMonth.AddMonths(-3);
        var recentTradingDays = tradingDaysByMonth.Where(entry => entry.Key >= recent3Cutoff).Sum(entry => entry.Value);

        foreach (var cat in categoryPaces)
        {
            var isRentFixed = IsStepFixedRentExpense(cat);
            var expectedMonthly = isRentFixed
                ? EstimateStepFixedMonthlyAmount(cat.MonthlyHistory, targetMonthStart, cat.Trailing3MonthMonthlyAverage)
                : ComputeWeightedMonthlySpend(cat.MonthlyHistory, targetMonthStart, cat.Trailing3MonthMonthlyAverage);
            var isFixedMonthly = isRentFixed || IsRecurringFixedExpense(cat, baselineMonth, recent3Cutoff);

            if (isFixedMonthly)
            {
                fixedProjected += Math.Max(cat.MtdAmount, expectedMonthly);
            }
            else
            {
                var dailyPace = elapsedTradingDays > 0 ? cat.MtdAmount / elapsedTradingDays : 0m;
                var recordedSpend = cat.MonthlyHistory?.Where(entry => entry.MonthStart >= recent3Cutoff
                    && entry.MonthStart < baselineMonth).Sum(entry => entry.Amount) ?? 0m;
                var priorPace = recentTradingDays > 0 && cat.MonthlyHistory is not null
                    ? recordedSpend / recentTradingDays : expectedMonthly / 26m;
                var mtdWeight = elapsedTradingDays > 0
                    ? (priorPace > 0m ? Math.Min(0.85m, elapsedTradingDays / 14m) : 1m) : 0m;
                variableProjected += cat.MtdAmount + Math.Max(0m, dailyPace * mtdWeight + priorPace * (1m - mtdWeight)) * remainingTradingDays;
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

    internal static bool IsStepFixedRentExpense(ExpenseCategoryPaceInput cat) =>
        cat.CategoryKind == ExpenseCategory.Rent
        || (!string.IsNullOrWhiteSpace(cat.CategoryName) && cat.CategoryName.AsSpan().ContainsAny(StepFixedRentKeywords));

    /// <summary>
    /// Models step-fixed expenses such as rent: carries forward the latest persistent monthly rate
    /// unchanged until a rate change occurs, ignoring older pre-change rates and catch-up double payments
    /// after a skipped month.
    /// </summary>
    internal static decimal EstimateStepFixedMonthlyAmount(
        IReadOnlyList<MonthlyCategorySpend>? history,
        DateOnly targetMonthStart,
        decimal fallbackAverage)
    {
        if (history is null || history.Count == 0)
        {
            return Math.Max(0m, fallbackAverage);
        }

        var ordered = history
            .Where(h => h.MonthStart < targetMonthStart && h.Amount > 0m)
            .OrderBy(h => h.MonthStart)
            .ToList();

        if (ordered.Count == 0)
        {
            return Math.Max(0m, fallbackAverage);
        }

        var anchorIdx = ordered.Count - 1;
        if (ordered.Count >= 2)
        {
            var latest = ordered[anchorIdx];
            var prev = ordered[anchorIdx - 1];
            if (MonthsBetween(prev.MonthStart, latest.MonthStart) == 2
                && prev.Amount > 0m
                && latest.Amount >= prev.Amount * 1.85m
                && latest.Amount <= prev.Amount * 2.15m)
            {
                anchorIdx--;
            }
        }

        var anchor = ordered[anchorIdx].Amount;
        var sum = anchor;
        var count = 1;
        for (var i = anchorIdx - 1; i >= 0; i--)
        {
            var amt = ordered[i].Amount;
            if (Math.Abs(amt - anchor) > anchor * 0.08m)
            {
                break;
            }
            sum += amt;
            count++;
        }

        return decimal.Round(sum / count, 2, MidpointRounding.AwayFromZero);
    }

    private static bool IsRecurringFixedExpense(ExpenseCategoryPaceInput cat, DateOnly targetMonthStart, DateOnly recent3Cutoff)
    {
        if (cat.CategoryKind is ExpenseCategory.Rent or ExpenseCategory.Utilities)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(cat.CategoryName) && cat.CategoryName.AsSpan().ContainsAny(RecurringBillKeywords))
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
        string forecastMethod,
        bool hasRentCategory)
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
                var fixedLabel = hasRentCategory ? "rent & fixed bills" : "recurring/fixed bills";
                list.Add($"Projected total operating expenses: {projectedExpenses:N0} ({fixedLabel}: {projectedFixedExpenses:N0}; variable: {projectedVariableExpenses:N0}).");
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
        DateOnly trainingThrough,
        DateOnly? earliestActivityDate)
    {
        var effective = new HashSet<DateOnly>(explicitClosedDates);
        var recurringOffWeekdays = DetectRecurringOffWeekdays(explicitClosedDates, historyByDate, trainingThrough, earliestActivityDate);
        if (recurringOffWeekdays.Count == 0)
        {
            return effective;
        }

        var lookbackFloor = new DateOnly(asOfDate.Year, asOfDate.Month, 1).AddMonths(-14);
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
