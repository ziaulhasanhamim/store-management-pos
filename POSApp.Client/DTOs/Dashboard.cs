using POSApp.Client.Enums;

namespace POSApp.Client.DTOs;

public sealed record DashboardData(
    int Items,
    decimal Stock,
    int OutOfStock,
    decimal? StockValue,
    decimal? SupplierDue,
    IReadOnlyList<ReceiptRow> Receipts)
{
    public decimal TodaySales { get; init; }
    public int TodayOrdersCount { get; init; }
    public decimal? TodayProfit { get; init; }
    public decimal OfficeCash { get; init; }
    public decimal? BankBalance { get; init; }
    public int OpenDrawersCount { get; init; }
    public int TotalDrawersCount { get; init; }
    public DateOnly BusinessDate { get; init; }
    public string? LocationName { get; init; }
    public IReadOnlyList<RecentSaleRow> RecentSales { get; init; } = [];
    public int TotalReceiptsCount { get; init; }
    public IReadOnlyList<StockAlertItem> StockAlerts { get; init; } = [];
    public int StockAlertsCount { get; init; }
    public decimal CodAwaitingClearing { get; init; }
    public int PendingDeliveryCount { get; init; }
    public decimal TotalAwaitingClearing { get; init; }
    public DashboardMonthPace? MonthPace { get; init; }
    public IReadOnlyList<BusinessAlertItem> BusinessAlerts { get; init; } = [];
}

public sealed record DashboardMonthPace(
    DateOnly MonthStart,
    decimal MtdSales,
    decimal MtdNetProfit,
    decimal ProjectedSales,
    decimal ProjectedNetProfit,
    decimal LastMonthMtdSales,
    decimal? SalesVsLastMonthMtdPercent,
    decimal BreakEvenCoveragePercent,
    bool BreakEvenReached,
    string HealthStatus,
    string HealthLabel,
    int ElapsedCalendarDays,
    int TotalCalendarDays,
    decimal AverageDailySales)
{
    public decimal ProjectedGrossProfit { get; init; }
    public decimal ProjectedGrossMarginPercent { get; init; }
    public decimal ProjectedServicingProfit { get; init; }
    public decimal ProjectedTotalExpenses { get; init; }
}

public sealed record BusinessAlertItem(
    string Kind,
    string Severity,
    string Title,
    string Detail,
    string ActionHref,
    string ActionLabel);

public sealed record DashboardMonthPaceResult(
    DashboardMonthPace? MonthPace,
    IReadOnlyList<BusinessAlertItem> Alerts);

public sealed record RecentSaleRow(
    int Id,
    string ReceiptNumber,
    DateTimeOffset SoldAt,
    string Cashier,
    string Customer,
    decimal Total,
    PaymentMethod PaymentMethod,
    int ItemCount);

public sealed record StockAlertItem(
    int Id,
    string Name,
    string? Barcode,
    decimal Stock,
    string Unit,
    string Supplier,
    int ReorderLevel = 0);
