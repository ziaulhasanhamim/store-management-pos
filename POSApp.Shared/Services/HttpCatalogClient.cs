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
        if (stockedOnly) query.Add("stockedOnly=true");
        if (!string.IsNullOrWhiteSpace(sort)) query.Add($"sort={Uri.EscapeDataString(sort)}");

        return http.ReadAsync<CatalogPageDto>("api/catalog/items?" + string.Join("&", query), ct);
    }

    public Task<ItemDetail?> GetItemAsync(int id, CancellationToken ct = default) =>
        http.ReadOrNotFoundAsync<ItemDetail>($"api/catalog/items/{id}", ct);

    public Task<ItemRow?> FindByBarcodeAsync(string code, CancellationToken ct = default) =>
        http.ReadOrNotFoundAsync<ItemRow>($"api/catalog/barcode/{Uri.EscapeDataString(code)}", ct);

    public Task<IReadOnlyList<Lookup>> GetCategoriesAsync(CancellationToken ct = default) =>
        http.ReadAsync<IReadOnlyList<Lookup>>("api/catalog/categories", ct);

    public Task<ItemLocationOptions> GetLocationsAsync(CancellationToken ct = default) =>
        http.ReadAsync<ItemLocationOptions>("api/catalog/locations", ct);
}
