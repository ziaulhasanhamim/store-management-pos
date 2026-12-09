using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using POSApp.Client.DTOs;
using POSApp.Client.Enums;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using POSApp.Services;
using POSApp.Tests.Integration.Infrastructure;

namespace POSApp.Tests.Integration.Services;

public class SalesServiceTests : PosIntegrationTestBase
{
    private async Task<int> SetupProductWithStockAsync(decimal cost, decimal price, decimal quantity)
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();

        var productId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = $"Test Product {Guid.NewGuid():N}",
            Unit = "piece",
            CostPrice = cost,
            SellingPrice = price,
            SupplierId = 1,
            CategoryId = 1
        });

        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            RequestId: Guid.NewGuid(),
            SupplierId: 1,
            LocationId: 1,
            Lines: [new ReceiveLine(productId, quantity, cost)],
            Payment: cost * quantity,
            Method: PaymentMethod.Cash,
            Invoice: $"INV-{Guid.NewGuid():N}"[..12],
            Notes: "Setup stock"));

        return productId;
    }

    [Test]
    public async Task SaveAsync_CompleteSale_DecrementsStock_UpdatesCustomerBalance_AndRecordsPayment()
    {
        var productId = await SetupProductWithStockAsync(cost: 100m, price: 200m, quantity: 10m);

        await using var scope = CreateScope();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // Total = 3 * 200 = 600. Payment = 400 (cash). Credit due = 200.
        var saleCommand = new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: 1,
            Lines: [new SalesLine(productId, Quantity: 3, UnitPrice: 200m)],
            Discount: 0m,
            Payment: 400m,
            Method: PaymentMethod.Cash,
            Notes: "Direct service sale test");

        var result = await sales.SaveAsync(SalesUser, saleCommand, complete: true);
        await result.Should().NotBeNull();
        await result.Id.Should().BeGreaterThan(0);

        // 1. Verify stock decremented to 7
        var balance = await db.InventoryBalances.AsNoTracking()
            .SingleOrDefaultAsync(b => b.ProductId == productId && b.StockLocationId == 1);
        await balance.Should().NotBeNull();
        await balance!.QuantityOnHand.Should().BeEqualTo(7m);

        // 2. Verify negative inventory movement logged
        var movement = await db.InventoryMovements.AsNoTracking()
            .FirstOrDefaultAsync(m => m.ProductId == productId && m.Type == InventoryMovementType.Sale);
        await movement.Should().NotBeNull();
        await movement!.Quantity.Should().BeEqualTo(-3m);

        // 3. Verify customer balance updated for unpaid credit (200)
        var customerBalance = await db.CustomerBalances.AsNoTracking()
            .SingleOrDefaultAsync(cb => cb.CustomerId == 1);
        await customerBalance.Should().NotBeNull();
        await customerBalance!.CurrentBalance.Should().BeEqualTo(200m);

        // 4. Verify cash movement recorded for payment (400)
        var cashMovements = await db.CashMovements.AsNoTracking().ToListAsync();
        var saleCash = cashMovements.FirstOrDefault(cm => cm.Amount == 400m);
        await saleCash.Should().NotBeNull();
    }

    [Test]
    public async Task SaveAsync_DraftSale_DoesNotDecrementStock_AndCanBeRetrieved()
    {
        var productId = await SetupProductWithStockAsync(cost: 50m, price: 100m, quantity: 5m);

        await using var scope = CreateScope();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var draftId = Guid.NewGuid();
        var saleCommand = new SalesCommand(
            RequestId: draftId,
            LocationId: 1,
            CustomerId: 1,
            Lines: [new SalesLine(productId, Quantity: 2, UnitPrice: 100m)],
            Discount: 0m,
            Payment: 0m,
            Method: PaymentMethod.Cash,
            Notes: "Draft for later");

        var result = await sales.SaveAsync(SalesUser, saleCommand, complete: false);
        await result.Should().NotBeNull();

        // Stock must still be 5
        var balance = await db.InventoryBalances.AsNoTracking()
            .SingleOrDefaultAsync(b => b.ProductId == productId && b.StockLocationId == 1);
        await balance!.QuantityOnHand.Should().BeEqualTo(5m);

        // Retrieve draft
        var retrievedDraft = await sales.DraftAsync(SalesUser, draftId);
        await retrievedDraft.Should().NotBeNull();
        await retrievedDraft!.RequestId.Should().BeEqualTo(draftId);
        await retrievedDraft.Notes.Should().BeEqualTo("Draft for later");
        await retrievedDraft.Lines.Length.Should().BeEqualTo(1);
        await retrievedDraft.Lines[0].Quantity.Should().BeEqualTo(2m);
    }

    [Test]
    public async Task SaveAsync_WhenFractionalQuantityOnWholeUnitProduct_ThrowsValidationException()
    {
        var productId = await SetupProductWithStockAsync(cost: 30m, price: 60m, quantity: 10m);

        await using var scope = CreateScope();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();

        // Try selling 1.5 units when AllowFractionUnit is false (default for piece products)
        var saleCommand = new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: 1,
            Lines: [new SalesLine(productId, Quantity: 1.5m, UnitPrice: 60m)],
            Discount: 0m,
            Payment: 90m,
            Method: PaymentMethod.Cash,
            Notes: "Should fail due to fractional quantity");

        await Assert.ThrowsAsync<ValidationException>(() => sales.SaveAsync(SalesUser, saleCommand, complete: true));
    }

    [Test]
    public async Task BillAsync_ReturnsCorrectSaleDetails_AndTracksVoidStatus()
    {
        var productId = await SetupProductWithStockAsync(cost: 40m, price: 80m, quantity: 10m);

        await using var scope = CreateScope();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var records = scope.ServiceProvider.GetRequiredService<RecordAdministration>();

        var saleCommand = new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: 1,
            Lines: [new SalesLine(productId, Quantity: 2, UnitPrice: 80m)],
            Discount: 10m,
            Payment: 150m,
            Method: PaymentMethod.Cash,
            Notes: "Sale to verify bill and void");

        var saleResult = await sales.SaveAsync(SalesUser, saleCommand, complete: true);

        // 1. Check bill
        var bill = await sales.BillAsync(AdminUser, saleResult.Id);
        await bill.Should().NotBeNull();
        await bill!.Subtotal.Should().BeEqualTo(160m);
        await bill.Discount.Should().BeEqualTo(10m);
        await bill.Total.Should().BeEqualTo(150m);
        await bill.Paid.Should().BeEqualTo(150m);
        await bill.IsVoided.Should().BeFalse();

        // 2. Void sale via RecordAdministration
        var recordData = await records.FindAsync(AdminUser, "sale", saleResult.Id);
        await recordData.Should().NotBeNull();

        await records.ChangeAsync(AdminUser, "sale", saleResult.Id, new RecordCorrectionInput
        {
            PartyId = recordData!.PartyId,
            Reason = "Item damaged during packaging, sale canceled and voided",
            ExpectedRevision = recordData.Revision
        }, delete: true);

        // 3. Verify bill shows IsVoided = true
        var voidedBill = await sales.BillAsync(AdminUser, saleResult.Id);
        await voidedBill.Should().NotBeNull();
        await voidedBill!.IsVoided.Should().BeTrue();

        // 4. Verify stock was restored to 10
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var balance = await db.InventoryBalances.AsNoTracking()
            .SingleOrDefaultAsync(b => b.ProductId == productId && b.StockLocationId == 1);
        await balance!.QuantityOnHand.Should().BeEqualTo(10m);
    }

    [Test]
    public async Task SaveAsync_CompleteSaleWithoutOpenShift_SucceedsOnContinuousDrawer()
    {
        var productId = await SetupProductWithStockAsync(cost: 50m, price: 100m, quantity: 10m);

        await using var scope = CreateScope();
        var drawerService = scope.ServiceProvider.GetRequiredService<CashDrawerService>();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();

        // 1. Close drawer for location 1
        var closeInput = new CloseCashInput
        {
            SessionId = 1,
            ActualCash = 99500m,
            Confirmed = true,
            Notes = "Closing for test"
        };
        await drawerService.CloseAsync(AdminUser, closeInput);

        // 2. Under continuous ledger, completing a sale succeeds directly without an open shift
        var cashSale = new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: 1,
            Lines: [new SalesLine(productId, Quantity: 1, UnitPrice: 100m)],
            Discount: 0m,
            Payment: 100m,
            Method: PaymentMethod.Cash,
            Notes: "Sale completed on continuous drawer");

        var result = await sales.SaveAsync(SalesUser, cashSale, complete: true);
        await result.Completed.Should().BeTrue();

        // 3. Card sale also succeeds on continuous ledger
        var cardSale = cashSale with { RequestId = Guid.NewGuid(), Method = PaymentMethod.Card };
        var cardResult = await sales.SaveAsync(SalesUser, cardSale, complete: true);
        await cardResult.Completed.Should().BeTrue();

        // 4. Saving as draft (complete: false) also succeeds
        var draftSale = cashSale with { RequestId = Guid.NewGuid(), Notes = "Draft saved while drawer closed" };
        var draftResult = await sales.SaveAsync(SalesUser, draftSale, complete: false);
        await draftResult.Should().NotBeNull();
    }

    [Test]
    public async Task OptionsAsync_ReturnsAssignedDefaultLocation_AndAccurateOpenLocationIds()
    {
        await using var scope = CreateScope();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var drawerService = scope.ServiceProvider.GetRequiredService<CashDrawerService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // Add a second selling location (North Outlet)
        var northId = await inventory.AddLocationAsync(AdminUser, "North Outlet Test", canSell: true);

        // Assign SalesUser (Id 3) to North Outlet
        var user = await db.Users.SingleAsync(u => u.Id == 3);
        user.CashLocationId = northId;
        await db.SaveChangesAsync();

        // Check options: Location 1 drawer is open (seeded in DB), Location 2 (north) has no open drawer
        var options = await sales.OptionsAsync(SalesUser);
        await options.DefaultLocationId.Should().BeEqualTo(northId);
        await options.OpenLocationIds.Should().Contain(1);
        await options.OpenLocationIds.Should().NotContain(northId);

        // Now open drawer for North Outlet
        await drawerService.OpenAsync(AdminUser, new OpenCashInput
        {
            RequestId = Guid.NewGuid(),
            StockLocationId = northId,
            OpeningCash = 200m
        });

        // Re-check options: both location 1 and northId must be in OpenLocationIds
        var optionsAfterOpen = await sales.OptionsAsync(SalesUser);
        await optionsAfterOpen.OpenLocationIds.Should().Contain(1);
        await optionsAfterOpen.OpenLocationIds.Should().Contain(northId);
    }

    [Test]
    public async Task VoidSale_UsingBillRevision_SucceedsAndRestoresStock()
    {
        var productId = await SetupProductWithStockAsync(cost: 40m, price: 80m, quantity: 10m);

        await using var scope = CreateScope();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var records = scope.ServiceProvider.GetRequiredService<RecordAdministration>();

        var saleCommand = new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: 1,
            Lines: [new SalesLine(productId, Quantity: 2, UnitPrice: 80m)],
            Discount: 0m,
            Payment: 160m,
            Method: PaymentMethod.Cash,
            Notes: "Sale for bill revision void test");

        var saleResult = await sales.SaveAsync(SalesUser, saleCommand, complete: true);
        var bill = await sales.BillAsync(AdminUser, saleResult.Id);
        await bill.Should().NotBeNull();
        await string.IsNullOrWhiteSpace(bill!.Revision).Should().BeFalse();

        // Void using bill.Revision directly as done on the Bill.razor page
        await records.ChangeAsync(AdminUser, "sale", saleResult.Id, new RecordCorrectionInput
        {
            Reason = "Voided from bill UI",
            ExpectedRevision = bill.Revision
        }, delete: true);

        var voidedBill = await sales.BillAsync(AdminUser, saleResult.Id);
        await voidedBill.Should().NotBeNull();
        await voidedBill!.IsVoided.Should().BeTrue();

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var balance = await db.InventoryBalances.AsNoTracking()
            .SingleOrDefaultAsync(b => b.ProductId == productId && b.StockLocationId == 1);
        await balance!.QuantityOnHand.Should().BeEqualTo(10m);
    }

    [Test]
    public async Task VoidSale_WithMismatchedRevision_ThrowsValidationException()
    {
        var productId = await SetupProductWithStockAsync(cost: 40m, price: 80m, quantity: 10m);

        await using var scope = CreateScope();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var records = scope.ServiceProvider.GetRequiredService<RecordAdministration>();

        var saleCommand = new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: 1,
            Lines: [new SalesLine(productId, Quantity: 1, UnitPrice: 80m)],
            Discount: 0m,
            Payment: 80m,
            Method: PaymentMethod.Cash,
            Notes: "Sale for mismatched revision void test");

        var saleResult = await sales.SaveAsync(SalesUser, saleCommand, complete: true);

        await Assert.ThrowsAsync<ValidationException>(() => records.ChangeAsync(AdminUser, "sale", saleResult.Id, new RecordCorrectionInput
        {
            Reason = "Void with bad revision",
            ExpectedRevision = "2020-01-01T00:00:00.0000000+00:00"
        }, delete: true));
    }

    [Test]
    public async Task SaveAsync_WhenCustomerHasPreviousDue_AllowsPaymentUpToGrandTotal_AndClearsBalance()
    {
        var productId = await SetupProductWithStockAsync(cost: 100m, price: 200m, quantity: 10m);

        await using var scope = CreateScope();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // Set customer 1's balance to 500
        var customerBalance = await db.CustomerBalances.SingleOrDefaultAsync(cb => cb.CustomerId == 1);
        if (customerBalance is null)
        {
            customerBalance = new CustomerBalance { CustomerId = 1, CurrentBalance = 500m, OpeningBalance = 500m, OpenedAt = DateTimeOffset.UtcNow };
            db.CustomerBalances.Add(customerBalance);
        }
        else
        {
            customerBalance.CurrentBalance = 500m;
        }
        await db.SaveChangesAsync();

        // Sale: 1 item @ 200m => order total 200m.
        // Customer previous due = 500m. Grand total = 700m.
        // Customer pays 700m in full (covering both order and past due).
        var saleCommand = new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: 1,
            Lines: [new SalesLine(productId, Quantity: 1, UnitPrice: 200m)],
            Discount: 0m,
            Payment: 0m,
            Method: PaymentMethod.Cash,
            Notes: "Sale clearing previous due")
        {
            Payments = [new PaymentInput(PaymentMethod.Cash, 700m)]
        };

        var result = await sales.SaveAsync(SalesUser, saleCommand, complete: true);
        await result.Completed.Should().BeTrue();
        await result.Total.Should().BeEqualTo(200m);
        await result.Paid.Should().BeEqualTo(700m);
        await result.Due.Should().BeEqualTo(0m);

        // Verify customer balance in DB is now 0 (500 + 200 - 700 = 0)
        var updatedBalance = await db.CustomerBalances.AsNoTracking().SingleAsync(cb => cb.CustomerId == 1);
        await updatedBalance.CurrentBalance.Should().BeEqualTo(0m);

        // Verify Bill reflects the previous due and grand total
        var bill = await sales.BillAsync(AdminUser, result.Id);
        await bill.Should().NotBeNull();
        await bill!.Total.Should().BeEqualTo(200m);
        await bill.PreviousDue.Should().BeEqualTo(500m);
        await bill.Paid.Should().BeEqualTo(700m);
    }

    [Test]
    public async Task SaveAsync_DeliveryChargeAndCodAdvanceFlow_SeparatesRevenueAndReversesClearingOnVoid()
    {
        var productId = await SetupProductWithStockAsync(cost: 600m, price: 1000m, quantity: 5m);

        await using var scope = CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppSettingsService>()
            .SaveAsync(AdminUser, new AppCustomizationInput { OnlineDeliveryEnabled = true });
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var finance = scope.ServiceProvider.GetRequiredService<FinanceService>();
        var closing = scope.ServiceProvider.GetRequiredService<ClosingService>();
        var records = scope.ServiceProvider.GetRequiredService<RecordAdministration>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // Reject delivery charge when RequiresDelivery is false
        var invalidCommand = new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: 1,
            Lines: [new SalesLine(productId, Quantity: 1m, UnitPrice: 1000m)],
            Discount: 0m,
            Payment: 1150m,
            Method: PaymentMethod.Cash,
            Notes: "Invalid delivery")
        {
            RequiresDelivery = false,
            DeliveryCharge = 150m
        };
        await Assert.ThrowsAsync<ValidationException>(() => sales.SaveAsync(SalesUser, invalidCommand, complete: true));

        // Create delivery customer with phone and address
        var customerId = await sales.AddCustomerAsync(SalesUser, new CustomerInput("Delivery Customer", "01700000001", 0m)
        {
            Address = "House 12, Road 3, Dhaka"
        });

        // Customer without address cannot complete a COD order
        var noAddressCustomerId = await sales.AddCustomerAsync(SalesUser, new CustomerInput("No Address Customer", "01700000002", 0m));
        var missingAddressCod = new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: noAddressCustomerId,
            Lines: [new SalesLine(productId, Quantity: 1m, UnitPrice: 1000m)],
            Discount: 0m,
            Payment: 0m,
            Method: PaymentMethod.Cash,
            Notes: "Missing address COD")
        {
            RequiresDelivery = true,
            DeliveryCharge = 150m,
            Payments = [new PaymentInput(PaymentMethod.CashOnDelivery, 1150m)]
        };
        await Assert.ThrowsAsync<ValidationException>(() => sales.SaveAsync(SalesUser, missingAddressCod, complete: true));

        // Complete order: products 1000 + delivery 150 = 1150; 150 MobileWallet advance + 1000 COD
        var draftId = Guid.NewGuid();
        var codCommand = new SalesCommand(
            RequestId: draftId,
            LocationId: 1,
            CustomerId: customerId,
            Lines: [new SalesLine(productId, Quantity: 1m, UnitPrice: 1000m)],
            Discount: 0m,
            Payment: 0m,
            Method: PaymentMethod.Cash,
            Notes: "COD order")
        {
            RequiresDelivery = true,
            DeliveryCharge = 150m,
            DeliveryCourier = "Steadfast",
            TrackingNumber = "SF-12345",
            Payments =
            [
                new PaymentInput(PaymentMethod.MobileWallet, 150m),
                new PaymentInput(PaymentMethod.CashOnDelivery, 1000m)
            ]
        };

        var delivery = scope.ServiceProvider.GetRequiredService<DeliveryClearingService>();
        var reports = scope.ServiceProvider.GetRequiredService<ReportService>();

        var result = await sales.SaveAsync(SalesUser, codCommand, complete: true);
        await result.PendingDelivery.Should().BeTrue();
        await result.Total.Should().BeEqualTo(1150m);
        await result.Paid.Should().BeEqualTo(150m);
        await result.Due.Should().BeEqualTo(0m);

        // Stock decremented to 4; no CustomerBalance Invoice entry created while pending
        var stock = await db.InventoryBalances.AsNoTracking().SingleAsync(b => b.ProductId == productId && b.StockLocationId == 1);
        await stock.QuantityOnHand.Should().BeEqualTo(4m);
        var pendingCustomerBalance = await db.CustomerBalances.AsNoTracking().SingleAsync(cb => cb.CustomerId == customerId);
        await pendingCustomerBalance.CurrentBalance.Should().BeEqualTo(0m);
        await (await db.CustomerBalanceEntries.AsNoTracking().AnyAsync(e => e.SaleId == result.Id)).Should().BeFalse();

        // While PendingDelivery: ONLY MobileWallet advance clearing entry exists; order is NOT in sales/profit reports
        var pendingEntries = await db.PaymentClearingEntries.AsNoTracking()
            .Where(e => e.Payment!.SaleId == result.Id)
            .ToListAsync();
        await pendingEntries.Count.Should().BeEqualTo(1);
        await pendingEntries[0].Method.Should().BeEqualTo(PaymentMethod.MobileWallet);

        var today = AccountingCalendar.Today(null);
        var pendingProfit = await finance.ProfitAsync(AdminUser, "custom", today, today, "day");
        await pendingProfit.Revenue.Should().BeEqualTo(0m);
        await pendingProfit.DeliveryIncome.Should().BeEqualTo(0m);

        var pendingBill = await sales.BillAsync(AdminUser, result.Id);
        await pendingBill!.IsPendingDelivery.Should().BeTrue();
        await pendingBill.PendingCodAmount.Should().BeEqualTo(1000m);
        await pendingBill.Payments.Length.Should().BeEqualTo(1);

        // Mark Delivered -> transitions to Completed, posts CustomerBalance & creates COD clearing entry (1000)
        await delivery.MarkDeliveredAsync(AdminUser, new MarkDeliveredInput
        {
            SaleId = result.Id,
            DeliveryDate = today
        });

        var custBalance = await db.CustomerBalances.AsNoTracking().SingleAsync(cb => cb.CustomerId == customerId);
        await custBalance.CurrentBalance.Should().BeEqualTo(0m);

        var clearingEntries = await db.PaymentClearingEntries.AsNoTracking()
            .Where(e => e.Payment!.SaleId == result.Id)
            .OrderBy(e => e.Id)
            .ToListAsync();
        await clearingEntries.Count.Should().BeEqualTo(2);
        await clearingEntries.Single(e => e.Method == PaymentMethod.MobileWallet).GrossAmount.Should().BeEqualTo(150m);
        await clearingEntries.Single(e => e.Method == PaymentMethod.CashOnDelivery).GrossAmount.Should().BeEqualTo(1000m);

        // Bill exposes delivery metadata and both payments
        var bill = await sales.BillAsync(AdminUser, result.Id);
        await bill.Should().NotBeNull();
        await bill!.IsPendingDelivery.Should().BeFalse();
        await bill.RequiresDelivery.Should().BeTrue();
        await bill.DeliveryCharge.Should().BeEqualTo(150m);
        await bill.DeliveryCourier.Should().BeEqualTo("Steadfast");
        await bill.TrackingNumber.Should().BeEqualTo("SF-12345");
        await bill.Payments.Length.Should().BeEqualTo(2);

        // Sales report (/reports/sales) excludes delivery charge (shows 1000, not 1150)
        var salesReport = await reports.ReadAsync(AdminUser, sales: true, period: "custom", start: today, end: today);
        var reportRow = salesReport.Rows.Single(r => r.Id == result.Id);
        await reportRow.Total.Should().BeEqualTo(1000m);
        await reportRow.DeliveryCharge.Should().BeEqualTo(150m);
        await reportRow.Profit.Should().BeEqualTo(400m);
        await salesReport.DeliveryTotal.Should().BeEqualTo(150m);

        // Profit report separates product revenue (1000) from delivery income (150)
        var profit = await finance.ProfitAsync(AdminUser, "custom", today, today, "day");
        await profit.Revenue.Should().BeEqualTo(1000m);
        await profit.DeliveryIncome.Should().BeEqualTo(150m);
        await profit.Cogs.Should().BeEqualTo(600m);

        var dayClosing = await closing.ReadAsync(AdminUser, today, ClosingKind.Day);
        await dayClosing.Revenue.Should().BeEqualTo(1000m);
        await dayClosing.DeliveryIncome.Should().BeEqualTo(150m);
        await dayClosing.Daily!.AwaitingPayout!.CodAmount.Should().BeEqualTo(1000m);

        // Non-sale expense cannot use CashOnDelivery
        await Assert.ThrowsAsync<ValidationException>(() => finance.AddExpenseAsync(SalesUser, new ExpenseInput
        {
            Amount = 50m,
            Category = ExpenseCategory.Other,
            Method = PaymentMethod.CashOnDelivery,
            Notes = "Should fail"
        }));

        // Voiding reverses both clearing entries
        await records.ChangeAsync(AdminUser, "sale", result.Id, new RecordCorrectionInput
        {
            Reason = "Customer cancelled",
            ExpectedRevision = bill.Revision
        }, delete: true);

        var reversedEntries = await db.PaymentClearingEntries.AsNoTracking()
            .Where(e => e.Payment!.SaleId == result.Id)
            .ToListAsync();
        await reversedEntries.All(e => e.Status == PaymentClearingStatus.Reversed).Should().BeTrue();
    }

    [Test]
    public async Task SaveAsync_CodIncludingCustomerPreviousDue_AllowsCollectingGrandTotalAndClearsBalanceOnDelivery()
    {
        var productId = await SetupProductWithStockAsync(cost: 2000m, price: 3000m, quantity: 3m);

        await using var scope = CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppSettingsService>()
            .SaveAsync(AdminUser, new AppCustomizationInput { OnlineDeliveryEnabled = true });
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var delivery = scope.ServiceProvider.GetRequiredService<DeliveryClearingService>();
        var integrity = scope.ServiceProvider.GetRequiredService<BalanceIntegrityService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var customerId = await sales.AddCustomerAsync(AdminUser, new CustomerInput("Due + COD Buyer", "01733334444", 1000m)
        {
            Address = "Dhanmondi 27, Dhaka"
        });

        var result = await sales.SaveAsync(SalesUser, new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: customerId,
            Lines: [new SalesLine(productId, Quantity: 1m, UnitPrice: 3000m)],
            Discount: 0m,
            Payment: 0m,
            Method: PaymentMethod.Cash,
            Notes: "Collect invoice + previous due on COD")
        {
            RequiresDelivery = true,
            DeliveryCharge = 150m,
            DeliveryCourier = "Steadfast",
            Payments = [new PaymentInput(PaymentMethod.CashOnDelivery, 4150m)]
        }, complete: true);

        await result.PendingDelivery.Should().BeTrue();
        await result.Total.Should().BeEqualTo(3150m);
        await result.Due.Should().BeEqualTo(0m);

        var pendingBill = await sales.BillAsync(AdminUser, result.Id);
        await pendingBill!.IsPendingDelivery.Should().BeTrue();
        await pendingBill.PreviousDue.Should().BeEqualTo(1000m);
        await pendingBill.PendingCodAmount.Should().BeEqualTo(4150m);

        var today = AccountingCalendar.Today(null);
        await delivery.MarkDeliveredAsync(AdminUser, new MarkDeliveredInput
        {
            SaleId = result.Id,
            DeliveryDate = today
        });

        var balanceAfterDelivery = await db.CustomerBalances.AsNoTracking().SingleAsync(cb => cb.CustomerId == customerId);
        await balanceAfterDelivery.CurrentBalance.Should().BeEqualTo(0m);

        var codEntry = await db.PaymentClearingEntries.AsNoTracking()
            .SingleAsync(e => e.Payment!.SaleId == result.Id && e.Method == PaymentMethod.CashOnDelivery);
        await codEntry.GrossAmount.Should().BeEqualTo(4150m);

        var issues = await integrity.ReadAsync(AdminUser);
        await issues.Count.Should().BeEqualTo(0);
    }
}
