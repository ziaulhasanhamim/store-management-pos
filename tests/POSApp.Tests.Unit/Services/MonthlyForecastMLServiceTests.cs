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
    public async Task BuildForecast_WithSufficientHistoryAndYoy_UsesSeasonalMlAndProjectsProfitAndServicing()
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
        await forecast.ForecastMethod.Should().BeEqualTo("ML.NET Seasonal Regression");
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
}
