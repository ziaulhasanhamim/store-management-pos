using POSApp.Client.DTOs;
using POSApp.Persistence.Entities;
using POSApp.Services.ML;

namespace POSApp.Tests.Unit.Services;

public class MonthlyForecastMLServiceTests
{
    [Test]
    public async Task MonthImportanceWeight_PrioritizesRecentMonthsAndSameMonthLastYear()
    {
        var octWeight = MonthlyForecastMLService.MonthImportanceWeight(1);
        var sepWeight = MonthlyForecastMLService.MonthImportanceWeight(2);
        var julWeight = MonthlyForecastMLService.MonthImportanceWeight(4);
        var sameMonthLastYear = MonthlyForecastMLService.MonthImportanceWeight(12);
        var distant7Months = MonthlyForecastMLService.MonthImportanceWeight(7);

        await octWeight.Should().BeGreaterThan(sepWeight);
        await sepWeight.Should().BeGreaterThan(julWeight);
        await sameMonthLastYear.Should().BeGreaterThan(distant7Months);
    }

    [Test]
    public async Task BuildForecast_WithSufficientHistoryAndYoy_ReportsHoldoutAndProjectsProfitAndServicing()
    {
        var today = new DateOnly(2026, 12, 10);
        var monthStart = new DateOnly(2026, 12, 1);
        var history = new List<HistoricalDayMetric>();
        for (var i = 45; i >= 0; i--)
        {
            var date = today.AddDays(-i);
            var baseSales = date.DayOfWeek == DayOfWeek.Friday ? 18000m : 12000m + (45 - i) * 60m;
            history.Add(new HistoricalDayMetric(date, baseSales, baseSales * 0.7m, ServicingProfit: 500m, DeliveryIncome: 300m));
        }

        var lastYearStart = new DateOnly(2025, 12, 1);
        for (var d = 0; d < 10; d++)
        {
            history.Add(new HistoricalDayMetric(lastYearStart.AddDays(d), 25000m, 17500m, ServicingProfit: 400m));
        }

        var forecast = MonthlyForecastMLService.BuildForecast(new MonthlyForecastRequest
        {
            MonthStart = monthStart,
            Today = today,
            HistoryDays = history,
            ClosedDates = new HashSet<DateOnly>(),
            CategoryPaces =
            [
                new("Rent", ExpenseCategory.Rent, 10000m, 1, 10000m,
                [
                    new(new DateOnly(2026, 10, 1), 10000m),
                    new(new DateOnly(2026, 11, 1), 10000m)
                ]),
                new("Electricity Bill", ExpenseCategory.Utilities, 0m, 0, 4500m,
                [
                    new(new DateOnly(2026, 10, 1), 4400m),
                    new(new DateOnly(2026, 11, 1), 4600m)
                ]),
                new("Packaging Supplies", ExpenseCategory.Other, 2000m, 3, 6000m)
            ],
            PriorMonths =
            [
                new(new DateOnly(2026, 11, 1), 360000m, 65000m, 40000m, 35000m, Cogs: 252000m, ServicingProfit: 12000m, TradingDays: 30),
                new(new DateOnly(2026, 10, 1), 340000m, 58000m, 38000m, 35000m, Cogs: 238000m, ServicingProfit: 11000m, TradingDays: 31),
                new(new DateOnly(2025, 12, 1), 410000m, 80000m, 42000m, 32000m, Cogs: 287000m, ServicingProfit: 15000m, TradingDays: 31)
            ],
            ScheduledSalariesTotal = 35000m,
            ActualExpensesToDate = 12000m,
            ActualPayrollToDate = 10000m,
            IncludeDelivery = true
        });

        await forecast.IsCurrentMonth.Should().BeTrue();
        await forecast.IsFutureMonth.Should().BeFalse();
        await forecast.BacktestCalendarDays.Should().BeEqualTo(21);
        await forecast.BacktestWeeklySalesError.HasValue.Should().BeTrue();
        await (forecast.BacktestWeeklySalesError <= forecast.BacktestBaselineWeeklySalesError).Should().BeTrue();
        await forecast.UsedYearOverYearSeasonality.Should().BeTrue();
        await forecast.SameMonthLastYearSales.Should().BeEqualTo(410000m);
        await forecast.ActualMtdSales.Should().BeGreaterThan(0m);
        await forecast.ProjectedSales.Should().BeGreaterThanOrEqualTo(forecast.ActualMtdSales);
        await forecast.ProjectedGrossProfit.Should().BeGreaterThan(0m);
        await forecast.ProjectedGrossMarginPercent.Should().BeGreaterThan(0m);
        await forecast.ProjectedServicingProfit.Should().BeGreaterThan(0m);
        await forecast.ProjectedFixedExpenses.Should().BeGreaterThanOrEqualTo(14500m);
        await forecast.ProjectedExpenses.Should().BeGreaterThanOrEqualTo(forecast.ProjectedFixedExpenses);
        await forecast.ProjectedSalesLow.Should().BeLessThanOrEqualTo(forecast.ProjectedSales);
        await forecast.ProjectedSalesHigh.Should().BeGreaterThanOrEqualTo(forecast.ProjectedSales);
        await forecast.UnpaidScheduledSalaries.Should().BeEqualTo(25000m);
        await forecast.ProjectedPayroll.Should().BeGreaterThanOrEqualTo(35000m);
        await forecast.CumulativeSeries.Count.Should().BeEqualTo(31);
        await forecast.Insights.Count.Should().BeGreaterThan(0);
    }

    [Test]
    public async Task BuildForecast_FixedExpensesAlreadyPaidEarly_DoNotScaleByRemainingDays()
    {
        var today = new DateOnly(2026, 12, 5);
        var monthStart = new DateOnly(2026, 12, 1);

        var forecast = MonthlyForecastMLService.BuildForecast(new MonthlyForecastRequest
        {
            MonthStart = monthStart,
            Today = today,
            HistoryDays = Enumerable.Range(1, 5)
                .Select(d => new HistoricalDayMetric(new DateOnly(2026, 12, d), 10000m, 7000m))
                .ToList(),
            ClosedDates = new HashSet<DateOnly>(),
            CategoryPaces =
            [
                new("Shop Rent", ExpenseCategory.Rent, 20000m, 1, 20000m,
                [
                    new(new DateOnly(2026, 10, 1), 20000m),
                    new(new DateOnly(2026, 11, 1), 20000m)
                ]),
                new("Electricity Bill", ExpenseCategory.Utilities, 0m, 0, 5000m,
                [
                    new(new DateOnly(2026, 10, 1), 5000m),
                    new(new DateOnly(2026, 11, 1), 5000m)
                ])
            ],
            PriorMonths = [],
            ActualExpensesToDate = 20000m,
            ActualPayrollToDate = 0m
        });

        await forecast.ProjectedFixedExpenses.Should().BeEqualTo(25000m);
        await forecast.ProjectedExpenses.Should().BeEqualTo(25000m);
    }

    [Test]
    public async Task BuildForecast_WithShortHistory_FallsBackGracefullyWithoutErrors()
    {
        var today = new DateOnly(2026, 12, 10);
        var monthStart = new DateOnly(2026, 12, 1);

        var runRateForecast = MonthlyForecastMLService.BuildForecast(new MonthlyForecastRequest
        {
            MonthStart = monthStart,
            Today = today,
            HistoryDays =
            [
                new(new DateOnly(2026, 12, 8), 5000m, 3500m),
                new(new DateOnly(2026, 12, 9), 7000m, 4900m)
            ],
            ClosedDates = new HashSet<DateOnly>(),
            CategoryPaces = [],
            PriorMonths = [],
            ActualExpensesToDate = 1000m,
            ActualPayrollToDate = 0m
        });

        await runRateForecast.ForecastMethod.Should().BeEqualTo("Run-Rate Estimate");
        await runRateForecast.ProjectedSales.Should().BeGreaterThan(runRateForecast.ActualMtdSales);

        var weekdayHistory = Enumerable.Range(0, 9)
            .Select(i => new HistoricalDayMetric(today.AddDays(-i), 4000m, 2600m))
            .ToList();

        var weekdayForecast = MonthlyForecastMLService.BuildForecast(new MonthlyForecastRequest
        {
            MonthStart = monthStart,
            Today = today,
            HistoryDays = weekdayHistory,
            ClosedDates = new HashSet<DateOnly>(),
            CategoryPaces = [],
            PriorMonths = [],
            ActualExpensesToDate = 2000m,
            ActualPayrollToDate = 0m
        });

        await weekdayForecast.ForecastMethod.Should().BeEqualTo("Weekday Pace");
        await weekdayForecast.ConfidenceLabel.Should().BeEqualTo("Medium");
    }

    [Test]
    public async Task BuildForecast_PastAndFutureMonths_HandleBoundariesCorrectly()
    {
        var today = new DateOnly(2026, 12, 10);
        var pastMonth = new DateOnly(2026, 11, 1);
        var pastForecast = MonthlyForecastMLService.BuildForecast(new MonthlyForecastRequest
        {
            MonthStart = pastMonth,
            Today = today,
            HistoryDays =
            [
                new(new DateOnly(2026, 11, 5), 10000m, 7000m, DeliveryIncome: 200m),
                new(new DateOnly(2026, 11, 15), 15000m, 10000m)
            ],
            ClosedDates = new HashSet<DateOnly>(),
            CategoryPaces = [],
            PriorMonths = [],
            ActualExpensesToDate = 3000m,
            ActualPayrollToDate = 1500m,
            IncludeDelivery = true
        });

        await pastForecast.IsCurrentMonth.Should().BeFalse();
        await pastForecast.RemainingCalendarDays.Should().BeEqualTo(0);
        await pastForecast.ProjectedSales.Should().BeEqualTo(25000m);
        await pastForecast.ProjectedNetProfit.Should().BeEqualTo(pastForecast.ActualMtdNetProfit);

        var futureForecast = MonthlyForecastMLService.BuildForecast(new MonthlyForecastRequest
        {
            MonthStart = new DateOnly(2027, 1, 1),
            Today = today,
            HistoryDays = [],
            ClosedDates = new HashSet<DateOnly>(),
            CategoryPaces = [],
            PriorMonths = []
        });

        await futureForecast.IsFutureMonth.Should().BeTrue();
        await futureForecast.ProjectedSales.Should().BeEqualTo(0m);
    }

    [Test]
    public async Task BuildForecast_PopulatesLastMonthAndThreeMonthBenchmarks()
    {
        var today = new DateOnly(2026, 12, 11);
        var monthStart = new DateOnly(2026, 12, 1);

        var forecast = MonthlyForecastMLService.BuildForecast(new MonthlyForecastRequest
        {
            MonthStart = monthStart,
            Today = today,
            HistoryDays =
            [
                new(new DateOnly(2026, 12, 1), 10000m, 7000m, ServicingProfit: 500m, DeliveryIncome: 200m)
            ],
            ClosedDates = new HashSet<DateOnly>(),
            CategoryPaces = [],
            PriorMonths =
            [
                new(new DateOnly(2026, 11, 1), Sales: 300000m, NetProfit: 35000m, Expenses: 30000m, Payroll: 40000m, Cogs: 210000m, ServicingProfit: 12000m, DeliveryContribution: 3000m, TradingDays: 26),
                new(new DateOnly(2026, 10, 1), Sales: 240000m, NetProfit: 17000m, Expenses: 24000m, Payroll: 38000m, Cogs: 168000m, ServicingProfit: 9000m, DeliveryContribution: 2000m, TradingDays: 27),
                new(new DateOnly(2026, 9, 1), Sales: 180000m, NetProfit: -5000m, Expenses: 21000m, Payroll: 36000m, Cogs: 132000m, ServicingProfit: 3000m, DeliveryContribution: 1000m, TradingDays: 26)
            ],
            ScheduledSalariesTotal = 40000m,
            ActualExpensesToDate = 5000m,
            ActualPayrollToDate = 10000m,
            IncludeDelivery = true
        });

        await forecast.LastMonthFullSales.Should().BeEqualTo(300000m);
        await forecast.LastMonthFullGrossProfit.Should().BeEqualTo(90000m);
        await forecast.LastMonthFullServicingProfit.Should().BeEqualTo(12000m);
        await forecast.LastMonthFullDeliveryContribution.Should().BeEqualTo(3000m);
        await forecast.LastMonthFullExpenses.Should().BeEqualTo(30000m);
        await forecast.LastMonthFullPayroll.Should().BeEqualTo(40000m);
        await forecast.LastMonthFullNetProfit.Should().BeEqualTo(35000m);

        await forecast.Trailing3MonthAvgSales.Should().BeEqualTo(240000m);
        await forecast.Trailing3MonthAvgGrossProfit.Should().BeEqualTo(70000m);
        await forecast.Trailing3MonthAvgServicingProfit.Should().BeEqualTo(8000m);
        await forecast.Trailing3MonthAvgDeliveryContribution.Should().BeEqualTo(2000m);
        await forecast.Trailing3MonthAvgExpenses.Should().BeEqualTo(25000m);
        await forecast.Trailing3MonthAvgPayroll.Should().BeEqualTo(38000m);
        await forecast.Trailing3MonthAvgNetProfit.Should().BeEqualTo(15666.67m);
    }

    [Test]
    public async Task BuildForecast_WithRecurringClosedFridays_ExcludesFutureFridaysFromSalesAndProfit()
    {
        var today = new DateOnly(2026, 12, 11); // Friday (closed)
        var monthStart = new DateOnly(2026, 12, 1);

        var closedDates = new HashSet<DateOnly>
        {
            new(2026, 12, 4),  // Friday
            new(2026, 12, 11)  // Friday (today)
        };

        var history = new List<HistoricalDayMetric>();
        for (var i = 35; i >= 0; i--)
        {
            var d = today.AddDays(-i);
            if (d.DayOfWeek == DayOfWeek.Friday) continue;
            history.Add(new HistoricalDayMetric(d, 10000m, 7000m, ServicingProfit: 500m, DeliveryIncome: 200m));
        }

        var forecast = MonthlyForecastMLService.BuildForecast(new MonthlyForecastRequest
        {
            MonthStart = monthStart,
            Today = today,
            HistoryDays = history,
            ClosedDates = closedDates,
            CategoryPaces =
            [
                new("Rent", ExpenseCategory.Rent, 20000m, 1, 20000m),
                new("Packaging", ExpenseCategory.Other, 4500m, 9, 10000m)
            ],
            PriorMonths = [],
            ScheduledSalariesTotal = 30000m,
            ActualExpensesToDate = 24500m,
            ActualPayrollToDate = 0m,
            IncludeDelivery = true
        });

        await forecast.ElapsedTradingDays.Should().BeEqualTo(9);
        await forecast.ElapsedOffDays.Should().BeEqualTo(2);

        await forecast.RemainingOffDays.Should().BeEqualTo(2);
        await forecast.RemainingTradingDays.Should().BeEqualTo(18);

        await forecast.ProjectedFixedExpenses.Should().BeEqualTo(20000m);

        var dec17 = forecast.CumulativeSeries.Single(p => p.Date == new DateOnly(2026, 12, 17)).ProjectedCumulativeSales;
        var dec18 = forecast.CumulativeSeries.Single(p => p.Date == new DateOnly(2026, 12, 18)).ProjectedCumulativeSales;
        var dec24 = forecast.CumulativeSeries.Single(p => p.Date == new DateOnly(2026, 12, 24)).ProjectedCumulativeSales;
        var dec25 = forecast.CumulativeSeries.Single(p => p.Date == new DateOnly(2026, 12, 25)).ProjectedCumulativeSales;
        await dec18.Should().BeEqualTo(dec17);
        await dec25.Should().BeEqualTo(dec24);
    }

    [Test]
    public async Task BuildForecast_FutureLeapMonthUsesClosuresSalaryAndCostWithoutFutureActuals()
    {
        var today = new DateOnly(2028, 1, 25);
        var month = new DateOnly(2028, 2, 1);
        var history = Enumerable.Range(1, 85).Select(i => today.AddDays(-i))
            .Where(d => d.DayOfWeek != DayOfWeek.Friday)
            .Select(d => new HistoricalDayMetric(d, 1000m, 600m, DeliveryIncome: 40m))
            .Append(new HistoricalDayMetric(month.AddDays(1), 900000m, 0m))
            .ToArray();
        var result = MonthlyForecastMLService.BuildForecast(new MonthlyForecastRequest
        {
            MonthStart = month,
            Today = today,
            HistoryDays = history,
            ClosedDates = new HashSet<DateOnly> { new(2028, 2, 10) },
            PriorMonths = [new(new DateOnly(2027, 12, 1), 26000m, 8000m, 3100m, 2100m, 15600m, 0m, 1040m, 26)],
            CategoryPaces = [new("Rent", ExpenseCategory.Rent, 0m, 0, 1200m)],
            ScheduledSalariesTotal = 2500m,
            OutstandingSalaryCash = 2500m
        });

        await result.TotalCalendarDays.Should().BeEqualTo(29);
        await result.RemainingTradingDays.Should().BeEqualTo(24);
        await result.ActualMtdSales.Should().BeEqualTo(0m);
        await result.ProjectedSales.Should().BeEqualTo(24000m);
        await result.ProjectedGrossProfit.Should().BeEqualTo(9600m);
        await result.ProjectedFixedExpenses.Should().BeEqualTo(1200m);
        await result.ProjectedPayroll.Should().BeEqualTo(2500m);
        await result.ProjectedNetProfit.Should().BeEqualTo(6860m);
        await result.CumulativeSeries.Single(day => day.Date == new DateOnly(2028, 2, 10)).ProjectedCumulativeSales
            .Should().BeEqualTo(result.CumulativeSeries.Single(day => day.Date == new DateOnly(2028, 2, 9)).ProjectedCumulativeSales);
        await result.BacktestCalendarDays.Should().BeEqualTo(21);
        await result.BacktestWeeklySalesError.Should().BeEqualTo(0m);
    }

    [Test]
    public async Task BuildForecast_ActualPayrollAndUnpaidSalaryAreAddedSeparately()
    {
        var today = new DateOnly(2026, 6, 12);
        var result = MonthlyForecastMLService.BuildForecast(new MonthlyForecastRequest
        {
            MonthStart = today,
            Today = today,
            HistoryDays = [],
            ClosedDates = new HashSet<DateOnly>(),
            CategoryPaces = [],
            PriorMonths = [],
            ScheduledSalariesTotal = 20000m,
            ActualPayrollToDate = 10000m,
            OutstandingSalaryCash = 17000m
        });
        await result.UnpaidScheduledSalaries.Should().BeEqualTo(17000m);
        await result.ProjectedPayroll.Should().BeEqualTo(27000m);
        await result.ProjectedNetProfit.Should().BeEqualTo(-27000m);
    }

    [Test]
    public async Task BuildForecast_NonLinearPaydayAndWeekendSurge_MlOrEnsembleBeatsBaseline()
    {
        var today = new DateOnly(2026, 12, 10);
        var monthStart = new DateOnly(2026, 12, 1);
        var history = new List<HistoricalDayMetric>();

        // 90 days with strong non-linear payday + Friday interaction and upward trend
        for (var i = 90; i >= 0; i--)
        {
            var date = today.AddDays(-i);
            var isFriday = date.DayOfWeek == DayOfWeek.Friday;
            var isPayday = date.Day <= 7;
            var isMonthEnd = date.Day > DateTime.DaysInMonth(date.Year, date.Month) - 5;
            var trend = (90 - i) * 75m;
            var sales = 10000m + trend;
            if (isPayday) sales += 4500m;
            if (isFriday) sales += isPayday ? 6000m : 2500m;
            if (isMonthEnd) sales += 2000m;

            history.Add(new HistoricalDayMetric(date, sales, sales * 0.68m, ServicingProfit: 450m));
        }

        var forecast = MonthlyForecastMLService.BuildForecast(new MonthlyForecastRequest
        {
            MonthStart = monthStart,
            Today = today,
            HistoryDays = history,
            ClosedDates = new HashSet<DateOnly>(),
            CategoryPaces = [],
            PriorMonths = [],
            ActualExpensesToDate = 10000m,
            ActualPayrollToDate = 5000m
        });

        await forecast.BacktestCalendarDays.Should().BeEqualTo(21);
        await forecast.BacktestWeeklySalesError.HasValue.Should().BeTrue();
        await forecast.BacktestBaselineWeeklySalesError.HasValue.Should().BeTrue();
        await (forecast.BacktestWeeklySalesError!.Value < forecast.BacktestBaselineWeeklySalesError!.Value).Should().BeTrue();
        await (forecast.ForecastMethod.Contains("ML") || forecast.ForecastMethod.Contains("Boosted") || forecast.ForecastMethod.Contains("Neural") || forecast.ForecastMethod.Contains("Ridge")).Should().BeTrue();
    }

    [Test]
    public async Task BuildForecast_WithSingleMassiveOutlierSpike_RemainsRobust()
    {
        var today = new DateOnly(2026, 12, 12);
        var monthStart = new DateOnly(2026, 12, 1);
        var history = new List<HistoricalDayMetric>();

        for (var i = 70; i >= 0; i--)
        {
            var date = today.AddDays(-i);
            // Steady ~10,000/day store with one 8x bulk institutional order 10 days ago
            var sales = i == 10 ? 80000m : 10000m;
            history.Add(new HistoricalDayMetric(date, sales, sales * 0.7m));
        }

        var forecast = MonthlyForecastMLService.BuildForecast(new MonthlyForecastRequest
        {
            MonthStart = monthStart,
            Today = today,
            HistoryDays = history,
            ClosedDates = new HashSet<DateOnly>(),
            CategoryPaces = [],
            PriorMonths = [],
            ActualExpensesToDate = 5000m,
            ActualPayrollToDate = 0m
        });

        await forecast.BacktestCalendarDays.Should().BeEqualTo(21);
        await (forecast.BacktestWeeklySalesError <= forecast.BacktestBaselineWeeklySalesError).Should().BeTrue();
        // Projected sales should stay grounded near normal ~310k + one spike (~380k), not exploded to >500k
        await forecast.ProjectedSales.Should().BeGreaterThan(280000m);
        await forecast.ProjectedSales.Should().BeLessThan(460000m);
    }

    [Test]
    public async Task ForecastModels_DirectSmallSampleAndConstantSanity()
    {
        const int n = 35;
        var x = new float[n][];
        var yNonLinear = new float[n];
        var yConst = new float[n];
        var weights = new float[n];

        for (var i = 0; i < n; i++)
        {
            var f0 = (i % 7) / 6f;
            var f1 = i < 10 ? 1f : 0f;
            x[i] = [f0, f1, MathF.Sin(i), MathF.Cos(i), f0 * f1, i / 35f];
            yNonLinear[i] = 9.0f + 0.35f * f0 + 0.5f * f0 * f1 + 0.01f * i;
            yConst[i] = 6.908755f;
            weights[i] = 1f;
        }

        var gbdtConst = GradientBoostedTrees.Fit(x, yConst, weights, seed: 42);
        var mlpConst = NeuralNetBag.Fit(x, yConst, weights, seed: 137);
        var ridgeConst = RidgeLinearModel.Fit(x, yConst, weights);

        await Math.Abs(gbdtConst.Predict(x[0]) - yConst[0]).Should().BeLessThan(1e-3f);
        await Math.Abs(mlpConst.Predict(x[0]) - yConst[0]).Should().BeLessThan(1e-3f);
        await Math.Abs(ridgeConst.Predict(x[0]) - yConst[0]).Should().BeLessThan(1e-3f);

        var gbdt = GradientBoostedTrees.Fit(x, yNonLinear, weights, seed: 42);
        var mlp = NeuralNetBag.Fit(x, yNonLinear, weights, seed: 137);
        var ridge = RidgeLinearModel.Fit(x, yNonLinear, weights);

        var gbdtMae = Enumerable.Range(0, n).Average(i => Math.Abs(gbdt.Predict(x[i]) - yNonLinear[i]));
        var mlpMae = Enumerable.Range(0, n).Average(i => Math.Abs(mlp.Predict(x[i]) - yNonLinear[i]));
        var ridgeMae = Enumerable.Range(0, n).Average(i => Math.Abs(ridge.Predict(x[i]) - yNonLinear[i]));

        await gbdtMae.Should().BeLessThan(0.25f);
        await mlpMae.Should().BeLessThan(0.25f);
        await ridgeMae.Should().BeLessThan(0.25f);
    }

    [Test]
    public async Task BuildForecast_RentUsesLatestPersistentRateAfterChange_AndIgnoresCatchupDoublePayments()
    {
        var today = new DateOnly(2026, 12, 5);
        var monthStart = new DateOnly(2026, 12, 1);

        // Rent was 20,000 for 6 months, then changed to 25,000 in Nov 2026 (unpaid so far in Dec).
        var rentIncreased = MonthlyForecastMLService.BuildForecast(new MonthlyForecastRequest
        {
            MonthStart = monthStart,
            Today = today,
            HistoryDays = Enumerable.Range(1, 5)
                .Select(d => new HistoricalDayMetric(new DateOnly(2026, 12, d), 8000m, 5600m))
                .ToList(),
            ClosedDates = new HashSet<DateOnly>(),
            CategoryPaces =
            [
                new("Shop Rent", ExpenseCategory.Rent, 0m, 0, 21666.67m,
                [
                    new(new DateOnly(2026, 5, 1), 20000m),
                    new(new DateOnly(2026, 6, 1), 20000m),
                    new(new DateOnly(2026, 7, 1), 20000m),
                    new(new DateOnly(2026, 8, 1), 20000m),
                    new(new DateOnly(2026, 9, 1), 20000m),
                    new(new DateOnly(2026, 10, 1), 20000m),
                    new(new DateOnly(2026, 11, 1), 25000m)
                ])
            ],
            PriorMonths = [],
            ActualExpensesToDate = 0m
        });

        await rentIncreased.ProjectedFixedExpenses.Should().BeEqualTo(25000m);

        // Rent decreased from 25,000 to 18,000 in Nov -> immediately projects 18,000 in Dec.
        var rentDecreased = MonthlyForecastMLService.BuildForecast(new MonthlyForecastRequest
        {
            MonthStart = monthStart,
            Today = today,
            HistoryDays = [],
            ClosedDates = new HashSet<DateOnly>(),
            CategoryPaces =
            [
                new("Shop Rent", ExpenseCategory.Rent, 0m, 0, 22666.67m,
                [
                    new(new DateOnly(2026, 6, 1), 25000m),
                    new(new DateOnly(2026, 7, 1), 25000m),
                    new(new DateOnly(2026, 8, 1), 25000m),
                    new(new DateOnly(2026, 9, 1), 25000m),
                    new(new DateOnly(2026, 10, 1), 25000m),
                    new(new DateOnly(2026, 11, 1), 18000m)
                ])
            ],
            PriorMonths = []
        });

        await rentDecreased.ProjectedFixedExpenses.Should().BeEqualTo(18000m);

        // Missed Oct (0) and paid double catch-up 40,000 in Nov after steady 20,000 months -> keeps projecting 20,000.
        var catchUpRent = MonthlyForecastMLService.EstimateStepFixedMonthlyAmount(
        [
            new(new DateOnly(2026, 8, 1), 20000m),
            new(new DateOnly(2026, 9, 1), 20000m),
            new(new DateOnly(2026, 11, 1), 40000m)
        ], monthStart, 20000m);

        await catchUpRent.Should().BeEqualTo(20000m);
    }
}
