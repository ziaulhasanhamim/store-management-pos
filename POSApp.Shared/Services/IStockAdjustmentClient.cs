using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public interface IStockAdjustmentClient
{
    Task<IReadOnlyList<StockAdjustmentProduct>> SearchAsync(int locationId, string search, CancellationToken ct = default);
    Task<PagedResult<StockAdjustmentHistory>> HistoryAsync(int page = 1, int pageSize = 30);
    Task<StockAdjustmentDetail> ReadAsync(int id, CancellationToken ct = default);
    Task<StockAdjustmentResult> CreateAsync(StockAdjustmentCommand input);
}
