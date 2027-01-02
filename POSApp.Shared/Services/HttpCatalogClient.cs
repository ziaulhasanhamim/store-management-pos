using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public sealed class HttpCatalogClient(HttpReceivingClient http) : ICatalogClient
{
    public Task<CatalogPageDto> GetItemsAsync(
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
        CancellationToken ct = default)
    {
        var query = new List<string>
        {
            $"page={page}",
            $"pageSize={pageSize}"
        };
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search)}");
        if (locationId.HasValue) query.Add($"locationId={locationId.Value}");
        if (categoryId.HasValue) query.Add($"categoryId={categoryId.Value}");
        if (supplierId.HasValue) query.Add($"supplierId={supplierId.Value}");
        if (stockedOnly) query.Add("stockedOnly=true");
        if (outOfStockOnly) query.Add("outOfStockOnly=true");
        if (minStock.HasValue) query.Add($"minStock={minStock.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        if (maxStock.HasValue) query.Add($"maxStock={maxStock.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        if (!string.IsNullOrWhiteSpace(sort)) query.Add($"sort={Uri.EscapeDataString(sort)}");
        if (!string.IsNullOrWhiteSpace(archive)) query.Add($"archive={Uri.EscapeDataString(archive)}");

        return http.ReadAsync<CatalogPageDto>("api/catalog/items?" + string.Join("&", query), ct);
    }

    public Task<ItemDetail?> GetItemAsync(
        int id,
        int? locationId = null,
        int page = 1,
        int pageSize = 50,
        CancellationToken ct = default)
    {
        var path = $"api/catalog/items/{id}";
        if (locationId.HasValue || page != 1 || pageSize != 50)
        {
            var query = new List<string>();
            if (locationId.HasValue) query.Add($"locationId={locationId.Value}");
            query.Add($"page={page}");
            query.Add($"pageSize={pageSize}");
            path += "?" + string.Join("&", query);
        }
        return http.ReadOrNotFoundAsync<ItemDetail>(path, ct);
    }

    public Task<ItemRow?> FindByBarcodeAsync(string code, CancellationToken ct = default) =>
        http.ReadOrNotFoundAsync<ItemRow>($"api/catalog/barcode/{Uri.EscapeDataString(code)}", ct);

    public Task<IReadOnlyList<Lookup>> GetCategoriesAsync(CancellationToken ct = default) =>
        http.ReadAsync<IReadOnlyList<Lookup>>("api/catalog/categories", ct);

    public Task<IReadOnlyList<ProductCategoryRow>> GetCategoryRowsAsync(CancellationToken ct = default, string? search = null, string? sort = null)
    {
        var query = new List<string>();
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search)}");
        if (!string.IsNullOrWhiteSpace(sort)) query.Add($"sort={Uri.EscapeDataString(sort)}");
        var suffix = query.Count > 0 ? "?" + string.Join("&", query) : string.Empty;
        return http.ReadAsync<IReadOnlyList<ProductCategoryRow>>($"api/catalog/categories/rows{suffix}", ct);
    }

    public Task<int> SaveCategoryAsync(CategoryInput input) =>
        http.WriteAsync<CategoryInput, int>("api/inventory/items/categories", input);

    public Task<ItemLocationOptions> GetLocationsAsync(CancellationToken ct = default) =>
        http.ReadAsync<ItemLocationOptions>("api/catalog/locations", ct);

    public Task<IReadOnlyList<LocationRow>> GetLocationRowsAsync(CancellationToken ct = default) =>
        http.ReadAsync<IReadOnlyList<LocationRow>>("api/inventory/locations/rows", ct);

    public Task SetLocationSellingAsync(int id, bool canSell) =>
        http.WriteNoContentAsync($"api/inventory/locations/{id}", new LocationSellingInput(canSell), HttpMethod.Put);

    public Task<ItemRow> UpdateProductAsync(int id, ProductInput input) =>
        http.PutAsync<ProductInput, ItemRow>($"api/inventory/items/{id}", input);

    public Task SetProductArchiveAsync(int id, string? action) =>
        http.WriteNoContentAsync($"api/inventory/items/{id}/archive", new ArchiveActionInput(action));

    public Task<int> BulkUpdateProductsAsync(BulkEditInput input) =>
        http.WriteAsync<BulkEditInput, int>("api/inventory/items/bulk-edit", input);

    public Task<int> BulkArchiveProductsAsync(int[] ids, string? action) =>
        http.WriteAsync<BulkArchiveInput, int>("api/inventory/items/bulk-archive", new BulkArchiveInput(ids, action));

    public Task<IReadOnlyList<BarcodeLabel>> GetLabelsAsync(int[] ids) =>
        http.WriteAsync<BarcodeLabelsInput, IReadOnlyList<BarcodeLabel>>("api/inventory/items/labels", new BarcodeLabelsInput(ids));
}
