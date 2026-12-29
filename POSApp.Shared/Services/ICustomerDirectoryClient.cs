using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public interface ICustomerDirectoryClient
{
    Task<CustomerDirectory> GetCustomersAsync(
        string? search = null,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default);

    Task<CustomerAccount?> GetCustomerAsync(
        int id,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default);
}
