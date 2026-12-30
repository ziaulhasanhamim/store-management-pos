namespace POSApp.Endpoints;

public static class StockLocationEndpoints
{
    public static RouteGroupBuilder MapStockLocationEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/rows", RowsAsync);
        group.MapPost("", CreateAsync);
        group.MapPut("/{id:int}", SetSellingAsync);

        return group;
    }

    public static Task<IReadOnlyList<LocationRow>> RowsAsync(
        HttpContext context,
        StockTransferService transfers) =>
        transfers.LocationsAsync(context.User, context.RequestAborted);

    public static Task<int> CreateAsync(
        LocationInput input,
        HttpContext context,
        InventoryService inventory)
    {
        return inventory.AddLocationAsync(context.User, input.Name, context.RequestAborted, input.CanSell);
    }

    public static async Task<IResult> SetSellingAsync(
        int id,
        LocationSellingInput input,
        HttpContext context,
        StockTransferService transfers)
    {
        await transfers.SetSellingAsync(context.User, id, input.CanSell, context.RequestAborted);
        return Results.NoContent();
    }
}
