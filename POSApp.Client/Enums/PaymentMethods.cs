namespace POSApp.Client.Enums;

public static class PaymentMethods
{
    public static IReadOnlyList<PaymentMethod> Standard { get; } =
    [
        PaymentMethod.Cash,
        PaymentMethod.Card,
        PaymentMethod.MobileWallet,
        PaymentMethod.BankTransfer
    ];

    public static IReadOnlyList<PaymentMethod> ForSale(bool requiresDelivery) =>
        requiresDelivery
            ? [PaymentMethod.Cash, PaymentMethod.Card, PaymentMethod.MobileWallet, PaymentMethod.BankTransfer, PaymentMethod.CashOnDelivery]
            : Standard;

    public static bool IsStandard(PaymentMethod method) =>
        method is PaymentMethod.Cash or PaymentMethod.Card or PaymentMethod.MobileWallet or PaymentMethod.BankTransfer;

    public static bool IsClearing(PaymentMethod method) =>
        method is PaymentMethod.Card or PaymentMethod.MobileWallet or PaymentMethod.CashOnDelivery;

    public static string DisplayName(PaymentMethod method) => method switch
    {
        PaymentMethod.MobileWallet => "Mobile wallet",
        PaymentMethod.BankTransfer => "Bank transfer",
        PaymentMethod.CashOnDelivery => "Cash on delivery",
        _ => method.ToString()
    };
}
