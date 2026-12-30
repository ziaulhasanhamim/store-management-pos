using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public interface IReceivingClient
{
    Task<IReadOnlyList<ItemRow>> SearchAsync(string search, CancellationToken cancellationToken = default, int? locationId = null, bool receivableOnly = false);
    Task<ReceivingOptions> OptionsAsync();
    Task<ItemRow> SaveProductAsync(ProductInput input);
    Task<int> AddSupplierAsync(SupplierInput input);
    Task<int> AddLocationAsync(LocationInput input);
    Task<ReceiveResult> ReceiveAsync(ReceiveCommand command);
    Task<TransferResult> TransferAsync(TransferCommand command);
    Task<IReadOnlyList<ReceiptRow>> ReceiptsAsync(CancellationToken ct = default);
    Task<PurchaseDetail?> GetReceiptAsync(int id, CancellationToken ct = default);
    Task<PagedResult<TransferRow>> TransferHistoryAsync(int page = 1, int pageSize = 30, CancellationToken ct = default);
}
