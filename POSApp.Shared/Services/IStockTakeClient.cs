using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public interface IStockTakeClient
{
    Task<PagedResult<StockTakeRow>> HistoryAsync(int page = 1, int pageSize = 30, CancellationToken ct = default);
    Task<int> StartAsync(StockTakeStartInput input);
    Task<IReadOnlyList<StockTakeLine>> SearchAsync(int id, string search, CancellationToken ct = default);
    Task<StockTakeList> BrowseAsync(int id, string? search, string? status, int? categoryId, string sort, int page, int pageSize, CancellationToken ct = default);
    Task<StockTakePage> ReadAsync(int id);
    Task<StockTakePage> SaveAsync(int id, StockTakeSave input);
    Task<StockTakePage> UpsertCountsAsync(int id, StockTakeDeltaSave input, CancellationToken ct = default);
    Task<StockTakePage> RefreshAsync(int id, StockTakeRefresh input);
    Task<StockTakePage> ApplyAsync(int id, StockTakeApply input);
    Task DiscardDraftAsync(int id);
}
