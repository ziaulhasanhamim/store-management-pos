using POSApp.Client.DTOs;

namespace POSApp.Client.Services;

public interface ISalesClient
{
    Task<IReadOnlyList<SalesProduct>> SearchAsync(int locationId, string? search, CancellationToken ct = default);
    Task<SalesOptions> OptionsAsync();
    Task<SalesResult> SaveAsync(SalesCommand command, bool complete);
    Task<SalesDraft?> DraftAsync(Guid id);
    Task DiscardDraftAsync(Guid id);
    Task<SaleBill?> FindReceiptAsync(string receiptNumber);
    Task<IReadOnlyList<CustomerOption>> SearchCustomersAsync(string? search, CancellationToken ct = default);
    Task<CustomerOption?> GetCustomerAsync(int id, CancellationToken ct = default);
    Task<int> AddCustomerAsync(CustomerInput input);
}
