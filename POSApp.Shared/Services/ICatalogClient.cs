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
        CancellationToken ct = default);

    Task<ItemDetail?> GetItemAsync(int id, CancellationToken ct = default);
    Task<ItemRow?> FindByBarcodeAsync(string code, CancellationToken ct = default);
    Task<IReadOnlyList<Lookup>> GetCategoriesAsync(CancellationToken ct = default);
    Task<ItemLocationOptions> GetLocationsAsync(CancellationToken ct = default);
}
