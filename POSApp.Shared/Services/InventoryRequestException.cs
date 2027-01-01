using BetterErrors;

namespace POSApp.Shared.Services;

public sealed class InventoryRequestException(string message, Fault? fault = null) : Exception(message)
{
    public Fault? Fault { get; } = fault;
}
