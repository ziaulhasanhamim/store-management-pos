using POSApp.Client.DTOs;

namespace POSApp.Services;

internal static class FinanceProfit
{
    public static decimal Net(ClosingTotals totals) =>
        totals.Revenue - totals.Cogs + totals.DeliveryIncome + totals.DeliveryFines - totals.Expenses - totals.Salaries
        + totals.StockVariance + CashVariance(totals);

    public static decimal CashVariance(ClosingTotals totals) => totals.Difference
        ?? (totals.CountedCash is { } counted ? counted - totals.ClosingCash : totals.CashVariance);
}
