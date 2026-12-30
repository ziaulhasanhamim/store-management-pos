namespace POSApp.Endpoints;

public static class ItemEndpoints
{
    public static RouteGroupBuilder MapItemEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("", SearchAsync);
        group.MapPost("", CreateAsync);
        group.MapPut("/{id:int}", UpdateAsync);
        group.MapPost("/{id:int}/archive", ArchiveAsync);
        group.MapPost("/bulk-edit", BulkEditAsync);
        group.MapPost("/bulk-archive", BulkArchiveAsync);
        group.MapPost("/labels", LabelsAsync);
        group.MapGet("/categories", CategoriesAsync);
        group.MapPost("/categories", SaveCategoryAsync);
        group.MapGet("/attributes", AttributesAsync);
        group.MapPost("/attributes", SaveAttributeAsync);

        return group;
    }

    public static Task<IReadOnlyList<ItemRow>> SearchAsync(
        string? search,
        int? locationId,
        bool? receivableOnly,
        HttpContext context,
        InventoryService inventory)
    {
        return inventory.ListAsync(context.User, search, ct: context.RequestAborted, locationId: locationId, stockedOnly: true, receivableOnly: receivableOnly == true);
    }

    public static async Task<ItemRow> CreateAsync(
        ProductInput input,
        HttpContext context,
        InventoryService inventory)
    {
        var id = await inventory.SaveProductAsync(context.User, null, input, context.RequestAborted);
        var item = await inventory.FindAsync(context.User, id, context.RequestAborted);

        return item!.Item;
    }

    public static async Task<ItemRow> UpdateAsync(
        int id,
        ProductInput input,
        HttpContext context,
        InventoryService inventory)
    {
        var savedId = await inventory.SaveProductAsync(context.User, id, input, context.RequestAborted);
        var item = await inventory.FindAsync(context.User, savedId, context.RequestAborted);
        return item!.Item;
    }

    public static async Task<IResult> ArchiveAsync(
        int id,
        ArchiveActionInput input,
        HttpContext context,
        RecordAdministration records)
    {
        await records.SetArchiveAsync(context.User, "product", id, input.Action, context.RequestAborted);
        return Results.NoContent();
    }

    public static Task<int> BulkEditAsync(
        BulkEditInput input,
        HttpContext context,
        InventoryService inventory) =>
        inventory.BulkUpdateProductsAsync(context.User, input, context.RequestAborted);

    public static Task<int> BulkArchiveAsync(
        BulkArchiveInput input,
        HttpContext context,
        RecordAdministration records) =>
        records.SetProductArchivesAsync(context.User, input.Ids, input.Action, context.RequestAborted);

    public static async Task<IReadOnlyList<BarcodeLabel>> LabelsAsync(
        BarcodeLabelsInput input,
        HttpContext context,
        BarcodeService barcodes)
    {
        await barcodes.GenerateMissingAsync(context.User, input.Ids, context.RequestAborted);
        return await barcodes.LabelsAsync(context.User, input.Ids, context.RequestAborted);
    }

    public static Task<IReadOnlyList<Lookup>> CategoriesAsync(HttpContext context, InventoryService inventory) =>
        inventory.CategoriesAsync(context.User, context.RequestAborted);

    public static Task<int> SaveCategoryAsync(CategoryInput input, HttpContext context, InventoryService inventory) =>
        inventory.SaveCategoryAsync(context.User, input, context.RequestAborted);

    public static Task<IReadOnlyList<ProductAttributeDefinitionOption>> AttributesAsync(HttpContext context, InventoryService inventory) =>
        inventory.AttributeDefinitionsAsync(context.User, context.RequestAborted);

    public static Task<int> SaveAttributeAsync(ProductAttributeDefinitionInput input, HttpContext context, InventoryService inventory) =>
        inventory.SaveAttributeDefinitionAsync(context.User, input, context.RequestAborted);
}
