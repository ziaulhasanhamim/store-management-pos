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
        string? sort = null,
        int? supplierId = null,
        int? categoryId = null,
        string? cashier = null,
        string? paymentMethod = null,
        string? status = null,
        CancellationToken ct = default)
    {
        var path = BuildRangePath("api/reports/sales", period, start, end, page, pageSize, search, locationId);
        var extra = new List<string>();
        if (!string.IsNullOrWhiteSpace(sort)) extra.Add($"sort={Uri.EscapeDataString(sort)}");
        if (supplierId.HasValue) extra.Add($"supplierId={supplierId.Value}");
        if (categoryId.HasValue) extra.Add($"categoryId={categoryId.Value}");
        if (!string.IsNullOrWhiteSpace(cashier)) extra.Add($"cashier={Uri.EscapeDataString(cashier)}");
        if (!string.IsNullOrWhiteSpace(paymentMethod)) extra.Add($"paymentMethod={Uri.EscapeDataString(paymentMethod)}");
        if (!string.IsNullOrWhiteSpace(status)) extra.Add($"status={Uri.EscapeDataString(status)}");
        if (extra.Count > 0) path += "&" + string.Join("&", extra);
        return http.ReadAsync<ReportPage>(path, ct);
    }

    public Task<ReportPage> GetPurchasesReportAsync(
        string? period = null,
        DateOnly? start = null,
        DateOnly? end = null,
        int page = 1,
        int pageSize = 30,
        string? search = null,
        int? locationId = null,
        string? sort = null,
        int? supplierId = null,
        int? categoryId = null,
        string? status = null,
        CancellationToken ct = default)
    {
        var path = BuildRangePath("api/reports/purchases", period, start, end, page, pageSize, search, locationId);
        var extra = new List<string>();
        if (!string.IsNullOrWhiteSpace(sort)) extra.Add($"sort={Uri.EscapeDataString(sort)}");
        if (supplierId.HasValue) extra.Add($"supplierId={supplierId.Value}");
        if (categoryId.HasValue) extra.Add($"categoryId={categoryId.Value}");
        if (!string.IsNullOrWhiteSpace(status)) extra.Add($"status={Uri.EscapeDataString(status)}");
        if (extra.Count > 0) path += "&" + string.Join("&", extra);
        return http.ReadAsync<ReportPage>(path, ct);
    }

    public Task<CategoryPerformanceReportData> GetCategoryPerformanceAsync(
        DateOnly startDate,
        DateOnly endDate,
        int? locationId = null,
        int? supplierId = null,
        string? search = null,
        string? sort = null,
        CancellationToken ct = default)
    {
        var query = new List<string>
        {
            $"startDate={startDate:yyyy-MM-dd}",
            $"endDate={endDate:yyyy-MM-dd}"
        };
        if (locationId.HasValue) query.Add($"locationId={locationId.Value}");
        if (supplierId.HasValue) query.Add($"supplierId={supplierId.Value}");
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search)}");
        if (!string.IsNullOrWhiteSpace(sort)) query.Add($"sort={Uri.EscapeDataString(sort)}");

        return http.ReadAsync<CategoryPerformanceReportData>("api/reports/categories?" + string.Join("&", query), ct);
    }

    public Task<StockLossReportPage> GetStockLossReportAsync(
        string? period = null,
        DateOnly? start = null,
        DateOnly? end = null,
        int? locationId = null,
        string? reason = null,
        int? categoryId = null,
        int? supplierId = null,
        string? search = null,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default,
        string? sort = null)
    {
        var path = BuildRangePath("api/reports/stock-loss", period, start, end, page, pageSize, search, locationId);
        var extra = new List<string>();
        if (!string.IsNullOrWhiteSpace(reason)) extra.Add($"reason={Uri.EscapeDataString(reason)}");
        if (categoryId.HasValue) extra.Add($"categoryId={categoryId.Value}");
        if (supplierId.HasValue) extra.Add($"supplierId={supplierId.Value}");
        if (!string.IsNullOrWhiteSpace(sort)) extra.Add($"sort={Uri.EscapeDataString(sort)}");
        if (extra.Count > 0) path += "&" + string.Join("&", extra);
        return http.ReadAsync<StockLossReportPage>(path, ct);
    }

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

    public Task<ProductSalesReport> GetProductSalesReportAsync(
        string? period = null,
        DateOnly? start = null,
        DateOnly? end = null,
        int page = 1,
        int pageSize = 30,
        string? search = null,
        string? sort = null,
        int? locationId = null,
        int? supplierId = null,
        int? categoryId = null,
        CancellationToken ct = default)
    {
        var query = new List<string> { $"page={page}", $"pageSize={pageSize}" };
        if (!string.IsNullOrWhiteSpace(period)) query.Add($"period={Uri.EscapeDataString(period)}");
        if (start.HasValue) query.Add($"start={start.Value:yyyy-MM-dd}");
        if (end.HasValue) query.Add($"end={end.Value:yyyy-MM-dd}");
        if (locationId.HasValue) query.Add($"locationId={locationId.Value}");
        if (supplierId.HasValue) query.Add($"supplierId={supplierId.Value}");
        if (categoryId.HasValue) query.Add($"categoryId={categoryId.Value}");
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search)}");
        if (!string.IsNullOrWhiteSpace(sort)) query.Add($"sort={Uri.EscapeDataString(sort)}");
        return http.ReadAsync<ProductSalesReport>("api/reports/items?" + string.Join("&", query), ct);
    }

    public Task<InventoryValueReport> GetInventoryValuationAsync(
        int? supplierId = null,
        int? locationId = null,
        int? categoryId = null,
        string? search = null,
        string? sort = null,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default)
    {
        var query = new List<string> { $"page={page}", $"pageSize={pageSize}" };
        if (supplierId.HasValue) query.Add($"supplierId={supplierId.Value}");
        if (locationId.HasValue) query.Add($"locationId={locationId.Value}");
        if (categoryId.HasValue) query.Add($"categoryId={categoryId.Value}");
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search)}");
        if (!string.IsNullOrWhiteSpace(sort)) query.Add($"sort={Uri.EscapeDataString(sort)}");
        return http.ReadAsync<InventoryValueReport>("api/reports/inventory?" + string.Join("&", query), ct);
    }

    public Task<ReceivingActivityReport> GetReceivingActivityAsync(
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
        var query = new List<string> { $"page={page}", $"pageSize={pageSize}" };
        if (!string.IsNullOrWhiteSpace(period)) query.Add($"period={Uri.EscapeDataString(period)}");
        if (start.HasValue) query.Add($"start={start.Value:yyyy-MM-dd}");
        if (end.HasValue) query.Add($"end={end.Value:yyyy-MM-dd}");
        if (locationId.HasValue) query.Add($"locationId={locationId.Value}");
        if (supplierId.HasValue) query.Add($"supplierId={supplierId.Value}");
        if (categoryId.HasValue) query.Add($"categoryId={categoryId.Value}");
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search)}");
        if (!string.IsNullOrWhiteSpace(sort)) query.Add($"sort={Uri.EscapeDataString(sort)}");
        return http.ReadAsync<ReceivingActivityReport>("api/reports/receiving?" + string.Join("&", query), ct);
    }

    public Task<SupplierSalesPerformanceReportData> GetSupplierSalesPerformanceAsync(
        DateOnly startDate,
        DateOnly endDate,
        int? locationId = null,
        int? categoryId = null,
        string? search = null,
        CancellationToken ct = default)
    {
        var query = new List<string>
        {
            $"startDate={startDate:yyyy-MM-dd}",
            $"endDate={endDate:yyyy-MM-dd}"
        };
        if (locationId.HasValue) query.Add($"locationId={locationId.Value}");
        if (categoryId.HasValue) query.Add($"categoryId={categoryId.Value}");
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search)}");
        return http.ReadAsync<SupplierSalesPerformanceReportData>("api/reports/suppliers-sales?" + string.Join("&", query), ct);
    }

    public Task<CustomerAnalyticsReport> GetCustomerAnalyticsAsync(
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        string? segment = null,
        string? search = null,
        string? sort = null,
        CancellationToken ct = default)
    {
        var query = new List<string>();
        if (startDate.HasValue) query.Add($"startDate={startDate.Value:yyyy-MM-dd}");
        if (endDate.HasValue) query.Add($"endDate={endDate.Value:yyyy-MM-dd}");
        if (!string.IsNullOrWhiteSpace(segment)) query.Add($"segment={Uri.EscapeDataString(segment)}");
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search)}");
        if (!string.IsNullOrWhiteSpace(sort)) query.Add($"sort={Uri.EscapeDataString(sort)}");
        var path = query.Count > 0 ? "api/reports/customers?" + string.Join("&", query) : "api/reports/customers";
        return http.ReadAsync<CustomerAnalyticsReport>(path, ct);
    }

    public Task<InventoryVelocityReportData> GetInventoryVelocityAsync(
        int daysThreshold = 60,
        int? locationId = null,
        int? categoryId = null,
        int? supplierId = null,
        string? search = null,
        CancellationToken ct = default)
    {
        var query = new List<string> { $"daysThreshold={daysThreshold}" };
        if (locationId.HasValue) query.Add($"locationId={locationId.Value}");
        if (categoryId.HasValue) query.Add($"categoryId={categoryId.Value}");
        if (supplierId.HasValue) query.Add($"supplierId={supplierId.Value}");
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search)}");
        return http.ReadAsync<InventoryVelocityReportData>("api/reports/inventory-velocity?" + string.Join("&", query), ct);
    }

    public Task<MarginMatrixReportData> GetMarginMatrixAsync(
        DateOnly startDate,
        DateOnly endDate,
        int? locationId = null,
        string mode = "ai",
        int? categoryId = null,
        int? supplierId = null,
        string? search = null,
        CancellationToken ct = default)
    {
        var query = new List<string>
        {
            $"startDate={startDate:yyyy-MM-dd}",
            $"endDate={endDate:yyyy-MM-dd}",
            $"mode={Uri.EscapeDataString(mode)}"
        };
        if (locationId.HasValue) query.Add($"locationId={locationId.Value}");
        if (categoryId.HasValue) query.Add($"categoryId={categoryId.Value}");
        if (supplierId.HasValue) query.Add($"supplierId={supplierId.Value}");
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search)}");
        return http.ReadAsync<MarginMatrixReportData>("api/reports/margin-matrix?" + string.Join("&", query), ct);
    }

    public Task<SupplierOrderIntelligenceData> GetOrderIntelligenceAsync(
        int? supplierId = null,
        int? locationId = null,
        bool includeAllPurchased = false,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        var query = new List<string>();
        if (supplierId.HasValue) query.Add($"supplierId={supplierId.Value}");
        if (locationId.HasValue) query.Add($"locationId={locationId.Value}");
        if (includeAllPurchased) query.Add("includeAllPurchased=true");
        if (forceRefresh) query.Add("forceRefresh=true");
        var path = query.Count > 0 ? "api/reports/order-intelligence?" + string.Join("&", query) : "api/reports/order-intelligence";
        return http.ReadAsync<SupplierOrderIntelligenceData>(path, ct);
    }

    public Task<ReceivingEditorState?> GetOrderIntelligencePrefillAsync(
        int supplierId,
        int? locationId = null,
        CancellationToken ct = default)
    {
        var query = new List<string> { $"supplierId={supplierId}" };
        if (locationId.HasValue) query.Add($"locationId={locationId.Value}");
        return http.ReadOrNotFoundAsync<ReceivingEditorState>("api/reports/order-intelligence/prefill?" + string.Join("&", query), ct);
    }

    public Task<ExpenseReportDto> GetExpensesReportAsync(
        string? period = null,
        DateOnly? start = null,
        DateOnly? end = null,
        int? locationId = null,
        int? categoryId = null,
        string? search = null,
        CancellationToken ct = default)
    {
        var query = new List<string>();
        if (!string.IsNullOrWhiteSpace(period)) query.Add($"period={Uri.EscapeDataString(period)}");
        if (start.HasValue) query.Add($"start={start.Value:yyyy-MM-dd}");
        if (end.HasValue) query.Add($"end={end.Value:yyyy-MM-dd}");
        if (locationId.HasValue) query.Add($"locationId={locationId.Value}");
        if (categoryId.HasValue) query.Add($"categoryId={categoryId.Value}");
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search)}");
        var path = query.Count > 0 ? "api/reports/expenses?" + string.Join("&", query) : "api/reports/expenses";
        return http.ReadAsync<ExpenseReportDto>(path, ct);
    }

    public Task<SalesTimingReport> GetSalesTimingAsync(
        DateOnly? start = null,
        DateOnly? end = null,
        int? locationId = null,
        CancellationToken ct = default)
    {
        var query = new List<string>();
        if (start.HasValue) query.Add($"start={start.Value:yyyy-MM-dd}");
        if (end.HasValue) query.Add($"end={end.Value:yyyy-MM-dd}");
        if (locationId.HasValue) query.Add($"locationId={locationId.Value}");
        var path = query.Count > 0 ? "api/reports/sales-timing?" + string.Join("&", query) : "api/reports/sales-timing";
        return http.ReadAsync<SalesTimingReport>(path, ct);
    }

    public Task<OutstandingAccountsReport> GetOutstandingAccountsAsync(
        bool suppliers = false,
        bool credits = false,
        string? search = null,
        int page = 1,
        CancellationToken ct = default)
    {
        var query = new List<string> { $"page={page}" };
        if (suppliers) query.Add("suppliers=true");
        if (credits) query.Add("credits=true");
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search)}");
        return http.ReadAsync<OutstandingAccountsReport>("api/reports/outstanding-accounts?" + string.Join("&", query), ct);
    }

    public Task<ProfitReport> GetProfitLossAsync(
        string? period = null,
        DateOnly? start = null,
        DateOnly? end = null,
        string? group = null,
        CancellationToken ct = default)
    {
        var query = new List<string>();
        if (!string.IsNullOrWhiteSpace(period)) query.Add($"period={Uri.EscapeDataString(period)}");
        if (start.HasValue) query.Add($"start={start.Value:yyyy-MM-dd}");
        if (end.HasValue) query.Add($"end={end.Value:yyyy-MM-dd}");
        if (!string.IsNullOrWhiteSpace(group)) query.Add($"group={Uri.EscapeDataString(group)}");
        var path = query.Count > 0 ? "api/reports/profit-loss?" + string.Join("&", query) : "api/reports/profit-loss";
        return http.ReadAsync<ProfitReport>(path, ct);
    }

    public Task<StockStatement> GetStockStatementAsync(
        int? productId = null,
        int? locationId = null,
        string period = "month",
        DateOnly? start = null,
        DateOnly? end = null,
        int page = 1,
        int pageSize = 50,
        CancellationToken ct = default)
    {
        var query = new List<string>
        {
            $"period={Uri.EscapeDataString(period)}",
            $"page={page}",
            $"pageSize={pageSize}"
        };
        if (productId.HasValue) query.Add($"productId={productId.Value}");
        if (locationId.HasValue) query.Add($"locationId={locationId.Value}");
        if (start.HasValue) query.Add($"start={start.Value:yyyy-MM-dd}");
        if (end.HasValue) query.Add($"end={end.Value:yyyy-MM-dd}");
        return http.ReadAsync<StockStatement>("api/reports/statements/stock?" + string.Join("&", query), ct);
    }

    public Task<BalanceStatement> GetBalanceStatementAsync(
        string account,
        string period = "today",
        DateOnly? start = null,
        DateOnly? end = null,
        int? drawerId = null,
        int page = 1,
        CancellationToken ct = default)
    {
        var query = new List<string>
        {
            $"period={Uri.EscapeDataString(period)}",
            $"page={page}"
        };
        if (start.HasValue) query.Add($"start={start.Value:yyyy-MM-dd}");
        if (end.HasValue) query.Add($"end={end.Value:yyyy-MM-dd}");
        if (drawerId.HasValue) query.Add($"drawerId={drawerId.Value}");
        return http.ReadAsync<BalanceStatement>($"api/reports/statements/{Uri.EscapeDataString(account)}?" + string.Join("&", query), ct);
    }

    public Task<(byte[] Bytes, string FileName)> DownloadExportAsync(
        string kind,
        string? period = null,
        DateOnly? start = null,
        DateOnly? end = null,
        int? locationId = null,
        int? supplierId = null,
        int? categoryId = null,
        string? search = null,
        string? sort = null,
        string? format = null,
        int? id = null,
        bool includeVoided = false,
        IReadOnlyList<string>? columns = null,
        string? reason = null,
        CancellationToken ct = default)
    {
        var query = new List<string>();
        if (!string.IsNullOrWhiteSpace(period)) query.Add($"period={Uri.EscapeDataString(period)}");
        if (start.HasValue) query.Add($"start={start.Value:yyyy-MM-dd}");
        if (end.HasValue) query.Add($"end={end.Value:yyyy-MM-dd}");
        if (locationId.HasValue) query.Add($"locationId={locationId.Value}");
        if (supplierId.HasValue) query.Add($"supplierId={supplierId.Value}");
        if (categoryId.HasValue) query.Add($"categoryId={categoryId.Value}");
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search)}");
        if (!string.IsNullOrWhiteSpace(sort)) query.Add($"sort={Uri.EscapeDataString(sort)}");
        if (!string.IsNullOrWhiteSpace(format)) query.Add($"format={Uri.EscapeDataString(format)}");
        if (id.HasValue) query.Add($"id={id.Value}");
        if (includeVoided) query.Add("voided=true");
        if (!string.IsNullOrWhiteSpace(reason)) query.Add($"reason={Uri.EscapeDataString(reason)}");
        if (columns is { Count: > 0 })
        {
            foreach (var column in columns)
            {
                if (!string.IsNullOrWhiteSpace(column))
                {
                    query.Add($"columns={Uri.EscapeDataString(column)}");
                }
            }
        }
        var path = $"api/reports/export/{Uri.EscapeDataString(kind)}";
        if (query.Count > 0) path += "?" + string.Join("&", query);
        return http.ReadBytesAsync(path, ct);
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
