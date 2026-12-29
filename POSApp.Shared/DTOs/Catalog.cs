namespace POSApp.Shared.DTOs;

public sealed record CatalogPageDto(IReadOnlyList<ItemRow> Items, int TotalCount, int Page, int PageSize);
