using POSApp.Shared.DTOs;
using POSApp.Shared.Services;

namespace POSApp.Tests.Unit.Calculations;

public class ProfitLossCalculatorTests
{
    [Test]
    public async Task NetProfit_AddsDeliveryFinesMatchingWebFormula()
    {
        var report = new ProfitReport(
            Range: new ReportRange(
                new DateOnly(2026, 1, 1),
                new DateOnly(2026, 1, 31),
                new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 2, 1, 0, 0, 0, TimeSpan.Zero)),
            GrossSales: 1100m,
            Returns: 50m,
            Discount: 50m,
            Revenue: 1000m,
            Cogs: 600m,
            Expenses: 150m,
            Salaries: 100m,
            AdvancesPaid: 0m,
            Periods: [])
        {
            DeliveryIncome = 80m,
            DeliveryFines = 25m,
            StockVariance = -10m
        };

        // 1000 - 600 + 80 + 25 - 10 - 150 - 100 = 245
        await ProfitLossCalculator.NetProfit(report).Should().BeEqualTo(245m);
        // GrossProfit matches ProfitLoss.razor: Revenue - Cogs + DeliveryIncome + DeliveryFines = 505
        await ProfitLossCalculator.GrossProfit(report).Should().BeEqualTo(505m);
        await ProfitLossCalculator.NetMarginPercent(report).Should().BeEqualTo(24.5m);
    }

    [Test]
    public async Task PeriodNetProfit_AddsDeliveryFinesMatchingWebFormula()
    {
        var period = new ProfitPeriod(
            Label: "2026-W01",
            Revenue: 500m,
            Cogs: 300m,
            Expenses: 60m,
            Salaries: 50m)
        {
            DeliveryIncome = 40m,
            DeliveryFines = 15m,
            StockVariance = 5m
        };

        // 500 - 300 + 40 + 15 + 5 - 60 - 50 = 150
        await ProfitLossCalculator.NetProfit(period).Should().BeEqualTo(150m);
    }
}
