using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public sealed class HttpReportsClient(HttpReceivingClient http) : IReportsClient
{
    public Task<ReportPage> GetSalesReportAsync(
        string? period = null,
        DateOnly? start = null,
        DateOnly? end = null,
        int page = 1,
        int pageSize = 30,
        string? search = null,
        int? locationId = null,
        CancellationToken ct = default) =>
        http.ReadAsync<ReportPage>(BuildRangePath("api/reports/sales", period, start, end, page, pageSize, search, locationId), ct);

    public Task<ReportPage> GetPurchasesReportAsync(
        string? period = null,
        DateOnly? start = null,
        DateOnly? end = null,
        int page = 1,
        int pageSize = 30,
        string? search = null,
        int? locationId = null,
        CancellationToken ct = default) =>
        http.ReadAsync<ReportPage>(BuildRangePath("api/reports/purchases", period, start, end, page, pageSize, search, locationId), ct);

    public Task<CategoryPerformanceReportData> GetCategoryPerformanceAsync(
        DateOnly startDate,
        DateOnly endDate,
        int? locationId = null,
        string? search = null,
        CancellationToken ct = default)
    {
        var query = new List<string>
        {
            $"startDate={startDate:yyyy-MM-dd}",
            $"endDate={endDate:yyyy-MM-dd}"
        };
        if (locationId.HasValue) query.Add($"locationId={locationId.Value}");
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search)}");

        return http.ReadAsync<CategoryPerformanceReportData>("api/reports/categories?" + string.Join("&", query), ct);
    }

    public Task<StockLossReportPage> GetStockLossReportAsync(
        string? period = null,
        DateOnly? start = null,
        DateOnly? end = null,
        int? locationId = null,
        string? search = null,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default) =>
        http.ReadAsync<StockLossReportPage>(BuildRangePath("api/reports/stock-loss", period, start, end, page, pageSize, search, locationId), ct);

    public Task<PurchaseItemsReport> GetPurchaseItemsReportAsync(
        string? period = null,
        DateOnly? start = null,
        DateOnly? end = null,
        int? locationId = null,
        int? supplierId = null,
        int? categoryId = null,
        string? search = null,
        string? sort = null,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default)
    {
        var query = new List<string>
        {
            $"page={page}",
            $"pageSize={pageSize}"
        };
        if (!string.IsNullOrWhiteSpace(period)) query.Add($"period={Uri.EscapeDataString(period)}");
        if (start.HasValue) query.Add($"start={start.Value:yyyy-MM-dd}");
        if (end.HasValue) query.Add($"end={end.Value:yyyy-MM-dd}");
        if (locationId.HasValue) query.Add($"locationId={locationId.Value}");
        if (supplierId.HasValue) query.Add($"supplierId={supplierId.Value}");
        if (categoryId.HasValue) query.Add($"categoryId={categoryId.Value}");
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search)}");
        if (!string.IsNullOrWhiteSpace(sort)) query.Add($"sort={Uri.EscapeDataString(sort)}");

        return http.ReadAsync<PurchaseItemsReport>("api/reports/purchase-items?" + string.Join("&", query), ct);
    }

    public Task<StockIntelligenceReportData> GetStockIntelligenceAsync(
        int? locationId = null,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        var query = new List<string>();
        if (locationId.HasValue) query.Add($"locationId={locationId.Value}");
        if (forceRefresh) query.Add("forceRefresh=true");

        var path = query.Count > 0 ? "api/reports/stock-intelligence?" + string.Join("&", query) : "api/reports/stock-intelligence";
        return http.ReadAsync<StockIntelligenceReportData>(path, ct);
    }

    private static string BuildRangePath(
        string basePath,
        string? period,
        DateOnly? start,
        DateOnly? end,
        int page,
        int pageSize,
        string? search,
        int? locationId)
    {
        var query = new List<string>
        {
            $"page={page}",
            $"pageSize={pageSize}"
        };
        if (!string.IsNullOrWhiteSpace(period)) query.Add($"period={Uri.EscapeDataString(period)}");
        if (start.HasValue) query.Add($"start={start.Value:yyyy-MM-dd}");
        if (end.HasValue) query.Add($"end={end.Value:yyyy-MM-dd}");
        if (locationId.HasValue) query.Add($"locationId={locationId.Value}");
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search)}");

        return basePath + "?" + string.Join("&", query);
    }
}
