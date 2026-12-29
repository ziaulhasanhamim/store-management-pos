using POSApp.Shared.Enums;

namespace POSApp.Shared.DTOs;

public sealed record PaymentInput(PaymentMethod Method, decimal Amount);

public sealed record PaymentDetail(PaymentMethod Method, decimal Amount, decimal Tendered);
