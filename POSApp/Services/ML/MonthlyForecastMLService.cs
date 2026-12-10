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
    decimal Payroll);

public sealed record ExpenseCategoryPaceInput(
    string CategoryName,
    ExpenseCategory CategoryKind,
    decimal MtdAmount,
    int MtdEntryCount,
    decimal Trailing3MonthMonthlyAverage);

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
    public float TrendIndex { get; set; }
    public float Label { get; set; }
}

public sealed class DailySalesRegressionPrediction
{
    [ColumnName("Score")]
    public float PredictedSales { get; set; }
}

/// <summary>
/// On-demand ML.NET regression and pace analyzer for monthly business performance and end-of-month projections.
/// </summary>
public static class MonthlyForecastMLService
{
    private const int MinimumTrainingDays = 14;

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
                ElapsedCalendarDays = 0,
                TotalCalendarDays = totalCalendarDays,
                RemainingCalendarDays = totalCalendarDays,
                ElapsedTradingDays = 0,
                RemainingTradingDays = Enumerable.Range(0, totalCalendarDays)
                    .Count(i => !request.ClosedDates.Contains(monthStart.AddDays(i))),
                HealthStatus = "Early",
                HealthLabel = "Upcoming Month",
                ForecastMethod = "Not Started",
                ConfidenceLabel = "Pending",
                Insights = ["This month has not started yet. Projections begin automatically once trading starts."]
            };
        }

        var asOfDate = isCurrentMonth ? request.Today : monthEnd;
        var elapsedCalendarDays = isCurrentMonth ? asOfDate.Day : totalCalendarDays;
        var remainingCalendarDays = totalCalendarDays - elapsedCalendarDays;

        var historyByDate = request.HistoryDays
            .GroupBy(d => d.Date)
            .ToDictionary(g => g.Key, g => new HistoricalDayMetric(
                g.Key,
                g.Sum(x => x.Sales),
                g.Sum(x => x.Cogs),
                g.Sum(x => x.ServicingProfit),
                request.IncludeDelivery ? g.Sum(x => x.DeliveryIncome) : 0m,
                request.IncludeDelivery ? g.Sum(x => x.DeliveryFines) : 0m,
                g.Sum(x => x.Expenses),
                g.Sum(x => x.Payroll)));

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
            .Where(d => !request.ClosedDates.Contains(d))
            .ToList();
        var elapsedTradingDays = openElapsedDates.Count;

        var remainingOpenDates = isCurrentMonth
            ? Enumerable.Range(elapsedCalendarDays, remainingCalendarDays)
                .Select(i => monthStart.AddDays(i))
                .Where(d => !request.ClosedDates.Contains(d))
                .ToList()
            : [];
        var remainingTradingDays = remainingOpenDates.Count;

        var lastMonthStart = monthStart.AddMonths(-1);
        var lastMonthTotalDays = DateTime.DaysInMonth(lastMonthStart.Year, lastMonthStart.Month);
        var mtdMatchDays = Math.Min(elapsedCalendarDays, lastMonthTotalDays);
        var lastMonthMtdSales = Enumerable.Range(0, mtdMatchDays)
            .Select(i => lastMonthStart.AddDays(i))
            .Sum(d => historyByDate.TryGetValue(d, out var m) ? m.Sales : 0m);

        var priorLastMonth = request.PriorMonths.FirstOrDefault(p => p.MonthStart == lastMonthStart);
        var lastMonthFullSales = priorLastMonth?.Sales
            ?? Enumerable.Range(0, lastMonthTotalDays)
                .Select(i => lastMonthStart.AddDays(i))
                .Sum(d => historyByDate.TryGetValue(d, out var m) ? m.Sales : 0m);
        var lastMonthFullNetProfit = priorLastMonth?.NetProfit ?? 0m;

        var lastMonthMtdGrossAndService = Enumerable.Range(0, mtdMatchDays)
            .Select(i => lastMonthStart.AddDays(i))
            .Sum(d => historyByDate.TryGetValue(d, out var m)
                ? (m.Sales - m.Cogs + m.ServicingProfit + m.DeliveryIncome + m.DeliveryFines)
                : 0m);
        var lastMonthMtdExpensesAndPayroll = Enumerable.Range(0, mtdMatchDays)
            .Select(i => lastMonthStart.AddDays(i))
            .Sum(d => historyByDate.TryGetValue(d, out var m) ? (m.Expenses + m.Payroll) : 0m);
        var lastMonthMtdNetProfit = lastMonthMtdGrossAndService - lastMonthMtdExpensesAndPayroll;

        var trailingPriorMonths = request.PriorMonths
            .Where(p => p.MonthStart < monthStart)
            .OrderByDescending(p => p.MonthStart)
            .Take(3)
            .ToList();
        var trailing3MonthAvgSales = trailingPriorMonths.Count > 0 ? Math.Round(trailingPriorMonths.Average(p => p.Sales), 2, MidpointRounding.AwayFromZero) : 0m;
        var trailing3MonthAvgNetProfit = trailingPriorMonths.Count > 0 ? Math.Round(trailingPriorMonths.Average(p => p.NetProfit), 2, MidpointRounding.AwayFromZero) : 0m;
        var trailing3MonthAvgPayroll = trailingPriorMonths.Count > 0 ? Math.Round(trailingPriorMonths.Average(p => p.Payroll), 2, MidpointRounding.AwayFromZero) : 0m;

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

        var trainingStart = monthStart.AddDays(-180);
        var trainingDates = new List<DateOnly>();
        for (var d = trainingStart; d <= asOfDate; d = d.AddDays(1))
        {
            if (!request.ClosedDates.Contains(d))
            {
                trainingDates.Add(d);
            }
        }
        var nonZeroTrainingDays = trainingDates.Count(d => historyByDate.TryGetValue(d, out var m) && m.Sales > 0);
        var firstSaleDate = historyByDate.Values.Where(h => h.Sales > 0 && h.Date <= asOfDate).Select(h => (DateOnly?)h.Date).Min();
        var activeTrainingDates = firstSaleDate.HasValue
            ? trainingDates.Where(d => d >= firstSaleDate.Value).ToList()
            : [];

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
                    activeTrainingDates, remainingOpenDates, historyByDate, request.ClosedDates);
                if (usedMl)
                {
                    forecastMethod = "ML.NET Regression";
                    confidenceLabel = activeTrainingDates.Count >= 45 ? "High" : "Medium";
                }
                else
                {
                    (predictedByDate, sigma, forecastMethod, confidenceLabel) = PredictWithWeekdayOrRunRate(
                        activeTrainingDates, openElapsedDates, remainingOpenDates, historyByDate, actualSales);
                }
            }
            else
            {
                (predictedByDate, sigma, forecastMethod, confidenceLabel) = PredictWithWeekdayOrRunRate(
                    activeTrainingDates, openElapsedDates, remainingOpenDates, historyByDate, actualSales);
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

        var trailing60From = asOfDate.AddDays(-60);
        var trailing60Sales = historyByDate.Values.Where(h => h.Date >= trailing60From && h.Date <= asOfDate).Sum(h => h.Sales);
        var trailing60Cogs = historyByDate.Values.Where(h => h.Date >= trailing60From && h.Date <= asOfDate).Sum(h => h.Cogs);
        var trailingMargin = trailing60Sales > 0 ? (trailing60Sales - trailing60Cogs) / trailing60Sales : 0m;
        var mtdMargin = actualSales > 0 ? (actualSales - actualCogs) / actualSales : trailingMargin;

        decimal blendedMargin;
        if (actualSales <= 0)
        {
            blendedMargin = trailingMargin;
        }
        else if (trailing60Sales > 0 && elapsedTradingDays < 7)
        {
            var weightMtd = elapsedTradingDays / 7m;
            blendedMargin = mtdMargin * weightMtd + trailingMargin * (1m - weightMtd);
        }
        else
        {
            blendedMargin = mtdMargin;
        }
        blendedMargin = Math.Clamp(blendedMargin, -0.5m, 0.95m);

        var projectedGrossProfit = isCurrentMonth
            ? decimal.Round(actualGrossProfit + predictedRemainingSales * blendedMargin, 2, MidpointRounding.AwayFromZero)
            : actualGrossProfit;

        var avgDailyServicing = elapsedTradingDays > 0 ? actualServicing / elapsedTradingDays : 0m;
        var avgDailyDelivery = elapsedTradingDays > 0 ? actualDelivery / elapsedTradingDays : 0m;
        var projectedServicing = isCurrentMonth
            ? decimal.Round(actualServicing + avgDailyServicing * remainingTradingDays, 2, MidpointRounding.AwayFromZero)
            : actualServicing;
        var projectedDelivery = request.IncludeDelivery
            ? (isCurrentMonth
                ? decimal.Round(actualDelivery + avgDailyDelivery * remainingTradingDays, 2, MidpointRounding.AwayFromZero)
                : actualDelivery)
            : 0m;

        var projectedExpenses = isCurrentMonth
            ? ProjectExpenses(request.ActualExpensesToDate, request.CategoryPaces, elapsedTradingDays, remainingTradingDays)
            : request.ActualExpensesToDate;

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
                else if (isCurrentMonth && !request.ClosedDates.Contains(d))
                {
                    var predSalesDay = predictedByDate.GetValueOrDefault(d, 0m);
                    cumContrib += predSalesDay * blendedMargin + avgDailyServicing + (request.IncludeDelivery ? avgDailyDelivery : 0m);
                }

                if (cumContrib >= fixedCostsEstimate)
                {
                    estimatedBreakEvenDate = d;
                    break;
                }
            }
        }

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
            projectedNetProfit,
            actualSales,
            lastMonthMtdSales,
            lastMonthFullSales,
            salesVsLastMtdPct,
            projectedVsLastPct,
            projectedVs3MoPct,
            breakEvenReached,
            breakEvenCoveragePercent,
            estimatedBreakEvenDate,
            unpaidScheduledSalaries,
            requiredDailyToBeatLast,
            remainingTradingDays,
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
            ProjectedServicingProfit = projectedServicing,
            ProjectedDeliveryContribution = projectedDelivery,
            ProjectedExpenses = projectedExpenses,
            ProjectedPayroll = projectedPayroll,
            UnpaidScheduledSalaries = decimal.Round(unpaidScheduledSalaries, 2, MidpointRounding.AwayFromZero),
            ProjectedNetProfit = projectedNetProfit,
            ProjectedNetProfitLow = projectedNetProfitLow,
            ProjectedNetProfitHigh = projectedNetProfitHigh,
            LastMonthMtdSales = decimal.Round(lastMonthMtdSales, 2, MidpointRounding.AwayFromZero),
            LastMonthMtdNetProfit = decimal.Round(lastMonthMtdNetProfit, 2, MidpointRounding.AwayFromZero),
            LastMonthFullSales = decimal.Round(lastMonthFullSales, 2, MidpointRounding.AwayFromZero),
            LastMonthFullNetProfit = decimal.Round(lastMonthFullNetProfit, 2, MidpointRounding.AwayFromZero),
            Trailing3MonthAvgSales = trailing3MonthAvgSales,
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

    private static (Dictionary<DateOnly, decimal> Predictions, decimal Sigma, bool Success) PredictRemainingWithMl(
        List<DateOnly> trainingDates,
        List<DateOnly> remainingOpenDates,
        Dictionary<DateOnly, HistoricalDayMetric> historyByDate,
        IReadOnlySet<DateOnly> closedDates)
    {
        try
        {
            var mlContext = new MLContext(seed: 42);
            var ordered = trainingDates.OrderBy(d => d).ToList();
            var salesHistory = ordered.Select(d => historyByDate.TryGetValue(d, out var m) ? m.Sales : 0m).ToList();

            var inputs = new List<DailySalesRegressionInput>(ordered.Count);
            for (var i = 0; i < ordered.Count; i++)
            {
                var d = ordered[i];
                var r7 = TrailingAvg(salesHistory, i, 7);
                var r28 = TrailingAvg(salesHistory, i, 28);
                inputs.Add(BuildFeatureRow(d, r7, r28, i, salesHistory[i]));
            }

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
                    maximumNumberOfIterations: 100));

            var model = pipeline.Fit(dataView);
            var predEngine = mlContext.Model.CreatePredictionEngine<DailySalesRegressionInput, DailySalesRegressionPrediction>(model);

            var sqResiduals = new List<double>(inputs.Count);
            foreach (var row in inputs)
            {
                var pred = Math.Max(0f, predEngine.Predict(row).PredictedSales);
                var diff = (double)row.Label - pred;
                sqResiduals.Add(diff * diff);
            }
            var sigma = sqResiduals.Count > 1
                ? (decimal)Math.Sqrt(sqResiduals.Average())
                : 0m;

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
                var row = BuildFeatureRow(futureDate, r7, r28, trendIdx++, 0m);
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

    private static (Dictionary<DateOnly, decimal> Predictions, decimal Sigma, string Method, string Confidence) PredictWithWeekdayOrRunRate(
        List<DateOnly> activeTrainingDates,
        List<DateOnly> openElapsedDates,
        List<DateOnly> remainingOpenDates,
        Dictionary<DateOnly, HistoricalDayMetric> historyByDate,
        decimal actualSales)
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

            return (pred, sigma, "Weekday Pace", "Medium");
        }

        var runRate = openElapsedDates.Count > 0 ? actualSales / openElapsedDates.Count : 0m;
        var flat = remainingOpenDates.ToDictionary(
            d => d,
            _ => decimal.Round(Math.Max(0m, runRate), 2, MidpointRounding.AwayFromZero));
        return (flat, decimal.Round(runRate * 0.25m, 2, MidpointRounding.AwayFromZero), "Run-Rate Estimate", "Early Estimate");
    }

    private static decimal ProjectExpenses(
        decimal actualExpensesToDate,
        IReadOnlyList<ExpenseCategoryPaceInput> categoryPaces,
        int elapsedTradingDays,
        int remainingTradingDays)
    {
        if (remainingTradingDays <= 0)
        {
            return actualExpensesToDate;
        }
        if (categoryPaces.Count == 0)
        {
            var avgDaily = elapsedTradingDays > 0 ? actualExpensesToDate / elapsedTradingDays : 0m;
            return decimal.Round(actualExpensesToDate + avgDaily * remainingTradingDays, 2, MidpointRounding.AwayFromZero);
        }

        decimal totalProjected = 0m;
        foreach (var cat in categoryPaces)
        {
            var isFixedMonthly = cat.CategoryKind is ExpenseCategory.Rent or ExpenseCategory.Utilities
                || (cat.MtdEntryCount <= 2 && cat.Trailing3MonthMonthlyAverage > 0 && cat.MtdAmount >= cat.Trailing3MonthMonthlyAverage * 0.75m);

            if (isFixedMonthly)
            {
                totalProjected += Math.Max(cat.MtdAmount, cat.Trailing3MonthMonthlyAverage);
            }
            else
            {
                var dailyPace = elapsedTradingDays > 0 ? cat.MtdAmount / elapsedTradingDays : 0m;
                var mtdRunRate = cat.MtdAmount + dailyPace * remainingTradingDays;
                if (cat.Trailing3MonthMonthlyAverage > 0 && elapsedTradingDays < 10)
                {
                    var mtdWeight = elapsedTradingDays / 10m;
                    var blended = mtdRunRate * mtdWeight + Math.Max(cat.MtdAmount, cat.Trailing3MonthMonthlyAverage) * (1m - mtdWeight);
                    totalProjected += Math.Max(cat.MtdAmount, blended);
                }
                else
                {
                    totalProjected += Math.Max(cat.MtdAmount, mtdRunRate);
                }
            }
        }

        return decimal.Round(Math.Max(actualExpensesToDate, totalProjected), 2, MidpointRounding.AwayFromZero);
    }

    private static DailySalesRegressionInput BuildFeatureRow(
        DateOnly date,
        decimal rolling7,
        decimal rolling28,
        int trendIndex,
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
        decimal projectedNetProfit,
        decimal actualSales,
        decimal lastMonthMtdSales,
        decimal lastMonthFullSales,
        decimal? salesVsLastMtdPct,
        decimal? projectedVsLastPct,
        decimal? projectedVs3MoPct,
        bool breakEvenReached,
        decimal breakEvenCoveragePercent,
        DateOnly? estimatedBreakEvenDate,
        decimal unpaidScheduledSalaries,
        decimal requiredDailyToBeatLast,
        int remainingTradingDays,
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
                list.Add($"{forecastMethod} projects month-end sales of {projectedSales:N0} ({Math.Abs(projectedVsLastPct.Value):N1}% {dir} vs last month's {lastMonthFullSales:N0}).");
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
        }
        else
        {
            if (projectedVsLastPct.HasValue)
            {
                var dir = projectedVsLastPct.Value >= 0 ? "grew" : "declined";
                list.Add($"Total sales {dir} {Math.Abs(projectedVsLastPct.Value):N1}% compared to the prior month ({actualSales:N0} vs {lastMonthFullSales:N0}).");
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
}
