namespace POSApp.Client.DTOs;

public sealed record AppCustomizationSettings
{
    public bool OnlineDeliveryEnabled { get; init; }
    public decimal DefaultDeliveryCharge { get; init; }
}

public sealed class AppCustomizationInput
{
    public bool OnlineDeliveryEnabled { get; set; }
    public decimal DefaultDeliveryCharge { get; set; }
}
