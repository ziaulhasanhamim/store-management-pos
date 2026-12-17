using System.Net;
using System.Security.Claims;
using Microsoft.Extensions.Configuration;
using POSApp.Client.DTOs;
using Microsoft.Extensions.DependencyInjection;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using POSApp.Services;
using POSApp.Tests.Integration.Infrastructure;

namespace POSApp.Tests.Integration.Services;

public class StockIntelligenceReportTests : PosIntegrationTestBase
{
    [Test]
    public async Task Report_SeparatesReceiptsReturnsAndOpenOrders_AndUsesActualSales()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var today = AccountingCalendar.Today(configuration);
        var restockedAt = AccountingCalendar.At(today.AddDays(-20), new TimeOnly(12, 0), configuration);
        var saleAt = AccountingCalendar.At(today.AddDays(-4), new TimeOnly(12, 0), configuration);
        db.InventoryBalances.Add(new() { ProductId = 1, StockLocationId = 1, QuantityOnHand = 1, CreatedAt = restockedAt });
        db.InventoryMovements.Add(new() { ProductId = 1, StockLocationId = 1, Quantity = 11, UnitCost = 100, OccurredAt = restockedAt });
        db.InventoryMovements.Add(new() { ProductId = 1, StockLocationId = 1, Quantity = -10, UnitCost = 100, OccurredAt = saleAt });
        AddPurchase("received", PurchaseStatus.Received, 12, restockedAt.AddDays(-5), restockedAt);
        AddPurchase("returned", PurchaseStatus.Received, -1, restockedAt, restockedAt);
        AddPurchase("open", PurchaseStatus.Ordered, 8, saleAt, null);
        AddPurchase("cancelled", PurchaseStatus.Cancelled, 100, saleAt, null);
        AddSale("completed", SaleStatus.Completed, 10);
        AddSale("voided", SaleStatus.Voided, 99);
        await db.SaveChangesAsync();

        var service = scope.ServiceProvider.GetRequiredService<StockIntelligenceService>();
        var report = await service.GetStockIntelligenceAsync(AdminUser, 1, forceRefresh: true);
        var row = report.Items.Single(x => x.ProductId == 1);
        await Assert.That(row.UnitsReceived).IsEqualTo(12m);
        await Assert.That(row.UnitsReturnedToSupplier).IsEqualTo(1m);
        await Assert.That(row.UnitsOnOrder).IsEqualTo(8m);
        await Assert.That(row.LeadTimeDays).IsEqualTo(5);
        await Assert.That(row.LeadTimeSamples).IsEqualTo(1);
        await Assert.That(row.ObservedTradingDays).IsEqualTo(20);
        await Assert.That(row.UnitsSoldLast30Days).IsEqualTo(10m);
        await Assert.That(row.ForecastUnitsNext30TradingDays).IsEqualTo(15m);
        await Assert.That(row.TargetStock).IsGreaterThan(1m);
        await Assert.That(row.RecommendedOrderQty).IsEqualTo(0m);
        await Assert.That(row.ReorderUrgency).IsEqualTo(StockReorderUrgency.AwaitingStock);
        var cached = await service.GetStockIntelligenceAsync(AdminUser, 1);
        await Assert.That(cached.IsCached).IsTrue();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetStockIntelligenceAsync(new ClaimsPrincipal(), 1));

        void AddPurchase(string code, PurchaseStatus status, decimal quantity, DateTimeOffset ordered, DateTimeOffset? received)
        {
            var purchase = new Purchase { PurchaseNumber = code, SupplierId = 1, StockLocationId = 1,
                Status = status, OrderedAt = ordered, ReceivedAt = received };
            purchase.Items.Add(new() { PurchaseId = 0, ProductId = 1, Quantity = quantity, UnitCost = 100 });
            db.Purchases.Add(purchase);
        }

        void AddSale(string code, SaleStatus status, decimal quantity)
        {
            var sale = new Sale { ReceiptNumber = code, StockLocationId = 1, CashierId = 1, Status = status, SoldAt = saleAt };
            sale.Items.Add(new() { SaleId = 0, ProductId = 1, Quantity = quantity, UnitPrice = 150, UnitCost = 100 });
            db.Sales.Add(sale);
        }
    }

    [Test]
    public async Task SupplierOrderIntelligence_UsesActualPurchaseHistory_IgnoresDefaultSupplier_IncludesWarehousesAndCheaperVendorAlerts()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var today = AccountingCalendar.Today(configuration);
        var receivedOlder = AccountingCalendar.At(today.AddDays(-25), new TimeOnly(11, 0), configuration);
        var receivedNewer = AccountingCalendar.At(today.AddDays(-10), new TimeOnly(11, 0), configuration);
        var saleAt = AccountingCalendar.At(today.AddDays(-3), new TimeOnly(14, 0), configuration);

        var warehouse = new StockLocation
        {
            Code = "WH-CENTRAL",
            Name = "Central Warehouse",
            NormalizedName = "CENTRAL WAREHOUSE",
            CanSell = false
        };
        var supplierAlpha = new Supplier { Name = "Alpha Vendor", NormalizedName = "ALPHA VENDOR" };
        var supplierBeta = new Supplier { Name = "Beta Cheaper Vendor", NormalizedName = "BETA CHEAPER VENDOR" };
        db.StockLocations.Add(warehouse);
        db.Suppliers.AddRange(supplierAlpha, supplierBeta);
        await db.SaveChangesAsync();

        // Product 1 has default SupplierId = 1 (seeded), NOT supplierAlpha, yet we purchase it from supplierAlpha.
        // We also buy it once from supplierBeta at a lower cost (80 vs 100) so Beta shows up as cheaper alternate.
        // Product 2 has default SupplierId = supplierAlpha.Id, but zero actual purchases from supplierAlpha — must NOT appear under Alpha!
        var productNeverBoughtFromAlpha = new Product
        {
            Name = "Never Bought From Alpha Item",
            NormalizedName = "NEVER BOUGHT FROM ALPHA ITEM",
            Barcode = "NB-ALPHA-1",
            Unit = "pcs",
            CostPrice = 50m,
            SellingPrice = 80m,
            SupplierId = supplierAlpha.Id,
            CategoryId = 1
        };
        db.Products.Add(productNeverBoughtFromAlpha);
        await db.SaveChangesAsync();

        db.InventoryBalances.Add(new() { ProductId = 1, StockLocationId = 1, QuantityOnHand = 2m, CreatedAt = receivedOlder });
        db.InventoryMovements.Add(new() { ProductId = 1, StockLocationId = 1, Quantity = 22m, UnitCost = 100m, OccurredAt = receivedOlder });
        db.InventoryMovements.Add(new() { ProductId = 1, StockLocationId = 1, Quantity = -20m, UnitCost = 100m, OccurredAt = saleAt });

        // Purchase 1 from Alpha into non-sellable Central Warehouse (must still be included!)
        var pAlpha1 = new Purchase
        {
            PurchaseNumber = "ORD-ALPHA-1",
            SupplierId = supplierAlpha.Id,
            StockLocationId = warehouse.Id,
            Status = PurchaseStatus.Received,
            OrderedAt = receivedOlder,
            ReceivedAt = receivedOlder,
            Subtotal = 1500m,
            TotalAmount = 1500m
        };
        pAlpha1.Items.Add(new() { PurchaseId = 0, ProductId = 1, Quantity = 15m, UnitCost = 100m, TotalAmount = 1500m });
        // Return 3 units to Alpha
        var pAlphaReturn = new Purchase
        {
            PurchaseNumber = "ORD-ALPHA-RET",
            SupplierId = supplierAlpha.Id,
            StockLocationId = warehouse.Id,
            Status = PurchaseStatus.Received,
            OrderedAt = receivedNewer,
            ReceivedAt = receivedNewer,
            Subtotal = -300m,
            TotalAmount = -300m
        };
        pAlphaReturn.Items.Add(new() { PurchaseId = 0, ProductId = 1, Quantity = -3m, UnitCost = 100m, TotalAmount = -300m });

        // Voided purchase from Alpha must be excluded
        var pAlphaVoided = new Purchase
        {
            PurchaseNumber = "ORD-ALPHA-VOID",
            SupplierId = supplierAlpha.Id,
            StockLocationId = 1,
            Status = PurchaseStatus.Cancelled,
            IsDeleted = true,
            OrderedAt = receivedNewer,
            ReceivedAt = receivedNewer,
            Subtotal = 5000m,
            TotalAmount = 5000m
        };
        pAlphaVoided.Items.Add(new() { PurchaseId = 0, ProductId = productNeverBoughtFromAlpha.Id, Quantity = 100m, UnitCost = 50m, TotalAmount = 5000m });

        // Purchase from Beta at cheaper price (80 < 100)
        var pBeta = new Purchase
        {
            PurchaseNumber = "ORD-BETA-1",
            SupplierId = supplierBeta.Id,
            StockLocationId = 1,
            Status = PurchaseStatus.Received,
            OrderedAt = receivedNewer,
            ReceivedAt = receivedNewer,
            Subtotal = 800m,
            TotalAmount = 800m
        };
        pBeta.Items.Add(new() { PurchaseId = 0, ProductId = 1, Quantity = 10m, UnitCost = 80m, TotalAmount = 800m });

        var sale = new Sale
        {
            ReceiptNumber = "ORD-SALE-1",
            StockLocationId = 1,
            CashierId = 1,
            Status = SaleStatus.Completed,
            SoldAt = saleAt
        };
        sale.Items.Add(new() { SaleId = 0, ProductId = 1, Quantity = 20m, UnitPrice = 150m, UnitCost = 100m });

        db.Purchases.AddRange(pAlpha1, pAlphaReturn, pAlphaVoided, pBeta);
        db.Sales.Add(sale);
        await db.SaveChangesAsync();

        var service = scope.ServiceProvider.GetRequiredService<StockIntelligenceService>();
        var orderReport = await service.GetSupplierOrderIntelligenceAsync(
            AdminUser, supplierId: supplierAlpha.Id, includeAllPurchased: true);

        // Supplier list comes from purchase history
        await Assert.That(orderReport.AvailableSuppliers.Any(s => s.SupplierId == supplierAlpha.Id)).IsTrue();
        await Assert.That(orderReport.AvailableSuppliers.Any(s => s.SupplierId == supplierBeta.Id)).IsTrue();

        // Product assigned to Alpha only via Product.SupplierId (without real non-voided receipts) MUST NOT appear!
        await Assert.That(orderReport.Items.Any(i => i.ProductId == productNeverBoughtFromAlpha.Id)).IsFalse();

        // Product 1 received into Central Warehouse from Alpha MUST appear with net qty = 15 purchased, 3 returned (20% return rate), cheaper Beta alternate
        var row = orderReport.Items.Single(i => i.ProductId == 1);
        await Assert.That(row.TotalUnitsPurchasedFromSupplier).IsEqualTo(15m);
        await Assert.That(row.UnitsReturnedToSupplier).IsEqualTo(3m);
        await Assert.That(row.SupplierReturnRatePercent).IsEqualTo(20m);
        await Assert.That(row.LastUnitCostFromSupplier).IsEqualTo(100m);
        await Assert.That(row.CheaperAlternateSupplierName).IsEqualTo("Beta Cheaper Vendor");
        await Assert.That(row.CheaperAlternateUnitCost).IsEqualTo(80m);
        await Assert.That(row.PredictedCoverDays).IsGreaterThan(0);
        await Assert.That(row.RecommendedOrderQty).IsGreaterThan(0m);

        // HTTP page, CSV export, and Receiving prefill handoff (no manual coverage input)
        var pageRes = await AdminClient.GetAsync($"/reports/stock-intelligence?mode=order&supplierId={supplierAlpha.Id}&locationId=");
        await pageRes.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var html = await pageRes.Content.ReadAsStringAsync();
        await html.Contains("Order Intelligence", StringComparison.Ordinal).Should().BeTrue();
        await html.Contains("Auto-predicted cover", StringComparison.Ordinal).Should().BeTrue();
        await html.Contains("Target stock cover:", StringComparison.Ordinal).Should().BeFalse();
        await html.Contains("Beta Cheaper Vendor", StringComparison.Ordinal).Should().BeTrue();

        var csvRes = await AdminClient.GetAsync($"/api/reports/export/order-intelligence?supplierId={supplierAlpha.Id}");
        await csvRes.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var csv = await csvRes.Content.ReadAsStringAsync();
        await csv.Contains("Predicted Cover Days", StringComparison.Ordinal).Should().BeTrue();
        await csv.Contains("Recommended Order Qty", StringComparison.Ordinal).Should().BeTrue();
        await csv.Contains("Alpha Vendor", StringComparison.Ordinal).Should().BeTrue();

        var receivingRes = await AdminClient.GetAsync($"/receiving?orderSupplierId={supplierAlpha.Id}");
        await receivingRes.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
    }
}
