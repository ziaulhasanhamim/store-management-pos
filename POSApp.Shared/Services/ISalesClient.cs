using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public interface ISalesClient
{
    Task<IReadOnlyList<SalesProduct>> SearchAsync(int locationId, string? search, CancellationToken ct = default);
    Task<SalesOptions> OptionsAsync();
    Task<AppCustomizationSettings> GetStoreProfileAsync(CancellationToken ct = default);
    Task<SalesResult> SaveAsync(SalesCommand command, bool complete);
    Task<SalesDraft?> DraftAsync(Guid id);
    Task DiscardDraftAsync(Guid id);
    Task<SaleBill?> FindReceiptAsync(string receiptNumber);
    Task<SaleBill?> BillAsync(int id, CancellationToken ct = default);
    Task VoidSaleAsync(int id, RecordCorrectionInput input, CancellationToken ct = default);
    Task<IReadOnlyList<CustomerOption>> SearchCustomersAsync(string? search, CancellationToken ct = default);
    Task<CustomerOption?> GetCustomerAsync(int id, CancellationToken ct = default);
    Task<int> AddCustomerAsync(CustomerInput input);
}
