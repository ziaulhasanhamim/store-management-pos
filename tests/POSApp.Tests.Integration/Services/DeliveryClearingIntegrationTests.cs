using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using POSApp.Client.DTOs;
using POSApp.Client.Enums;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using POSApp.Services;
using POSApp.Tests.Integration.Infrastructure;
using TUnit.Assertions.Should;

namespace POSApp.Tests.Integration.Services;

public class DeliveryClearingIntegrationTests : PosIntegrationTestBase
{
    private static Task EnableDeliveryAsync(AsyncServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<AppSettingsService>()
            .SaveAsync(CreatePrincipal(1, "Admin", Client.Security.AppRoles.Admin),
                new AppCustomizationInput { OnlineDeliveryEnabled = true, DefaultDeliveryCharge = 0m });

    [Test]
    public async Task ReturnDelivery_RestoresStockRefundsCashOrBankRecordsOptionalCourierExpenseAndFine_AndKeepsBalanceIntegrityClean()
    {
        await using var scope = CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppSettingsService>()
            .SaveAsync(AdminUser, new AppCustomizationInput { OnlineDeliveryEnabled = true });
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var delivery = scope.ServiceProvider.GetRequiredService<DeliveryClearingService>();
        var closing = scope.ServiceProvider.GetRequiredService<ClosingService>();
        var finance = scope.ServiceProvider.GetRequiredService<FinanceService>();
        var integrity = scope.ServiceProvider.GetRequiredService<BalanceIntegrityService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var productId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = $"RTO Product {Guid.NewGuid():N}",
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
            Lines: [new ReceiveLine(productId, Quantity: 5m, UnitCost: 500m)],
            Payment: 2500m,
            Method: PaymentMethod.BankTransfer,
            Invoice: "PO-RTO-001",
            Notes: "Stock for RTO test"));

        var customerId = await sales.AddCustomerAsync(SalesUser, new CustomerInput("RTO Customer", "01799999999", 0m)
        {
            Address = "Banani, Dhaka"
        });

        var bankBefore = (await db.BankAccounts.AsNoTracking().SingleAsync(b => b.Code == "MAIN")).CurrentBalance;
        var drawerBefore = (await db.CashDrawers.AsNoTracking().SingleAsync(d => d.StockLocationId == 1)).CurrentCash;
        var today = AccountingCalendar.Today(null);

        // Dispatch order: 1,000 + 130 delivery = 1,130 total; 200 Cash advance + 930 COD
        var order1 = await sales.SaveAsync(SalesUser, new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: customerId,
            Lines: [new SalesLine(productId, Quantity: 1m, UnitPrice: 1000m)],
            Discount: 0m,
            Payment: 0m,
            Method: PaymentMethod.Cash,
            Notes: "Order 1 RTO with fine")
        {
            RequiresDelivery = true,
            DeliveryCharge = 130m,
            DeliveryCourier = "Pathao",
            TrackingNumber = "PTH-1",
            Payments =
            [
                new PaymentInput(PaymentMethod.Cash, 200m),
                new PaymentInput(PaymentMethod.CashOnDelivery, 930m)
            ]
        }, complete: true);

        // Dispatch second order: 1,000 + 130 delivery = 1,130 total; 1,130 COD (0 advance, will return with 0 expense and 0 fine)
        var order2 = await sales.SaveAsync(SalesUser, new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: customerId,
            Lines: [new SalesLine(productId, Quantity: 1m, UnitPrice: 1000m)],
            Discount: 0m,
            Payment: 0m,
            Method: PaymentMethod.Cash,
            Notes: "Order 2 RTO no fine")
        {
            RequiresDelivery = true,
            DeliveryCharge = 130m,
            DeliveryCourier = "Pathao",
            TrackingNumber = "PTH-2",
            Payments = [new PaymentInput(PaymentMethod.CashOnDelivery, 1130m)]
        }, complete: true);

        // Stock should be 5 - 2 = 3 while both are PendingDelivery
        var stockWhilePending = await db.InventoryBalances.AsNoTracking().SingleAsync(b => b.ProductId == productId && b.StockLocationId == 1);
        await stockWhilePending.QuantityOnHand.Should().BeEqualTo(3m);

        // Return Order 1: refund 200, courier charge 130, fine 150 (all settled through Bank)
        await delivery.ReturnDeliveryAsync(AdminUser, new ReturnDeliveryInput
        {
            SaleId = order1.Id,
            ReturnDate = today,
            RefundAmount = 200m,
            CourierChargeExpense = 130m,
            CustomerFineAmount = 150m,
            Notes = "Customer cancelled at doorstep, fined 150"
        });

        // Return Order 2: 0 refund, 0 courier expense, 0 fine (unreachable customer)
        await delivery.ReturnDeliveryAsync(AdminUser, new ReturnDeliveryInput
        {
            SaleId = order2.Id,
            ReturnDate = today,
            RefundAmount = 0m,
            CourierChargeExpense = 0m,
            CustomerFineAmount = 0m,
            Notes = "Customer unreachable"
        });

        // Stock fully restored to 5
        var stockAfterReturn = await db.InventoryBalances.AsNoTracking().SingleAsync(b => b.ProductId == productId && b.StockLocationId == 1);
        await stockAfterReturn.QuantityOnHand.Should().BeEqualTo(5m);

        // Cash drawer: +200 upfront cash advance on order1 only
        var drawerAfter = (await db.CashDrawers.AsNoTracking().SingleAsync(d => d.StockLocationId == 1)).CurrentCash;
        await drawerAfter.Should().BeEqualTo(drawerBefore + 200m);

        // Bank: -200 refund - 130 courier expense + 150 fine = -180
        var bankAfter = (await db.BankAccounts.AsNoTracking().SingleAsync(b => b.Code == "MAIN")).CurrentBalance;
        await bankAfter.Should().BeEqualTo(bankBefore - 180m);

        // Closing & Finance Profit: Revenue=0, DeliveryIncome=0, DeliveryFines=150, Expenses=130, NetProfit adds +150 - 130 = +20 from delivery return
        var closingTotals = await closing.ReadAsync(AdminUser, today, ClosingKind.Day);
        await closingTotals.Revenue.Should().BeEqualTo(0m);
        await closingTotals.DeliveryIncome.Should().BeEqualTo(0m);
        await closingTotals.DeliveryFines.Should().BeEqualTo(150m);
        await closingTotals.Expenses.Should().BeEqualTo(130m);
        await FinanceProfit.Net(closingTotals).Should().BeEqualTo(20m);

        var profitReport = await finance.ProfitAsync(AdminUser, "custom", today, today, "day");
        await profitReport.DeliveryFines.Should().BeEqualTo(150m);
        await profitReport.Expenses.Should().BeEqualTo(130m);

        // Returned bill exposes status and return breakdown
        var returnedBill = await sales.BillAsync(AdminUser, order1.Id);
        await returnedBill!.IsDeliveryReturned.Should().BeTrue();
        await returnedBill.DeliveryReturnFine.Should().BeEqualTo(150m);
        await returnedBill.DeliveryReturnCourierCost.Should().BeEqualTo(130m);
        await returnedBill.DeliveryReturnRefund.Should().BeEqualTo(200m);

        // Delivery margin report captures returned orders, fines, and return courier expenses
        var margin = await delivery.GetDeliveryMarginReportAsync(AdminUser, today, today, locationId: 1);
        await margin.ReturnedOrderCount.Should().BeEqualTo(2);
        await margin.TotalDeliveryFines.Should().BeEqualTo(150m);
        await margin.TotalCourierReturnExpense.Should().BeEqualTo(130m);
        await margin.TotalCourierCategoryExpense.Should().BeEqualTo(130m);

        // Balance integrity must report zero issues
        var issues = await integrity.ReadAsync(AdminUser);
        await issues.Count.Should().BeEqualTo(0);
    }

    [Test]
    public async Task DeliverAndSettleNow_PlusVoidPendingDelivery_KeepAccountingAndInventoryBalanced()
    {
        await using var scope = CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppSettingsService>()
            .SaveAsync(AdminUser, new AppCustomizationInput { OnlineDeliveryEnabled = true });
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var delivery = scope.ServiceProvider.GetRequiredService<DeliveryClearingService>();
        var records = scope.ServiceProvider.GetRequiredService<RecordAdministration>();
        var integrity = scope.ServiceProvider.GetRequiredService<BalanceIntegrityService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var productId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = $"Direct Deliver Product {Guid.NewGuid():N}",
            Unit = "piece",
            CostPrice = 400m,
            SellingPrice = 800m,
            SupplierId = 1,
            CategoryId = 1
        });
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            RequestId: Guid.NewGuid(),
            SupplierId: 1,
            LocationId: 1,
            Lines: [new ReceiveLine(productId, Quantity: 4m, UnitCost: 400m)],
            Payment: 1600m,
            Method: PaymentMethod.BankTransfer,
            Invoice: "PO-DEL-NOW",
            Notes: "Stock"));

        var customerId = await sales.AddCustomerAsync(SalesUser, new CustomerInput("Direct Buyer", "01712345678", 0m)
        {
            Address = "Gulshan 2"
        });
        var bankBefore = (await db.BankAccounts.AsNoTracking().SingleAsync(b => b.Code == "MAIN")).CurrentBalance;
        var today = AccountingCalendar.Today(null);

        // Order A: Delivered and COD settled immediately with 80 Tk courier deduction (800 + 100 = 900 -> net 820)
        var orderA = await sales.SaveAsync(SalesUser, new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: customerId,
            Lines: [new SalesLine(productId, Quantity: 1m, UnitPrice: 800m)],
            Discount: 0m,
            Payment: 0m,
            Method: PaymentMethod.Cash,
            Notes: "Order A")
        {
            RequiresDelivery = true,
            DeliveryCharge = 100m,
            DeliveryCourier = "RedX",
            Payments = [new PaymentInput(PaymentMethod.CashOnDelivery, 900m)]
        }, complete: true);

        await delivery.MarkDeliveredAsync(AdminUser, new MarkDeliveredInput
        {
            SaleId = orderA.Id,
            DeliveryDate = today,
            SettleCodNow = true,
            CodNetAmount = 820m,
            Reference = "REDX-900"
        });

        var bankAfter = (await db.BankAccounts.AsNoTracking().SingleAsync(b => b.Code == "MAIN")).CurrentBalance;
        await bankAfter.Should().BeEqualTo(bankBefore + 820m);

        // Order B: PendingDelivery voided directly -> restores stock & reverses upfront Cash advance
        var orderB = await sales.SaveAsync(SalesUser, new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: customerId,
            Lines: [new SalesLine(productId, Quantity: 1m, UnitPrice: 800m)],
            Discount: 0m,
            Payment: 0m,
            Method: PaymentMethod.Cash,
            Notes: "Order B to void")
        {
            RequiresDelivery = true,
            DeliveryCharge = 100m,
            Payments =
            [
                new PaymentInput(PaymentMethod.Cash, 100m),
                new PaymentInput(PaymentMethod.CashOnDelivery, 800m)
            ]
        }, complete: true);

        var billB = await sales.BillAsync(AdminUser, orderB.Id);
        await records.ChangeAsync(AdminUser, "sale", orderB.Id, new RecordCorrectionInput
        {
            Reason = "Cancelled before pickup",
            ExpectedRevision = billB!.Revision
        }, delete: true);

        var stockFinal = await db.InventoryBalances.AsNoTracking().SingleAsync(b => b.ProductId == productId && b.StockLocationId == 1);
        await stockFinal.QuantityOnHand.Should().BeEqualTo(3m);

        var issues = await integrity.ReadAsync(AdminUser);
        await issues.Count.Should().BeEqualTo(0);
    }

    [Test]
    public async Task MarkDelivered_WithPriorDayAdvance_DoesNotMutateHistoricalDuesAndSyncsDeliveredAt()
    {
        await using var scope = CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppSettingsService>()
            .SaveAsync(AdminUser, new AppCustomizationInput { OnlineDeliveryEnabled = true });
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var delivery = scope.ServiceProvider.GetRequiredService<DeliveryClearingService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var today = AccountingCalendar.Today(null);
        var day1 = today.AddDays(-1);
        var day1At = PostgresTimestamp(AccountingCalendar.At(day1, null));

        var productId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = $"CrossDay Product {Guid.NewGuid():N}",
            Unit = "piece",
            CostPrice = 500m,
            SellingPrice = 1000m,
            SupplierId = 1,
            CategoryId = 1
        });
        await inventory.ReceiveAsync(AdminUser, new ReceiveCommand(
            RequestId: Guid.NewGuid(),
            SupplierId: 1,
            LocationId: 1,
            Lines: [new ReceiveLine(productId, Quantity: 2m, UnitCost: 500m)],
            Payment: 1000m,
            Method: PaymentMethod.BankTransfer,
            Invoice: "PO-XDAY-1",
            Notes: "Day 1 stock")
        {
            TransactionTime = day1At
        });

        var customerId = await sales.AddCustomerAsync(SalesUser, new CustomerInput("CrossDay Customer", "01711112222", 0m)
        {
            Address = "Dhanmondi, Dhaka"
        });

        var order = await sales.SaveAsync(AdminUser, new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: customerId,
            Lines: [new SalesLine(productId, Quantity: 1m, UnitPrice: 1000m)],
            Discount: 0m,
            Payment: 0m,
            Method: PaymentMethod.BankTransfer,
            Notes: "Day 1 advance dispatch")
        {
            TransactionTime = day1At,
            RequiresDelivery = true,
            DeliveryCharge = 150m,
            DeliveryCourier = "Steadfast",
            Payments =
            [
                new PaymentInput(PaymentMethod.BankTransfer, 200m),
                new PaymentInput(PaymentMethod.CashOnDelivery, 950m)
            ]
        }, complete: true);

        await delivery.MarkDeliveredAsync(AdminUser, new MarkDeliveredInput
        {
            SaleId = order.Id,
            DeliveryDate = today
        });

        var savedSale = await db.Sales.AsNoTracking().SingleAsync(s => s.Id == order.Id);
        await savedSale.DeliveredAt.Should().BeEqualTo(savedSale.SoldAt);

        var customerLedger = await db.CustomerBalances.AsNoTracking()
            .Include(b => b.Entries)
            .SingleAsync(b => b.CustomerId == customerId);
        var salePaymentIds = await db.Payments.AsNoTracking()
            .Where(p => p.SaleId == order.Id)
            .Select(p => p.Id)
            .ToArrayAsync();

        var relatedEntries = customerLedger.Entries
            .Where(e => e.SaleId == order.Id || (e.PaymentId.HasValue && salePaymentIds.Contains(e.PaymentId.Value)))
            .ToList();
        await relatedEntries.Count.Should().BeEqualTo(3);
        foreach (var entry in relatedEntries)
        {
            await entry.OccurredAt.Should().BeEqualTo(savedSale.SoldAt);
        }

        // Historical customer dues before today (end of Day 1) must still be zero
        var day2StartUtc = AccountingCalendar.At(today, TimeOnly.MinValue, null);
        var (_, customerDueAtDay2Start) = await FinancePositionReader.DuesAtAsync(db, day2StartUtc, CancellationToken.None);
        await customerDueAtDay2Start.Should().BeEqualTo(0m);
    }

    [Test]
    public async Task MonthlyAssets_ReconcilesAssetGrowthWithNetProfitAcrossPendingDeliveredAndSettledStages()
    {
        await using var scope = CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppSettingsService>()
            .SaveAsync(AdminUser, new AppCustomizationInput { OnlineDeliveryEnabled = true });
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var delivery = scope.ServiceProvider.GetRequiredService<DeliveryClearingService>();
        var closing = scope.ServiceProvider.GetRequiredService<ClosingService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var today = AccountingCalendar.Today(null);
        var baselineAssetGrowth = (await closing.ReadAsync(AdminUser, today, ClosingKind.Month)).Monthly!.AssetGrowth;

        var productId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = $"AssetRecon Product {Guid.NewGuid():N}",
            Unit = "piece",
            CostPrice = 600m,
            SellingPrice = 1000m,
            SupplierId = 1,
            CategoryId = 1
        });
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            RequestId: Guid.NewGuid(),
            SupplierId: 1,
            LocationId: 1,
            Lines: [new ReceiveLine(productId, Quantity: 2m, UnitCost: 600m)],
            Payment: 1200m,
            Method: PaymentMethod.BankTransfer,
            Invoice: "PO-ASSET-1",
            Notes: "Stock for asset reconciliation"));

        var customerId = await sales.AddCustomerAsync(SalesUser, new CustomerInput("Recon Customer", "01722223333", 0m)
        {
            Address = "Uttara, Dhaka"
        });

        // Stage 1: PendingDelivery dispatch (COGS 600 in transit, Bank advance 150, COD 1000 pending)
        var order = await sales.SaveAsync(SalesUser, new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: customerId,
            Lines: [new SalesLine(productId, Quantity: 1m, UnitPrice: 1000m)],
            Discount: 0m,
            Payment: 0m,
            Method: PaymentMethod.BankTransfer,
            Notes: "Stage 1 dispatch")
        {
            RequiresDelivery = true,
            DeliveryCharge = 150m,
            DeliveryCourier = "Pathao",
            Payments =
            [
                new PaymentInput(PaymentMethod.BankTransfer, 150m),
                new PaymentInput(PaymentMethod.CashOnDelivery, 1000m)
            ]
        }, complete: true);

        var dayPending = await closing.ReadAsync(AdminUser, today, ClosingKind.Day);
        await dayPending.Daily!.StockActivity!.Outward
            .Any(x => x.Type == "Delivery Dispatch (Pending)" && x.TotalCostValue == 600m)
            .Should().BeTrue();

        var monthPending = await closing.ReadAsync(AdminUser, today, ClosingKind.Month);
        await monthPending.Monthly!.ClosingAssets.InTransitStock.Should().BeEqualTo(600m);
        await monthPending.Monthly.ClosingAssets.PendingDeliveryAdvances.Should().BeEqualTo(150m);
        await monthPending.Monthly.NetProfit.Should().BeEqualTo(0m);
        await (monthPending.Monthly.AssetGrowth - baselineAssetGrowth).Should().BeEqualTo(0m);

        // Stage 2: Delivered, COD awaiting clearing (Gross profit 400 + Delivery 150 = 550)
        await delivery.MarkDeliveredAsync(AdminUser, new MarkDeliveredInput
        {
            SaleId = order.Id,
            DeliveryDate = today
        });

        var monthDelivered = await closing.ReadAsync(AdminUser, today, ClosingKind.Month);
        await monthDelivered.Monthly!.ClosingAssets.InTransitStock.Should().BeEqualTo(0m);
        await monthDelivered.Monthly.ClosingAssets.PendingDeliveryAdvances.Should().BeEqualTo(0m);
        await monthDelivered.Monthly.ClosingAssets.AwaitingClearing.Should().BeEqualTo(1000m);
        await monthDelivered.Monthly.NetProfit.Should().BeEqualTo(550m);
        await (monthDelivered.Monthly.AssetGrowth - baselineAssetGrowth).Should().BeEqualTo(550m);

        // Stage 3: Settle COD with 120 courier fee (NetProfit = 550 - 120 = 430, AssetGrowth = 430)
        var pageData = await delivery.GetPageDataAsync(AdminUser);
        var codEntry = pageData.UnsettledCodEntries.Single(e => e.SaleId == order.Id);
        await delivery.RecordCodPayoutAsync(AdminUser, new RecordPayoutInput
        {
            RequestId = Guid.NewGuid(),
            Method = PaymentMethod.CashOnDelivery,
            StockLocationId = 1,
            GrossAmount = 1000m,
            NetAmount = 880m,
            BusinessDate = today,
            ClearingEntryIds = [codEntry.Id],
            Reference = "PTH-SETTLE-1"
        });

        var monthSettled = await closing.ReadAsync(AdminUser, today, ClosingKind.Month);
        await monthSettled.Monthly!.ClosingAssets.AwaitingClearing.Should().BeEqualTo(0m);
        await monthSettled.Monthly.NetProfit.Should().BeEqualTo(430m);
        await (monthSettled.Monthly.AssetGrowth - baselineAssetGrowth).Should().BeEqualTo(430m);
    }

    [Test]
    public async Task ReturnDelivery_WithPartialAdvanceRetention_RecordsForfeitedAdvanceAsFineAndBalancesProfitAndAssets()
    {
        await using var scope = CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppSettingsService>()
            .SaveAsync(AdminUser, new AppCustomizationInput { OnlineDeliveryEnabled = true });
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var delivery = scope.ServiceProvider.GetRequiredService<DeliveryClearingService>();
        var closing = scope.ServiceProvider.GetRequiredService<ClosingService>();
        var integrity = scope.ServiceProvider.GetRequiredService<BalanceIntegrityService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var today = AccountingCalendar.Today(null);
        var baselineAssetGrowth = (await closing.ReadAsync(AdminUser, today, ClosingKind.Month)).Monthly!.AssetGrowth;

        var productId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = $"Forfeit Product {Guid.NewGuid():N}",
            Unit = "piece",
            CostPrice = 600m,
            SellingPrice = 1000m,
            SupplierId = 1,
            CategoryId = 1
        });
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            RequestId: Guid.NewGuid(),
            SupplierId: 1,
            LocationId: 1,
            Lines: [new ReceiveLine(productId, Quantity: 2m, UnitCost: 600m)],
            Payment: 1200m,
            Method: PaymentMethod.BankTransfer,
            Invoice: "PO-FORFEIT-1",
            Notes: "Stock"));

        var customerId = await sales.AddCustomerAsync(SalesUser, new CustomerInput("Forfeit Buyer", "01733334444", 0m)
        {
            Address = "Mirpur, Dhaka"
        });

        var order = await sales.SaveAsync(SalesUser, new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: customerId,
            Lines: [new SalesLine(productId, Quantity: 1m, UnitPrice: 1000m)],
            Discount: 0m,
            Payment: 0m,
            Method: PaymentMethod.BankTransfer,
            Notes: "Order with 200 advance")
        {
            RequiresDelivery = true,
            DeliveryCharge = 130m,
            DeliveryCourier = "Steadfast",
            Payments =
            [
                new PaymentInput(PaymentMethod.BankTransfer, 200m),
                new PaymentInput(PaymentMethod.CashOnDelivery, 930m)
            ]
        }, complete: true);

        // Refund only 50 of the 200 advance -> 150 forfeited advance becomes fine income; 130 courier expense; 0 extra fine
        var returnInput = new ReturnDeliveryInput
        {
            RequestId = Guid.NewGuid(),
            SaleId = order.Id,
            ReturnDate = today,
            RefundAmount = 50m,
            CourierChargeExpense = 130m,
            CustomerFineAmount = 0m,
            Notes = "Retained 150 to cover courier cost"
        };
        await delivery.ReturnDeliveryAsync(AdminUser, returnInput);
        // Retry with same values must remain idempotent
        await delivery.ReturnDeliveryAsync(AdminUser, returnInput);

        var returnedSale = await db.Sales.AsNoTracking().SingleAsync(s => s.Id == order.Id);
        await returnedSale.DeliveryReturnRefund.Should().BeEqualTo(50m);
        await returnedSale.DeliveryReturnFine.Should().BeEqualTo(150m);

        var dayAfter = await closing.ReadAsync(AdminUser, today, ClosingKind.Day);
        await dayAfter.DeliveryFines.Should().BeEqualTo(150m);
        await dayAfter.Daily!.StockActivity!.Inward
            .Any(x => x.SupplierInvoiceNumber == "Delivery Return (RTO)" && x.TotalAmount == 600m)
            .Should().BeTrue();

        var monthAfter = await closing.ReadAsync(AdminUser, today, ClosingKind.Month);
        await monthAfter.Monthly!.NetProfit.Should().BeEqualTo(20m);
        await (monthAfter.Monthly.AssetGrowth - baselineAssetGrowth).Should().BeEqualTo(20m);

        var issues = await integrity.ReadAsync(AdminUser);
        await issues.Count.Should().BeEqualTo(0);
    }

    [Test]
    public async Task DeliveryMarginReport_IncludesPrepaidDeliveryOrdersInOrdersAndTotals()
    {
        await using var scope = CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppSettingsService>()
            .SaveAsync(AdminUser, new AppCustomizationInput { OnlineDeliveryEnabled = true });
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var delivery = scope.ServiceProvider.GetRequiredService<DeliveryClearingService>();

        var today = AccountingCalendar.Today(null);

        var productId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = $"Prepaid Delivery Product {Guid.NewGuid():N}",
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
            Lines: [new ReceiveLine(productId, Quantity: 2m, UnitCost: 500m)],
            Payment: 1000m,
            Method: PaymentMethod.BankTransfer,
            Invoice: "PO-PREPAID-1",
            Notes: "Stock"));

        var customerId = await sales.AddCustomerAsync(SalesUser, new CustomerInput("Prepaid Buyer", "01744445555", 0m)
        {
            Address = "Banani, Dhaka"
        });

        // 100% prepaid delivery order: 1,000 + 120 delivery = 1,120 paid by BankTransfer (COD == 0)
        var order = await sales.SaveAsync(SalesUser, new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: customerId,
            Lines: [new SalesLine(productId, Quantity: 1m, UnitPrice: 1000m)],
            Discount: 0m,
            Payment: 0m,
            Method: PaymentMethod.BankTransfer,
            Notes: "Prepaid delivery order")
        {
            RequiresDelivery = true,
            DeliveryCharge = 120m,
            DeliveryCourier = "Paperfly",
            TrackingNumber = "PF-100",
            Payments = [new PaymentInput(PaymentMethod.BankTransfer, 1120m)]
        }, complete: true);

        await delivery.MarkDeliveredAsync(AdminUser, new MarkDeliveredInput
        {
            SaleId = order.Id,
            DeliveryDate = today
        });

        var report = await delivery.GetDeliveryMarginReportAsync(AdminUser, today, today, locationId: 1);
        var prepaidRow = report.Orders.Single(o => o.SaleId == order.Id);
        await prepaidRow.CodAmount.Should().BeEqualTo(0m);
        await prepaidRow.DeliveryCharged.Should().BeEqualTo(120m);
        await prepaidRow.PaidViaCourierExpense.Should().BeTrue();
        await report.TotalDeliveryChargedAllOrders.Should().BeEqualTo(120m);
        await report.TotalDeliveryChargedOnDeductedOrders.Should().BeEqualTo(0m);
    }

    [Test]
    public async Task DashboardAsync_RecentSales_ExcludesDeliveryCharge()
    {
        await using var scope = CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppSettingsService>()
            .SaveAsync(AdminUser, new AppCustomizationInput { OnlineDeliveryEnabled = true });
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var delivery = scope.ServiceProvider.GetRequiredService<DeliveryClearingService>();

        var today = AccountingCalendar.Today(null);

        var productId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = $"Dashboard Delivery Product {Guid.NewGuid():N}",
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
            Lines: [new ReceiveLine(productId, Quantity: 2m, UnitCost: 500m)],
            Payment: 1000m,
            Method: PaymentMethod.BankTransfer,
            Invoice: "PO-DASH-1",
            Notes: "Stock"));

        var customerId = await sales.AddCustomerAsync(SalesUser, new CustomerInput("Dashboard Buyer", "01755556666", 0m)
        {
            Address = "Mohakhali, Dhaka"
        });

        var order = await sales.SaveAsync(SalesUser, new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: customerId,
            Lines: [new SalesLine(productId, Quantity: 1m, UnitPrice: 1000m)],
            Discount: 0m,
            Payment: 0m,
            Method: PaymentMethod.CashOnDelivery,
            Notes: "Delivery order")
        {
            RequiresDelivery = true,
            DeliveryCharge = 150m,
            DeliveryCourier = "Pathao",
            Payments = [new PaymentInput(PaymentMethod.CashOnDelivery, 1150m)]
        }, complete: true);

        await delivery.MarkDeliveredAsync(AdminUser, new MarkDeliveredInput
        {
            SaleId = order.Id,
            DeliveryDate = today
        });

        var dashboard = await inventory.DashboardAsync(AdminUser);
        await dashboard.TodaySales.Should().BeEqualTo(1000m);
        var recentRow = dashboard.RecentSales.Single(r => r.Id == order.Id);
        await recentRow.Total.Should().BeEqualTo(1000m);
    }
}
