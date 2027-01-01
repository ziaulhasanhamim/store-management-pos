using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

/// <summary>
/// Shared Profit &amp; Loss formulas matching Web <c>ProfitLoss.razor</c> and <c>FinanceProfit.cs</c>.
/// Delivery fines collected on returned deliveries are added back to profit (positive contribution).
/// </summary>
public static class ProfitLossCalculator
{
    public static decimal GrossProfit(ProfitReport report) =>
        report.Revenue - report.Cogs + report.DeliveryIncome + report.DeliveryFines;

    public static decimal NetProfit(ProfitReport report) =>
        report.Revenue - report.Cogs + report.DeliveryIncome + report.DeliveryFines + report.StockVariance - report.Expenses - report.Salaries;

    public static decimal NetProfit(ProfitPeriod period) =>
        period.Revenue - period.Cogs + period.DeliveryIncome + period.DeliveryFines + period.StockVariance - period.Expenses - period.Salaries;

    public static decimal NetMarginPercent(ProfitReport report) =>
        report.Revenue > 0m ? (NetProfit(report) / report.Revenue) * 100m : 0m;
}
