using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public interface ICatalogClient
{
    Task<CatalogPageDto> GetItemsAsync(
        string? search = null,
        int page = 1,
        int pageSize = 30,
        int? locationId = null,
        int? categoryId = null,
        bool stockedOnly = false,
        string? sort = null,
        string? archive = null,
        int? supplierId = null,
        bool outOfStockOnly = false,
        decimal? minStock = null,
        decimal? maxStock = null,
        CancellationToken ct = default);

    Task<ItemDetail?> GetItemAsync(
        int id,
        int? locationId = null,
        int page = 1,
        int pageSize = 50,
        CancellationToken ct = default);
    Task<ItemRow?> FindByBarcodeAsync(string code, CancellationToken ct = default);
    Task<IReadOnlyList<Lookup>> GetCategoriesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<ProductCategoryRow>> GetCategoryRowsAsync(CancellationToken ct = default, string? search = null, string? sort = null);
    Task<int> SaveCategoryAsync(CategoryInput input);
    Task<ItemLocationOptions> GetLocationsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<LocationRow>> GetLocationRowsAsync(CancellationToken ct = default);
    Task SetLocationSellingAsync(int id, bool canSell);
    Task<ItemRow> UpdateProductAsync(int id, ProductInput input);
    Task SetProductArchiveAsync(int id, string? action);
    Task<int> BulkUpdateProductsAsync(BulkEditInput input);
    Task<int> BulkArchiveProductsAsync(int[] ids, string? action);
    Task<IReadOnlyList<BarcodeLabel>> GetLabelsAsync(int[] ids);
}
