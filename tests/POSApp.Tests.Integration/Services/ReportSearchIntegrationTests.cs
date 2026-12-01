using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using POSApp.Client.DTOs;
using POSApp.Client.Enums;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using POSApp.Services;
using POSApp.Tests.Integration.Infrastructure;

namespace POSApp.Tests.Integration.Services;

public class ReportSearchIntegrationTests : PosIntegrationTestBase
{
    private sealed record SeededReportData(
        int AudioCategoryId,
        int WatchesCategoryId,
        int AlphaSupplierId,
        int BetaSupplierId,
        int AudioProductId,
        int WatchProductId);

    private async Task<SeededReportData> SeedDataAsync()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var adjustments = scope.ServiceProvider.GetRequiredService<StockAdjustmentService>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var today = AccountingCalendar.Today(config);

        var audioCategory = new Category { Name = "Audio Gear", NormalizedName = "AUDIO GEAR" };
        var watchCategory = new Category { Name = "Smart Watches", NormalizedName = "SMART WATCHES" };
        db.Categories.AddRange(audioCategory, watchCategory);

        var alphaSupplier = new Supplier { Name = "Alpha Supply", NormalizedName = "ALPHA SUPPLY" };
        var betaSupplier = new Supplier { Name = "Beta Tech", NormalizedName = "BETA TECH" };
        db.Suppliers.AddRange(alphaSupplier, betaSupplier);
        await db.SaveChangesAsync();

        var audioProductId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "Alpha Studio Mic",
            Barcode = "MIC-100",
            Unit = "piece",
            CostPrice = 500m,
            SellingPrice = 800m,
            SupplierId = alphaSupplier.Id,
            CategoryId = audioCategory.Id
        });

        var watchProductId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "Beta Chrono Watch",
            Barcode = "WCH-200",
            Unit = "piece",
            CostPrice = 1000m,
            SellingPrice = 1500m,
            SupplierId = betaSupplier.Id,
            CategoryId = watchCategory.Id
        });

        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            RequestId: Guid.NewGuid(),
            SupplierId: alphaSupplier.Id,
            LocationId: 1,
            Lines: [new ReceiveLine(audioProductId, 10m, 500m)],
            Payment: 5000m,
            Method: PaymentMethod.Cash,
            Invoice: "INV-ALPHA-1",
            Notes: "Alpha audio shipment"));

        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            RequestId: Guid.NewGuid(),
            SupplierId: betaSupplier.Id,
            LocationId: 1,
            Lines: [new ReceiveLine(watchProductId, 10m, 1000m)],
            Payment: 10000m,
            Method: PaymentMethod.BankTransfer,
            Invoice: "INV-BETA-2",
            Notes: "Beta watch shipment"));

        await sales.SaveAsync(SalesUser, new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: 1,
            Lines: [new SalesLine(audioProductId, 2m, 800m)],
            Discount: 0m,
            Payment: 1600m,
            Method: PaymentMethod.Cash,
            Notes: "Audio sale"), complete: true);

        await sales.SaveAsync(SalesUser, new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: 1,
            Lines: [new SalesLine(watchProductId, 1m, 1500m)],
            Discount: 0m,
            Payment: 1500m,
            Method: PaymentMethod.MobileWallet,
            Notes: "Watch bkash sale"), complete: true);

        await adjustments.CreateAsync(AdminUser, new StockAdjustmentCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            Date: today,
            Notes: "Damaged microphone",
            Items:
            [
                new StockAdjustmentEntry(audioProductId, Quantity: -1m, UnitCost: 500m)
                {
                    Reason = StockAdjustmentReason.Damaged
                }
            ]));

        return new SeededReportData(
            audioCategory.Id,
            watchCategory.Id,
            alphaSupplier.Id,
            betaSupplier.Id,
            audioProductId,
            watchProductId);
    }

    [Test]
    public async Task SalesAndItemsReports_FilterBySupplierCategoryAndFieldTokens()
    {
        var data = await SeedDataAsync();

        await using var scope = CreateScope();
        var reports = scope.ServiceProvider.GetRequiredService<ReportService>();

        var salesBySupplierSearch = await reports.ReadAsync(
            AdminUser, sales: true, period: "today", start: null, end: null, page: 1,
            search: "sup:\"Beta Tech\"", locationId: null, pageSize: 30);
        await salesBySupplierSearch.Count.Should().BeEqualTo(1);
        await salesBySupplierSearch.Total.Should().BeEqualTo(1500m);

        var salesByCategoryFilter = await reports.ReadAsync(
            AdminUser, sales: true, period: "today", start: null, end: null, page: 1,
            search: null, locationId: null, pageSize: 30, supplierId: null, categoryId: data.AudioCategoryId);
        await salesByCategoryFilter.Count.Should().BeEqualTo(1);
        await salesByCategoryFilter.Total.Should().BeEqualTo(1600m);

        var salesByPaymentAlias = await reports.ReadAsync(
            AdminUser, sales: true, period: "today", start: null, end: null, page: 1,
            search: "bkash", locationId: null, pageSize: 30);
        await salesByPaymentAlias.Count.Should().BeEqualTo(1);
        await salesByPaymentAlias.Total.Should().BeEqualTo(1500m);

        var itemsByCategoryToken = await reports.ProductsAsync(
            AdminUser, period: "today", start: null, end: null, page: 1,
            search: "cat:Audio", locationId: null, pageSize: 30);
        await itemsByCategoryToken.Rows.Count.Should().BeEqualTo(1);
        await itemsByCategoryToken.Rows[0].ProductId.Should().BeEqualTo(data.AudioProductId);
        await itemsByCategoryToken.Rows[0].Category.Should().BeEqualTo("Audio Gear");
        await itemsByCategoryToken.Rows[0].Supplier.Should().BeEqualTo("Alpha Supply");

        var itemsBySupplierId = await reports.ProductsAsync(
            AdminUser, period: "today", start: null, end: null, page: 1,
            search: null, locationId: null, pageSize: 30, supplierId: data.BetaSupplierId);
        await itemsBySupplierId.Rows.Count.Should().BeEqualTo(1);
        await itemsBySupplierId.Rows[0].ProductId.Should().BeEqualTo(data.WatchProductId);
    }

    [Test]
    public async Task InventoryReceivingStockLossAndAnalytics_FilterBySupplierCategoryAndSearch()
    {
        var data = await SeedDataAsync();

        await using var scope = CreateScope();
        var receiving = scope.ServiceProvider.GetRequiredService<ReceivingReportService>();
        var valuation = scope.ServiceProvider.GetRequiredService<InventoryValuation>();
        var reports = scope.ServiceProvider.GetRequiredService<ReportService>();
        var analytics = scope.ServiceProvider.GetRequiredService<AnalyticsService>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var today = AccountingCalendar.Today(config);

        var rec = await receiving.ReadAsync(
            AdminUser, period: "today", start: null, end: null, locationId: null, page: 1,
            search: "cat:Watches", pageSize: 30);
        await rec.Rows.Count.Should().BeEqualTo(1);
        await rec.Rows[0].Source.Should().BeEqualTo("Beta Tech");

        var inv = await valuation.ReadAsync(
            AdminUser, supplierId: null, locationId: null, search: "sup:\"Alpha Supply\"",
            page: 1, sort: null, pageSize: 30, categoryId: data.AudioCategoryId);
        await inv.Rows.Count.Should().BeEqualTo(1);
        await inv.Rows[0].Id.Should().BeEqualTo(data.AudioProductId);
        await inv.Rows[0].Category.Should().BeEqualTo("Audio Gear");

        var loss = await reports.StockLossReportAsync(
            AdminUser, period: "today", start: null, end: null, locationId: null,
            search: "sup:\"Alpha Supply\" cat:Audio", page: 1, pageSize: 30);
        await loss.TotalQuantity.Should().BeEqualTo(1m);
        await loss.Rows[0].ProductId.Should().BeEqualTo(data.AudioProductId);
        await loss.Rows[0].Category.Should().BeEqualTo("Audio Gear");
        await loss.Rows[0].Supplier.Should().BeEqualTo("Alpha Supply");

        var catPerf = await analytics.GetCategoryPerformanceAsync(
            AdminUser, today, today, locationId: null, supplierId: data.BetaSupplierId, search: "watch");
        await catPerf.Categories.Count.Should().BeEqualTo(1);
        await catPerf.Categories[0].CategoryName.Should().BeEqualTo("Smart Watches");

        var supPerf = await analytics.GetSupplierSalesPerformanceAsync(
            AdminUser, today, today, locationId: null, categoryId: data.AudioCategoryId, search: "alpha");
        await supPerf.Suppliers.Count.Should().BeEqualTo(1);
        await supPerf.Suppliers[0].SupplierName.Should().BeEqualTo("Alpha Supply");

        var velocity = await analytics.GetInventoryVelocityAsync(
            AdminUser, daysThreshold: 30, locationId: null, categoryId: data.AudioCategoryId,
            supplierId: data.AlphaSupplierId, search: "MIC-100");
        await velocity.Items.Count.Should().BeEqualTo(1);
        await velocity.Items[0].ProductId.Should().BeEqualTo(data.AudioProductId);

        var margin = await analytics.GetMarginMatrixAsync(
            AdminUser, today, today, locationId: null, mode: "ai",
            categoryId: data.WatchesCategoryId, supplierId: data.BetaSupplierId, search: "Beta");
        await margin.Items.Count.Should().BeEqualTo(1);
        await margin.Items[0].ProductId.Should().BeEqualTo(data.WatchProductId);
        await margin.Items[0].SupplierName.Should().BeEqualTo("Beta Tech");
    }

    [Test]
    public async Task ExportEndpoints_ApplySupplierCategoryAndSearchFilters()
    {
        var data = await SeedDataAsync();

        var itemsResponse = await AdminClient.GetAsync(
            $"/api/reports/export/items?period=today&supplierId={data.AlphaSupplierId}&categoryId={data.AudioCategoryId}&search=cat%3AAudio");
        await itemsResponse.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var itemsCsv = await itemsResponse.Content.ReadAsStringAsync();
        await itemsCsv.Contains("Alpha Studio Mic").Should().BeEqualTo(true);
        await itemsCsv.Contains("Beta Chrono Watch").Should().BeEqualTo(false);
        await itemsCsv.Contains("Supplier").Should().BeEqualTo(true);

        var invResponse = await AdminClient.GetAsync(
            $"/api/reports/export/inventory?categoryId={data.WatchesCategoryId}&search=Beta");
        await invResponse.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var invCsv = await invResponse.Content.ReadAsStringAsync();
        await invCsv.Contains("Beta Chrono Watch").Should().BeEqualTo(true);
        await invCsv.Contains("Alpha Studio Mic").Should().BeEqualTo(false);
    }
}
