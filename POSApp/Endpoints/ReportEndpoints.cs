using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text;
using System.Text.Json;
using POSApp.Services;

namespace POSApp.Endpoints;

public static class ReportEndpoints
{
    public static RouteGroupBuilder MapReportEndpoints(this RouteGroupBuilder group)
    {
        group.RequireAuthorization();
        group.AddEndpointFilter<StoreRequestFilter>();
        group.MapGet("/export/{kind}", ExportAsync).RequireAuthorization(AppPolicies.MakeSales);
        group.MapGet("/sales", GetSalesReportAsync).RequireAuthorization(AppPolicies.MakeSales);
        group.MapGet("/purchases", GetPurchasesReportAsync).RequireAuthorization(AppPolicies.ManageInventory);
        group.MapGet("/categories", GetCategoryPerformanceAsync).RequireAuthorization(AppPolicies.ViewFinancialReports);
        group.MapGet("/stock-loss", GetStockLossReportAsync).RequireAuthorization(AppPolicies.ManageInventory);
        group.MapGet("/purchase-items", GetPurchaseItemsReportAsync).RequireAuthorization(AppPolicies.ManageInventory);
        group.MapGet("/stock-intelligence", GetStockIntelligenceAsync).RequireAuthorization(AppPolicies.ManageInventory);
        group.MapGet("/items", GetProductSalesReportAsync).RequireAuthorization(AppPolicies.ViewFinancialReports);
        group.MapGet("/inventory", GetInventoryValuationAsync).RequireAuthorization(AppPolicies.ManageInventory);
        group.MapGet("/receiving", GetReceivingActivityAsync).RequireAuthorization(AppPolicies.ManageInventory);
        group.MapGet("/suppliers-sales", GetSupplierSalesPerformanceAsync).RequireAuthorization(AppPolicies.ViewFinancialReports);
        group.MapGet("/customers", GetCustomerAnalyticsAsync).RequireAuthorization(AppPolicies.ViewFinancialReports);
        group.MapGet("/inventory-velocity", GetInventoryVelocityAsync).RequireAuthorization(AppPolicies.ViewFinancialReports);
        group.MapGet("/margin-matrix", GetMarginMatrixAsync).RequireAuthorization(AppPolicies.ViewFinancialReports);
        group.MapGet("/order-intelligence", GetOrderIntelligenceAsync).RequireAuthorization(AppPolicies.ManageInventory);
        group.MapGet("/order-intelligence/prefill", GetOrderIntelligencePrefillAsync).RequireAuthorization(AppPolicies.ManageInventory);
        group.MapGet("/expenses", GetExpensesReportAsync).RequireAuthorization(AppPolicies.ViewFinancialReports);
        group.MapGet("/sales-timing", GetSalesTimingAsync).RequireAuthorization(AppPolicies.ViewFinancialReports);
        group.MapGet("/outstanding-accounts", GetOutstandingAccountsAsync).RequireAuthorization(AppPolicies.ViewFinancialReports);
        group.MapGet("/profit-loss", GetProfitLossAsync).RequireAuthorization(AppPolicies.ViewFinancialReports);
        group.MapGet("/statements/stock", GetStockStatementAsync).RequireAuthorization(AppPolicies.ManageInventory);
        group.MapGet("/statements/{account:regex(^(cash|bank)$)}", GetBalanceStatementAsync).RequireAuthorization(AppPolicies.ViewFinancialReports);
        return group;
    }

    public static Task<ReportPage> GetSalesReportAsync(
        string? period,
        DateOnly? start,
        DateOnly? end,
        int? page,
        int? pageSize,
        string? search,
        int? locationId,
        string? sort,
        int? supplierId,
        int? categoryId,
        string? cashier,
        string? paymentMethod,
        string? status,
        HttpContext context,
        ReportService reports) =>
        reports.ReadAsync(
            context.User,
            sales: true,
            period,
            start,
            end,
            Math.Max(1, page ?? 1),
            context.RequestAborted,
            search: search,
            sort: sort,
            locationId: locationId,
            pageSize: Math.Clamp(pageSize ?? 30, 1, 250),
            supplierId: supplierId,
            categoryId: categoryId,
            cashier: cashier,
            paymentMethod: paymentMethod,
            status: status);

    public static Task<ReportPage> GetPurchasesReportAsync(
        string? period,
        DateOnly? start,
        DateOnly? end,
        int? page,
        int? pageSize,
        string? search,
        int? locationId,
        string? sort,
        int? supplierId,
        int? categoryId,
        string? status,
        HttpContext context,
        ReportService reports) =>
        reports.ReadAsync(
            context.User,
            sales: false,
            period,
            start,
            end,
            Math.Max(1, page ?? 1),
            context.RequestAborted,
            search: search,
            sort: sort,
            locationId: locationId,
            pageSize: Math.Clamp(pageSize ?? 30, 1, 250),
            supplierId: supplierId,
            categoryId: categoryId,
            status: status);

    public static Task<CategoryPerformanceReportData> GetCategoryPerformanceAsync(
        DateOnly startDate,
        DateOnly endDate,
        int? locationId,
        int? supplierId,
        string? search,
        string? sort,
        HttpContext context,
        AnalyticsService analytics) =>
        analytics.GetCategoryPerformanceAsync(
            context.User,
            startDate,
            endDate,
            locationId,
            context.RequestAborted,
            supplierId: supplierId,
            search: search,
            sort: sort);

    public static Task<StockLossReportPage> GetStockLossReportAsync(
        string? period,
        DateOnly? start,
        DateOnly? end,
        int? locationId,
        string? reason,
        int? categoryId,
        int? supplierId,
        string? search,
        string? sort,
        int? page,
        int? pageSize,
        HttpContext context,
        ReportService reports) =>
        reports.StockLossReportAsync(
            context.User,
            period,
            start,
            end,
            locationId,
            search,
            Math.Max(1, page ?? 1),
            Math.Clamp(pageSize ?? 30, 1, 250),
            context.RequestAborted,
            supplierId: supplierId,
            categoryId: categoryId,
            reason: reason,
            sort: sort);

    public static Task<PurchaseItemsReport> GetPurchaseItemsReportAsync(
        string? period,
        DateOnly? start,
        DateOnly? end,
        int? locationId,
        int? supplierId,
        int? categoryId,
        string? search,
        string? sort,
        int? page,
        int? pageSize,
        HttpContext context,
        ReceivingReportService receiving) =>
        receiving.ItemsAsync(
            context.User,
            period,
            start,
            end,
            locationId,
            page: Math.Max(1, page ?? 1),
            ct: context.RequestAborted,
            search: search,
            sort: sort,
            pageSize: Math.Clamp(pageSize ?? 30, 1, 250),
            supplierId: supplierId,
            categoryId: categoryId);

    public static Task<StockIntelligenceReportData> GetStockIntelligenceAsync(
        int? locationId,
        bool? forceRefresh,
        HttpContext context,
        StockIntelligenceService intelligence) =>
        intelligence.GetStockIntelligenceAsync(
            context.User,
            locationId,
            forceRefresh == true,
            context.RequestAborted);

    public static Task<ProductSalesReport> GetProductSalesReportAsync(
        string? period,
        DateOnly? start,
        DateOnly? end,
        int? page,
        int? pageSize,
        string? search,
        string? sort,
        int? locationId,
        int? supplierId,
        int? categoryId,
        HttpContext context,
        ReportService reports) =>
        reports.ProductsAsync(
            context.User,
            period,
            start,
            end,
            Math.Max(1, page ?? 1),
            context.RequestAborted,
            search: search,
            sort: sort,
            locationId: locationId,
            pageSize: Math.Clamp(pageSize ?? 30, 1, 250),
            supplierId: supplierId,
            categoryId: categoryId);

    public static Task<InventoryValueReport> GetInventoryValuationAsync(
        int? supplierId,
        int? locationId,
        int? categoryId,
        string? search,
        string? sort,
        int? page,
        int? pageSize,
        HttpContext context,
        InventoryValuation valuation) =>
        valuation.ReadAsync(
            context.User,
            supplierId,
            locationId,
            search,
            Math.Max(1, page ?? 1),
            context.RequestAborted,
            sort: sort,
            pageSize: Math.Clamp(pageSize ?? 30, 1, 250),
            categoryId: categoryId);

    public static Task<ReceivingActivityReport> GetReceivingActivityAsync(
        string? period,
        DateOnly? start,
        DateOnly? end,
        int? locationId,
        int? supplierId,
        int? categoryId,
        string? search,
        string? sort,
        int? page,
        int? pageSize,
        HttpContext context,
        ReceivingReportService receiving) =>
        receiving.ReadAsync(
            context.User,
            period,
            start,
            end,
            locationId,
            Math.Max(1, page ?? 1),
            context.RequestAborted,
            search: search,
            sort: sort,
            pageSize: Math.Clamp(pageSize ?? 30, 1, 250),
            supplierId: supplierId,
            categoryId: categoryId);

    public static Task<SupplierSalesPerformanceReportData> GetSupplierSalesPerformanceAsync(
        DateOnly startDate,
        DateOnly endDate,
        int? locationId,
        int? categoryId,
        string? search,
        HttpContext context,
        AnalyticsService analytics) =>
        analytics.GetSupplierSalesPerformanceAsync(
            context.User,
            startDate,
            endDate,
            locationId,
            context.RequestAborted,
            categoryId: categoryId,
            search: search);

    public static Task<CustomerAnalyticsReport> GetCustomerAnalyticsAsync(
        DateOnly? startDate,
        DateOnly? endDate,
        string? segment,
        string? search,
        string? sort,
        HttpContext context,
        CustomerService customers) =>
        customers.GetAnalyticsAsync(
            context.User,
            startDate,
            endDate,
            segment,
            search,
            sort,
            context.RequestAborted);

    public static Task<InventoryVelocityReportData> GetInventoryVelocityAsync(
        int? daysThreshold,
        int? locationId,
        int? categoryId,
        int? supplierId,
        string? search,
        HttpContext context,
        AnalyticsService analytics) =>
        analytics.GetInventoryVelocityAsync(
            context.User,
            daysThreshold ?? 60,
            locationId,
            categoryId,
            context.RequestAborted,
            supplierId: supplierId,
            search: search);

    public static Task<MarginMatrixReportData> GetMarginMatrixAsync(
        DateOnly startDate,
        DateOnly endDate,
        int? locationId,
        string? mode,
        int? categoryId,
        int? supplierId,
        string? search,
        HttpContext context,
        AnalyticsService analytics) =>
        analytics.GetMarginMatrixAsync(
            context.User,
            startDate,
            endDate,
            locationId,
            string.IsNullOrWhiteSpace(mode) ? "ai" : mode,
            context.RequestAborted,
            categoryId: categoryId,
            supplierId: supplierId,
            search: search);

    public static Task<SupplierOrderIntelligenceData> GetOrderIntelligenceAsync(
        int? supplierId,
        int? locationId,
        bool? includeAllPurchased,
        bool? forceRefresh,
        HttpContext context,
        StockIntelligenceService intelligence) =>
        intelligence.GetSupplierOrderIntelligenceAsync(
            context.User,
            supplierId,
            locationId,
            includeAllPurchased == true,
            forceRefresh == true,
            context.RequestAborted);

    public static async Task<IResult> GetOrderIntelligencePrefillAsync(
        int supplierId,
        int? locationId,
        HttpContext context,
        StockIntelligenceService intelligence)
    {
        var prefill = await intelligence.BuildReceivingPrefillAsync(
            context.User,
            supplierId,
            locationId,
            context.RequestAborted);
        return prefill is null ? Results.NoContent() : Results.Ok(prefill);
    }

    public static Task<ExpenseReportDto> GetExpensesReportAsync(
        string? period,
        DateOnly? start,
        DateOnly? end,
        int? locationId,
        int? categoryId,
        string? search,
        HttpContext context,
        ExpenseReportService expenses) =>
        expenses.GetExpenseReportAsync(
            context.User,
            period,
            start,
            end,
            locationId,
            categoryId,
            search,
            context.RequestAborted);

    public static Task<SalesTimingReport> GetSalesTimingAsync(
        DateOnly? start,
        DateOnly? end,
        int? locationId,
        HttpContext context,
        ReportService reports) =>
        reports.SalesTimingAsync(
            context.User,
            start,
            end,
            locationId,
            context.RequestAborted);

    public static Task<OutstandingAccountsReport> GetOutstandingAccountsAsync(
        bool? suppliers,
        bool? credits,
        string? search,
        int? page,
        HttpContext context,
        ReportService reports) =>
        reports.OutstandingAccountsAsync(
            context.User,
            suppliers == true,
            credits == true,
            search,
            Math.Max(1, page ?? 1),
            context.RequestAborted);

    public static Task<ProfitReport> GetProfitLossAsync(
        string? period,
        DateOnly? start,
        DateOnly? end,
        string? group,
        HttpContext context,
        FinanceService finance) =>
        finance.ProfitAsync(
            context.User,
            period,
            start,
            end,
            group,
            context.RequestAborted);

    public static Task<StockStatement> GetStockStatementAsync(
        int? productId,
        int? locationId,
        string? period,
        DateOnly? start,
        DateOnly? end,
        int? page,
        int? pageSize,
        HttpContext context,
        StatementService statements) =>
        statements.StockAsync(
            context.User,
            productId,
            locationId,
            period ?? "month",
            start,
            end,
            Math.Max(1, page ?? 1),
            Math.Clamp(pageSize ?? 50, 1, 250),
            context.RequestAborted);

    public static Task<BalanceStatement> GetBalanceStatementAsync(
        string account,
        string? period,
        DateOnly? start,
        DateOnly? end,
        int? drawerId,
        int? page,
        HttpContext context,
        StatementService statements) =>
        statements.ReadAsync(
            context.User,
            account,
            period ?? "today",
            start,
            end,
            drawerId,
            Math.Max(1, page ?? 1),
            context.RequestAborted);

    public static async Task<IResult> ExportAsync(string kind, string? period, DateOnly? start, DateOnly? end,
        int? locationId, int? supplierId, int? categoryId, string? search, string? sort, HttpContext context, ReportService reports,
        ReceivingReportService receiving, InventoryService inventory, SupplierService suppliers,
        InventoryValuation valuation,
        string[]? columns = null,
        string? format = null,
        string? reason = null)
    {
        const int limit = 10000;
        var rows = new List<string[]>();
        ReportRange? range = null;
        int count;
        var userTime = BusinessTime.ResolveUserTimeZone(context, context.RequestServices.GetRequiredService<IConfiguration>());
        if (kind == "products")
        {
            var result = await inventory.ListAsync(context.User, search, ct: context.RequestAborted,
                locationId: locationId, pageSize: limit + 1, sort: "id", categoryId: categoryId, supplierId: supplierId);
            count = await inventory.CountAsync(context.User, search, context.RequestAborted,
                locationId: locationId, categoryId: categoryId, supplierId: supplierId);
            rows.Add(["Item ID", "Item", "Category", "Supplier", "Barcode", "Unit", "Stock", "Selling price", "Average cost", "Stock value"]);
            rows.AddRange(result.Select(item => new[] { Number(item.Id), item.Name, item.Category ?? "", item.Supplier,
                item.Barcode ?? "", item.Unit, Number(item.Stock), Number(item.Price), item.Cost is not null ? Number(item.Cost.Value) : "",
                item.Cost is not null ? Number(item.Stock * item.Cost.Value) : "" }));
            rows.Add(["TOTAL", "", "", "", "", "", "", "", "", ""]);
        }
        else if (kind == "suppliers")
        {
            var result = await suppliers.ListAsync(context.User, search, context.RequestAborted);
            count = result.Count;
            rows.Add(["Supplier ID", "Supplier", "Phone", "Opening balance", "Current balance", "Assigned stock value"]);
            rows.AddRange(result.Take(limit).Select(supplier => new[] { Number(supplier.Id), supplier.Name, supplier.Phone ?? "",
                Number(supplier.OpeningBalance), Number(supplier.Balance), Number(supplier.StockValue) }));
        }
        else if (kind == "inventory")
        {
            var data = await valuation.ReadAsync(context.User, supplierId, locationId, search, 1,
                context.RequestAborted, sort, limit + 1, categoryId);
            count = data.Count;
            rows.Add(["Item ID", "Item", "Category", "Barcode", "Default supplier", "Quantity", "Average cost", "Stock value"]);
            rows.AddRange(data.Rows.Select(item => new[] { Number(item.Id), item.Name, item.Category ?? "", item.Barcode ?? "", item.Supplier,
                Number(item.Quantity), Number(item.UnitCost), Number(item.Value) }));
            rows.Add(["TOTAL", "", "", "", "", "", "", Number(data.TotalValue)]);
        }
        else if (kind == "sales")
        {
            var data = await reports.ReadAsync(context.User, true, period, start, end,
                ct: context.RequestAborted, search: search, sort: sort, locationId: locationId, pageSize: limit,
                supplierId: supplierId, categoryId: categoryId);
            range = data.Range;
            count = data.Count;
            rows.Add(data.CanViewCosts
                ? ["Sale ID", "Receipt", "Customer", "Date", "Sales", "Paid", "Due", "Cost", "Profit"]
                : ["Sale ID", "Receipt", "Customer", "Date", "Sales", "Paid", "Due"]);
            foreach (var row in data.Rows)
            {
                string[] values = [Number(row.Id), row.Number, row.Party, userTime.Format(row.At, "yyyy-MM-dd HH:mm:ss zzz"), Number(row.Total), Number(row.Paid), Number(row.Total - row.Paid)];
                rows.Add(data.CanViewCosts ? [.. values, Number(row.Cost ?? 0), Number(row.Profit ?? 0)] : values);
            }
            string[] totals = ["TOTAL", "", "", "", Number(data.Total), Number(data.Paid), Number(data.Total - data.Paid)];
            rows.Add(data.CanViewCosts ? [.. totals, Number(data.Cost ?? 0), Number(data.Profit ?? 0)] : totals);
        }
        else if (kind == "items")
        {
            var data = await reports.ProductsAsync(context.User, period, start, end,
                ct: context.RequestAborted, search: search, sort: sort, locationId: locationId, pageSize: limit,
                supplierId: supplierId, categoryId: categoryId);
            range = data.Range;
            count = data.Count;
            rows.Add(["Item ID", "Item", "Category", "Supplier", "Barcode", "Unit", "Net quantity", "Average cost", "Cost", "Subtotal", "Discount", "Sales", "Profit"]);
            rows.AddRange(data.Rows.Select(row => new[] { Number(row.ProductId), row.Name, row.Category ?? "", row.Supplier ?? "", row.Barcode, row.Unit,
                Number(row.Quantity), row.AverageCost is not null ? Number(row.AverageCost.Value) : "", Number(row.Cost), Number(row.Subtotal),
                Number(row.Discount), Number(row.Total), Number(row.Profit) }));
            rows.Add(["TOTAL", "", "", "", "", "", "", "", Number(data.Cost), Number(data.Subtotal), Number(data.Discount), Number(data.Total), Number(data.Profit)]);
        }
        else if (kind == "receiving")
        {
            var data = await receiving.ReadAsync(context.User, period, start, end,
                locationId, ct: context.RequestAborted, search: search, sort: sort, pageSize: limit,
                supplierId: supplierId, categoryId: categoryId);
            range = data.Range;
            count = data.Count;
            rows.Add(["ID", "Type", "Date", "Item", "Barcode", "From", "To", "Quantity", "Unit cost", "Value"]);
            foreach (var row in data.Rows)
            {
                if (row.Items.Count > 0)
                {
                    foreach (var item in row.Items)
                    {
                        rows.Add([Number(row.Id), row.IsTransfer ? "Transfer" : "Purchase",
                            userTime.Format(row.At, "yyyy-MM-dd HH:mm:ss zzz"), item.Product, item.Barcode ?? "", row.Source, row.Destination,
                            Number(item.Quantity), Number(item.UnitCost), Number(item.Value)]);
                    }
                }
                else
                {
                    rows.Add([Number(row.Id), row.IsTransfer ? "Transfer" : "Purchase",
                        userTime.Format(row.At, "yyyy-MM-dd HH:mm:ss zzz"), row.Product, row.Barcode ?? "", row.Source, row.Destination,
                        Number(row.Quantity), Number(row.UnitCost), Number(row.Value)]);
                }
            }
            rows.Add(["TOTAL", "", "", "", "", "", "", "", "", Number(data.NetValue)]);
        }
        else if (kind == "purchase-items")
        {
            var data = await receiving.ItemsAsync(context.User, period, start, end,
                locationId, page: 1, ct: context.RequestAborted, search: search, sort: sort, pageSize: limit,
                supplierId: supplierId, categoryId: categoryId);
            range = data.Range;
            count = data.Count;
            rows.Add(["Item ID", "Item", "Category", "Suppliers", "Barcode", "Unit", "Receipts", "Purchased Qty", "Returned Qty", "Net Qty", "Avg Unit Cost", "Purchased Value", "Returned Value", "Net Purchase Value", "Last Purchased"]);
            rows.AddRange(data.Rows.Select(row => new[]
            {
                Number(row.ProductId),
                row.Name,
                row.Category ?? "",
                string.Join("; ", row.Suppliers),
                row.Barcode,
                row.Unit,
                Number(row.ReceiptCount),
                Number(row.PurchasedQuantity),
                Number(row.ReturnedQuantity),
                Number(row.NetQuantity),
                row.AverageUnitCost is not null ? Number(row.AverageUnitCost.Value) : "",
                Number(row.PurchasedValue),
                Number(row.ReturnedValue),
                Number(row.NetValue),
                userTime.Format(row.LastPurchasedAt, "yyyy-MM-dd HH:mm:ss zzz")
            }));
            rows.Add(["TOTAL", $"{data.Count} items", "", $"{data.DistinctSuppliers} suppliers", "", "",
                Number(data.TotalReceipts),
                Number(data.TotalPurchasedQuantity),
                Number(data.TotalReturnedQuantity),
                Number(data.TotalNetQuantity),
                "",
                Number(data.TotalPurchasedValue),
                Number(data.TotalReturnedValue),
                Number(data.TotalNetValue),
                ""]);
        }
        else if (kind == "stock-loss")
        {
            var data = await reports.StockLossReportAsync(context.User, period, start, end,
                locationId, search: search, page: 1, pageSize: limit, ct: context.RequestAborted,
                supplierId: supplierId, categoryId: categoryId, reason: reason);
            range = data.Range;
            count = data.Rows.Count;
            rows.Add(["Date", "Location", "Item ID", "Item", "Category", "Supplier", "Barcode", "Unit", "Reason", "Quantity Lost", "Unit Cost", "Total Financial Loss", "Notes"]);
            rows.AddRange(data.Rows.Select(row => new[] {
                userTime.Format(row.OccurredAt, "yyyy-MM-dd HH:mm:ss zzz"), row.LocationName, Number(row.ProductId), row.ProductName,
                row.Category ?? "", row.Supplier ?? "", row.Barcode ?? "", row.Unit, row.Reason, Number(row.Quantity), Number(row.UnitCost),
                Number(row.TotalLoss), row.Notes ?? ""
            }));
            rows.Add(["TOTAL", "", "", "", "", "", "", "", "", Number(data.TotalQuantity), "", Number(data.TotalFinancialLoss), ""]);
        }
        else if (kind == "categories")
        {
            var analytics = context.RequestServices.GetRequiredService<AnalyticsService>();
            var config = context.RequestServices.GetRequiredService<IConfiguration>();
            var zone = AccountingCalendar.Zone(config);
            range = ReportService.ResolveRange(period, start, end, zone, DateTimeOffset.UtcNow);
            var data = await analytics.GetCategoryPerformanceAsync(context.User, range.Start, range.End, locationId, context.RequestAborted, supplierId, search, sort);
            count = data.Categories.Count;
            if (data.CanViewCosts)
            {
                rows.Add(["Category ID", "Category Name", "Purchased Products", "Purchased Units", "Returned Units", "Net Purchased Units", "Purchased Value", "Sold Products", "Units Sold", "Net Qty Flow", "Sell-Through %", "Total Revenue", "Wholesale Sold (Cost)", "Net Stock In", "Gross Profit", "Margin %", "Revenue Share %", "Top Product"]);
                rows.AddRange(data.Categories.Select(c => new[] {
                    Number(c.CategoryId),
                    c.CategoryName,
                    Number(c.PurchasedProductCount),
                    Number(c.PurchasedUnits),
                    Number(c.ReturnedToSupplierUnits),
                    Number(c.NetPurchasedUnits),
                    Number(c.PurchasedValue),
                    Number(c.ProductCount),
                    Number(c.UnitsSold),
                    Number(c.NetUnitsFlow),
                    c.SellThroughPercent is not null ? Number(c.SellThroughPercent.Value) : "",
                    Number(c.TotalRevenue),
                    Number(c.TotalCost),
                    Number(c.NetValueFlow),
                    Number(c.GrossProfit),
                    Number(c.MarginPercent),
                    Number(c.RevenueSharePercent),
                    c.TopProductName
                }));
                var totalSellThrough = data.TotalNetPurchasedUnits > 0
                    ? Number(decimal.Round(data.TotalUnitsSold / data.TotalNetPurchasedUnits * 100m, 1, MidpointRounding.AwayFromZero))
                    : "";
                rows.Add(["TOTAL", $"{data.Categories.Count} categories",
                    Number(data.Categories.Sum(c => c.PurchasedProductCount)),
                    Number(data.TotalPurchasedUnits),
                    Number(data.TotalReturnedToSupplierUnits),
                    Number(data.TotalNetPurchasedUnits),
                    Number(data.TotalPurchasedValue),
                    Number(data.Categories.Sum(c => c.ProductCount)),
                    Number(data.TotalUnitsSold),
                    Number(data.NetUnitsFlow),
                    totalSellThrough,
                    Number(data.TotalRevenue),
                    Number(data.TotalCost),
                    Number(data.NetValueFlow),
                    Number(data.TotalProfit),
                    Number(data.OverallMarginPercent),
                    data.TotalRevenue > 0 ? "100.0" : "0.0",
                    ""]);
            }
            else
            {
                rows.Add(["Category ID", "Category Name", "Purchased Products", "Purchased Units", "Returned Units", "Net Purchased Units", "Sold Products", "Units Sold", "Net Qty Flow", "Sell-Through %", "Total Revenue", "Revenue Share %", "Top Product"]);
                rows.AddRange(data.Categories.Select(c => new[] {
                    Number(c.CategoryId),
                    c.CategoryName,
                    Number(c.PurchasedProductCount),
                    Number(c.PurchasedUnits),
                    Number(c.ReturnedToSupplierUnits),
                    Number(c.NetPurchasedUnits),
                    Number(c.ProductCount),
                    Number(c.UnitsSold),
                    Number(c.NetUnitsFlow),
                    c.SellThroughPercent is not null ? Number(c.SellThroughPercent.Value) : "",
                    Number(c.TotalRevenue),
                    Number(c.RevenueSharePercent),
                    c.TopProductName
                }));
                var totalSellThrough = data.TotalNetPurchasedUnits > 0
                    ? Number(decimal.Round(data.TotalUnitsSold / data.TotalNetPurchasedUnits * 100m, 1, MidpointRounding.AwayFromZero))
                    : "";
                rows.Add(["TOTAL", $"{data.Categories.Count} categories",
                    Number(data.Categories.Sum(c => c.PurchasedProductCount)),
                    Number(data.TotalPurchasedUnits),
                    Number(data.TotalReturnedToSupplierUnits),
                    Number(data.TotalNetPurchasedUnits),
                    Number(data.Categories.Sum(c => c.ProductCount)),
                    Number(data.TotalUnitsSold),
                    Number(data.NetUnitsFlow),
                    totalSellThrough,
                    Number(data.TotalRevenue),
                    data.TotalRevenue > 0 ? "100.0" : "0.0",
                    ""]);
            }
        }
        else if (kind == "suppliers-sales")
        {
            var analytics = context.RequestServices.GetRequiredService<AnalyticsService>();
            var config = context.RequestServices.GetRequiredService<IConfiguration>();
            var zone = AccountingCalendar.Zone(config);
            range = ReportService.ResolveRange(period, start, end, zone, DateTimeOffset.UtcNow);
            var data = await analytics.GetSupplierSalesPerformanceAsync(context.User, range.Start, range.End, locationId, context.RequestAborted, categoryId, search);
            count = data.Suppliers.Count;
            rows.Add(["Supplier ID", "Supplier Name", "Distinct Items Sold", "Units Sold", "Total Revenue", "Total Cost", "Gross Profit", "Margin %", "Stock Units", "Stock Value"]);
            rows.AddRange(data.Suppliers.Select(s => new[] {
                Number(s.SupplierId),
                s.SupplierName,
                Number(s.ProductsSoldDistinct),
                Number(s.UnitsSold),
                Number(s.TotalRevenue),
                Number(s.TotalCost),
                Number(s.GrossProfit),
                Number(s.MarginPercent),
                Number(s.CurrentStockUnits),
                Number(s.CurrentStockValue)
            }));
            rows.Add(["TOTAL", $"{data.Suppliers.Count} suppliers",
                Number(data.Suppliers.Sum(s => s.ProductsSoldDistinct)),
                Number(data.Suppliers.Sum(s => s.UnitsSold)),
                Number(data.TotalRevenue),
                Number(data.Suppliers.Sum(s => s.TotalCost)),
                Number(data.TotalProfit),
                data.TotalRevenue > 0 ? Number(decimal.Round(data.TotalProfit / data.TotalRevenue * 100, 1)) : "0",
                Number(data.Suppliers.Sum(s => s.CurrentStockUnits)),
                Number(data.TotalStockValue)]);
        }
        else if (kind == "inventory-velocity")
        {
            var analytics = context.RequestServices.GetRequiredService<AnalyticsService>();
            int threshold = int.TryParse(context.Request.Query["daysThreshold"], out var t) ? t : 60;
            int? catId = categoryId ?? (int.TryParse(context.Request.Query["categoryId"], out var cid) ? cid : null);
            var data = await analytics.GetInventoryVelocityAsync(context.User, threshold, locationId, catId, context.RequestAborted, supplierId, search);
            count = data.Items.Count;
            rows.Add(["Product ID", "Product Name", "Barcode", "Category", "Supplier", "Stock Qty", "Cost Price", "Selling Price", "Tied-Up Capital", "Last Sold Date", "Days Since Last Sale", "Units Sold in Period", "Velocity Tier"]);
            rows.AddRange(data.Items.Select(item => new[] {
                Number(item.ProductId),
                item.ProductName,
                item.Barcode ?? "",
                item.CategoryName,
                item.SupplierName,
                Number(item.QuantityOnHand),
                Number(item.CostPrice),
                Number(item.SellingPrice),
                Number(item.TiedUpCapital),
                item.LastSoldDate?.ToString("yyyy-MM-dd") ?? "Never",
                Number(item.DaysSinceLastSale),
                Number(item.UnitsSoldPeriod),
                item.Tier.ToString()
            }));
            rows.Add(["TOTAL", $"{data.Items.Count} products", "", "", "",
                Number(data.Items.Sum(i => i.QuantityOnHand)),
                "", "",
                Number(data.Items.Sum(i => i.TiedUpCapital)),
                "", "", "",
                $"Dead: {Number(data.TotalDeadStockCapital)}"]);
        }
        else if (kind == "margin-matrix")
        {
            var analytics = context.RequestServices.GetRequiredService<AnalyticsService>();
            var config = context.RequestServices.GetRequiredService<IConfiguration>();
            var zone = AccountingCalendar.Zone(config);
            range = ReportService.ResolveRange(period, start, end, zone, DateTimeOffset.UtcNow);
            var mode = context.Request.Query["mode"].ToString();
            if (string.IsNullOrEmpty(mode)) mode = "ai";
            var quadrant = context.Request.Query["quadrant"].ToString();
            var data = await analytics.GetMarginMatrixAsync(context.User, range.Start, range.End, locationId, mode, context.RequestAborted, categoryId, supplierId, search);
            var filtered = string.IsNullOrEmpty(quadrant)
                ? data.Items
                : data.Items.Where(i => i.Quadrant.ToString().Equals(quadrant, StringComparison.OrdinalIgnoreCase)).ToList();
            count = filtered.Count;
            rows.Add(["Product ID", "Product Name", "Category", "Supplier", "Units Sold", "Total Revenue", "Total Cost", "Gross Profit", "Margin %", "Quadrant", "Forecast Units", "Forecast Margin %", "Trend Status"]);
            rows.AddRange(filtered.Select(item => new[] {
                Number(item.ProductId),
                item.ProductName,
                item.CategoryName,
                item.SupplierName ?? "",
                Number(item.UnitsSold),
                Number(item.TotalRevenue),
                Number(item.TotalCost),
                Number(item.TotalProfit),
                Number(item.MarginPercent),
                item.Quadrant.ToString(),
                Number(item.ForecastUnitsSold),
                Number(item.ForecastMarginPercent),
                item.TrendStatus.ToString()
            }));
            rows.Add(["TOTAL", $"{filtered.Count} products", "", "",
                Number(filtered.Sum(i => i.UnitsSold)),
                Number(filtered.Sum(i => i.TotalRevenue)),
                Number(filtered.Sum(i => i.TotalCost)),
                Number(filtered.Sum(i => i.TotalProfit)),
                filtered.Sum(i => i.TotalRevenue) > 0 ? Number(decimal.Round(filtered.Sum(i => i.TotalProfit) / filtered.Sum(i => i.TotalRevenue) * 100, 1)) : "0",
                "", "", "", ""]);
        }
        else if (kind == "expenses")
        {
            var expenseReportService = context.RequestServices.GetRequiredService<ExpenseReportService>();
            var catId = categoryId ?? (int.TryParse(context.Request.Query["categoryId"], out var cid) ? (int?)cid : null);
            var expenseCsv = await expenseReportService.ExportCsvAsync(context.User, period, start, end, locationId, catId, search, context.RequestAborted);
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(expenseCsv)).ToArray(),
                "text/csv; charset=utf-8", $"expense-report-{period ?? "custom"}-{DateTime.UtcNow:yyyyMMddHHmmss}.csv");
        }
        else if (kind == "stock-intelligence")
        {
            var intelligence = context.RequestServices.GetRequiredService<StockIntelligenceService>();
            var data = await intelligence.GetStockIntelligenceAsync(context.User, locationId, false, context.RequestAborted);
            var catName = categoryId.HasValue ? data.Categories.FirstOrDefault(c => c.Id == categoryId.Value)?.Name : null;
            var supName = supplierId.HasValue ? data.Suppliers.FirstOrDefault(s => s.Id == supplierId.Value)?.Name : null;
            var tokens = ReportSearch.Parse(search);
            var filteredItems = data.Items
                .Where(i => (catName is null || string.Equals(i.CategoryName, catName, StringComparison.OrdinalIgnoreCase))
                    && (supName is null || string.Equals(i.SupplierName, supName, StringComparison.OrdinalIgnoreCase)))
                .Where(i =>
                {
                    foreach (var token in tokens)
                    {
                        var id = ReportSearch.TryParseId(token.Value);
                        var matched = token.Field switch
                        {
                            "id" => i.ProductId == id,
                            "supplier" => ReportSearch.Contains(i.SupplierName, token.Value),
                            "category" => ReportSearch.Contains(i.CategoryName, token.Value),
                            "barcode" => ReportSearch.Contains(i.Barcode, token.Value),
                            "product" => ReportSearch.Contains(i.ProductName, token.Value),
                            _ => i.ProductId == id
                                || ReportSearch.Contains(i.ProductName, token.Value)
                                || ReportSearch.Contains(i.Barcode, token.Value)
                                || ReportSearch.Contains(i.CategoryName, token.Value)
                                || ReportSearch.Contains(i.SupplierName, token.Value)
                        };
                        if (!matched) return false;
                    }
                    return true;
                })
                .ToList();
            count = filteredItems.Count;
            rows.Add([
                "Product ID", "Product Name", "Barcode", "Category", "Supplier",
                "Current Stock", "Cost Price", "Realized Selling Price", "Realized Margin %",
                "Realized Unit Profit", "Total Units Sold", "Total Revenue", "Total Profit",
                "Daily Velocity", "Days Of Supply", "Days Since Last Sale", "Tied Up Capital",
                "Lifetime Gross Profit / Current Stock Cost", "Profit Per Tk Invested", "Role Segment", "Reorder Urgency",
                "Recommended Order Qty", "Estimated Order Cost", "Potential Gross Profit at Historical Unit Margin", "Is Dead Stock",
                "Sold Last 30 Days", "Sold Last 90 Days", "Lifetime Units Received", "Lifetime Units Returned to Supplier",
                "Receipt Count", "Units on Order", "Tracked Trading Days", "Stockout Trading Days",
                "Current Stockout Trading Days", "Forecast Next 30 Trading Days", "Forecast Method",
                "Weekly Backtest Error (Units)", "Lead Time Days", "Lead Time Samples", "Target Stock"
            ]);
            rows.AddRange(filteredItems.Take(limit).Select(i => new[]
            {
                Number(i.ProductId), i.ProductName, i.Barcode ?? "", i.CategoryName, i.SupplierName,
                Number(i.CurrentStock), Number(i.CostPrice), Number(i.RealizedAvgPrice), Number(i.RealizedMarginPercent),
                Number(i.RealizedUnitProfit), Number(i.TotalUnitsSold), Number(i.TotalRevenue), Number(i.TotalGrossProfit),
                Number(i.DailyVelocity), Number(i.DaysOfSupply), i.DaysSinceLastSale.ToString(), Number(i.TiedUpCapital),
                Number(i.Gmroi), Number(i.ProfitPerInvestmentTk), i.Segment.ToString(), i.ReorderUrgency.ToString(),
                Number(i.RecommendedOrderQty), Number(i.EstimatedOrderCost), Number(i.ExpectedProfitReturn),
                i.IsDeadStock ? "Yes" : "No",
                Number(i.UnitsSoldLast30Days), Number(i.UnitsSoldLast90Days), Number(i.UnitsReceived),
                Number(i.UnitsReturnedToSupplier), Number(i.ReceiptCount), Number(i.UnitsOnOrder),
                Number(i.ObservedTradingDays), Number(i.StockoutDays), Number(i.CurrentStockoutDays),
                Number(i.ForecastUnitsNext30TradingDays), i.ForecastMethod,
                i.ForecastWeeklyError is { } error ? Number(error) : "", Number(i.LeadTimeDays),
                Number(i.LeadTimeSamples), Number(i.TargetStock)
            }));
        }
        else if (kind == "order-intelligence")
        {
            var intelligence = context.RequestServices.GetRequiredService<StockIntelligenceService>();
            var showAll = context.Request.Query.TryGetValue("showAll", out var sVal) && bool.TryParse(sVal, out var bVal) && bVal;
            var orderData = await intelligence.GetSupplierOrderIntelligenceAsync(
                context.User, supplierId, locationId, showAll, false, context.RequestAborted);
            var tokens = ReportSearch.Parse(search);
            var filteredItems = orderData.Items.Where(x =>
            {
                foreach (var token in tokens)
                {
                    var id = ReportSearch.TryParseId(token.Value);
                    var matched = token.Field switch
                    {
                        "id" => x.ProductId == id,
                        "category" => ReportSearch.Contains(x.CategoryName, token.Value),
                        "barcode" => ReportSearch.Contains(x.Barcode, token.Value),
                        "product" => ReportSearch.Contains(x.ProductName, token.Value),
                        _ => x.ProductId == id
                            || ReportSearch.Contains(x.ProductName, token.Value)
                            || ReportSearch.Contains(x.Barcode, token.Value)
                            || ReportSearch.Contains(x.CategoryName, token.Value)
                    };
                    if (!matched) return false;
                }
                return true;
            }).ToList();
            count = filteredItems.Count;
            rows.Add([
                "Product ID", "Product Name", "Barcode", "Category", "Unit",
                "Supplier", "Supplier Receipts", "Units Purchased From Supplier", "Units Returned To Supplier",
                "Return Rate %", "Last Purchased Date", "Typical Order Qty", "Supplier Share %",
                "Last Supplier Unit Cost", "Avg Supplier Unit Cost", "Cheaper Alternate Supplier", "Cheaper Unit Cost",
                "Sold Last 30 Days", "Sold Last 90 Days", "Daily Velocity", "Current Stock", "Days of Supply",
                "Predicted Cover Days", "Target Stock", "Recommended Order Qty", "Estimated Line Cost", "Expected Profit Return",
                "Priority", "Reason"
            ]);
            rows.AddRange(filteredItems.Take(limit).Select(i => new[]
            {
                Number(i.ProductId), i.ProductName, i.Barcode ?? "", i.CategoryName, i.Unit,
                orderData.SupplierName ?? "", Number(i.SupplierReceiptCount), Number(i.TotalUnitsPurchasedFromSupplier),
                Number(i.UnitsReturnedToSupplier), Number(i.SupplierReturnRatePercent), i.LastPurchasedDate.ToString("yyyy-MM-dd"),
                Number(i.MedianOrderQtyFromSupplier), Number(i.SupplierSharePercent),
                orderData.CanSeeCost ? Number(i.LastUnitCostFromSupplier) : "",
                orderData.CanSeeCost ? Number(i.AvgUnitCostFromSupplier) : "",
                i.CheaperAlternateSupplierName ?? "",
                orderData.CanSeeCost && i.CheaperAlternateUnitCost.HasValue ? Number(i.CheaperAlternateUnitCost.Value) : "",
                Number(i.UnitsSoldLast30Days), Number(i.UnitsSoldLast90Days), Number(i.DailyVelocity),
                Number(i.CurrentStock), Number(i.DaysOfSupply), Number(i.PredictedCoverDays), Number(i.TargetStock),
                Number(i.RecommendedOrderQty),
                orderData.CanSeeCost ? Number(i.EstimatedLineCost) : "",
                orderData.CanSeeCost ? Number(i.ExpectedProfitReturn) : "",
                i.Priority.ToString(), i.RecommendationReason
            }));
        }
        else if (kind == "customer-ledger")
        {
            var ledgerService = context.RequestServices.GetRequiredService<LedgerService>();
            var id = context.Request.Query.TryGetValue("id", out var idVal) && int.TryParse(idVal, out var cid) ? cid : 0;
            var voided = context.Request.Query.TryGetValue("voided", out var vVal) && bool.TryParse(vVal, out var v) && v;
            var data = await ledgerService.ReadCustomerLedgerAsync(context.User, id, period, start, end, voided, context.RequestAborted);
            range = new ReportRange(data.Start, data.End, DateTimeOffset.MinValue, DateTimeOffset.MaxValue);
            count = data.Entries.Count;
            rows.Add(["Date", "Subject", "Reference", "In (Debit)", "Out (Credit)", "Balance", "Remarks"]);
            rows.Add([data.Start.ToString("yyyy-MM-dd"), "Opening Balance", "", "", "", Number(data.OpeningBalance), "Brought forward"]);
            rows.AddRange(data.Entries.Select(e => new[]
            {
                e.Date.ToBusinessTime(context.RequestServices.GetRequiredService<IConfiguration>()).ToString("yyyy-MM-dd HH:mm"),
                e.Subject + (e.IsVoided ? " [VOIDED]" : ""),
                e.Reference ?? "",
                e.Debit.HasValue ? Number(e.Debit.Value) : "",
                e.Credit.HasValue ? Number(e.Credit.Value) : "",
                Number(e.Balance),
                e.Remarks ?? ""
            }));
            rows.Add(["TOTAL", "", "", Number(data.TotalDebit), Number(data.TotalCredit), Number(data.ClosingBalance), ""]);
        }
        else if (kind == "supplier-ledger")
        {
            var ledgerService = context.RequestServices.GetRequiredService<LedgerService>();
            var id = context.Request.Query.TryGetValue("id", out var idVal) && int.TryParse(idVal, out var sid) ? sid : 0;
            var voided = context.Request.Query.TryGetValue("voided", out var vVal) && bool.TryParse(vVal, out var v) && v;
            var data = await ledgerService.ReadSupplierLedgerAsync(context.User, id, period, start, end, voided, context.RequestAborted);
            range = new ReportRange(data.Start, data.End, DateTimeOffset.MinValue, DateTimeOffset.MaxValue);
            count = data.Entries.Count;
            rows.Add(["Date", "Subject", "Reference", "In (Debit)", "Out (Credit)", "Balance", "Remarks"]);
            rows.Add([data.Start.ToString("yyyy-MM-dd"), "Opening Balance", "", "", "", Number(data.OpeningBalance), "Brought forward"]);
            rows.AddRange(data.Entries.Select(e => new[]
            {
                e.Date.ToBusinessTime(context.RequestServices.GetRequiredService<IConfiguration>()).ToString("yyyy-MM-dd HH:mm"),
                e.Subject + (e.IsVoided ? " [VOIDED]" : ""),
                e.Reference ?? "",
                e.Debit.HasValue ? Number(e.Debit.Value) : "",
                e.Credit.HasValue ? Number(e.Credit.Value) : "",
                Number(e.Balance),
                e.Remarks ?? ""
            }));
            rows.Add(["TOTAL", "", "", Number(data.TotalDebit), Number(data.TotalCredit), Number(data.ClosingBalance), ""]);
        }
        else
        {
            return Results.NotFound();
        }
        if (count > limit)
        {
            throw new ValidationException("This export exceeds 10,000 rows. Choose a shorter date range or a more specific search.");
        }
        var hasTotals = rows.Count > 1 && rows[^1].Length > 0 && string.Equals(rows[^1][0], "TOTAL", StringComparison.OrdinalIgnoreCase);
        if (columns is { Length: > 0 } && rows.Count > 0)
        {
            var selected = columns.ToHashSet(StringComparer.Ordinal);
            var indexes = rows[0].Select((header, index) => (header, index))
                .Where(column => selected.Contains(column.header))
                .Select(column => column.index)
                .ToArray();
            if (indexes.Length > 0)
            {
                rows = rows.Select(row => indexes
                    .Where(index => index < row.Length)
                    .Select(index => row[index])
                    .ToArray()).ToList();
            }
        }
        context.Response.Headers.CacheControl = "no-store";
        var fileDate = userTime.Today().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (string.Equals(format, "json", StringComparison.OrdinalIgnoreCase))
        {
            var headers = rows.Count > 0 ? rows[0] : [];
            var dataEnd = hasTotals ? rows.Count - 1 : rows.Count;
            var jsonRows = new List<Dictionary<string, string>>(Math.Max(0, dataEnd - 1));
            for (var r = 1; r < dataEnd; r++)
            {
                var obj = new Dictionary<string, string>(headers.Length, StringComparer.Ordinal);
                for (var c = 0; c < headers.Length; c++)
                {
                    obj[headers[c]] = c < rows[r].Length ? rows[r][c] : "";
                }
                jsonRows.Add(obj);
            }
            Dictionary<string, string>? totals = null;
            if (hasTotals)
            {
                totals = new Dictionary<string, string>(headers.Length, StringComparer.Ordinal);
                var last = rows[^1];
                for (var c = 0; c < headers.Length; c++)
                {
                    totals[headers[c]] = c < last.Length ? last[c] : "";
                }
            }
            var payload = new
            {
                report = kind,
                generatedAt = userTime.Format(DateTimeOffset.UtcNow, "yyyy-MM-dd HH:mm:ss zzz"),
                range = range is null ? null : new { start = range.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), end = range.End.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
                count = jsonRows.Count,
                columns = headers,
                rows = jsonRows,
                totals
            };
            var jsonName = range is null
                ? $"pos-{kind}-{fileDate}.json"
                : $"pos-{kind}-{range.Start:yyyy-MM-dd}-{range.End:yyyy-MM-dd}.json";
            return Results.File(JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions),
                "application/json; charset=utf-8", jsonName);
        }
        var csv = string.Join("\r\n", rows.Select(row => string.Join(',', row.Select(Escape))));
        var fileName = range is null
            ? $"pos-{kind}-{fileDate}.csv"
            : $"pos-{kind}-{range.Start:yyyy-MM-dd}-{range.End:yyyy-MM-dd}.csv";
        return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(csv)).ToArray(),
            "text/csv; charset=utf-8", fileName);
    }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static string Number(decimal value) => value.ToString("0.####################", CultureInfo.InvariantCulture);

    private static string Escape(string value)
    {
        // Prevent names/notes being interpreted as spreadsheet formulas.
        if (value.Length > 0 && "=+@\t\r".Contains(value[0]))
        {
            value = "'" + value;
        }
        if (value.StartsWith('-') && !decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out _))
        {
            value = "'" + value;
        }
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
