using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using POSApp.Client.DTOs;
using POSApp.Client.Enums;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using POSApp.Services;
using POSApp.Tests.Integration.Infrastructure;

namespace POSApp.Tests.Integration.Services;

public class InventoryServiceTests : PosIntegrationTestBase
{
    [Test]
    public async Task SaveProductAsync_WhenValid_PersistsProductWithGeneratedBarcode()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var input = new ProductInput
        {
            Name = "Mechanical Keyboard Blue Switch",
            Unit = "piece",
            CostPrice = 45m,
            SellingPrice = 89.99m,
            SupplierId = 1,
            CategoryId = 1,
            GenerateBarcodeWhenEmpty = true
        };

        var productId = await inventory.SaveProductAsync(InventoryUser, null, input);
        await productId.Should().BeGreaterThan(0);

        var product = await db.Products.AsNoTracking().SingleOrDefaultAsync(p => p.Id == productId);
        await product.Should().NotBeNull();
        await product!.Name.Should().BeEqualTo("Mechanical Keyboard Blue Switch");
        await string.IsNullOrWhiteSpace(product.Barcode).Should().BeFalse();
        await product.CostPrice.Should().BeEqualTo(45m);
        await product.SellingPrice.Should().BeEqualTo(89.99m);
    }

    [Test]
    public async Task ReceiveAsync_IncreasesStock_AndCalculatesMovingAverageCost()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // 1. Create a product with initial cost = 100
        var productInput = new ProductInput
        {
            Name = "Ergonomic Office Chair",
            Unit = "piece",
            CostPrice = 100m,
            SellingPrice = 250m,
            SupplierId = 1,
            CategoryId = 1
        };
        var productId = await inventory.SaveProductAsync(InventoryUser, null, productInput);

        // 2. First receiving: 10 units @ 100
        var receive1 = new ReceiveCommand(
            RequestId: Guid.NewGuid(),
            SupplierId: 1,
            LocationId: 1,
            Lines: [new ReceiveLine(productId, Quantity: 10, UnitCost: 100m)],
            Payment: 1000m,
            Method: PaymentMethod.Cash,
            Invoice: "PO-CHAIR-001",
            Notes: "Batch 1");

        var result1 = await inventory.ReceiveAsync(InventoryUser, receive1);
        await result1.Should().NotBeNull();

        var balance1 = await db.InventoryBalances.AsNoTracking()
            .SingleOrDefaultAsync(b => b.ProductId == productId && b.StockLocationId == 1);
        await balance1.Should().NotBeNull();
        await balance1!.QuantityOnHand.Should().BeEqualTo(10);

        var productAfter1 = await db.Products.AsNoTracking().SingleAsync(p => p.Id == productId);
        await productAfter1.CostPrice.Should().BeEqualTo(100m);

        // 3. Second receiving: 10 units @ 200 (Total stock will be 20, weighted average: (10*100 + 10*200) / 20 = 150)
        var receive2 = new ReceiveCommand(
            RequestId: Guid.NewGuid(),
            SupplierId: 1,
            LocationId: 1,
            Lines: [new ReceiveLine(productId, Quantity: 10, UnitCost: 200m)],
            Payment: 2000m,
            Method: PaymentMethod.Cash,
            Invoice: "PO-CHAIR-002",
            Notes: "Batch 2");

        var result2 = await inventory.ReceiveAsync(InventoryUser, receive2);
        await result2.Should().NotBeNull();

        var balance2 = await db.InventoryBalances.AsNoTracking()
            .SingleOrDefaultAsync(b => b.ProductId == productId && b.StockLocationId == 1);
        await balance2!.QuantityOnHand.Should().BeEqualTo(20);

        var productAfter2 = await db.Products.AsNoTracking().SingleAsync(p => p.Id == productId);
        await productAfter2.CostPrice.Should().BeEqualTo(150m);
    }

    [Test]
    public async Task ReceiveAsync_WithCredit_UpdatesSupplierDueAndBalanceEntries()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var productInput = new ProductInput
        {
            Name = "USB-C Hub Multiport",
            Unit = "piece",
            CostPrice = 30m,
            SellingPrice = 60m,
            SupplierId = 1,
            CategoryId = 1
        };
        var productId = await inventory.SaveProductAsync(InventoryUser, null, productInput);

        // Total purchase amount = 10 * 30 = 300, payment = 100 -> Unpaid credit = 200
        var receiveCommand = new ReceiveCommand(
            RequestId: Guid.NewGuid(),
            SupplierId: 1,
            LocationId: 1,
            Lines: [new ReceiveLine(productId, Quantity: 10, UnitCost: 30m)],
            Payment: 100m,
            Method: PaymentMethod.Cash,
            Invoice: "PO-HUB-001",
            Notes: "Partial payment receipt");

        await inventory.ReceiveAsync(InventoryUser, receiveCommand);

        var supplierBalance = await db.SupplierBalances.AsNoTracking()
            .SingleOrDefaultAsync(sb => sb.SupplierId == 1);
        await supplierBalance.Should().NotBeNull();
        await supplierBalance!.CurrentBalance.Should().BeEqualTo(200m);

        var balanceEntries = await db.SupplierBalanceEntries.AsNoTracking()
            .Where(e => e.SupplierBalanceId == supplierBalance.Id)
            .ToListAsync();
        await balanceEntries.Count.Should().BeGreaterThanOrEqualTo(1);
    }

    [Test]
    public async Task ListAsync_WithLocationFilter_ReturnsStockScopedToLocation()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();

        // 1. Create a second location
        var loc2Id = await inventory.AddLocationAsync(AdminUser, "Warehouse South", canSell: true);
        await loc2Id.Should().BeGreaterThan(1);

        // 2. Create product
        var productInput = new ProductInput
        {
            Name = "Ultra HD Web Camera",
            Unit = "piece",
            CostPrice = 75m,
            SellingPrice = 130m,
            SupplierId = 1,
            CategoryId = 1
        };
        var productId = await inventory.SaveProductAsync(InventoryUser, null, productInput);

        // 3. Receive stock only in Location 1
        var receive = new ReceiveCommand(
            RequestId: Guid.NewGuid(),
            SupplierId: 1,
            LocationId: 1,
            Lines: [new ReceiveLine(productId, Quantity: 15, UnitCost: 75m)],
            Payment: 1125m,
            Method: PaymentMethod.Cash,
            Invoice: "PO-CAM-001",
            Notes: "Location 1 stock");
        await inventory.ReceiveAsync(InventoryUser, receive);

        // 4. Assert stock in Location 1 is 15
        var loc1Items = await inventory.ListAsync(InventoryUser, search: "Ultra HD Web Camera", locationId: 1);
        var itemInLoc1 = loc1Items.FirstOrDefault(i => i.Id == productId);
        await itemInLoc1.Should().NotBeNull();
        await itemInLoc1!.Stock.Should().BeEqualTo(15);

        // 5. Assert stock in Location 2 is 0
        var loc2Items = await inventory.ListAsync(InventoryUser, search: "Ultra HD Web Camera", locationId: loc2Id);
        var itemInLoc2 = loc2Items.FirstOrDefault(i => i.Id == productId);
        await itemInLoc2.Should().NotBeNull();
        await itemInLoc2!.Stock.Should().BeEqualTo(0);
    }

    [Test]
    public async Task SaveProductAsync_CanChangeToNonStocked_WhenZeroQuantityAndNoSales()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // 1. Create a stocked product
        var productInput = new ProductInput
        {
            Name = "Service Fee Placeholder",
            Unit = "piece",
            CostPrice = 0m,
            SellingPrice = 50m,
            SupplierId = 1,
            CategoryId = 1,
            IsNonStocked = false
        };
        var productId = await inventory.SaveProductAsync(InventoryUser, null, productInput);

        // Add a zero-quantity balance and zero-quantity movement
        db.InventoryBalances.Add(new Persistence.Entities.InventoryBalance
        {
            ProductId = productId,
            StockLocationId = 1,
            QuantityOnHand = 0m
        });
        db.InventoryMovements.Add(new Persistence.Entities.InventoryMovement
        {
            ProductId = productId,
            StockLocationId = 1,
            Quantity = 0m,
            UnitCost = 0m,
            Type = InventoryMovementType.Adjustment
        });
        await db.SaveChangesAsync();

        // 2. Change to non-stocked
        productInput.IsNonStocked = true;
        var updatedId = await inventory.SaveProductAsync(InventoryUser, productId, productInput);
        await updatedId.Should().BeEqualTo(productId);

        var product = await db.Products.AsNoTracking().SingleAsync(p => p.Id == productId);
        await product.IsNonStocked.Should().BeTrue();
        await product.CostPrice.Should().BeEqualTo(0m);

        var balances = await db.InventoryBalances.Where(b => b.ProductId == productId).ToListAsync();
        await balances.Count.Should().BeEqualTo(0);
    }

    [Test]
    public async Task ReceiveAsync_WhenReturnExceedsOnHandStock_AllowsNegativeInventoryBalance()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var productInput = new ProductInput
        {
            Name = "Awei H57 Smart Watch Return Item",
            Unit = "piece",
            CostPrice = 2500m,
            SellingPrice = 3500m,
            SupplierId = 1,
            CategoryId = 1
        };
        var productId = await inventory.SaveProductAsync(InventoryUser, null, productInput);

        var returnCommand = new ReceiveCommand(
            RequestId: Guid.NewGuid(),
            SupplierId: 1,
            LocationId: 1,
            Lines: [new ReceiveLine(productId, Quantity: -2, UnitCost: 2500m)],
            Payment: 0m,
            Method: PaymentMethod.Cash,
            Invoice: "RET-001",
            Notes: "Return to supplier with zero initial stock");

        var result = await inventory.ReceiveAsync(InventoryUser, returnCommand);
        await result.Should().NotBeNull();
        await result.Total.Should().BeEqualTo(-5000m);

        var balance = await db.InventoryBalances.AsNoTracking()
            .SingleOrDefaultAsync(b => b.ProductId == productId && b.StockLocationId == 1);
        await balance.Should().NotBeNull();
        await balance!.QuantityOnHand.Should().BeEqualTo(-2m);

        var movement = await db.InventoryMovements.AsNoTracking()
            .SingleOrDefaultAsync(m => m.ProductId == productId && m.StockLocationId == 1 && m.Type == InventoryMovementType.PurchaseReturn);
        await movement.Should().NotBeNull();
        await movement!.Quantity.Should().BeEqualTo(-2m);
    }

    [Test]
    public async Task DashboardAsync_FiltersTodaySales_OrdersRecentDeliveriesByDate_AndReportsTrueBadgeCounts()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var today = AccountingCalendar.Today(config);

        // Seed 7 low-stock products so total StockAlertsCount > 6
        for (var i = 1; i <= 7; i++)
        {
            await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
            {
                Name = $"Low Stock Item {i}",
                Unit = "piece",
                CostPrice = 10m,
                SellingPrice = 20m,
                ReorderLevel = 5,
                SupplierId = 1,
                CategoryId = 1
            });
        }

        // Seed one yesterday sale (must NOT show under Today's Sales) and two today sales
        var yesterdaySale = new Sale
        {
            ReceiptNumber = "SAL-YESTERDAY",
            StockLocationId = 1,
            CashierId = 1,
            Status = SaleStatus.Completed,
            SoldAt = AccountingCalendar.At(today.AddDays(-1), new TimeOnly(21, 14), config),
            TotalAmount = 500m
        };
        yesterdaySale.Items.Add(new SaleItem { SaleId = 0, ProductId = 1, Quantity = 1m, UnitPrice = 500m, UnitCost = 300m });
        db.Sales.Add(yesterdaySale);

        for (var i = 1; i <= 7; i++)
        {
            var sale = new Sale
            {
                ReceiptNumber = $"SAL-TODAY-{i}",
                StockLocationId = 1,
                CashierId = 1,
                Status = SaleStatus.Completed,
                SoldAt = AccountingCalendar.At(today, new TimeOnly(9 + i, 0), config),
                TotalAmount = 100m * i
            };
            sale.Items.Add(new SaleItem { SaleId = 0, ProductId = 1, Quantity = 1m, UnitPrice = 100m * i, UnitCost = 50m });
            db.Sales.Add(sale);
        }

        // Seed recent delivery first, then an older backdated delivery (should sort by ReceivedAt desc, not Id desc)
        for (var i = 1; i <= 6; i++)
        {
            db.Purchases.Add(new Purchase
            {
                PurchaseNumber = $"PUR-RECENT-{i}",
                SupplierId = 1,
                StockLocationId = 1,
                Status = PurchaseStatus.Received,
                OrderedAt = AccountingCalendar.At(today, new TimeOnly(8, i), config),
                ReceivedAt = AccountingCalendar.At(today, new TimeOnly(8, i), config),
                TotalAmount = 200m
            });
        }
        db.Purchases.Add(new Purchase
        {
            PurchaseNumber = "PUR-BACKDATED-OLDER",
            SupplierId = 1,
            StockLocationId = 1,
            Status = PurchaseStatus.Received,
            OrderedAt = AccountingCalendar.At(today.AddDays(-5), new TimeOnly(10, 0), config),
            ReceivedAt = AccountingCalendar.At(today.AddDays(-5), new TimeOnly(10, 0), config),
            TotalAmount = 999m
        });

        await db.SaveChangesAsync();

        var dashboard = await inventory.DashboardAsync(AdminUser);

        await dashboard.TodayOrdersCount.Should().BeEqualTo(7);
        await dashboard.RecentSales.Count.Should().BeEqualTo(6);
        await dashboard.RecentSales.Any(s => s.ReceiptNumber == "SAL-YESTERDAY").Should().BeEqualTo(false);
        await dashboard.RecentSales[0].ReceiptNumber.Should().BeEqualTo("SAL-TODAY-7");

        await dashboard.TotalReceiptsCount.Should().BeGreaterThanOrEqualTo(7);
        await dashboard.Receipts[0].Number.Should().BeEqualTo("PUR-RECENT-6");

        await dashboard.StockAlerts.Count.Should().BeEqualTo(6);
        await dashboard.StockAlertsCount.Should().BeGreaterThanOrEqualTo(7);
    }

    [Test]
    public async Task SaveCategoryAsync_WhenIdProvided_UpdatesExistingCategory_AndRejectsDuplicateName()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();

        var firstId = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput
        {
            Name = "Smart Audio",
            Description = "Speakers and headsets"
        });
        var secondId = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput
        {
            Name = "Phone Cases",
            Description = "Protective covers"
        });

        // Update name and description on firstId
        var savedId = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput
        {
            Id = firstId,
            Name = "Smart Audio & Hi-Fi",
            Description = "Wireless speakers and earbuds"
        });
        await savedId.Should().BeEqualTo(firstId);

        // Allow updating description while keeping the same name
        await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput
        {
            Id = firstId,
            Name = "Smart Audio & Hi-Fi",
            Description = "Updated audio description"
        });

        var rows = await inventory.CategoryRowsAsync(InventoryUser);
        var updated = rows.Single(c => c.Id == firstId);
        await updated.Name.Should().BeEqualTo("Smart Audio & Hi-Fi");
        await updated.Description.Should().BeEqualTo("Updated audio description");

        // Renaming to another existing category's name must fail
        await Assert.ThrowsAsync<System.ComponentModel.DataAnnotations.ValidationException>(() =>
            inventory.SaveCategoryAsync(InventoryUser, new CategoryInput
            {
                Id = firstId,
                Name = "Phone Cases"
            }));
        await secondId.Should().BeGreaterThan(0);
    }

    [Test]
    public async Task ProductDefaults_ReorderLevelIsZero_WhenNotSpecified()
    {
        var input = new ProductInput
        {
            Name = "Default Reorder Item",
            Unit = "piece",
            CostPrice = 10m,
            SellingPrice = 20m,
            SupplierId = 1,
            CategoryId = 1
        };

        await input.ReorderLevel.Should().BeEqualTo(0);

        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var productId = await inventory.SaveProductAsync(InventoryUser, null, input);
        var saved = await db.Products.AsNoTracking().SingleAsync(p => p.Id == productId);
        await saved.ReorderLevel.Should().BeEqualTo(0);

        // Seeded default product from migrations also should not remain at old default 5
        var defaultProduct = await db.Products.AsNoTracking().SingleAsync(p => p.Id == 1);
        await defaultProduct.ReorderLevel.Should().BeEqualTo(0);
    }

    [Test]
    public async Task ReceiveAsync_WithExplicitLineTotalAdjustment_PersistsExactTotalAndWeightedCost()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var productId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "Weighted Adjustment Item",
            Unit = "piece",
            CostPrice = 100m,
            SellingPrice = 150m,
            SupplierId = 1,
            CategoryId = 1
        });

        var command = new ReceiveCommand(
            RequestId: Guid.NewGuid(),
            SupplierId: 1,
            LocationId: 1,
            Lines: [new ReceiveLine(productId, Quantity: 10m, UnitCost: 100.33m, LineTotal: 1003.33m)],
            Payment: 0m,
            Method: PaymentMethod.Cash,
            Invoice: "INV-ADJ-03",
            Notes: "Includes 0.03 leftover extra cost");

        var result = await inventory.ReceiveAsync(InventoryUser, command);
        await result.Total.Should().BeEqualTo(1003.33m);

        var purchase = await db.Purchases.AsNoTracking()
            .Include(p => p.Items)
            .SingleAsync(p => p.Id == result.Id);
        await purchase.TotalAmount.Should().BeEqualTo(1003.33m);
        await purchase.Items.Single().UnitCost.Should().BeEqualTo(100.33m);
        await purchase.Items.Single().TotalAmount.Should().BeEqualTo(1003.33m);

        var product = await db.Products.AsNoTracking().SingleAsync(p => p.Id == productId);
        await product.CostPrice.Should().BeEqualTo(100.33m);
    }
}
