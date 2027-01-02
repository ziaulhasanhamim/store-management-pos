using Microsoft.EntityFrameworkCore;
using POSApp.Persistence;
using POSApp.Services;
using POSApp.Shared.DTOs;

namespace POSApp.Endpoints;

public static class CatalogEndpoints
{
    public static RouteGroupBuilder MapCatalogEndpoints(this RouteGroupBuilder group)
    {
        group.RequireAuthorization();
        group.AddEndpointFilter<StoreRequestFilter>();
        group.MapGet("/items", GetItemsAsync);
        group.MapGet("/items/{id:int}", GetItemAsync);
        group.MapGet("/barcode/{code}", FindByBarcodeAsync);
        group.MapGet("/categories", GetCategoriesAsync);
        group.MapGet("/categories/rows", GetCategoryRowsAsync);
        group.MapGet("/locations", GetLocationsAsync);
        return group;
    }

    public static async Task<CatalogPageDto> GetItemsAsync(
        string? search,
        int? page,
        int? pageSize,
        int? locationId,
        int? categoryId,
        int? supplierId,
        bool? stockedOnly,
        bool? outOfStockOnly,
        decimal? minStock,
        decimal? maxStock,
        string? sort,
        string? archive,
        HttpContext context,
        InventoryService inventory)
    {
        var effectivePage = Math.Max(1, page ?? 1);
        var effectivePageSize = Math.Clamp(pageSize ?? 30, 1, 250);
        var ct = context.RequestAborted;
        var effectiveStockedOnly = stockedOnly == true || outOfStockOnly == true;
        var effectiveMaxStock = outOfStockOnly == true ? 0m : maxStock;
        var items = await inventory.ListAsync(
            context.User,
            search,
            effectivePage,
            ct,
            locationId: locationId,
            stockedOnly: effectiveStockedOnly,
            sort: sort,
            pageSize: effectivePageSize,
            categoryId: categoryId,
            supplierId: supplierId,
            minStock: minStock,
            maxStock: effectiveMaxStock,
            archive: archive);
        var totalCount = await inventory.CountAsync(
            context.User,
            search,
            ct,
            locationId: locationId,
            stockedOnly: effectiveStockedOnly,
            categoryId: categoryId,
            supplierId: supplierId,
            minStock: minStock,
            maxStock: effectiveMaxStock,
            archive: archive);
        return new CatalogPageDto(items, totalCount, effectivePage, effectivePageSize);
    }

    public static async Task<IResult> GetItemAsync(
        int id,
        int? locationId,
        int? page,
        int? pageSize,
        HttpContext context,
        InventoryService inventory)
    {
        var ct = context.RequestAborted;
        var item = locationId.HasValue || page.HasValue || pageSize.HasValue
            ? await inventory.FindForLocationAsync(
                context.User,
                id,
                locationId,
                ct,
                Math.Max(1, page ?? 1),
                Math.Clamp(pageSize ?? 50, 1, 250))
            : await inventory.FindAsync(context.User, id, ct);
        return item is null
            ? Results.NotFound(new InventoryApiError("Item not found."))
            : Results.Ok(item);
    }

    public static async Task<IResult> FindByBarcodeAsync(string code, HttpContext context, InventoryService inventory)
    {
        var trimmed = code.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return Results.NotFound(new InventoryApiError("Item not found."));
        }

        var matches = await inventory.ListAsync(context.User, trimmed, page: 1, ct: context.RequestAborted, pageSize: 20);
        var exact = matches.FirstOrDefault(item => string.Equals(item.Barcode, trimmed, StringComparison.OrdinalIgnoreCase));
        return exact is null
            ? Results.NotFound(new InventoryApiError("Item not found."))
            : Results.Ok(exact);
    }

    public static async Task<IReadOnlyList<Lookup>> GetCategoriesAsync(AppDbContext db, CancellationToken ct) =>
        await db.Categories.AsNoTracking()
            .Where(category => !category.IsDeleted)
            .OrderBy(category => category.Name)
            .Select(category => new Lookup(category.Id, category.Name))
            .ToListAsync(ct);

    public static Task<IReadOnlyList<ProductCategoryRow>> GetCategoryRowsAsync(
        string? search,
        string? sort,
        HttpContext context,
        InventoryService inventory) =>
        inventory.CategoryRowsAsync(context.User, context.RequestAborted, search, sort);

    public static Task<ItemLocationOptions> GetLocationsAsync(HttpContext context, InventoryService inventory) =>
        inventory.ItemLocationsAsync(context.User, context.RequestAborted);
}
