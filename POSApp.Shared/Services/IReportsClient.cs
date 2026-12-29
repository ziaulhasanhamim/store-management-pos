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
        CancellationToken ct = default);

    Task<ReportPage> GetPurchasesReportAsync(
        string? period = null,
        DateOnly? start = null,
        DateOnly? end = null,
        int page = 1,
        int pageSize = 30,
        string? search = null,
        int? locationId = null,
        CancellationToken ct = default);

    Task<CategoryPerformanceReportData> GetCategoryPerformanceAsync(
        DateOnly startDate,
        DateOnly endDate,
        int? locationId = null,
        string? search = null,
        CancellationToken ct = default);

    Task<StockLossReportPage> GetStockLossReportAsync(
        string? period = null,
        DateOnly? start = null,
        DateOnly? end = null,
        int? locationId = null,
        string? search = null,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default);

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
}
