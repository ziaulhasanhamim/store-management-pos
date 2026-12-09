using POSApp.Client.Enums;

namespace POSApp.Client.DTOs;

public sealed record DeliveryClearingSummaryDto(
    int PendingDeliveryCount,
    decimal PendingDeliveryOrderTotal,
    decimal PendingDeliveryCodTotal,
    decimal PendingDeliveryAdvanceTotal,
    decimal UnsettledCodAmount,
    int UnsettledCodCount,
    DateOnly? OldestDate,
    int OverdueCount,
    decimal OverdueAmount,
    int ReturnedCount,
    decimal TotalFinesCollected);

public sealed record PendingDeliveryOrderDto(
    int SaleId,
    string SaleNumber,
    DateOnly BusinessDate,
    DateTimeOffset DispatchedAt,
    int StockLocationId,
    string StockLocationName,
    int? CustomerId,
    string? CustomerName,
    string? CustomerPhone,
    string? CustomerAddress,
    string? DeliveryCourier,
    string? TrackingNumber,
    decimal Subtotal,
    decimal Discount,
    decimal DeliveryCharge,
    decimal OrderTotal,
    decimal AdvancePaid,
    decimal PendingCodAmount,
    int DaysPending,
    int ItemCount,
    string ItemsSummary);

public sealed record ReturnedDeliveryRowDto(
    int SaleId,
    string SaleNumber,
    DateTimeOffset DispatchedAt,
    DateTimeOffset ReturnedAt,
    int StockLocationId,
    string StockLocationName,
    string? CustomerName,
    string? CustomerPhone,
    string? DeliveryCourier,
    string? TrackingNumber,
    decimal OrderTotal,
    decimal DeliveryCharge,
    decimal AdvancePaid,
    decimal RefundedAmount,
    decimal CourierChargeExpense,
    decimal CustomerFineAmount,
    string? ReturnNotes);

public sealed class MarkDeliveredInput
{
    public Guid RequestId { get; set; } = Guid.NewGuid();
    public int SaleId { get; set; }
    public DateOnly? DeliveryDate { get; set; }
    public bool SettleCodNow { get; set; }
    public decimal? CodNetAmount { get; set; }
    public int? BankAccountId { get; set; }
    public string? Reference { get; set; }
    public string? Notes { get; set; }
}

public sealed class ReturnDeliveryInput
{
    public Guid RequestId { get; set; } = Guid.NewGuid();
    public int SaleId { get; set; }
    public DateOnly? ReturnDate { get; set; }
    public decimal RefundAmount { get; set; }
    public PaymentMethod RefundMethod { get; set; } = PaymentMethod.BankTransfer;
    public decimal CourierChargeExpense { get; set; }
    public PaymentMethod CourierChargeMethod { get; set; } = PaymentMethod.BankTransfer;
    public decimal CustomerFineAmount { get; set; }
    public PaymentMethod FineMethod { get; set; } = PaymentMethod.BankTransfer;
    public string? Reference { get; set; }
    public string Notes { get; set; } = "";
}

public sealed record CodAgeingDto(
    int LocationId,
    string LocationName,
    decimal Under3Days,
    decimal From3To7Days,
    decimal Over7Days,
    decimal Total);

public sealed record DeliveryClearingPageData(
    DeliveryClearingSummaryDto Summary,
    IReadOnlyList<StockLocationOption> Locations,
    IReadOnlyList<PendingDeliveryOrderDto> PendingDeliveries,
    IReadOnlyList<ClearingSaleItemDto> UnsettledCodEntries,
    IReadOnlyList<PayoutHistoryRowDto> CodPayoutHistory,
    IReadOnlyList<ReturnedDeliveryRowDto> ReturnedDeliveries,
    IReadOnlyList<CodAgeingDto> AgeingRows,
    IReadOnlyList<MonthlyFeeAnalyticsDto> FeeTrends,
    DateOnly WorkingDate,
    bool CanManagePayouts);

public sealed record DeliveryMarginOrderDto(
    int ClearingEntryId,
    int SaleId,
    string SaleNumber,
    DateOnly BusinessDate,
    DateOnly SettledDate,
    string StockLocationName,
    string? CustomerName,
    string? DeliveryCourier,
    string? TrackingNumber,
    decimal CodAmount,
    decimal DeliveryCharged,
    decimal? ActualDeliveryCost,
    decimal? Margin,
    bool PaidViaCourierExpense,
    bool IsProportionalAllocation);

public sealed record DeliveryMarginCourierSummaryDto(
    string Courier,
    int OrderCount,
    int DeductedOrderCount,
    decimal TotalCodAmount,
    decimal TotalDeliveryCharged,
    decimal TotalActualCost,
    decimal TotalMargin);

public sealed record DeliveryMarginMonthSummaryDto(
    DateOnly Month,
    int OrderCount,
    int DeductedOrderCount,
    decimal TotalCodAmount,
    decimal TotalDeliveryCharged,
    decimal TotalActualCost,
    decimal TotalMargin);

public sealed record DeliveryMarginReportDto(
    DateOnly StartDate,
    DateOnly EndDate,
    int? LocationId,
    IReadOnlyList<DeliveryMarginOrderDto> Orders,
    IReadOnlyList<DeliveryMarginCourierSummaryDto> ByCourier,
    IReadOnlyList<DeliveryMarginMonthSummaryDto> ByMonth,
    decimal TotalDeliveryChargedOnDeductedOrders,
    decimal TotalActualDeliveryCostOnOrders,
    decimal TotalOrderMargin,
    decimal TotalCourierCategoryExpense)
{
    public decimal TotalDeliveryFines { get; init; }
    public decimal TotalCourierReturnExpense { get; init; }
    public int ReturnedOrderCount { get; init; }
    public decimal TotalDeliveryChargedAllOrders { get; init; }
}
