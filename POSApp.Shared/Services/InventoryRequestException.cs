using ErrorOr;

namespace POSApp.Shared.Services;

public sealed class InventoryRequestException(string message, Error? error = null) : Exception(message)
{
    public Error? Error { get; } = error;
}
