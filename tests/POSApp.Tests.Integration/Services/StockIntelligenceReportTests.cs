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
}
