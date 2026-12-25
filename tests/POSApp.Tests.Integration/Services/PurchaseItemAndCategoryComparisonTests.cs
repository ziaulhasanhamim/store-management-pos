using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using POSApp.Client.DTOs;
using POSApp.Client.Enums;
using POSApp.Client.Security;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using POSApp.Security;
using POSApp.Services;
using POSApp.Tests.Integration.Infrastructure;

namespace POSApp.Tests.Integration.Services;

public sealed class PurchaseItemAndCategoryComparisonTests : PosIntegrationTestBase
{
    [Test]
    public async Task PurchaseItemsAsync_AggregatesQuantitiesReturnsCostsAndActualSuppliers()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var receiving = scope.ServiceProvider.GetRequiredService<ReceivingReportService>();

        var catA = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput { Name = "PI Cat A" });
        var catB = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput { Name = "PI Cat B" });
        var sup1 = await inventory.AddSupplierAsync(InventoryUser, "PI Sup One", null, 0m);
        var sup2 = await inventory.AddSupplierAsync(InventoryUser, "PI Sup Two", null, 0m);

        var prodA = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "PI Alpha Cable", Barcode = "PI-CBL-1", CategoryId = catA, SupplierId = sup1, Unit = "pcs", CostPrice = 100m, SellingPrice = 180m
        });
        var prodB = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "PI Beta Charger", Barcode = "PI-CHG-2", CategoryId = catB, SupplierId = sup2, Unit = "pcs", CostPrice = 50m, SellingPrice = 120m
        });

        // Receive Prod A from Sup 1 (10 @ 100) and Sup 2 (5 @ 120), then return 2 @ 100 to Sup 1
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            Guid.NewGuid(), sup1, 1, [new(prodA, 10m, 100m)], 0m, PaymentMethod.Cash, "INV-1", "First batch"));
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            Guid.NewGuid(), sup2, 1, [new(prodA, 5m, 120m), new(prodB, 4m, 50m)], 0m, PaymentMethod.Cash, "INV-2", "Second batch"));
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            Guid.NewGuid(), sup1, 1, [new(prodA, -2m, 100m)], 0m, PaymentMethod.Cash, "RET-1", "Defective return"));

        var all = await receiving.ItemsAsync(InventoryUser, "today", null, null, sort: "value-desc");
        await all.Count.Should().BeEqualTo(2);
        await all.TotalReceipts.Should().BeEqualTo(3);
        await all.DistinctSuppliers.Should().BeEqualTo(2);
        await all.TotalPurchasedQuantity.Should().BeEqualTo(19m);
        await all.TotalReturnedQuantity.Should().BeEqualTo(2m);
        await all.TotalNetQuantity.Should().BeEqualTo(17m);
        await all.TotalPurchasedValue.Should().BeEqualTo(1800m);
        await all.TotalReturnedValue.Should().BeEqualTo(200m);
        await all.TotalNetValue.Should().BeEqualTo(1600m);

        var rowA = all.Rows[0];
        await rowA.ProductId.Should().BeEqualTo(prodA);
        await rowA.ReceiptCount.Should().BeEqualTo(3);
        await rowA.PurchasedQuantity.Should().BeEqualTo(15m);
        await rowA.ReturnedQuantity.Should().BeEqualTo(2m);
        await rowA.NetQuantity.Should().BeEqualTo(13m);
        await rowA.PurchasedValue.Should().BeEqualTo(1600m);
        await rowA.ReturnedValue.Should().BeEqualTo(200m);
        await rowA.NetValue.Should().BeEqualTo(1400m);
        await rowA.MinUnitCost.Should().BeEqualTo(100m);
        await rowA.MaxUnitCost.Should().BeEqualTo(120m);
        await rowA.Suppliers.Count.Should().BeEqualTo(2);
        await rowA.Suppliers.Contains("PI Sup One").Should().BeTrue();
        await rowA.Suppliers.Contains("PI Sup Two").Should().BeTrue();

        // Supplier filter uses actual Purchase.SupplierId, NOT Product.SupplierId
        var bySup2 = await receiving.ItemsAsync(InventoryUser, "today", null, null, supplierId: sup2, sort: "value-desc");
        await bySup2.Count.Should().BeEqualTo(2);
        var sup2ProdA = bySup2.Rows.Single(r => r.ProductId == prodA);
        await sup2ProdA.NetQuantity.Should().BeEqualTo(5m);
        await sup2ProdA.NetValue.Should().BeEqualTo(600m);
        await sup2ProdA.Suppliers.Count.Should().BeEqualTo(1);
        await sup2ProdA.Suppliers[0].Should().BeEqualTo("PI Sup Two");

        // Search token filtering
        var byToken = await receiving.ItemsAsync(InventoryUser, "today", null, null, search: "supplier:\"PI Sup One\" cat:\"PI Cat A\"");
        await byToken.Count.Should().BeEqualTo(1);
        await byToken.Rows[0].ProductId.Should().BeEqualTo(prodA);

        // Pagination preserves grand totals across all matching items
        var paged = await receiving.ItemsAsync(InventoryUser, "today", null, null, page: 1, pageSize: 1, sort: "quantity-desc");
        await paged.Rows.Count.Should().BeEqualTo(1);
        await paged.Count.Should().BeEqualTo(2);
        await paged.TotalNetValue.Should().BeEqualTo(1600m);
        await paged.Rows[0].ProductId.Should().BeEqualTo(prodA);
    }

    [Test]
    public async Task GetCategoryPerformanceAsync_ComparesPurchasesAndSalesIncludingOneSidedCategories()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var analytics = scope.ServiceProvider.GetRequiredService<AnalyticsService>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var today = AccountingCalendar.Today(config);

        var bothCat = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput { Name = "CMP Both" });
        var purchaseOnlyCat = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput { Name = "CMP Purchase Only" });
        var saleOnlyCat = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput { Name = "CMP Sale Only" });
        var sup = await inventory.AddSupplierAsync(InventoryUser, "CMP Sup", null, 0m);

        var pBoth = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "CMP Both Item", CategoryId = bothCat, SupplierId = sup, Unit = "pcs", CostPrice = 100m, SellingPrice = 150m
        });
        var pPurchaseOnly = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "CMP Purchase Item", CategoryId = purchaseOnlyCat, SupplierId = sup, Unit = "pcs", CostPrice = 80m, SellingPrice = 120m
        });
        var pSaleOnly = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "CMP Sale Item", CategoryId = saleOnlyCat, SupplierId = sup, Unit = "pcs", CostPrice = 100m, SellingPrice = 200m
        });

        // Receive stock for SaleOnly item and backdate purchase outside today's range
        var oldPurchaseResult = await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            Guid.NewGuid(), sup, 1, [new(pSaleOnly, 5m, 100m)], 0m, PaymentMethod.Cash, "OLD-1", "Earlier stock"));
        var oldPurchase = await db.Purchases.SingleAsync(p => p.Id == oldPurchaseResult.Id);
        oldPurchase.ReceivedAt = DateTimeOffset.UtcNow.AddDays(-15);
        await db.SaveChangesAsync();

        // Today's purchases + return
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            Guid.NewGuid(), sup, 1, [new(pBoth, 10m, 100m), new(pPurchaseOnly, 5m, 80m)], 0m, PaymentMethod.Cash, "TODAY-1", "Today stock"));
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            Guid.NewGuid(), sup, 1, [new(pBoth, -2m, 100m)], 0m, PaymentMethod.Cash, "TODAY-RET", "Return"));

        // Today's sales
        await sales.SaveAsync(SalesUser, new SalesCommand(
            Guid.NewGuid(), 1, 1, [new(pBoth, 6m, 150m), new(pSaleOnly, 3m, 200m)],
            0m, 1500m, PaymentMethod.Cash, "Today sales"), complete: true);

        var report = await analytics.GetCategoryPerformanceAsync(AdminUser, today, today, sort: "purchased-value-desc");
        await report.Categories.Count.Should().BeEqualTo(3);
        await report.Categories[0].CategoryName.Should().BeEqualTo("CMP Both");
        await report.Categories[1].CategoryName.Should().BeEqualTo("CMP Purchase Only");
        await report.Categories[2].CategoryName.Should().BeEqualTo("CMP Sale Only");

        var both = report.Categories[0];
        await both.PurchasedUnits.Should().BeEqualTo(10m);
        await both.ReturnedToSupplierUnits.Should().BeEqualTo(2m);
        await both.NetPurchasedUnits.Should().BeEqualTo(8m);
        await both.PurchasedValue.Should().BeEqualTo(800m);
        await both.UnitsSold.Should().BeEqualTo(6m);
        await both.TotalCost.Should().BeEqualTo(600m);
        await both.TotalRevenue.Should().BeEqualTo(900m);
        await both.NetUnitsFlow.Should().BeEqualTo(2m);
        await both.NetValueFlow.Should().BeEqualTo(200m);
        await both.SellThroughPercent.Should().BeEqualTo(75.0m);

        var pOnly = report.Categories[1];
        await pOnly.NetPurchasedUnits.Should().BeEqualTo(5m);
        await pOnly.PurchasedValue.Should().BeEqualTo(400m);
        await pOnly.UnitsSold.Should().BeEqualTo(0m);
        await pOnly.TotalCost.Should().BeEqualTo(0m);
        await pOnly.TotalRevenue.Should().BeEqualTo(0m);
        await pOnly.NetUnitsFlow.Should().BeEqualTo(5m);
        await pOnly.NetValueFlow.Should().BeEqualTo(400m);
        await pOnly.SellThroughPercent.Should().BeEqualTo(0.0m);
        await pOnly.TopProductName.Should().BeEqualTo("CMP Purchase Item");

        var sOnly = report.Categories[2];
        await sOnly.NetPurchasedUnits.Should().BeEqualTo(0m);
        await sOnly.PurchasedValue.Should().BeEqualTo(0m);
        await sOnly.UnitsSold.Should().BeEqualTo(3m);
        await sOnly.TotalCost.Should().BeEqualTo(300m);
        await sOnly.TotalRevenue.Should().BeEqualTo(600m);
        await sOnly.NetUnitsFlow.Should().BeEqualTo(-3m);
        await sOnly.NetValueFlow.Should().BeEqualTo(-300m);
        await sOnly.SellThroughPercent.Should().BeNull();

        await report.TotalPurchasedUnits.Should().BeEqualTo(15m);
        await report.TotalReturnedToSupplierUnits.Should().BeEqualTo(2m);
        await report.TotalNetPurchasedUnits.Should().BeEqualTo(13m);
        await report.TotalPurchasedValue.Should().BeEqualTo(1200m);
        await report.TotalCost.Should().BeEqualTo(900m);
        await report.NetValueFlow.Should().BeEqualTo(300m);
        await report.TotalUnitsSold.Should().BeEqualTo(9m);
        await report.NetUnitsFlow.Should().BeEqualTo(4m);

        // Verify ViewCostPrice gating zeroes monetary purchase/cost values while keeping unit comparisons
        var matrix = await RolePermissionService.GetMatrixAsync(db);
        var granted = new HashSet<(string RoleName, string PolicyName)>();
        foreach (var row in matrix)
        {
            if (row.CashierGranted) granted.Add((AppRoles.InventoryManager, row.PolicyName));
            if (row.SalesAssociateGranted && row.PolicyName != AppPolicies.ViewCostPrice) granted.Add((AppRoles.SalesAssociate, row.PolicyName));
            if (row.InventoryViewerGranted) granted.Add((AppRoles.InventoryViewer, row.PolicyName));
        }
        await RolePermissionService.SaveMatrixAsync(db, 1, granted);
        var restricted = await analytics.GetCategoryPerformanceAsync(SalesUser, today, today);
        await restricted.CanViewCosts.Should().BeFalse();
        await restricted.TotalPurchasedValue.Should().BeEqualTo(0m);
        await restricted.TotalCost.Should().BeEqualTo(0m);
        await restricted.NetValueFlow.Should().BeEqualTo(0m);
        await restricted.TotalProfit.Should().BeEqualTo(0m);
        await restricted.TotalNetPurchasedUnits.Should().BeEqualTo(13m);
        await restricted.TotalUnitsSold.Should().BeEqualTo(9m);
    }

    [Test]
    public async Task ExportEndpoints_PurchaseItemsAndCategories_ReturnExpectedCsv()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();

        var cat = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput { Name = "EXP Cat" });
        var sup = await inventory.AddSupplierAsync(InventoryUser, "EXP Sup", null, 0m);
        var prod = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "EXP Widget", Barcode = "EXP-1", CategoryId = cat, SupplierId = sup, Unit = "pcs", CostPrice = 50m, SellingPrice = 100m
        });
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            Guid.NewGuid(), sup, 1, [new(prod, 4m, 50m)], 0m, PaymentMethod.Cash, "EXP-INV", "Seed"));
        await sales.SaveAsync(SalesUser, new SalesCommand(
            Guid.NewGuid(), 1, 1, [new(prod, 2m, 100m)], 0m, 200m, PaymentMethod.Cash, "Sale"), complete: true);

        var purchaseCsvRes = await AdminClient.GetAsync("/api/reports/export/purchase-items?period=today");
        await purchaseCsvRes.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var purchaseCsv = await purchaseCsvRes.Content.ReadAsStringAsync();
        await purchaseCsv.Contains("Net Purchase Value").Should().BeTrue();
        await purchaseCsv.Contains("EXP Widget").Should().BeTrue();
        await purchaseCsv.Contains("TOTAL").Should().BeTrue();

        var catCsvRes = await AdminClient.GetAsync("/api/reports/export/categories?period=today&sort=purchased-value-desc");
        await catCsvRes.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var catCsv = await catCsvRes.Content.ReadAsStringAsync();
        await catCsv.Contains("Net Purchased Units").Should().BeTrue();
        await catCsv.Contains("Wholesale Sold (Cost)").Should().BeTrue();
        await catCsv.Contains("Net Stock In").Should().BeTrue();
        await catCsv.Contains("Sell-Through %").Should().BeTrue();
        await catCsv.Contains("EXP Cat").Should().BeTrue();
        await catCsv.Contains("TOTAL").Should().BeTrue();

        var purchaseJsonRes = await AdminClient.GetAsync("/api/reports/export/purchase-items?period=today&format=json&columns=Item&columns=Net%20Purchase%20Value");
        await purchaseJsonRes.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        await purchaseJsonRes.Content.Headers.ContentType!.MediaType.Should().BeEqualTo("application/json");
        using var doc = System.Text.Json.JsonDocument.Parse(await purchaseJsonRes.Content.ReadAsStringAsync());
        await doc.RootElement.GetProperty("report").GetString().Should().BeEqualTo("purchase-items");
        await doc.RootElement.GetProperty("count").GetInt32().Should().BeEqualTo(1);
        await doc.RootElement.GetProperty("columns").GetArrayLength().Should().BeEqualTo(2);
        await doc.RootElement.GetProperty("rows")[0].GetProperty("Item").GetString().Should().BeEqualTo("EXP Widget");
        await doc.RootElement.GetProperty("rows")[0].GetProperty("Net Purchase Value").GetString().Should().BeEqualTo("200");
        await doc.RootElement.GetProperty("totals").GetProperty("Net Purchase Value").GetString().Should().BeEqualTo("200");

        var catJsonRes = await AdminClient.GetAsync("/api/reports/export/categories?period=today&format=json");
        await catJsonRes.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        await catJsonRes.Content.Headers.ContentType!.MediaType.Should().BeEqualTo("application/json");
    }
}
