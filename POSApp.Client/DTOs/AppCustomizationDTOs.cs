namespace POSApp.Client.DTOs;

public sealed record AppCustomizationSettings
{
    public bool OnlineDeliveryEnabled { get; init; }
    public bool ShowPaymentBreakdownOnBill { get; init; }
    public decimal DefaultDeliveryCharge { get; init; }
    public string StoreName { get; init; } = "";
    public string StoreSubtitle { get; init; } = "";
    public string StoreAddress { get; init; } = "";
    public string StoreCity { get; init; } = "";
    public string StorePhone { get; init; } = "";
    public string StoreEmail { get; init; } = "";
    public string StoreWebsite { get; init; } = "";
    public string InvoiceFooter { get; init; } = "";
    public string CurrencyCode { get; init; } = "BDT";
    public string BusinessTimeZone { get; init; } = "Asia/Dhaka";
    public bool HasCustomOverrides { get; init; }
}

public sealed class AppCustomizationInput
{
    public bool OnlineDeliveryEnabled { get; set; }
    public bool ShowPaymentBreakdownOnBill { get; set; }
    public decimal DefaultDeliveryCharge { get; set; }
    public string? StoreName { get; set; }
    public string? StoreSubtitle { get; set; }
    public string? StoreAddress { get; set; }
    public string? StoreCity { get; set; }
    public string? StorePhone { get; set; }
    public string? StoreEmail { get; set; }
    public string? StoreWebsite { get; set; }
    public string? InvoiceFooter { get; set; }
    public string? CurrencyCode { get; set; }
    public string? BusinessTimeZone { get; set; }
}
