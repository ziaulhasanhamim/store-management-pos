using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public interface ISupplierDirectoryClient
{
    Task<PagedResult<SupplierRow>> GetSuppliersAsync(
        string? search = null,
        bool archived = false,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default,
        string? sort = null);

    Task<SupplierDetail?> GetSupplierAsync(
        int id,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default);

    Task<SupplierRow> UpdateSupplierAsync(int id, PartyUpdateInput input, CancellationToken ct = default);

    Task<int> PayAsync(SupplierPaymentInput input, CancellationToken ct = default);

    Task<PartyLedgerReport> GetLedgerAsync(
        int id,
        string? period = null,
        DateOnly? start = null,
        DateOnly? end = null,
        bool includeVoided = false,
        CancellationToken ct = default);

    Task SetArchiveAsync(int id, string? action, CancellationToken ct = default);
}
