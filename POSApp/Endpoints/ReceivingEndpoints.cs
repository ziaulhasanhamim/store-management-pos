namespace POSApp.Endpoints;

public static class ReceivingEndpoints
{
    public static RouteGroupBuilder MapReceivingEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/options", GetOptionsAsync);
        group.MapGet("/receipts", ReceiptsAsync);
        group.MapGet("/receipts/{id:int}", GetReceiptAsync);
        group.MapPost("/receipts", ReceiveAsync);

        return group;
    }

    public static async Task<IResult> GetReceiptAsync(int id, HttpContext context, ReportService reports)
    {
        var detail = await reports.PurchaseAsync(context.User, id, context.RequestAborted);
        return detail is null
            ? Results.NotFound(new InventoryApiError("Receipt not found."))
            : Results.Ok(detail);
    }

    public static Task<ReceivingOptions> GetOptionsAsync(HttpContext context, InventoryService inventory)
    {
        return inventory.OptionsAsync(context.User, context.RequestAborted);
    }

    public static Task<IReadOnlyList<ReceiptRow>> ReceiptsAsync(HttpContext context, InventoryService inventory) =>
        inventory.ReceiptsAsync(context.User, context.RequestAborted);

    public static Task<ReceiveResult> ReceiveAsync(
        ReceiveCommand command,
        HttpContext context,
        InventoryService inventory)
    {
        return inventory.ReceiveAsync(context.User, command, context.RequestAborted);
    }
}
