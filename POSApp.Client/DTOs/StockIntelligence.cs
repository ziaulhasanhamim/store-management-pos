namespace POSApp.Client.DTOs;

public enum StockIntelligenceSegment
{
    CapitalCompounder = 1, // High GMROI / profit per investment Tk
    CashFlowAnchor = 2,     // High sales velocity & frequency; must-have staple
    RareGem = 3,            // Profitable slow mover: high unit profit, maintain small buffer
    StandardActive = 4,     // Regular performing item
    DeadStockTrap = 5       // Trapped working capital: low velocity, low margin, candidate for liquidation
}

public enum StockReorderUrgency
{
    Critical = 1,   // Out of stock or run-out before supplier lead time
    OrderSoon = 2,  // Stock below target buffer
    Healthy = 3,    // Adequate inventory on hand
    Overstocked = 4,// Inventory far exceeds demand cycle
    Liquidate = 5,  // Dead stock: do not reorder, clear out
    AwaitingStock = 6
}

public sealed record StockIntelligenceRow(
    int ProductId,
    string ProductName,
    string? Barcode,
    string CategoryName,
    string SupplierName,
    decimal CurrentStock,
    decimal CostPrice,
    decimal RealizedAvgPrice,
    decimal RealizedMarginPercent,
    decimal RealizedUnitProfit,
    decimal TotalUnitsSold,
    decimal TotalRevenue,
    decimal TotalGrossProfit,
    decimal DailyVelocity,
    decimal DaysOfSupply,
    int DaysSinceLastSale,
    decimal TiedUpCapital,
    decimal Gmroi,
    decimal ProfitPerInvestmentTk,
    StockIntelligenceSegment Segment,
    StockReorderUrgency ReorderUrgency,
    decimal RecommendedOrderQty,
    decimal EstimatedOrderCost,
    decimal ExpectedProfitReturn,
    bool IsDeadStock,
    bool? UserDeadStockOverride,
    float DeadStockProbability,
    int LeadTimeDays)
{
    public decimal UnitsSoldLast30Days { get; init; }
    public decimal UnitsSoldLast90Days { get; init; }
    public decimal UnitsReceived { get; init; }
    public decimal UnitsReturnedToSupplier { get; init; }
    public decimal UnitsOnOrder { get; init; }
    public int ReceiptCount { get; init; }
    public int ObservedTradingDays { get; init; }
    public int StockoutDays { get; init; }
    public int CurrentStockoutDays { get; init; }
    public decimal ForecastUnitsNext30TradingDays { get; init; }
    public decimal? ForecastWeeklyError { get; init; }
    public string ForecastMethod { get; init; } = "";
    public int LeadTimeSamples { get; init; }
    public decimal TargetStock { get; init; }
}

public sealed record StockIntelligenceReportData(
    decimal TotalInventoryInvestment,
    decimal UrgentReorderValue,
    int UrgentReorderSkuCount,
    decimal TrappedDeadStockValue,
    int DeadStockSkuCount,
    int CashFlowAnchorCount,
    int CapitalCompounderCount,
    int RareGemCount,
    DateTimeOffset ModelTrainedAt,
    bool IsCached,
    IReadOnlyList<StockIntelligenceRow> Items,
    IReadOnlyList<StockLocationOption> Locations,
    IReadOnlyList<CategoryOption> Categories)
{
    public IReadOnlyList<Lookup> Suppliers { get; init; } = [];
}

public enum SupplierOrderPriority
{
    MustOrder = 1,
    Recommended = 2,
    Watchlist = 3,
    Healthy = 4,
    AvoidDeadStock = 5
}

public sealed record SupplierOrderOption(
    int SupplierId,
    string SupplierName,
    int ProductCount,
    int ReceiptCount,
    DateOnly? LastReceivedDate,
    decimal CurrentPayable);

public sealed record SupplierOrderItemRow(
    int ProductId,
    string ProductName,
    string? Barcode,
    string CategoryName,
    string Unit,
    bool AllowFractionUnit,
    int SupplierReceiptCount,
    decimal TotalUnitsPurchasedFromSupplier,
    decimal UnitsReturnedToSupplier,
    decimal SupplierReturnRatePercent,
    DateOnly LastPurchasedDate,
    int DaysSinceLastPurchase,
    decimal MedianOrderQtyFromSupplier,
    decimal LastUnitCostFromSupplier,
    decimal AvgUnitCostFromSupplier,
    decimal SupplierSharePercent,
    string? CheaperAlternateSupplierName,
    decimal? CheaperAlternateUnitCost,
    decimal UnitsSoldLast30Days,
    decimal UnitsSoldLast90Days,
    decimal TotalUnitsSold,
    decimal DailyVelocity,
    decimal RealizedAvgPrice,
    decimal RealizedMarginPercent,
    decimal RealizedUnitProfit,
    decimal Gmroi,
    StockIntelligenceSegment Segment,
    bool IsDeadStock,
    decimal CurrentStock,
    decimal UnitsOnOrder,
    decimal DaysOfSupply,
    decimal TargetStock,
    decimal RecommendedOrderQty,
    decimal EstimatedLineCost,
    decimal ExpectedProfitReturn,
    SupplierOrderPriority Priority,
    string RecommendationReason,
    int PredictedCoverDays = 0);

public sealed record SupplierOrderIntelligenceData(
    int? SupplierId,
    string? SupplierName,
    decimal CurrentPayable,
    int CoverageDays,
    int InferredCadenceDays,
    int TotalReceiptsWithSupplier,
    DateOnly? LastOrderDate,
    int TotalHistoricalSkus,
    int RecommendedSkuCount,
    int UrgentSkuCount,
    decimal EstimatedOrderTotal,
    decimal ExpectedProfitTotal,
    bool CanSeeCost,
    IReadOnlyList<SupplierOrderItemRow> Items,
    IReadOnlyList<SupplierOrderOption> AvailableSuppliers,
    IReadOnlyList<StockLocationOption> Locations);
