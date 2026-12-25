using POSApp.Client.Enums;

namespace POSApp.Client.DTOs;

public sealed record CustomerOption(
    int Id,
    string Name,
    decimal Balance)
{
    public string? Phone { get; init; }
    public string? Address { get; init; }
}

public sealed record CustomerInput(
    string Name,
    string? Phone,
    decimal OpeningBalance)
{
    public string? Address { get; init; }
}

public sealed record SalesProduct(
    int Id,
    string Name,
    string? Barcode,
    string Unit,
    decimal Price,
    decimal Available,
    bool AllowFractionUnit,
    bool IsNonStocked = false)
{
    public IReadOnlyList<ItemAttributeDisplay> Attributes { get; init; } = [];
}

public sealed record SalesDraftRow(
    Guid RequestId,
    string Number,
    string? Customer,
    decimal Total);

public sealed record SalesOptions(
    Lookup[] Locations,
    CustomerOption[] Customers,
    SalesDraftRow[] Drafts)
{
    public DateOnly? WorkingDate { get; init; }
    public bool CanSetOpeningBalance { get; init; }
    public int? DefaultLocationId { get; init; }
    public int[] OpenLocationIds { get; init; } = [];
    public bool CanBackdate { get; init; }
    public bool OnlineDeliveryEnabled { get; init; } = true;
    public decimal DefaultDeliveryCharge { get; init; }
}

public sealed record SalesLine(
    int ProductId,
    decimal Quantity,
    decimal UnitPrice);

public sealed record SalesCommand(
    Guid RequestId,
    int LocationId,
    int? CustomerId,
    SalesLine[] Lines,
    decimal Discount,
    decimal Payment,
    PaymentMethod Method,
    string? Notes)
{
    public DateOnly? WorkingDate { get; init; }
    public DateTimeOffset? TransactionTime { get; init; }
    public long Revision { get; init; }
    public PaymentInput[]? Payments { get; init; }
    public int? OriginalSaleId { get; init; }
    public bool RequiresDelivery { get; init; }
    public decimal DeliveryCharge { get; init; }
    public string? DeliveryCourier { get; init; }
    public string? TrackingNumber { get; init; }
}

public sealed record SalesResult(
    int Id,
    string Number,
    bool Completed,
    decimal Total,
    decimal Paid,
    decimal Due)
{
    public long Revision { get; init; }
    public bool PendingDelivery { get; init; }
}

public sealed record DraftLine(
    SalesProduct Product,
    decimal Quantity,
    decimal UnitPrice);

public sealed record SalesDraft(
    Guid RequestId,
    int LocationId,
    int? CustomerId,
    DraftLine[] Lines,
    decimal Discount,
    decimal Payment,
    PaymentMethod Method,
    string? Notes)
{
    public long Revision { get; init; }
    public PaymentInput[]? Payments { get; init; }
    public int? OriginalSaleId { get; init; }
    public bool RequiresDelivery { get; init; }
    public decimal DeliveryCharge { get; init; }
    public string? DeliveryCourier { get; init; }
    public string? TrackingNumber { get; init; }
    public CustomerOption? Customer { get; init; }
}

public sealed record BillLine(
    string Name,
    string Barcode,
    string Unit,
    decimal Quantity,
    decimal UnitPrice,
    decimal Total)
{
    public int ProductId { get; init; }
    public string? Warranty { get; init; }
    public decimal UnitDiscount { get; init; }
}

public abstract record BarcodeScanOutcome
{
    private protected BarcodeScanOutcome() { }
}

public sealed record ProductFound(SalesProduct Product) : BarcodeScanOutcome;
public sealed record BarcodeNotFound(string Code) : BarcodeScanOutcome;
public sealed record AmbiguousMatches(IReadOnlyList<SalesProduct> Products) : BarcodeScanOutcome;

public abstract record CheckoutOutcome
{
    private protected CheckoutOutcome() { }
}

public sealed record CheckoutSuccess(SalesResult Result) : CheckoutOutcome;
public sealed record CheckoutValidationFailure(string Reason) : CheckoutOutcome;
public sealed record CheckoutCreditExceeded(string CustomerName, decimal AmountDue) : CheckoutOutcome;

public sealed record SaleBill(
    int Id,
    string Number,
    DateTimeOffset At,
    string? Customer,
    string Location,
    string Cashier,
    BillLine[] Lines,
    decimal Subtotal,
    decimal Discount,
    decimal Total,
    decimal Paid,
    decimal Tendered,
    string? Notes)
{
    public PaymentDetail[] Payments { get; init; } = [];
    public bool IsVoided { get; init; }
    public DateTimeOffset? VoidedAt { get; init; }
    public string? CustomerPhone { get; init; }
    public string? CustomerAddress { get; init; }
    public decimal PreviousDue { get; init; }
    public bool CanVoid { get; init; }
    public int CashierId { get; init; }
    public string Revision { get; init; } = "";
    public bool RequiresDelivery { get; init; }
    public decimal DeliveryCharge { get; init; }
    public string? DeliveryCourier { get; init; }
    public string? TrackingNumber { get; init; }
    public bool IsPendingDelivery { get; init; }
    public bool IsDeliveryReturned { get; init; }
    public decimal PendingCodAmount { get; init; }
    public decimal DeliveryReturnFine { get; init; }
    public decimal DeliveryReturnCourierCost { get; init; }
    public decimal DeliveryReturnRefund { get; init; }
    public DateTimeOffset? DeliveredAt { get; init; }
    public DateTimeOffset? DeliveryReturnedAt { get; init; }
    public string? DeliveryReturnNotes { get; init; }
    public int? CustomerId { get; init; }
}
