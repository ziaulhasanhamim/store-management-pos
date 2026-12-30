namespace POSApp.Endpoints;

public static class StockTransferEndpoints
{
    public static RouteGroupBuilder MapStockTransferEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/history", HistoryAsync);
        group.MapPost("", CreateAsync);
        return group;
    }

    public static Task<PagedResult<TransferRow>> HistoryAsync(
        int? page, int? pageSize, HttpContext context, StockTransferService transfers) =>
        transfers.HistoryPageAsync(context.User, page ?? 1, pageSize ?? 30, context.RequestAborted);

    public static Task<TransferResult> CreateAsync(
        TransferCommand command, HttpContext context, StockTransferService transfers)
    {
        return transfers.TransferItemsAsync(context.User, command, context.RequestAborted);
    }
}
