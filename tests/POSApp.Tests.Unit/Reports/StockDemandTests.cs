using POSApp.Services.ML;

namespace POSApp.Tests.Unit.Reports;

public class StockDemandTests
{
    private static readonly DateOnly Today = new(2026, 12, 1);

    [Test]
    public async Task StockoutAndClosedDays_DoNotDiluteObservedDemand()
    {
        var first = Today.AddDays(-30);
        var depletion = Today.AddDays(-11);
        var location = new StockHistoryLocation(1, 0, first,
            new Dictionary<DateOnly, decimal> { [first] = 38, [depletion] = -38 },
            Enumerable.Range(0, 20).Where(i => i != 1).ToDictionary(first.AddDays, _ => 2m));
        var report = StockDemand.Analyze(Today, [location], new HashSet<(DateOnly, int?)> { (first.AddDays(1), 1) });
        await Assert.That(report.ObservedDays).IsEqualTo(29);
        await Assert.That(report.StockoutDays).IsEqualTo(11);
        await Assert.That(report.CurrentStockoutDays).IsEqualTo(11);
        await Assert.That(report.Sold30).IsEqualTo(38m);
        await Assert.That(report.DailyDemand).IsEqualTo(2m);
    }

    [Test]
    public async Task AggregateAvailability_PositiveStockAtAnotherSiteSurvivesNegativeBalance()
    {
        var first = Today.AddDays(-20);
        var report = StockDemand.Analyze(Today,
            [new(1, -20, first, new Dictionary<DateOnly, decimal>(), new Dictionary<DateOnly, decimal>()),
             new(2, 4, first, new Dictionary<DateOnly, decimal>(), new Dictionary<DateOnly, decimal>())],
            new HashSet<(DateOnly, int?)>());
        await Assert.That(report.ObservedDays).IsEqualTo(20);
        await Assert.That(report.StockoutDays).IsEqualTo(0);
        await Assert.That(report.DailyDemand).IsEqualTo(0m);
    }

    [Test]
    public async Task ForwardBacktest_FavorsRecentDemandAfterSustainedShift()
    {
        var first = Today.AddDays(-90);
        var location = new StockHistoryLocation(1, 100, first,
            new Dictionary<DateOnly, decimal>(), Enumerable.Range(0, 90)
                .ToDictionary(first.AddDays, i => i < 48 ? 1m : 5m));
        var report = StockDemand.Analyze(Today, [location], new HashSet<(DateOnly, int?)>());
        await Assert.That(report.DailyDemand).IsEqualTo(5m);
        await Assert.That(report.BacktestError.HasValue).IsTrue();
    }

    [Test]
    public async Task FutureReceipt_DoesNotEraseHistoricalStockouts()
    {
        var first = Today.AddDays(-10);
        var location = new StockHistoryLocation(1, 12, first,
            new Dictionary<DateOnly, decimal> { [Today.AddDays(1)] = 12 },
            new Dictionary<DateOnly, decimal>());
        var report = StockDemand.Analyze(Today, [location], new HashSet<(DateOnly, int?)>());
        await Assert.That(report.StockoutDays).IsEqualTo(10);
        await Assert.That(report.DailyDemand).IsEqualTo(0m);
    }
}
