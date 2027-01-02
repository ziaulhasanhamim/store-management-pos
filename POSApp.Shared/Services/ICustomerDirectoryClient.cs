using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public interface ICustomerDirectoryClient
{
    Task<CustomerDirectory> GetCustomersAsync(
        string? search = null,
        int page = 1,
        int pageSize = 30,
        bool archived = false,
        CancellationToken ct = default,
        string? sort = null);

    Task<CustomerAccount?> GetCustomerAsync(
        int id,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default);

    Task<CustomerRow> UpdateCustomerAsync(int id, PartyUpdateInput input, CancellationToken ct = default);

    Task SetArchiveAsync(int id, string? action, CancellationToken ct = default);

    Task<PartyLedgerReport> GetLedgerAsync(
        int id,
        string? period = null,
        DateOnly? start = null,
        DateOnly? end = null,
        bool includeVoided = false,
        CancellationToken ct = default);
}
