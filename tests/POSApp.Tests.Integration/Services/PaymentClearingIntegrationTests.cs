using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using POSApp.Client.DTOs;
using POSApp.Client.Enums;
using POSApp.Persistence;
using POSApp.Services;
using POSApp.Tests.Integration.Infrastructure;
using TUnit.Assertions.Should;

namespace POSApp.Tests.Integration.Services;

public class PaymentClearingIntegrationTests : PosIntegrationTestBase
{
    [Test]
    public async Task RecordPayout_CreatesGrossDepositAndFeeExpense_MaintainsExactBankStatementAndLocationAttribution()
    {
        await using var scope = CreateScope();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var clearing = scope.ServiceProvider.GetRequiredService<PaymentClearingService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // 1. Setup product with stock at location 1 (Main Store)
        var productId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = $"Card Clearing Product {Guid.NewGuid():N}",
            Unit = "piece",
            CostPrice = 200m,
            SellingPrice = 850m,
            SupplierId = 1,
            CategoryId = 1
        });

        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            RequestId: Guid.NewGuid(),
            SupplierId: 1,
            LocationId: 1,
            Lines: [new ReceiveLine(productId, Quantity: 5m, UnitCost: 200m)],
            Payment: 1000m,
            Method: PaymentMethod.BankTransfer,
            Invoice: "PO-CLEAR-001",
            Notes: "Stock for card clearing test"));

        // Get initial bank balance
        var bankAccount = await db.BankAccounts.SingleAsync(b => b.Code == "MAIN");
        var initialBankBalance = bankAccount.CurrentBalance;

        // 2. Complete sale with Card payment = 850 Tk
        var saleCommand = new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: 1,
            Lines: [new SalesLine(productId, Quantity: 1m, UnitPrice: 850m)],
            Discount: 0m,
            Payment: 850m,
            Method: PaymentMethod.Card,
            Notes: "Sale paid by card");

        var saleResult = await sales.SaveAsync(SalesUser, saleCommand, complete: true);
        await saleResult.Should().NotBeNull();

        // 3. Verify PaymentClearingEntry was created and is Unsettled
        var clearingEntries = await db.PaymentClearingEntries.AsNoTracking()
            .Where(e => e.Payment!.SaleId == saleResult.Id)
            .ToListAsync();
        await clearingEntries.Count.Should().BeEqualTo(1);
        var entry = clearingEntries[0];
        await entry.Status.Should().BeEqualTo(PaymentClearingStatus.Unsettled);
        await entry.GrossAmount.Should().BeEqualTo(850m);
        await entry.StockLocationId.Should().BeEqualTo(1);

        // 4. Record settlement payout: Gross 850, Net 800 (Fee = 50 Tk)
        var today = AccountingCalendar.Today(null);
        var payoutInput = new RecordPayoutInput
        {
            StockLocationId = 1,
            Method = PaymentMethod.Card,
            ClearingEntryIds = [entry.Id],
            GrossAmount = 850m,
            NetAmount = 800m,
            BusinessDate = today,
            Reference = "BATCH-SETTLE-850",
            Notes = "Reconciled with bank statement"
        };

        var payoutId = await clearing.RecordPayoutAsync(AdminUser, payoutInput);
        await payoutId.Should().BeGreaterThan(0);

        // 5. Verify Clearing Entry is now Settled
        var settledEntry = await db.PaymentClearingEntries.AsNoTracking().SingleAsync(e => e.Id == entry.Id);
        await settledEntry.Status.Should().BeEqualTo(PaymentClearingStatus.Settled);
        await settledEntry.PayoutId.Should().BeEqualTo(payoutId);

        // 6. Verify Bank Balance increased by exactly net +800
        var updatedBank = await db.BankAccounts.AsNoTracking().SingleAsync(b => b.Code == "MAIN");
        await updatedBank.CurrentBalance.Should().BeEqualTo(initialBankBalance + 800m);

        // 7. Verify Bank Movements:
        //    Must contain GROSS deposit (+850) and FEE deduction (-50)
        var todayStart = AccountingCalendar.At(today, TimeOnly.MinValue, null);
        var todayEnd = AccountingCalendar.At(today.AddDays(1), TimeOnly.MinValue, null);
        var bankMovements = await db.BankMovements.AsNoTracking()
            .Where(m => m.OccurredAt >= todayStart && m.OccurredAt < todayEnd)
            .OrderBy(m => m.Id)
            .ToListAsync();

        var grossMove = bankMovements.SingleOrDefault(m => m.Amount == 850m && m.Kind == CashMovementKind.Payout);
        await grossMove.Should().NotBeNull();
        await grossMove!.Notes.Should().Contain("850");

        var feeMove = bankMovements.SingleOrDefault(m => m.Amount == -50m && m.Kind == CashMovementKind.Expense);
        await feeMove.Should().NotBeNull();
        await feeMove!.ExpenseId.HasValue.Should().BeTrue();

        // 8. Verify Expense: 50 Tk attributed to Location 1 under Payment Processing Fees
        var expense = await db.Expenses.Include(e => e.CategoryDefinition).SingleOrDefaultAsync(e => e.Id == feeMove.ExpenseId!.Value);
        await expense.Should().NotBeNull();
        await expense!.Amount.Should().BeEqualTo(50m);
        await expense.StockLocationId.Should().BeEqualTo(1);
        await expense.CategoryDefinition!.Name.Should().BeEqualTo("Payment Processing Fees");
        await expense.Method.Should().BeEqualTo(PaymentMethod.BankTransfer);
    }

    [Test]
    public async Task GetClearingPage_PrerendersSuccessfully_WithStaticSsrAndInteractiveAuto()
    {
        var response = await AdminClient.GetAsync("/finance/clearing");
        var content = await response.Content.ReadAsStringAsync();

        await Assert.That(response.StatusCode).IsEqualTo(System.Net.HttpStatusCode.OK);
        await Assert.That(content).Contains("Card & Wallet Clearing");
        await Assert.That(content).Contains("Settlement Hub");
    }

    [Test]
    public async Task GetClearingApi_ReturnsPageData_Successfully()
    {
        var response = await AdminClient.GetAsync("/api/finance/clearing");
        await Assert.That(response.StatusCode).IsEqualTo(System.Net.HttpStatusCode.OK);
    }

    [Test]
    public async Task GetCodClearingPage_AndApi_WorkSuccessfully()
    {
        await using (var scope = CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<AppSettingsService>()
                .SaveAsync(AdminUser, new AppCustomizationInput { OnlineDeliveryEnabled = true });
        }

        var pageResponse = await AdminClient.GetAsync("/finance/cod-clearing");
        var content = await pageResponse.Content.ReadAsStringAsync();

        await Assert.That(pageResponse.StatusCode).IsEqualTo(System.Net.HttpStatusCode.OK);
        await Assert.That(content).Contains("COD &amp; Delivery Clearing");

        var apiResponse = await AdminClient.GetAsync("/api/delivery/clearing");
        await Assert.That(apiResponse.StatusCode).IsEqualTo(System.Net.HttpStatusCode.OK);
    }

    [Test]
    public async Task CodClearing_BatchDeductionAndBulkDeal_ComputesCourierExpensesAndDeliveryMarginReport()
    {
        await using var scope = CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppSettingsService>()
            .SaveAsync(AdminUser, new AppCustomizationInput { OnlineDeliveryEnabled = true });
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var clearing = scope.ServiceProvider.GetRequiredService<PaymentClearingService>();
        var delivery = scope.ServiceProvider.GetRequiredService<DeliveryClearingService>();
        var finance = scope.ServiceProvider.GetRequiredService<FinanceService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var productId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = $"COD Clearing Product {Guid.NewGuid():N}",
            Unit = "piece",
            CostPrice = 500m,
            SellingPrice = 1000m,
            SupplierId = 1,
            CategoryId = 1
        });
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            RequestId: Guid.NewGuid(),
            SupplierId: 1,
            LocationId: 1,
            Lines: [new ReceiveLine(productId, Quantity: 10m, UnitCost: 500m)],
            Payment: 5000m,
            Method: PaymentMethod.BankTransfer,
            Invoice: "PO-COD-001",
            Notes: "Stock for COD clearing test"));

        var customerId = await sales.AddCustomerAsync(SalesUser, new CustomerInput("COD Buyer", "01711111111", 0m)
        {
            Address = "Dhaka 1205"
        });

        var bankBefore = (await db.BankAccounts.AsNoTracking().SingleAsync(b => b.Code == "MAIN")).CurrentBalance;

        var today = AccountingCalendar.Today(null);

        // Create 3 COD orders of 1,000 + 150 delivery = 1,150 each (dispatched as PendingDelivery)
        var codSaleIds = new List<int>();
        for (var i = 1; i <= 3; i++)
        {
            var sale = await sales.SaveAsync(SalesUser, new SalesCommand(
                RequestId: Guid.NewGuid(),
                LocationId: 1,
                CustomerId: customerId,
                Lines: [new SalesLine(productId, Quantity: 1m, UnitPrice: 1000m)],
                Discount: 0m,
                Payment: 0m,
                Method: PaymentMethod.Cash,
                Notes: $"COD order {i}")
            {
                RequiresDelivery = true,
                DeliveryCharge = 150m,
                DeliveryCourier = "Steadfast",
                TrackingNumber = $"TRK-{i}",
                Payments = [new PaymentInput(PaymentMethod.CashOnDelivery, 1150m)]
            }, complete: true);
            codSaleIds.Add(sale.Id);
        }

        // Create 1 bulk-deal COD order of 1,150
        var bulkSale = await sales.SaveAsync(SalesUser, new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: customerId,
            Lines: [new SalesLine(productId, Quantity: 1m, UnitPrice: 1000m)],
            Discount: 0m,
            Payment: 0m,
            Method: PaymentMethod.Cash,
            Notes: "Bulk deal COD order")
        {
            RequiresDelivery = true,
            DeliveryCharge = 150m,
            DeliveryCourier = "BulkCourier",
            TrackingNumber = "BLK-1",
            Payments = [new PaymentInput(PaymentMethod.CashOnDelivery, 1150m)]
        }, complete: true);

        // Before delivery, COD orders are in PendingDelivery and NOT in Card & Wallet clearing
        var cardSummaryBefore = await clearing.GetSummaryAsync(AdminUser);
        await cardSummaryBefore.TotalAwaiting.Should().BeEqualTo(0m);
        var deliveryPageBefore = await delivery.GetPageDataAsync(AdminUser, locationId: 1);
        await deliveryPageBefore.Summary.PendingDeliveryCodTotal.Should().BeEqualTo(4600m);

        // Mark all 4 delivered -> creates unsettled COD clearing entries
        var codEntryIds = new List<int>();
        foreach (var sid in codSaleIds)
        {
            await delivery.MarkDeliveredAsync(AdminUser, new MarkDeliveredInput { SaleId = sid, DeliveryDate = today });
            var entry = await db.PaymentClearingEntries.AsNoTracking()
                .SingleAsync(e => e.Payment!.SaleId == sid && e.Method == PaymentMethod.CashOnDelivery);
            codEntryIds.Add(entry.Id);
        }
        await delivery.MarkDeliveredAsync(AdminUser, new MarkDeliveredInput { SaleId = bulkSale.Id, DeliveryDate = today });
        var bulkEntry = await db.PaymentClearingEntries.AsNoTracking()
            .SingleAsync(e => e.Payment!.SaleId == bulkSale.Id && e.Method == PaymentMethod.CashOnDelivery);

        // 1. Clear the 3 Steadfast orders: Gross 3450, Net 3105 (345 deducted = 10.0%)
        var payoutId = await delivery.RecordCodPayoutAsync(AdminUser, new RecordPayoutInput
        {
            StockLocationId = 1,
            Method = PaymentMethod.CashOnDelivery,
            ClearingEntryIds = codEntryIds,
            GrossAmount = 3450m,
            NetAmount = 3105m,
            BusinessDate = today,
            Reference = "COD-BATCH-1",
            Notes = "Steadfast settlement"
        });
        await payoutId.Should().BeGreaterThan(0);

        // 2. Bulk-deal clear with Net == Gross (0 deduction), then record manual expense in Courier / Delivery Charges
        await delivery.RecordCodPayoutAsync(AdminUser, new RecordPayoutInput
        {
            StockLocationId = 1,
            Method = PaymentMethod.CashOnDelivery,
            ClearingEntryIds = [bulkEntry.Id],
            GrossAmount = 1150m,
            NetAmount = 1150m,
            BusinessDate = today,
            Reference = "BULK-BATCH-1",
            Notes = "Bulk courier full remittance"
        });

        var courierCat = await db.ExpenseCategories.AsNoTracking().SingleAsync(c => c.Name == DeliveryClearingService.CourierExpenseCategoryName);
        await finance.AddExpenseAsync(AdminUser, new ExpenseInput
        {
            Amount = 100m,
            CategoryId = courierCat.Id,
            StockLocationId = 1,
            Method = PaymentMethod.BankTransfer,
            Notes = "Monthly BulkCourier bill"
        });

        var bankAfter = (await db.BankAccounts.AsNoTracking().SingleAsync(b => b.Code == "MAIN")).CurrentBalance;
        // +3105 from batch 1 + 1150 from batch 2 - 100 manual courier expense = +4155
        await bankAfter.Should().BeEqualTo(bankBefore + 4155m);

        var pageData = await delivery.GetPageDataAsync(AdminUser);
        var batch1Row = pageData.CodPayoutHistory.Single(p => p.Id == payoutId);
        await batch1Row.FeeAmount.Should().BeEqualTo(345m);
        await batch1Row.FeePercentage.Should().BeEqualTo(10.00m);

        // Delivery margin report
        var report = await delivery.GetDeliveryMarginReportAsync(AdminUser, today, today, locationId: 1);
        await report.Orders.Count.Should().BeEqualTo(4);
        await report.TotalDeliveryChargedOnDeductedOrders.Should().BeEqualTo(450m);
        await report.TotalActualDeliveryCostOnOrders.Should().BeEqualTo(345m);
        await report.TotalOrderMargin.Should().BeEqualTo(105m);
        await report.Orders.Single(o => o.ClearingEntryId == bulkEntry.Id).PaidViaCourierExpense.Should().BeTrue();
        await report.TotalCourierCategoryExpense.Should().BeEqualTo(445m);
    }
}
