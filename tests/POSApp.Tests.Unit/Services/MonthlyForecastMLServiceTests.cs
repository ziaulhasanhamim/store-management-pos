using POSApp.Client.DTOs;
using POSApp.Persistence.Entities;
using POSApp.Services.ML;

namespace POSApp.Tests.Unit.Services;

public class MonthlyForecastMLServiceTests
{
    [Test]
    public async Task BuildForecast_WithSufficientHistory_UsesMlNetRegressionAndValidBands()
    {
        var today = new DateOnly(2026, 12, 10);
        var monthStart = new DateOnly(2026, 12, 1);
        var history = new List<HistoricalDayMetric>();
        for (var i = 45; i >= 0; i--)
        {
            var date = today.AddDays(-i);
            var baseSales = date.DayOfWeek == DayOfWeek.Friday ? 18000m : 12000m + (45 - i) * 60m;
            history.Add(new HistoricalDayMetric(date, baseSales, baseSales * 0.7m, DeliveryIncome: 300m));
        }

        var mtdExpenses = 15000m;
        var mtdPayroll = 10000m;
        var forecast = MonthlyForecastMLService.BuildForecast(new MonthlyForecastRequest
        {
            MonthStart = monthStart,
            Today = today,
            HistoryDays = history,
            ClosedDates = new HashSet<DateOnly>(),
            CategoryPaces =
            [
                new("Rent", ExpenseCategory.Rent, 10000m, 1, 10000m),
                new("Utilities", ExpenseCategory.Utilities, 5000m, 2, 12000m)
            ],
            PriorMonths =
            [
                new(new DateOnly(2026, 11, 1), 360000m, 65000m, 40000m, 35000m),
                new(new DateOnly(2026, 10, 1), 340000m, 58000m, 38000m, 35000m)
            ],
            ScheduledSalariesTotal = 35000m,
            ActualExpensesToDate = mtdExpenses,
            ActualPayrollToDate = mtdPayroll,
            IncludeDelivery = true
        });

        await forecast.IsCurrentMonth.Should().BeTrue();
        await forecast.IsFutureMonth.Should().BeFalse();
        await forecast.ForecastMethod.Should().BeEqualTo("ML.NET Regression");
        await forecast.ActualMtdSales.Should().BeGreaterThan(0m);
        await forecast.ProjectedSales.Should().BeGreaterThanOrEqualTo(forecast.ActualMtdSales);
        await forecast.ProjectedSalesLow.Should().BeLessThanOrEqualTo(forecast.ProjectedSales);
        await forecast.ProjectedSalesHigh.Should().BeGreaterThanOrEqualTo(forecast.ProjectedSales);
        await forecast.UnpaidScheduledSalaries.Should().BeEqualTo(25000m);
        await forecast.ProjectedPayroll.Should().BeGreaterThanOrEqualTo(35000m);
        await forecast.CumulativeSeries.Count.Should().BeEqualTo(31);
        await forecast.Insights.Count.Should().BeGreaterThan(0);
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
