namespace POSApp.Services.Calculations;

public static class SaleRevenue
{
    public static decimal ProductAmount(decimal totalAmount, decimal deliveryCharge) =>
        totalAmount - deliveryCharge;

    public static decimal DeliveryAmount(decimal deliveryCharge) =>
        deliveryCharge;
}
