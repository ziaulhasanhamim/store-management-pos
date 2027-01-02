using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public interface IReportsClient
{
    Task<ReportPage> GetSalesReportAsync(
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
        CancellationToken ct = default);

    Task<ReportPage> GetPurchasesReportAsync(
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
        CancellationToken ct = default);

    Task<CategoryPerformanceReportData> GetCategoryPerformanceAsync(
        DateOnly startDate,
        DateOnly endDate,
        int? locationId = null,
        int? supplierId = null,
        string? search = null,
        string? sort = null,
        CancellationToken ct = default);

    Task<StockLossReportPage> GetStockLossReportAsync(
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
        string? sort = null);

    Task<PurchaseItemsReport> GetPurchaseItemsReportAsync(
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
        CancellationToken ct = default);

    Task<StockIntelligenceReportData> GetStockIntelligenceAsync(
        int? locationId = null,
        bool forceRefresh = false,
        CancellationToken ct = default);

    Task<ProductSalesReport> GetProductSalesReportAsync(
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
        CancellationToken ct = default);

    Task<InventoryValueReport> GetInventoryValuationAsync(
        int? supplierId = null,
        int? locationId = null,
        int? categoryId = null,
        string? search = null,
        string? sort = null,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default);

    Task<ReceivingActivityReport> GetReceivingActivityAsync(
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
        CancellationToken ct = default);

    Task<SupplierSalesPerformanceReportData> GetSupplierSalesPerformanceAsync(
        DateOnly startDate,
        DateOnly endDate,
        int? locationId = null,
        int? categoryId = null,
        string? search = null,
        CancellationToken ct = default);

    Task<CustomerAnalyticsReport> GetCustomerAnalyticsAsync(
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        string? segment = null,
        string? search = null,
        string? sort = null,
        CancellationToken ct = default);

    Task<InventoryVelocityReportData> GetInventoryVelocityAsync(
        int daysThreshold = 60,
        int? locationId = null,
        int? categoryId = null,
        int? supplierId = null,
        string? search = null,
        CancellationToken ct = default);

    Task<MarginMatrixReportData> GetMarginMatrixAsync(
        DateOnly startDate,
        DateOnly endDate,
        int? locationId = null,
        string mode = "ai",
        int? categoryId = null,
        int? supplierId = null,
        string? search = null,
        CancellationToken ct = default);

    Task<SupplierOrderIntelligenceData> GetOrderIntelligenceAsync(
        int? supplierId = null,
        int? locationId = null,
        bool includeAllPurchased = false,
        bool forceRefresh = false,
        CancellationToken ct = default);

    Task<ReceivingEditorState?> GetOrderIntelligencePrefillAsync(
        int supplierId,
        int? locationId = null,
        CancellationToken ct = default);

    Task<ExpenseReportDto> GetExpensesReportAsync(
        string? period = null,
        DateOnly? start = null,
        DateOnly? end = null,
        int? locationId = null,
        int? categoryId = null,
        string? search = null,
        CancellationToken ct = default);

    Task<SalesTimingReport> GetSalesTimingAsync(
        DateOnly? start = null,
        DateOnly? end = null,
        int? locationId = null,
        CancellationToken ct = default);

    Task<OutstandingAccountsReport> GetOutstandingAccountsAsync(
        bool suppliers = false,
        bool credits = false,
        string? search = null,
        int page = 1,
        CancellationToken ct = default);

    Task<ProfitReport> GetProfitLossAsync(
        string? period = null,
        DateOnly? start = null,
        DateOnly? end = null,
        string? group = null,
        CancellationToken ct = default);

    Task<StockStatement> GetStockStatementAsync(
        int? productId = null,
        int? locationId = null,
        string period = "month",
        DateOnly? start = null,
        DateOnly? end = null,
        int page = 1,
        int pageSize = 50,
        CancellationToken ct = default);

    Task<BalanceStatement> GetBalanceStatementAsync(
        string account,
        string period = "today",
        DateOnly? start = null,
        DateOnly? end = null,
        int? drawerId = null,
        int page = 1,
        CancellationToken ct = default);

    Task<(byte[] Bytes, string FileName)> DownloadExportAsync(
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
        CancellationToken ct = default);
}
