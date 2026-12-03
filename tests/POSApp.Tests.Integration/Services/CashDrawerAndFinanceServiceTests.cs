using System.ComponentModel.DataAnnotations;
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

public class CashDrawerAndFinanceServiceTests : PosIntegrationTestBase
{
    [Test]
    public async Task CashDrawer_OpenAdjustAndClose_MaintainsAccurateSessionAndMovements()
    {
        await using var scope = CreateScope();
        var drawerService = scope.ServiceProvider.GetRequiredService<CashDrawerService>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // Create a new location to test drawer full lifecycle from scratch
        var locId = await inventory.AddLocationAsync(AdminUser, "North Outlet", canSell: true);

        // 1. Open drawer with 500 opening cash
        var openInput = new OpenCashInput
        {
            RequestId = Guid.NewGuid(),
            StockLocationId = locId,
            OpeningCash = 500m
        };
        var sessionId = await drawerService.OpenAsync(AdminUser, openInput);
        await sessionId.Should().BeGreaterThan(0);

        var sessionInDb = await db.CashSessions.AsNoTracking().SingleOrDefaultAsync(s => s.Id == sessionId);
        await sessionInDb.Should().NotBeNull();
        await sessionInDb!.OpeningCash.Should().BeEqualTo(500m);
        await sessionInDb.ExpectedCash.Should().BeEqualTo(500m);

        // 2. Adjust cash: add 200 petty cash deposit
        var adjustInput = new CashAdjustmentInput
        {
            RequestId = Guid.NewGuid(),
            SessionId = sessionId,
            Payout = false,
            Amount = 200m,
            Notes = "Midday cash addition"
        };
        await drawerService.AdjustAsync(AdminUser, adjustInput);

        // Check via ReadAsync
        var page = await drawerService.ReadAsync(AdminUser, sessionId);
        await page.Current.Should().NotBeNull();
        await page.Current!.Expected.Should().BeEqualTo(700m);

        // 3. Close drawer with actual cash 700
        var closeInput = new CloseCashInput
        {
            SessionId = sessionId,
            ExpectedCash = 700m,
            ActualCash = 700m,
            Confirmed = true,
            Notes = "Clean close"
        };
        await drawerService.CloseAsync(AdminUser, closeInput);

        var closedSession = await db.CashSessions.AsNoTracking().SingleAsync(s => s.Id == sessionId);
        await closedSession.ClosedAt.HasValue.Should().BeTrue();
        await closedSession.ActualClosingCash.Should().BeEqualTo(700m);
        await closedSession.Difference.Should().BeEqualTo(0m);

        // 4. Verify ReadAsync reflects "Counted and closed", NOT "Open" (SessionId must be null!)
        var pageAfterClose = await drawerService.ReadAsync(AdminUser);
        var locRow = pageAfterClose.Locations.Single(l => l.Id == locId);
        await locRow.SessionId.Should().BeNull();
        await locRow.ClosedToday.Should().BeTrue();
        await locRow.ClosedSessionId.Should().BeEqualTo(sessionId);
    }

    [Test]
    public async Task ClosingService_DailyClosing_ComputesAccurateRevenueFromRealSales()
    {
        var today = AccountingCalendar.Today(null);

        // 1. Setup product & stock
        int productId;
        await using (var scope = CreateScope())
        {
            var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
            productId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
            {
                Name = "Wireless Bluetooth Earbuds",
                Unit = "piece",
                CostPrice = 30m,
                SellingPrice = 75m,
                SupplierId = 1,
                CategoryId = 1
            });

            await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
                RequestId: Guid.NewGuid(),
                SupplierId: 1,
                LocationId: 1,
                Lines: [new ReceiveLine(productId, Quantity: 10m, UnitCost: 30m)],
                Payment: 300m,
                Method: PaymentMethod.Cash,
                Invoice: "PO-EARBUDS-001",
                Notes: "Initial batch"));
        }

        // 2. Complete sale for 2 units @ 75 = 150
        await using (var scope = CreateScope())
        {
            var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
            await sales.SaveAsync(SalesUser, new SalesCommand(
                RequestId: Guid.NewGuid(),
                LocationId: 1,
                CustomerId: 1,
                Lines: [new SalesLine(productId, Quantity: 2m, UnitPrice: 75m)],
                Discount: 0m,
                Payment: 150m,
                Method: PaymentMethod.Cash,
                Notes: "Closing calculation test sale"), complete: true);
        }

        // 3. Read daily closing totals
        await using (var scope = CreateScope())
        {
            var closingService = scope.ServiceProvider.GetRequiredService<ClosingService>();
            var totals = await closingService.ReadAsync(AdminUser, today, ClosingKind.Day);

            await totals.Should().NotBeNull();
            await totals.Revenue.Should().BeEqualTo(150m);
            await totals.SalesReceipts.Should().BeEqualTo(150m);
            await totals.Cogs.Should().BeEqualTo(60m); // 2 units @ 30 cost
        }
    }

    [Test]
    public async Task BalanceIntegrityService_WhenConsistent_ReportsZeroIssues()
    {
        await using var scope = CreateScope();
        var integrity = scope.ServiceProvider.GetRequiredService<BalanceIntegrityService>();

        var issues = await integrity.ReadAsync(AdminUser);
        await issues.Should().NotBeNull();
        await issues.Count.Should().BeEqualTo(0);
    }

    [Test]
    public async Task CashDrawer_OpenPreseededDrawer_SetsOpeningBalanceAndExpectedCashCorrectly()
    {
        await using var scope = CreateScope();
        var drawerService = scope.ServiceProvider.GetRequiredService<CashDrawerService>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // 1. Create a location and pre-seed a cash drawer with 0 balance and null OpeningDate (like AdminSeeder)
        var locId = await inventory.AddLocationAsync(AdminUser, "East Outlet", canSell: true);
        var preseededDrawer = new CashDrawer
        {
            StockLocationId = locId,
            OpeningBalance = 0m,
            CurrentCash = 0m,
            OpeningDate = null
        };
        db.CashDrawers.Add(preseededDrawer);
        await db.SaveChangesAsync();

        // 2. Open drawer with 8300 opening cash
        var openInput = new OpenCashInput
        {
            RequestId = Guid.NewGuid(),
            StockLocationId = locId,
            OpeningCash = 8300m
        };
        var sessionId = await drawerService.OpenAsync(AdminUser, openInput);
        await sessionId.Should().BeGreaterThan(0);

        // 3. Verify drawer and session reflect 8300
        var sessionInDb = await db.CashSessions.AsNoTracking().SingleAsync(s => s.Id == sessionId);
        await sessionInDb.OpeningCash.Should().BeEqualTo(8300m);
        await sessionInDb.ExpectedCash.Should().BeEqualTo(8300m);

        var drawerInDb = await db.CashDrawers.AsNoTracking().SingleAsync(d => d.StockLocationId == locId);
        await drawerInDb.OpeningBalance.Should().BeEqualTo(8300m);
        await drawerInDb.CurrentCash.Should().BeEqualTo(8300m);
        await drawerInDb.OpeningDate.HasValue.Should().BeTrue();
    }

    [Test]
    public async Task CashDrawer_Open_CreatesActiveShiftSession()
    {
        await using var scope = CreateScope();
        var drawerService = scope.ServiceProvider.GetRequiredService<CashDrawerService>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var locId = await inventory.AddLocationAsync(AdminUser, "West Outlet", canSell: true);

        var openInput = new OpenCashInput
        {
            RequestId = Guid.NewGuid(),
            StockLocationId = locId,
            OpeningCash = 1000m
        };

        await drawerService.OpenAsync(AdminUser, openInput);

        var drawer = await db.CashDrawers.Include(d => d.CurrentSession).SingleAsync(d => d.StockLocationId == locId);
        await drawer.CurrentSession.Should().NotBeNull();
        await drawer.CurrentSession!.OpeningCash.Should().BeEqualTo(1000m);
        await drawer.CurrentSession.ClosedAt.Should().BeNull();
    }

    [Test]
    public async Task BankService_AdjustmentAndMonthOpening_UpdatesBalanceAccurately()
    {
        await using var scope = CreateScope();
        var bankService = scope.ServiceProvider.GetRequiredService<BankService>();

        var page = await bankService.ReadAsync(AdminUser);
        await page.Should().NotBeNull();
        await page.MonthDate.HasValue.Should().BeTrue();
        var initialBalance = page.Balance;

        // Perform bank balance adjustment (non-drawer reconciliation)
        var adjustInput = new BankInput
        {
            RequestId = Guid.NewGuid(),
            Action = "adjustment",
            Amount = 250m,
            Notes = "Monthly bank interest earned",
            Date = DateOnly.FromDateTime(PostgresTimestamp(DateTimeOffset.UtcNow).UtcDateTime)
        };
        await bankService.SaveAsync(AdminUser, adjustInput);

        var updated = await bankService.ReadAsync(AdminUser);
        await updated.Balance.Should().BeEqualTo(initialBalance + 250m);
    }

    [Test]
    public async Task BankService_SaveAsync_BackdatedDeposit_SetsOccurredAtOnBothCashAndBankMovements()
    {
        await using var scope = CreateScope();
        var bankService = scope.ServiceProvider.GetRequiredService<BankService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var backdateTimestamp = PostgresTimestamp(DateTimeOffset.UtcNow).AddHours(-3);
        var input = new BankInput
        {
            RequestId = Guid.NewGuid(),
            Action = "deposit",
            Amount = 500m,
            Notes = "Afternoon cash deposit backdated",
            IsBackdate = true,
            OccurredAt = backdateTimestamp
        };

        await bankService.SaveAsync(AdminUser, input);

        var bankMovement = await db.BankMovements.SingleOrDefaultAsync(m => m.RequestId == input.RequestId);
        await bankMovement.Should().NotBeNull();
        await bankMovement!.Amount.Should().BeEqualTo(500m);
        await bankMovement.OccurredAt.Should().BeEqualTo(backdateTimestamp);

        var cashMovement = await db.CashMovements
            .SingleOrDefaultAsync(m => m.Kind == CashMovementKind.Transfer && m.OccurredAt == backdateTimestamp && m.Amount == -500m);
        await cashMovement.Should().NotBeNull();
        await cashMovement!.Notes.Should().BeEqualTo("Afternoon cash deposit backdated");
    }

    [Test]
    public async Task BankService_SaveAsync_BackdatedWithdrawal_SetsOccurredAtOnBothCashAndBankMovements()
    {
        await using var scope = CreateScope();
        var bankService = scope.ServiceProvider.GetRequiredService<BankService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var backdateTimestamp = PostgresTimestamp(DateTimeOffset.UtcNow).AddHours(-2);
        var input = new BankInput
        {
            RequestId = Guid.NewGuid(),
            Action = "withdraw",
            Amount = 200m,
            Notes = "Cash withdrawal backdated",
            IsBackdate = true,
            OccurredAt = backdateTimestamp
        };

        await bankService.SaveAsync(AdminUser, input);

        var bankMovement = await db.BankMovements.SingleOrDefaultAsync(m => m.RequestId == input.RequestId);
        await bankMovement.Should().NotBeNull();
        await bankMovement!.Amount.Should().BeEqualTo(-200m);
        await bankMovement.OccurredAt.Should().BeEqualTo(backdateTimestamp);

        var cashMovement = await db.CashMovements
            .SingleOrDefaultAsync(m => m.Kind == CashMovementKind.Transfer && m.OccurredAt == backdateTimestamp && m.Amount == 200m);
        await cashMovement.Should().NotBeNull();
        await cashMovement!.Notes.Should().BeEqualTo("Cash withdrawal backdated");
    }

    [Test]
    public async Task BankService_SaveAsync_BackdatedFutureDate_ThrowsValidationException()
    {
        await using var scope = CreateScope();
        var bankService = scope.ServiceProvider.GetRequiredService<BankService>();

        var input = new BankInput
        {
            RequestId = Guid.NewGuid(),
            Action = "deposit",
            Amount = 100m,
            Notes = "Future deposit",
            IsBackdate = true,
            OccurredAt = PostgresTimestamp(DateTimeOffset.UtcNow).AddDays(1)
        };

        var ex = await Assert.ThrowsAsync<ValidationException>(() => bankService.SaveAsync(AdminUser, input));
        await ex!.Message.Should().Contain("future");
    }

    [Test]
    public async Task BankService_SaveAsync_BackdateWithoutTimestamp_ThrowsValidationException()
    {
        await using var scope = CreateScope();
        var bankService = scope.ServiceProvider.GetRequiredService<BankService>();

        var input = new BankInput
        {
            RequestId = Guid.NewGuid(),
            Action = "deposit",
            Amount = 100m,
            Notes = "Missing timestamp",
            IsBackdate = true,
            OccurredAt = null
        };

        var ex = await Assert.ThrowsAsync<ValidationException>(() => bankService.SaveAsync(AdminUser, input));
        await ex!.Message.Should().Contain("Select the date and time");
    }

    [Test]
    public async Task MoneyEntryService_DeleteAsync_VoidSupplierPayment_ReversesMovementsAndRestoresBalance()
    {
        int paymentId;
        int supplierId;
        decimal balanceBeforePayment;

        await using (var scope = CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var supplier = await db.Suppliers.Include(s => s.Balance).FirstAsync();
            supplierId = supplier.Id;
            balanceBeforePayment = supplier.Balance?.CurrentBalance ?? 0m;

            var entries = scope.ServiceProvider.GetRequiredService<MoneyEntryService>();
            var calendar = scope.ServiceProvider.GetRequiredService<ClosingService>();
            var today = await calendar.SelectedAsync(AdminUser);

            // Record a supplier payment of 300 via Bank
            var command = new MoneyEntryCommand(
                RequestId: Guid.NewGuid(),
                WorkingDate: today,
                Rows: [new MoneyEntryInput
                {
                    RequestId = Guid.NewGuid(),
                    Id = null,
                    PartyId = supplierId,
                    CategoryId = 0,
                    Amount = 300m,
                    Method = PaymentMethod.BankTransfer,
                    Notes = "Test payment to be voided",
                    Receipt = null
                }]);

            var saveResult = await entries.SaveAsync(AdminUser, "supplier-payments", command);
            paymentId = saveResult.Ids.Single();
        }

        // Verify balance decreased after payment
        await using (var scope = CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var balanceAfterPayment = (await db.SupplierBalances.SingleAsync(b => b.SupplierId == supplierId)).CurrentBalance;
            await balanceAfterPayment.Should().BeEqualTo(balanceBeforePayment - 300m);

            // Void the payment
            var entries = scope.ServiceProvider.GetRequiredService<MoneyEntryService>();
            await entries.DeleteAsync(AdminUser, "supplier-payments", paymentId);
        }

        // Verify supplier balance is restored and payment is deleted
        await using (var scope = CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var restoredBalance = (await db.SupplierBalances.SingleAsync(b => b.SupplierId == supplierId)).CurrentBalance;
            await restoredBalance.Should().BeEqualTo(balanceBeforePayment);

            var paymentInDb = await db.SupplierPayments.SingleOrDefaultAsync(p => p.Id == paymentId);
            await paymentInDb.Should().NotBeNull();
            await paymentInDb!.IsVoided.Should().BeTrue();
            await paymentInDb.VoidedAt.HasValue.Should().BeTrue();

            // Verify audit entry exists
            var auditEntry = await db.SupplierBalanceEntries
                .OrderByDescending(e => e.Id)
                .FirstOrDefaultAsync(e => e.SupplierBalance!.SupplierId == supplierId && e.Type == BalanceEntryType.Adjustment);
            await auditEntry.Should().NotBeNull();
            await auditEntry!.Amount.Should().BeEqualTo(300m);
        }
    }

    [Test]
    public async Task ReadAsync_HistoricalSupplierPayment_AdminCanEdit_NonAdminCannotEdit()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var entries = scope.ServiceProvider.GetRequiredService<MoneyEntryService>();
        var supplier = await db.Suppliers.FirstAsync();

        var today = AccountingCalendar.Today(null);
        var yesterday = today.AddDays(-1);

        // Record a backdated supplier payment to yesterday
        var command = new MoneyEntryCommand(
            RequestId: Guid.NewGuid(),
            WorkingDate: yesterday,
            Rows: [new MoneyEntryInput
            {
                RequestId = Guid.NewGuid(),
                PartyId = supplier.Id,
                Amount = 500m,
                Method = PaymentMethod.Cash,
                Notes = "Historical supplier payment",
                TransactionTime = AccountingCalendar.At(yesterday, new TimeOnly(14, 0), null)
            }]);

        var saveResult = await entries.SaveAsync(AdminUser, "supplier-payments", command);
        var paymentId = saveResult.Ids.Single();

        // 1. Admin reads historical day: CanEdit must be true, LockedReason null
        var adminPage = await entries.ReadAsync(AdminUser, "supplier-payments", date: yesterday);
        var adminRow = adminPage.Rows.Single(r => r.Id == paymentId);
        await adminRow.CanEdit.Should().BeTrue();
        await adminRow.LockedReason.Should().BeNull();

        // 2. Non-admin reads historical day: CanEdit must be false, LockedReason indicates admin-only
        var inventoryPage = await entries.ReadAsync(InventoryUser, "supplier-payments", date: yesterday);
        var inventoryRow = inventoryPage.Rows.Single(r => r.Id == paymentId);
        await inventoryRow.CanEdit.Should().BeFalse();
        await inventoryRow.LockedReason.Should().BeEqualTo("Only administrators can edit recorded entries");

        // 3. Admin edits historical supplier payment (change amount from 500 to 750)
        var editCommand = new MoneyEntryCommand(
            RequestId: Guid.NewGuid(),
            WorkingDate: yesterday,
            Rows: [new MoneyEntryInput
            {
                Id = paymentId,
                Revision = adminRow.Revision,
                PartyId = supplier.Id,
                Amount = 750m,
                Method = PaymentMethod.Cash,
                Notes = "Updated historical payment",
                TransactionTime = adminRow.At
            }]);

        var editResult = await entries.SaveAsync(AdminUser, "supplier-payments", editCommand);
        await editResult.Ids.Single().Should().BeEqualTo(paymentId);

        // Verify edited payment
        var updatedPage = await entries.ReadAsync(AdminUser, "supplier-payments", date: yesterday);
        var updatedRow = updatedPage.Rows.Single(r => r.Id == paymentId);
        await updatedRow.Amount.Should().BeEqualTo(750m);
        await updatedRow.Notes.Should().BeEqualTo("Updated historical payment");
        await updatedRow.CanEdit.Should().BeTrue();
    }

    [Test]
    public async Task ReadAsync_HistoricalExpense_AdminCanEdit_NonAdminCannotEdit()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var entries = scope.ServiceProvider.GetRequiredService<MoneyEntryService>();

        var cat = new ExpenseCategoryDefinition
        {
            Name = "Snacks / refreshments",
            NormalizedName = "SNACKS / REFRESHMENTS",
            IsArchived = false
        };
        db.ExpenseCategories.Add(cat);
        await db.SaveChangesAsync();

        var today = AccountingCalendar.Today(null);
        var yesterday = today.AddDays(-1);

        // Record a backdated expense on yesterday
        var command = new MoneyEntryCommand(
            RequestId: Guid.NewGuid(),
            WorkingDate: yesterday,
            Rows: [new MoneyEntryInput
            {
                RequestId = Guid.NewGuid(),
                CategoryId = cat.Id,
                Amount = 100m,
                Method = PaymentMethod.Cash,
                Notes = "Tea and snacks",
                TransactionTime = AccountingCalendar.At(yesterday, new TimeOnly(15, 30), null)
            }]);

        var saveResult = await entries.SaveAsync(AdminUser, "expenses", command);
        var expenseId = saveResult.Ids.Single();

        // 1. Admin reads historical day: CanEdit must be true, LockedReason null
        var adminPage = await entries.ReadAsync(AdminUser, "expenses", date: yesterday);
        var adminRow = adminPage.Rows.Single(r => r.Id == expenseId);
        await adminRow.CanEdit.Should().BeTrue();
        await adminRow.LockedReason.Should().BeNull();

        // 2. Cashier (InventoryUser) records their own expense on today: CanEdit must be false, LockedReason indicates admin-only
        var salesCommand = new MoneyEntryCommand(
            RequestId: Guid.NewGuid(),
            WorkingDate: today,
            Rows: [new MoneyEntryInput
            {
                RequestId = Guid.NewGuid(),
                CategoryId = cat.Id,
                Amount = 25m,
                Method = PaymentMethod.Cash,
                Notes = "Cashier tea"
            }]);
        var salesSaveResult = await entries.SaveAsync(InventoryUser, "expenses", salesCommand);
        var salesExpenseId = salesSaveResult.Ids.Single();

        var salesPage = await entries.ReadAsync(InventoryUser, "expenses", date: today);
        var salesRow = salesPage.Rows.Single(r => r.Id == salesExpenseId);
        await salesRow.CanEdit.Should().BeFalse();
        await salesRow.LockedReason.Should().BeEqualTo("Only administrators can edit recorded entries");

        // 3. Admin edits historical expense (change amount from 100 to 150)
        var editCommand = new MoneyEntryCommand(
            RequestId: Guid.NewGuid(),
            WorkingDate: yesterday,
            Rows: [new MoneyEntryInput
            {
                Id = expenseId,
                Revision = adminRow.Revision,
                CategoryId = cat.Id,
                Amount = 150m,
                Method = PaymentMethod.Cash,
                Notes = "Tea and snacks (corrected)",
                TransactionTime = adminRow.At
            }]);

        var editResult = await entries.SaveAsync(AdminUser, "expenses", editCommand);
        await editResult.Ids.Single().Should().BeEqualTo(expenseId);

        // Verify edited expense
        var updatedPage = await entries.ReadAsync(AdminUser, "expenses", date: yesterday);
        var updatedRow = updatedPage.Rows.Single(r => r.Id == expenseId);
        await updatedRow.Amount.Should().BeEqualTo(150m);
        await updatedRow.Notes.Should().BeEqualTo("Tea and snacks (corrected)");
        await updatedRow.CanEdit.Should().BeTrue();
    }

    [Test]
    public async Task ChangeDateAsync_WhenAdminBackdatesExpense_UpdatesTimestampAndAuditLog()
    {
        var today = AccountingCalendar.Today(null);
        int expenseId;

        await using (var scope = CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var cat = new ExpenseCategoryDefinition
            {
                Name = "Office Utilities",
                NormalizedName = "OFFICE UTILITIES",
                IsArchived = false
            };
            db.ExpenseCategories.Add(cat);
            await db.SaveChangesAsync();

            var entries = scope.ServiceProvider.GetRequiredService<MoneyEntryService>();
            var command = new MoneyEntryCommand(
                RequestId: Guid.NewGuid(),
                WorkingDate: today,
                Rows: [new MoneyEntryInput
                {
                    RequestId = Guid.NewGuid(),
                    Id = null,
                    PartyId = 0,
                    CategoryId = cat.Id,
                    Amount = 50m,
                    Method = PaymentMethod.Cash,
                    Notes = "Office supplies",
                    Receipt = null
                }]);
            var result = await entries.SaveAsync(AdminUser, "expenses", command);
            expenseId = result.Ids[0];
        }

        // Now backdate the expense using DateCorrectionService
        var pastDate = today.AddDays(-3);
        var pastTimestamp = new DateTimeOffset(pastDate.Year, pastDate.Month, pastDate.Day, 14, 0, 0, TimeSpan.Zero);

        await using (var scope = CreateScope())
        {
            var corrections = scope.ServiceProvider.GetRequiredService<DateCorrectionService>();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            await corrections.ChangeDateAsync(AdminUser, "expense", expenseId, pastTimestamp, "Late entry submitted by clerk");

            var expense = await db.Expenses.SingleAsync(e => e.Id == expenseId);
            await expense.OccurredAt.Should().BeEqualTo(pastTimestamp);

            var movement = await db.CashMovements.SingleAsync(m => m.ExpenseId == expenseId);
            await movement.BusinessDate.Should().BeEqualTo(pastDate);

            var audit = await db.RecordChanges.FirstOrDefaultAsync(r => r.RecordType == "expense" && r.RecordId == expenseId);
            await audit.Should().NotBeNull();
            await audit!.Reason.Should().BeEqualTo("Late entry submitted by clerk");
        }
    }

    [Test]
    public async Task FinanceReports_AddUnpostedSupplierPaymentsWithoutDuplicatingLedgerPostings()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var closings = scope.ServiceProvider.GetRequiredService<ClosingService>();
        var config = scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>();
        var date = new DateOnly(2026, 11, 16);
        var at = AccountingCalendar.At(date, new TimeOnly(10, 0), config);
        var drawer = await db.CashDrawers.SingleAsync(row => row.StockLocationId == 1);
        var balance = new SupplierBalance { SupplierId = 1 };
        db.SupplierBalances.Add(balance);
        await db.SaveChangesAsync();
        var posted = new SupplierPayment { SupplierBalanceId = balance.Id, Amount = 120m, Method = PaymentMethod.Cash, PaidAt = at.AddDays(-1) };
        var legacy = new SupplierPayment { SupplierBalanceId = balance.Id, Amount = 30m, Method = PaymentMethod.Cash, PaidAt = at };
        db.SupplierPayments.AddRange(posted, legacy);
        await db.SaveChangesAsync();
        db.CashMovements.Add(new CashMovement
        {
            RequestId = Guid.NewGuid(), CashDrawerId = drawer.Id, OccurredAt = at, CreatedByUserId = 1,
            Kind = CashMovementKind.SupplierPayment, SupplierPaymentId = posted.Id, Amount = -120m, Notes = "Posted on the corrected day"
        });
        await db.SaveChangesAsync();

        var day = await closings.ReadAsync(AdminUser, date, ClosingKind.Day);
        var month = await closings.ReadAsync(AdminUser, date, ClosingKind.Month);
        await day.SupplierPaid.Should().BeEqualTo(150m);
        await day.Daily!.Payments.Where(row => row.Type == "Supplier payments" && !row.IsStockIn)
            .Sum(row => -row.Amount).Should().BeEqualTo(150m);
        await month.Monthly!.Days.Single(row => row.Date == date).SupplierPaid.Should().BeEqualTo(150m);
        await month.Monthly.TotalSupplierPaid.Should().BeEqualTo(150m);
        await month.Monthly.Suppliers.Single(row => row.SupplierId == 1).PaymentsMade.Should().BeEqualTo(150m);
    }

    [Test]
    public async Task DailyFinance_ShowsCountVarianceOnlyOnTheRecordedDay()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var drawers = scope.ServiceProvider.GetRequiredService<CashDrawerService>();
        var closings = scope.ServiceProvider.GetRequiredService<ClosingService>();
        var drawer = await db.CashDrawers.SingleAsync(d => d.StockLocationId == 1);
        var countedAt = PostgresTimestamp(DateTimeOffset.UtcNow).AddMinutes(-5);
        var date = DateOnly.FromDateTime(countedAt.ToBusinessTime().DateTime);
        drawer.OpeningDate = date.AddDays(-2);
        await db.SaveChangesAsync();

        var countId = await drawers.SubmitCountAsync(AdminUser, new CashCountInput
        {
            LocationId = 1,
            CountedCash = drawer.CurrentCash - 50m,
            CountedAt = countedAt,
            IsBackdate = true,
            Notes = "Cash shortage at the count checkpoint"
        });
        var count = await db.CashCounts.AsNoTracking().SingleAsync(c => c.Id == countId);

        var report = await closings.ReadAsync(AdminUser, date, ClosingKind.Day, locationId: 1);
        var row = report.Locations.Single();
        await row.Status.Should().BeEqualTo("Count pending review");
        await row.Expected.Should().BeEqualTo(count.ExpectedCash);
        await row.Counted.Should().BeEqualTo(count.CountedCash);
        await row.Difference.Should().BeEqualTo(-50m);

        var priorDay = await closings.ReadAsync(AdminUser, date.AddDays(-1), ClosingKind.Day, locationId: 1);
        var uncounted = priorDay.Locations.Single();
        await uncounted.Status.Should().BeEqualTo("No count recorded");
        await uncounted.Counted.HasValue.Should().BeFalse();
        await uncounted.Difference.HasValue.Should().BeFalse();
    }

    [Test]
    public async Task PhysicalCashCount_Balanced_CompletesImmediately_AndSetsCheckpoint()
    {
        await using var scope = CreateScope();
        var drawerService = scope.ServiceProvider.GetRequiredService<CashDrawerService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var drawer = await db.CashDrawers.FirstAsync(d => d.StockLocationId == 1);
        var expected = drawer.CurrentCash;

        var countId = await drawerService.SubmitCountAsync(AdminUser, new CashCountInput
        {
            LocationId = drawer.StockLocationId ?? 1,
            CountedCash = expected,
            Notes = "Perfect balance morning count"
        });

        var count = await db.CashCounts.SingleAsync(c => c.Id == countId);
        await count.Status.Should().BeEqualTo(CashCountStatus.Completed);
        await count.CompletedAt.HasValue.Should().BeTrue();
        await count.VarianceAcceptedAt.HasValue.Should().BeFalse();

        var updatedDrawer = await db.CashDrawers.AsNoTracking().SingleAsync(d => d.Id == drawer.Id);
        await updatedDrawer.LastCountedCash.Should().BeEqualTo(expected);
        await updatedDrawer.LastCountedAt.HasValue.Should().BeTrue();
    }

    [Test]
    public async Task PhysicalCashCount_WithVariance_QueuesAsPending_AndAdminAcceptsVariance()
    {
        await using var scope = CreateScope();
        var drawerService = scope.ServiceProvider.GetRequiredService<CashDrawerService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var drawer = await db.CashDrawers.FirstAsync(d => d.StockLocationId == 1);
        var originalCash = drawer.CurrentCash;
        var countedCash = originalCash - 150m;

        // 1. Submit count with difference != 0
        var countId = await drawerService.SubmitCountAsync(SalesUser, new CashCountInput
        {
            LocationId = drawer.StockLocationId ?? 1,
            CountedCash = countedCash,
            Notes = "Cash shortage counted at shift handover"
        });

        var count = await db.CashCounts.SingleAsync(c => c.Id == countId);
        await count.Status.Should().BeEqualTo(CashCountStatus.PendingReview);

        // Drawer balance should NOT be altered yet
        var unchangedDrawer = await db.CashDrawers.AsNoTracking().SingleAsync(d => d.Id == drawer.Id);
        await unchangedDrawer.CurrentCash.Should().BeEqualTo(originalCash);

        // 2. Admin accepts variance
        await drawerService.AcceptVarianceAsync(AdminUser, new AcceptVarianceInput
        {
            CountId = countId,
            Confirmed = true,
            Notes = "Approved shortage by manager"
        });

        var reviewedCount = await db.CashCounts.AsNoTracking().Include(c => c.VarianceMovement).SingleAsync(c => c.Id == countId);
        await reviewedCount.Status.Should().BeEqualTo(CashCountStatus.VarianceAccepted);
        await reviewedCount.AcceptedVariance.Should().BeEqualTo(-150m);
        await reviewedCount.VarianceMovementId.HasValue.Should().BeTrue();
        await reviewedCount.VarianceMovement!.Amount.Should().BeEqualTo(-150m);
        await reviewedCount.VarianceMovement.Kind.Should().BeEqualTo(CashMovementKind.Variance);
        await reviewedCount.VarianceMovement.Notes.Should().Contain("missing BDT 150.00");

        // Drawer balance now matches the physical count anchor
        var finalDrawer = await db.CashDrawers.AsNoTracking().SingleAsync(d => d.Id == drawer.Id);
        await finalDrawer.CurrentCash.Should().BeEqualTo(countedCash);

        var finance = scope.ServiceProvider.GetRequiredService<ClosingService>();
        var daily = await finance.ReadAsync(AdminUser, reviewedCount.BusinessDate, ClosingKind.Day);
        var monthly = await finance.ReadAsync(AdminUser, reviewedCount.BusinessDate, ClosingKind.Month);
        await daily.CashVariance.Should().BeEqualTo(-150m);
        await monthly.Monthly!.Days.Single(row => row.Date == reviewedCount.BusinessDate)
            .CashVariance.Should().BeEqualTo(-150m);
        await finalDrawer.LastCountedCash.Should().BeEqualTo(countedCash);
    }

    [Test]
    public async Task PhysicalCashCount_BackdatedSaleBeforeAnchor_DoesNotAlterDrawerBalance_AndDetectsDrift()
    {
        await using var scope = CreateScope();
        var drawerService = scope.ServiceProvider.GetRequiredService<CashDrawerService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var drawer = await db.CashDrawers.FirstAsync(d => d.StockLocationId == 1);
        var anchorTime = PostgresTimestamp(DateTimeOffset.UtcNow).AddHours(-1);

        // 1. Submit and accept an anchor count
        var countId = await drawerService.SubmitCountAsync(AdminUser, new CashCountInput
        {
            LocationId = drawer.StockLocationId ?? 1,
            CountedCash = 5000m,
            CountedAt = anchorTime,
            IsBackdate = true,
            Notes = "Anchor physical count at 5000"
        });

        // 2. Accept variance to set the anchor
        await drawerService.AcceptVarianceAsync(AdminUser, new AcceptVarianceInput
        {
            CountId = countId,
            Confirmed = true,
            Notes = "Manager confirmed anchor"
        });

        var drawerAfterAnchor = await db.CashDrawers.AsNoTracking().SingleAsync(d => d.Id == drawer.Id);
        await drawerAfterAnchor.CurrentCash.Should().BeEqualTo(5000m);

        // 3. Backfill a sale movement dated BEFORE the anchor
        var backfillTime = anchorTime.AddMinutes(-10);
        var backfilledMove = new CashMovement
        {
            RequestId = Guid.NewGuid(),
            BusinessDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(backfillTime, AccountingCalendar.Zone(null)).DateTime),
            Kind = CashMovementKind.Sale,
            Amount = 300m,
            Notes = "Backfilled historical cash sale",
            OccurredAt = backfillTime,
            CreatedByUserId = 1
        };
        await db.Entry(drawer).ReloadAsync();
        CashDrawerService.Append(db, drawer, backfilledMove);
        await db.SaveChangesAsync();

        // 4. Current drawer balance MUST remain 5000 (unaltered by historical backfilling)
        var drawerAfterBackfill = await db.CashDrawers.AsNoTracking().SingleAsync(d => d.Id == drawer.Id);
        await drawerAfterBackfill.CurrentCash.Should().BeEqualTo(5000m);

        // 5. ReadAsync should show the variance drift on the historical count
        var page = await drawerService.ReadAsync(AdminUser);
        var countRow = page.CountHistory.First(c => c.Id == countId);
        await countRow.HasVarianceDrift.Should().BeTrue();
    }

    [Test]
    public async Task PhysicalCashCount_BackdatedBeforeLastAccepted_ThrowsValidationException()
    {
        await using var scope = CreateScope();
        var drawerService = scope.ServiceProvider.GetRequiredService<CashDrawerService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var drawer = await db.CashDrawers.FirstAsync(d => d.StockLocationId == 1);
        var t1 = PostgresTimestamp(DateTimeOffset.UtcNow).AddHours(-2);
        drawer.OpeningDate = DateOnly.FromDateTime(t1.ToBusinessTime().DateTime).AddDays(-1);
        await db.SaveChangesAsync();

        // Accept count at t1
        var countId = await drawerService.SubmitCountAsync(AdminUser, new CashCountInput
        {
            LocationId = drawer.StockLocationId ?? 1,
            CountedCash = drawer.CurrentCash,
            CountedAt = t1,
            IsBackdate = true,
            Notes = "Baseline count"
        });

        // Try to backdate earlier than t1
        var ex = await Assert.ThrowsAsync<ValidationException>(() => drawerService.SubmitCountAsync(AdminUser, new CashCountInput
        {
            LocationId = drawer.StockLocationId ?? 1,
            CountedCash = 1000m,
            CountedAt = t1.AddMinutes(-30),
            IsBackdate = true,
            Notes = "Impossible earlier count"
        }));

        await ex!.Message.Should().Contain("cannot be on or earlier than the last accepted count");
    }

    [Test]
    public async Task PhysicalCashCount_ZeroVariance_AutoAcceptedAsAnchor()
    {
        await using var scope = CreateScope();
        var drawerService = scope.ServiceProvider.GetRequiredService<CashDrawerService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var drawer = await db.CashDrawers.FirstAsync(d => d.StockLocationId == 1);

        var countId = await drawerService.SubmitCountAsync(SalesUser, new CashCountInput
        {
            LocationId = drawer.StockLocationId ?? 1,
            CountedCash = drawer.CurrentCash,
            Notes = "Matched physical count"
        });

        var count = await db.CashCounts.AsNoTracking().SingleAsync(c => c.Id == countId);
        await count.Status.Should().BeEqualTo(CashCountStatus.Completed);
        await count.AcceptedVariance.Should().BeEqualTo(0m);
        await count.CompletedAt.HasValue.Should().BeTrue();
    }

    [Test]
    public async Task BulkChangeDateAsync_UpdatesMultipleRecords_WithAuditLog()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var entries = scope.ServiceProvider.GetRequiredService<MoneyEntryService>();
        var corrections = scope.ServiceProvider.GetRequiredService<DateCorrectionService>();

        var cat = new ExpenseCategoryDefinition { Name = "Bulk Utility", NormalizedName = "BULK UTILITY" };
        db.ExpenseCategories.Add(cat);
        await db.SaveChangesAsync();

        var today = AccountingCalendar.Today(null);
        var res1 = await entries.SaveAsync(AdminUser, "expenses", new MoneyEntryCommand(Guid.NewGuid(), today,
            [new MoneyEntryInput { RequestId = Guid.NewGuid(), CategoryId = cat.Id, Amount = 10m }]));
        var res2 = await entries.SaveAsync(AdminUser, "expenses", new MoneyEntryCommand(Guid.NewGuid(), today,
            [new MoneyEntryInput { RequestId = Guid.NewGuid(), CategoryId = cat.Id, Amount = 20m }]));

        var ids = new[] { res1.Ids[0], res2.Ids[0] };
        var targetDate = today.AddDays(-5);
        var targetTimestamp = new DateTimeOffset(targetDate.Year, targetDate.Month, targetDate.Day, 10, 0, 0, TimeSpan.Zero);

        var updated = await corrections.BulkChangeDateAsync(AdminUser, "expense", ids, targetTimestamp, "Bulk downtime backfill");
        await updated.Should().BeEqualTo(2);

        var exp1 = await db.Expenses.SingleAsync(e => e.Id == ids[0]);
        var exp2 = await db.Expenses.SingleAsync(e => e.Id == ids[1]);
        await exp1.OccurredAt.Should().BeEqualTo(targetTimestamp);
        await exp2.OccurredAt.Should().BeEqualTo(targetTimestamp);

        var logs = await db.RecordChanges.Where(r => r.RecordType == "expense" && ids.Contains(r.RecordId)).ToListAsync();
        await logs.Count.Should().BeEqualTo(2);
        await logs.All(l => l.Reason == "Bulk downtime backfill").Should().BeTrue();
    }

    [Test]
    public async Task GetCashBalanceAtAsync_AnchorsToCheckpoint_AndReflectsBackdatedMovements()
    {
        await using var scope = CreateScope();
        var drawerService = scope.ServiceProvider.GetRequiredService<CashDrawerService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var drawer = await db.CashDrawers.FirstAsync(d => d.StockLocationId == 1);
        var baseCash = drawer.CurrentCash;

        // Perform a physical cash count at T0
        var t0 = PostgresTimestamp(DateTimeOffset.UtcNow).AddHours(-10);
        var count = new CashCount
        {
            CashDrawerId = drawer.Id,
            StockLocationId = drawer.StockLocationId ?? 1,
            BusinessDate = DateOnly.FromDateTime(t0.UtcDateTime),
            CountedCash = baseCash,
            ExpectedCash = baseCash,
            CountedAt = t0,
            CountedByUserId = 1,
            Status = CashCountStatus.Completed
        };
        db.CashCounts.Add(count);
        drawer.LastCountedAt = t0;
        drawer.LastCountedCash = baseCash;
        await db.SaveChangesAsync();

        // Query balance at T0 -> should equal baseCash (checkpoint lookup)
        var balT0 = await drawerService.GetCashBalanceAtAsync(AdminUser, drawer.Id, t0);
        await balT0.Should().BeEqualTo(baseCash);

        // Add a backdated movement at T0 + 2 hours
        var t1 = t0.AddHours(2);
        var date1 = DateOnly.FromDateTime(t1.UtcDateTime);
        var movement = new CashMovement
        {
            CashDrawerId = drawer.Id,
            Kind = CashMovementKind.CashIn,
            Amount = 350m,
            BalanceAfter = baseCash + 350m,
            BusinessDate = date1,
            OccurredAt = t1,
            Notes = "Midday float addition"
        };
        db.CashMovements.Add(movement);
        drawer.CurrentCash += 350m;
        await db.SaveChangesAsync();

        // Balance before t1 (e.g. t0 + 1 hr) should still be baseCash
        var balBefore = await drawerService.GetCashBalanceAtAsync(AdminUser, drawer.Id, t0.AddHours(1));
        await balBefore.Should().BeEqualTo(baseCash);

        // Balance at or after t1 (e.g. t0 + 3 hrs) should be baseCash + 350
        var balAfter = await drawerService.GetCashBalanceAtAsync(AdminUser, drawer.Id, t0.AddHours(3));
        await balAfter.Should().BeEqualTo(baseCash + 350m);
    }

    [Test]
    public async Task PhysicalCashCount_DeleteCount_ReAnchorsToPrecedingCount()
    {
        await using var scope = CreateScope();
        var drawerService = scope.ServiceProvider.GetRequiredService<CashDrawerService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var drawer = await db.CashDrawers.FirstAsync(d => d.StockLocationId == 1);
        var baseCash = drawer.CurrentCash;

        // Step 1: Count 1 at T0: anchor at baseCash + 1000
        var t0 = PostgresTimestamp(DateTimeOffset.UtcNow).AddDays(-2);
        var count1 = new CashCount
        {
            RequestId = Guid.NewGuid(),
            CashDrawerId = drawer.Id,
            StockLocationId = drawer.StockLocationId ?? 1,
            BusinessDate = DateOnly.FromDateTime(t0.UtcDateTime),
            CountedCash = baseCash + 1000m,
            ExpectedCash = baseCash,
            CountedAt = t0,
            CountedByUserId = 1,
            Status = CashCountStatus.VarianceAccepted,
            AcceptedVariance = 1000m
        };
        db.CashCounts.Add(count1);
        await db.SaveChangesAsync();

        // Step 2: Movement +200 at T0 + 1 hr
        var move1 = new CashMovement
        {
            RequestId = Guid.NewGuid(),
            CashDrawerId = drawer.Id,
            BusinessDate = DateOnly.FromDateTime(t0.UtcDateTime),
            OccurredAt = t0.AddHours(1),
            Kind = CashMovementKind.Sale,
            Amount = 200m,
            BalanceAfter = baseCash + 1200m,
            Notes = "Sale 1",
            CreatedByUserId = 1
        };
        db.CashMovements.Add(move1);

        // Step 3: Count 2 at T0 + 2 hrs: anchor at 1500
        var t2 = t0.AddHours(2);
        var count2 = new CashCount
        {
            RequestId = Guid.NewGuid(),
            CashDrawerId = drawer.Id,
            StockLocationId = drawer.StockLocationId ?? 1,
            BusinessDate = DateOnly.FromDateTime(t2.UtcDateTime),
            CountedCash = 1500m,
            ExpectedCash = baseCash + 1200m,
            CountedAt = t2,
            CountedByUserId = 1,
            Status = CashCountStatus.VarianceAccepted,
            AcceptedVariance = 100m
        };
        db.CashCounts.Add(count2);
        drawer.LastCountedAt = t2;
        drawer.LastCountedCash = 1500m;
        drawer.CurrentCash = 1500m;
        await db.SaveChangesAsync();

        // While Count 2 is anchor, live balance is 1500
        var balWithCount2 = await CashDrawerService.CalculateLiveBalanceAsync(db, drawer, null);
        await balWithCount2.Should().BeEqualTo(1500m);

        // Now Admin deletes Count 2
        await drawerService.DeleteCountAsync(AdminUser, count2.Id);

        // After deleting Count 2, drawer must re-anchor to Count 1 (baseCash + 1000) + move1 (+200) = baseCash + 1200!
        var drawerAfter = await db.CashDrawers.AsNoTracking().FirstAsync(d => d.Id == drawer.Id);
        await drawerAfter.LastCountedAt.Should().BeEqualTo(t0);
        await drawerAfter.LastCountedCash.Should().BeEqualTo(baseCash + 1000m);
        await drawerAfter.CurrentCash.Should().BeEqualTo(baseCash + 1200m);
    }

    [Test]
    public async Task PhysicalCashCount_RetroactiveVoid_PlacesReversalInInterval_AndUpdatesVarianceDrift()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var drawerService = scope.ServiceProvider.GetRequiredService<CashDrawerService>();

        var drawer = await db.CashDrawers.FirstAsync(d => d.StockLocationId == 1);
        var zone = AccountingCalendar.Zone(null);
        var t0 = PostgresTimestamp(DateTimeOffset.UtcNow).AddHours(-6);
        drawer.OpeningDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t0, zone).DateTime).AddDays(-1);
        await db.SaveChangesAsync();
        var baseCash = drawer.CurrentCash;

        // Step 1: Create a sale, payment and movement at T0
        var sale = new Sale
        {
            ReceiptNumber = "REC-TEST-001",
            CashierId = 1,
            CustomerId = 1,
            StockLocationId = 1,
            Subtotal = 500m,
            TotalAmount = 500m,
            TenderedAmount = 500m,
            Status = SaleStatus.Completed,
            SoldAt = t0,
            CreatedAt = t0,
            CreatedByUserId = 1
        };
        db.Sales.Add(sale);
        await db.SaveChangesAsync();

        var salePayment = new Payment
        {
            SaleId = sale.Id,
            Amount = 500m,
            Method = PaymentMethod.Cash,
            PaidAt = t0,
            CreatedByUserId = 1
        };
        db.Payments.Add(salePayment);

        var saleMove = new CashMovement
        {
            RequestId = Guid.NewGuid(),
            CashDrawerId = drawer.Id,
            BusinessDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t0, zone).DateTime),
            OccurredAt = t0,
            Kind = CashMovementKind.Sale,
            Amount = 500m,
            BalanceAfter = baseCash + 500m,
            Notes = $"Test Sale #{sale.Id}",
            Payment = salePayment,
            CreatedByUserId = 1
        };
        db.CashMovements.Add(saleMove);
        drawer.CurrentCash += 500m;
        await db.SaveChangesAsync();

        // Step 2: Accept physical cash count at T0 + 1 hour with shortage of -500 (counted = baseCash, expected = baseCash + 500)
        var t1 = t0.AddHours(1);
        var countId = await drawerService.SubmitCountAsync(AdminUser, new CashCountInput
        {
            LocationId = drawer.StockLocationId ?? 1,
            CountedCash = baseCash,
            CountedAt = t1,
            IsBackdate = true,
            Notes = "Short by 500"
        });

        // Admin accepts the -500 shortage
        await drawerService.AcceptVarianceAsync(AdminUser, new AcceptVarianceInput
        {
            CountId = countId,
            Confirmed = true,
            Notes = "Shortage approved"
        });

        var acceptedCount = await db.CashCounts.Include(c => c.VarianceMovement).AsNoTracking().FirstAsync(c => c.Id == countId);
        await acceptedCount.AcceptedVariance.Should().BeEqualTo(-500m);
        await acceptedCount.VarianceMovementId.HasValue.Should().BeTrue();
        await acceptedCount.VarianceMovement!.Amount.Should().BeEqualTo(-500m);

        // Drawer balance should be anchored to baseCash
        var drawerCurrent = await db.CashDrawers.AsNoTracking().FirstAsync(d => d.Id == drawer.Id);
        await drawerCurrent.CurrentCash.Should().BeEqualTo(baseCash);

        // Step 3: Admin retroactively voids the sale at a later time (e.g., T0 + 3 hours)
        await CashDrawerService.ReverseAsync(db, "sale", sale.Id, 1, "Customer cancelled mistakenly", saleMove.BusinessDate, drawer.StockLocationId, default);

        // Verify the reversal movement:
        // 1. Reversal must take the original BusinessDate
        // 2. OccurredAt must sort directly after the original (+1ms)
        var reversal = await db.CashMovements.AsNoTracking().FirstAsync(m => m.ReversesMovementId == saleMove.Id);
        await reversal.BusinessDate.Should().BeEqualTo(saleMove.BusinessDate);
        await reversal.OccurredAt.Should().BeEqualTo(saleMove.OccurredAt.AddMilliseconds(1));
        await reversal.Kind.Should().BeEqualTo(CashMovementKind.Reversal);
        await reversal.Amount.Should().BeEqualTo(-500m);

        // Step 4: Verify variance drift on the count
        // Net movements before count are now (sale +500 + reversal -500) = 0.
        // Live expected cash is now baseCash + 0 = baseCash.
        // Live variance is now baseCash - baseCash = 0.
        // Accepted variance was -500, but live variance is now 0 (Variance drift!).
        var refreshedPage = await drawerService.ReadAsync(AdminUser);
        var reviewedCount = refreshedPage.CountHistory.First(c => c.Id == countId);
        await reviewedCount.AcceptedVariance.Should().BeEqualTo(-500m);
        await reviewedCount.HasVarianceDrift.Should().BeTrue();
        await reviewedCount.LiveVariance.Should().BeEqualTo(0m);

        // Under pure dynamic calculation, the original accepted variance movement in the database remains immutable (-500m)
        var originalVarMove = await db.CashMovements.AsNoTracking().FirstAsync(m => m.Id == acceptedCount.VarianceMovementId!.Value);
        await originalVarMove.Amount.Should().BeEqualTo(-500m);
    }

    [Test]
    public async Task CashDrawer_ExpectedAt_FollowsLedgerIntervalOrder_MatchingStatementDayOpening()
    {
        await using var scope = CreateScope();
        var drawerService = scope.ServiceProvider.GetRequiredService<CashDrawerService>();
        var statementService = scope.ServiceProvider.GetRequiredService<StatementService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var drawer = await db.CashDrawers.FirstAsync(d => d.StockLocationId == 1);
        var baseCash = drawer.CurrentCash;

        var day1Date = new DateOnly(2026, 11, 9);
        var day2Date = new DateOnly(2026, 11, 10);
        var day1Time = new DateTimeOffset(2026, 11, 9, 13, 0, 0, TimeSpan.FromHours(6));
        var day2Midnight = new DateTimeOffset(2026, 11, 10, 0, 0, 0, TimeSpan.FromHours(6));
        var day2Night = new DateTimeOffset(2026, 11, 10, 20, 36, 0, TimeSpan.FromHours(6));

        // Day 1: Add cash movement +3,600
        var m1 = new CashMovement
        {
            RequestId = Guid.NewGuid(),
            CashDrawerId = drawer.Id,
            BusinessDate = day1Date,
            OccurredAt = day1Time,
            Kind = CashMovementKind.OwnerContribution,
            Amount = 3600m,
            Notes = "Day 1 Cash In",
            CreatedByUserId = 1
        };
        db.CashMovements.Add(m1);

        // Day 2 (evening): Add supplier payments totaling -2,500
        var m2 = new CashMovement
        {
            RequestId = Guid.NewGuid(),
            CashDrawerId = drawer.Id,
            BusinessDate = day2Date,
            OccurredAt = day2Night,
            Kind = CashMovementKind.SupplierPayment,
            Amount = -1000m,
            Notes = "Supplier payment #31",
            CreatedByUserId = 1
        };
        var m3 = new CashMovement
        {
            RequestId = Guid.NewGuid(),
            CashDrawerId = drawer.Id,
            BusinessDate = day2Date,
            OccurredAt = day2Night,
            Kind = CashMovementKind.SupplierPayment,
            Amount = -1000m,
            Notes = "Supplier payment #18",
            CreatedByUserId = 1
        };
        var m4 = new CashMovement
        {
            RequestId = Guid.NewGuid(),
            CashDrawerId = drawer.Id,
            BusinessDate = day2Date,
            OccurredAt = day2Night,
            Kind = CashMovementKind.SupplierPayment,
            Amount = -500m,
            Notes = "Supplier payment #66",
            CreatedByUserId = 1
        };
        db.CashMovements.AddRange(m2, m3, m4);
        drawer.CurrentCash += (3600m - 2500m);
        await db.SaveChangesAsync();

        // 1. Calculate expected book cash as of Day 2 midnight (12:00 AM)
        var expectedAtMidnight = await drawerService.GetExpectedAtAsync(AdminUser, drawer.StockLocationId ?? 1, day2Midnight);

        // Expected book cash at midnight of Day 2 must include Day 1 movements (+3600), but EXCLUDE Day 2 20:36 night movements!
        // It also correctly excludes drawer opening balance since drawer.OpeningDate is today (after 10 Nov 2026).
        await expectedAtMidnight.Should().BeEqualTo(3600m);

        // 2. Query Statement for Day 2 (10 Nov 2026 - 12 Nov 2026)
        var statement = await statementService.ReadAsync(AdminUser, "cash", "custom", start: day2Date, end: new DateOnly(2026, 11, 12), drawerId: drawer.Id);

        // Opening balance in statement for 10 Nov must exactly match expectedAtMidnight
        await statement.Opening.Should().BeEqualTo(expectedAtMidnight);
    }

    [Test]
    public async Task PhysicalCashCount_AcceptedVariance_DoesNotDriftToZero_WithoutRetroactiveEntries()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var drawerService = scope.ServiceProvider.GetRequiredService<CashDrawerService>();
        var drawer = await db.CashDrawers.FirstAsync(d => d.StockLocationId == 1);

        var countTime = PostgresTimestamp(DateTimeOffset.UtcNow).AddHours(-1);
        drawer.OpeningDate = DateOnly.FromDateTime(countTime.ToBusinessTime().DateTime).AddDays(-1);
        await db.SaveChangesAsync();

        var expectedBefore = drawer.CurrentCash;
        var countedCash = expectedBefore - 100m; // Shortage of -100

        var countId = await drawerService.SubmitCountAsync(AdminUser, new CashCountInput
        {
            LocationId = drawer.StockLocationId ?? 1,
            CountedCash = countedCash,
            CountedAt = countTime,
            IsBackdate = true,
            Notes = "Count with shortage"
        });
        await drawerService.AcceptVarianceAsync(AdminUser, new AcceptVarianceInput
        {
            CountId = countId,
            Confirmed = true,
            Notes = "Approved shortage"
        });

        var read = await drawerService.ReadAsync(AdminUser);
        var countRow = read.CountHistory.First(c => c.Id == countId);

        await countRow.AcceptedVariance.Should().BeEqualTo(-100m);
        await countRow.LiveVariance.Should().BeEqualTo(-100m);
        await countRow.HasVarianceDrift.Should().BeFalse();
    }

    [Test]
    public async Task PhysicalCashCount_RetroactiveSale_ShiftsNextCountVariance_AndPreservesHistoricalStatementBalances()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var drawerService = scope.ServiceProvider.GetRequiredService<CashDrawerService>();
        var statementService = scope.ServiceProvider.GetRequiredService<StatementService>();
        var drawer = await db.CashDrawers.FirstAsync(d => d.StockLocationId == 1);
        drawer.OpeningBalance = 3600m;
        drawer.OpeningDate = new DateOnly(2026, 11, 8);
        drawer.CurrentCash = 3600m;
        await db.SaveChangesAsync();

        var day2Time = new DateTimeOffset(2026, 11, 10, 6, 36, 0, TimeSpan.FromHours(6));
        var countId = await drawerService.SubmitCountAsync(AdminUser, new CashCountInput
        {
            LocationId = drawer.StockLocationId ?? 1,
            CountedCash = 3500m,
            CountedAt = day2Time,
            IsBackdate = true,
            Notes = "Initial count shortage"
        });
        await drawerService.AcceptVarianceAsync(AdminUser, new AcceptVarianceInput
        {
            CountId = countId,
            Confirmed = true,
            Notes = "Approved shortage"
        });

        // Add backdated cash movement on 09 Nov (+850)
        var day1Date = new DateOnly(2026, 11, 9);
        var day1Time = new DateTimeOffset(2026, 11, 9, 14, 0, 0, TimeSpan.FromHours(6));
        var backdatedSale = new CashMovement
        {
            RequestId = Guid.NewGuid(),
            CashDrawerId = drawer.Id,
            BusinessDate = day1Date,
            OccurredAt = day1Time,
            Kind = CashMovementKind.Sale,
            Amount = 850m,
            Notes = "Backdated cash sale",
            CreatedByUserId = 1
        };
        db.CashMovements.Add(backdatedSale);
        await db.SaveChangesAsync();

        // 1. Verify Count #7 variance drifted from -100 to -950
        var read = await drawerService.ReadAsync(AdminUser);
        var countRow = read.CountHistory.First(c => c.Id == countId);
        await countRow.AcceptedVariance.Should().BeEqualTo(-100m);
        await countRow.LiveVariance.Should().BeEqualTo(-950m);
        await countRow.HasVarianceDrift.Should().BeTrue();

        // 2. Verify Count's original accepted variance movement in database remains immutable (-100)
        var countInDb = await db.CashCounts.Include(c => c.VarianceMovement).SingleAsync(c => c.Id == countId);
        await countInDb.VarianceMovement.Should().NotBeNull();
        await countInDb.VarianceMovement!.Amount.Should().BeEqualTo(-100m);

        // 3. Verify Statement preserves 3600 before the sale and reflects 4450 after the sale
        var statement = await statementService.ReadAsync(AdminUser, "cash", "custom", start: day1Date, end: new DateOnly(2026, 11, 12), drawerId: drawer.Id);
        var saleRow = statement.Rows.FirstOrDefault(r => r.Notes == "Backdated cash sale");
        await saleRow.Should().NotBeNull();
        await saleRow!.Balance.Should().BeEqualTo(4450m); // 3600 (prior) + 850 (sale)
    }

    [Test]
    public async Task PhysicalCashCount_BusinessWallClockConversion_MatchesDhakaLocalTimeAndCalculatesAccurateVariance()
    {
        await using var scope = CreateScope();
        var drawerService = scope.ServiceProvider.GetRequiredService<CashDrawerService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var config = scope.ServiceProvider.GetService<IConfiguration>();

        var drawer = await db.CashDrawers.FirstAsync(d => d.StockLocationId == 1);
        var baseCash = drawer.CurrentCash;

        // User picked 16:08 (4:08 PM) on 2026-11-10 in Asia/Dhaka (+06:00)
        var wallClock = new DateTime(2026, 11, 10, 16, 8, 0);
        var expectedUtc = BusinessTime.FromBusinessWallClockToUtc(wallClock, config);
        await expectedUtc.Offset.Should().BeEqualTo(TimeSpan.Zero);
        await expectedUtc.Hour.Should().BeEqualTo(10); // 16:08 Dhaka (+6) == 10:08 UTC
        await expectedUtc.Minute.Should().BeEqualTo(8);

        // Converted back to business time should exactly equal 16:08
        var backToBusiness = expectedUtc.ToBusinessTime(config);
        await backToBusiness.Hour.Should().BeEqualTo(16);
        await backToBusiness.Minute.Should().BeEqualTo(8);

        // Calculate expected cash at 16:08 Dhaka (10:08 UTC)
        var expectedCashAtTime = await CashDrawerService.CalculateLiveBalanceAsync(db, drawer, expectedUtc, default, config);

        // Submit count at 16:08 Dhaka (10:08 UTC) with 100 extra
        var countId = await drawerService.SubmitCountAsync(AdminUser, new CashCountInput
        {
            LocationId = drawer.StockLocationId ?? 1,
            CountedCash = expectedCashAtTime + 100m,
            CountedAt = expectedUtc,
            IsBackdate = true,
            Notes = "Over 100 extra"
        });

        var countEntity = await db.CashCounts.SingleAsync(c => c.Id == countId);
        await countEntity.CountedAt.Should().BeEqualTo(expectedUtc);
        await countEntity.IsDeleted.Should().BeFalse();
        await countEntity.ExpectedCash.Should().BeEqualTo(expectedCashAtTime);
        await countEntity.Difference.Should().BeEqualTo(100m);
    }

    [Test]
    public async Task CashMovement_OccurredAtSeparatedFromCreatedAt_CreatedAtRemainsImmutable()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var drawer = await db.CashDrawers.FirstAsync(d => d.StockLocationId == 1);
        var historicalTime = new DateTimeOffset(2026, 11, 10, 10, 8, 0, TimeSpan.Zero); // 16:08 Dhaka

        var beforeInsert = PostgresTimestamp(DateTimeOffset.UtcNow).AddSeconds(-2);

        // Post a backdated financial transaction
        await FinancialPosting.PostAsync(db, 1, PaymentMethod.Cash, 1500m,
            CashMovementKind.Sale, "Backdated cash sale test", new DateOnly(2026, 11, 10), default,
            cashLocationId: drawer.StockLocationId, occurredAt: historicalTime);
        await db.SaveChangesAsync();

        var movement = await db.CashMovements.OrderByDescending(m => m.Id).FirstAsync();
        await movement.OccurredAt.Should().BeEqualTo(historicalTime);
        await movement.CreatedAt.Should().BeGreaterThanOrEqualTo(beforeInsert);
        await movement.CreatedAt.Should().NotBeEqualTo(movement.OccurredAt);
    }

    [Test]
    public async Task AddPayrollAsync_WhenBackdated_SetsOccurredAtAndPostsToHistoricalDate()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var employeeService = scope.ServiceProvider.GetRequiredService<EmployeeService>();
        var financeService = scope.ServiceProvider.GetRequiredService<FinanceService>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();

        var employeeId = await employeeService.SaveAsync(AdminUser, new EmployeeInput
        {
            Name = "Payroll Historical Staff",
            MonthlySalary = 15000m
        });

        var historicalUtc = PostgresTimestamp(DateTimeOffset.UtcNow).AddDays(-2);
        var historicalDate = DateOnly.FromDateTime(historicalUtc.ToBusinessTime(config).DateTime);

        await AccountingCalendar.EnsureOpenAsync(db, historicalDate, default);
        var salaryMonth = new DateOnly(historicalDate.Year, historicalDate.Month, 1);
        var salary = new MonthlySalary
        {
            EmployeeId = employeeId,
            Month = salaryMonth,
            Amount = 15000m,
            SettledAmount = 0m,
            Notes = "",
            CreatedByUserId = 1
        };
        db.MonthlySalaries.Add(salary);
        await db.SaveChangesAsync();

        var requestId = Guid.NewGuid();
        var payrollInput = new PayrollInput
        {
            RequestId = requestId,
            EmployeeId = employeeId,
            Kind = PayrollKind.Salary,
            Month = salaryMonth,
            Amount = 5000m,
            Method = PaymentMethod.Cash,
            Notes = "Backdated salary payment",
            IsBackdate = true,
            TransactionTime = historicalUtc
        };

        var entryId = await financeService.AddPayrollAsync(AdminUser, payrollInput);
        await entryId.Should().BeGreaterThan(0);

        var entry = await db.PayrollEntries.SingleAsync(e => e.Id == entryId);
        await entry.OccurredAt.Should().BeEqualTo(historicalUtc);
        await entry.PaidAmount.Should().BeEqualTo(5000m);
        await entry.Amount.Should().BeEqualTo(5000m);

        var movement = await db.CashMovements.SingleOrDefaultAsync(m => m.PayrollEntryId == entryId);
        await movement.Should().NotBeNull();
        await movement!.OccurredAt.Should().BeEqualTo(historicalUtc);
        await movement.Kind.Should().BeEqualTo(CashMovementKind.Payroll);
        await movement.Amount.Should().BeEqualTo(-5000m);
    }

    [Test]
    public async Task AddPayrollAsync_WhenBackdatedWithFutureTime_ThrowsValidationException()
    {
        await using var scope = CreateScope();
        var employeeService = scope.ServiceProvider.GetRequiredService<EmployeeService>();
        var financeService = scope.ServiceProvider.GetRequiredService<FinanceService>();

        var employeeId = await employeeService.SaveAsync(AdminUser, new EmployeeInput
        {
            Name = "Future Payroll Staff",
            MonthlySalary = 10000m
        });

        var futureUtc = PostgresTimestamp(DateTimeOffset.UtcNow).AddDays(1);
        var payrollInput = new PayrollInput
        {
            RequestId = Guid.NewGuid(),
            EmployeeId = employeeId,
            Kind = PayrollKind.Bonus,
            Month = new DateOnly(futureUtc.Year, futureUtc.Month, 1),
            Amount = 2000m,
            Method = PaymentMethod.Cash,
            Notes = "Future bonus",
            IsBackdate = true,
            TransactionTime = futureUtc
        };

        var ex = await Assert.ThrowsAsync<ValidationException>(() => financeService.AddPayrollAsync(AdminUser, payrollInput));
        await ex!.Message.Should().BeEqualTo("Payroll payment date and time cannot be in the future.");
    }

    [Test]
    public async Task AddPayrollAsync_WhenBackdatedWithoutTime_ThrowsValidationException()
    {
        await using var scope = CreateScope();
        var employeeService = scope.ServiceProvider.GetRequiredService<EmployeeService>();
        var financeService = scope.ServiceProvider.GetRequiredService<FinanceService>();

        var employeeId = await employeeService.SaveAsync(AdminUser, new EmployeeInput
        {
            Name = "Missing Time Staff",
            MonthlySalary = 10000m
        });

        var payrollInput = new PayrollInput
        {
            RequestId = Guid.NewGuid(),
            EmployeeId = employeeId,
            Kind = PayrollKind.Bonus,
            Month = new DateOnly(2026, 11, 1),
            Amount = 2000m,
            Method = PaymentMethod.Cash,
            Notes = "Missing time backdate",
            IsBackdate = true,
            TransactionTime = null
        };

        var ex = await Assert.ThrowsAsync<ValidationException>(() => financeService.AddPayrollAsync(AdminUser, payrollInput));
        await ex!.Message.Should().BeEqualTo("Select the date and time for backdated payroll.");
    }

    [Test]
    public async Task EmployeePayrollReader_WhenSalaryPaidExceedsMonthlySalary_CalculatesNegativeRemainingAsAdvance()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var employeeService = scope.ServiceProvider.GetRequiredService<EmployeeService>();
        var financeService = scope.ServiceProvider.GetRequiredService<FinanceService>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();

        var employeeId = await employeeService.SaveAsync(AdminUser, new EmployeeInput
        {
            Name = "Advance Staff Member",
            MonthlySalary = 6000m
        });

        var today = AccountingCalendar.Today(config);
        var salaryMonth = new DateOnly(today.Year, today.Month, 1);
        await AccountingCalendar.EnsureOpenAsync(db, today, default);

        await employeeService.CreateSalaryAsync(AdminUser, new SalaryInput
        {
            EmployeeId = employeeId,
            Month = salaryMonth,
            Amount = 6000m,
            Notes = "November Salary"
        });

        // Pay 8000 (which is 2000 more than 6000 salary)
        await financeService.AddPayrollAsync(AdminUser, new PayrollInput
        {
            RequestId = Guid.NewGuid(),
            EmployeeId = employeeId,
            Kind = PayrollKind.Salary,
            Month = salaryMonth,
            Amount = 8000m,
            Method = PaymentMethod.Cash,
            Notes = "Salary plus advance payment"
        });

        var setup = await EmployeePayrollReader.ReadAsync(db, salaryMonth, config, default);
        var row = setup.Employees.Single(e => e.Id == employeeId);

        await row.SalaryAmount.Should().BeEqualTo(6000m);
        await row.Paid.Should().BeEqualTo(8000m);
        await row.Settled.Should().BeEqualTo(6000m);
        await row.Advance.Should().BeEqualTo(2000m);
        await row.Remaining.Should().BeEqualTo(-2000m);
    }

    [Test]
    public async Task BankStatement_WhenAccountHasOpeningBalance_MatchesCurrentBalanceWithoutDoubleCounting()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var statementService = scope.ServiceProvider.GetRequiredService<StatementService>();

        var bank = await db.BankAccounts.SingleOrDefaultAsync(b => b.Code == "MAIN");
        if (bank is null)
        {
            bank = new BankAccount { Code = "MAIN", CreatedByUserId = 1 };
            db.BankAccounts.Add(bank);
            await db.SaveChangesAsync();
        }
        var baseBalance = bank.CurrentBalance;

        // Set opening balance to 7,320 on 31 Oct 2026
        var openingDate = new DateOnly(2026, 10, 31);
        var openingAt = new DateTimeOffset(2026, 10, 31, 10, 0, 0, TimeSpan.FromHours(6));

        // Add a bank opening movement (as BankService.SaveAsync does when action is "opening")
        var openMovement = new BankMovement
        {
            RequestId = Guid.NewGuid(),
            BankAccountId = bank.Id,
            BusinessDate = openingDate,
            OccurredAt = openingAt,
            Kind = CashMovementKind.OpeningBalance,
            Amount = 7320m,
            BalanceAfter = baseBalance + 7320m,
            Notes = "Opening balance",
            CreatedByUserId = 1
        };
        db.BankMovements.Add(openMovement);
        bank.OpeningBalance = 7320m;
        bank.OpeningDate = openingDate;
        bank.CurrentBalance += 7320m;

        // Add a transfer on 15 Nov (+3,500)
        var transferDate = new DateOnly(2026, 11, 15);
        var transferAt = new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.FromHours(6));
        var transferMove = new BankMovement
        {
            RequestId = Guid.NewGuid(),
            BankAccountId = bank.Id,
            BusinessDate = transferDate,
            OccurredAt = transferAt,
            Kind = CashMovementKind.Transfer,
            Amount = 3500m,
            BalanceAfter = bank.CurrentBalance + 3500m,
            Notes = "Transfer in",
            CreatedByUserId = 1
        };
        db.BankMovements.Add(transferMove);
        bank.CurrentBalance += 3500m;

        // Add an expense on 18 Nov (-1,000)
        var expenseDate = new DateOnly(2026, 11, 18);
        var expenseAt = new DateTimeOffset(2026, 11, 18, 14, 0, 0, TimeSpan.FromHours(6));
        var expenseMove = new BankMovement
        {
            RequestId = Guid.NewGuid(),
            BankAccountId = bank.Id,
            BusinessDate = expenseDate,
            OccurredAt = expenseAt,
            Kind = CashMovementKind.Expense,
            Amount = -1000m,
            BalanceAfter = bank.CurrentBalance - 1000m,
            Notes = "Marketing expense",
            CreatedByUserId = 1
        };
        db.BankMovements.Add(expenseMove);
        bank.CurrentBalance -= 1000m;

        await db.SaveChangesAsync();

        // Query statement for 14 Nov 2026 to 20 Nov 2026
        var statement = await statementService.ReadAsync(
            AdminUser, "bank", period: "custom",
            start: new DateOnly(2026, 11, 14),
            end: new DateOnly(2026, 11, 20));

        // Expected opening balance before 14 Nov: baseBalance + 7320 (single counted)
        var expectedOpening = baseBalance + 7320m;
        await statement.Opening.Should().BeEqualTo(expectedOpening);
        await statement.MoneyIn.Should().BeEqualTo(3500m);
        await statement.MoneyOut.Should().BeEqualTo(1000m);
        // Closing balance MUST match the bank's CurrentBalance exactly (no extra 7320)
        await statement.Closing.Should().BeEqualTo(bank.CurrentBalance);
    }

    [Test]
    public async Task PhysicalCashCount_WhenBookBalanceIsNegative_AllowsSubmissionAndSetsAccurateCheckpoint()
    {
        await using var scope = CreateScope();
        var drawerService = scope.ServiceProvider.GetRequiredService<CashDrawerService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var drawer = await db.CashDrawers.FirstAsync(d => d.StockLocationId == 1);
        var baseCash = drawer.CurrentCash;

        // Post a large cash expense movement to make drawer balance negative
        var negativeExpense = new CashMovement
        {
            RequestId = Guid.NewGuid(),
            CashDrawerId = drawer.Id,
            BusinessDate = AccountingCalendar.Today(null),
            OccurredAt = DateTimeOffset.UtcNow.AddMinutes(-10),
            Kind = CashMovementKind.Expense,
            Amount = -(baseCash + 500m),
            Notes = "Emergency large cash expense",
            CreatedByUserId = 1
        };
        db.CashMovements.Add(negativeExpense);
        drawer.CurrentCash = -500m;
        await db.SaveChangesAsync();

        var readBefore = await drawerService.ReadAsync(AdminUser);
        await readBefore.CurrentCash.Should().BeLessThan(0m);

        // Submit physical count of 200 BDT in hand
        var countId = await drawerService.SubmitCountAsync(AdminUser, new CashCountInput
        {
            LocationId = 1,
            CountedCash = 200m,
            Notes = "Reconciling negative drawer with actual cash in hand"
        });

        var countEntity = await db.CashCounts.SingleAsync(c => c.Id == countId);
        await countEntity.ExpectedCash.Should().BeLessThan(0m);
        await countEntity.CountedCash.Should().BeEqualTo(200m);
        // Variance = 200 - (-500) = +700
        await countEntity.Difference.Should().BeEqualTo(700m);
        await countEntity.Status.Should().BeEqualTo(CashCountStatus.PendingReview);

        // Admin accepts the variance
        await drawerService.AcceptVarianceAsync(AdminUser, new AcceptVarianceInput
        {
            CountId = countId,
            Notes = "Approved positive adjustment to reconcile negative drawer"
        });

        var readAfter = await drawerService.ReadAsync(AdminUser);
        await readAfter.CurrentCash.Should().BeEqualTo(200m);
        var acceptedRow = readAfter.CountHistory.First(c => c.Id == countId);
        await acceptedRow.ExpectedCash.Should().BeLessThan(0m);
        await acceptedRow.CountedCash.Should().BeEqualTo(200m);
        await acceptedRow.Variance.Should().BeEqualTo(700m);
    }

    [Test]
    public async Task MoneyEntry_SupplierPaymentAndExpense_AllowNegativeCashAndBankBalance_WithWarnings()
    {
        await using var scope = CreateScope();
        var entries = scope.ServiceProvider.GetRequiredService<MoneyEntryService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var page = await entries.ReadAsync(AdminUser, "supplier-payments");
        await page.ResolvedCashLocationId.Should().BeEqualTo(1);
        await page.DrawerBalances.Count.Should().BeGreaterThan(0);
        await page.BankBalance.HasValue.Should().BeEqualTo(true);

        var startCash = page.DrawerBalances.Single(d => d.LocationId == 1).CashBalance;
        var payCashAmount = Math.Max(0m, startCash) + 500m;

        var supplierResult = await entries.SaveAsync(AdminUser, "supplier-payments", new MoneyEntryCommand(
            Guid.NewGuid(),
            page.WorkingDate,
            [
                new MoneyEntryInput
                {
                    PartyId = 1,
                    Amount = payCashAmount,
                    Method = PaymentMethod.Cash,
                    Notes = "Advance payment beyond drawer cash"
                }
            ]));

        await supplierResult.Ids.Count.Should().BeEqualTo(1);
        await supplierResult.Warnings.Any(w => w.Contains("Cash balance", StringComparison.OrdinalIgnoreCase) && w.Contains("negative", StringComparison.OrdinalIgnoreCase)).Should().BeEqualTo(true);
        await supplierResult.Warnings.Any(w => w.Contains("Supplier balance", StringComparison.OrdinalIgnoreCase) && w.Contains("negative", StringComparison.OrdinalIgnoreCase)).Should().BeEqualTo(true);

        var drawer = await db.CashDrawers.AsNoTracking().SingleAsync(d => d.StockLocationId == 1);
        await drawer.CurrentCash.Should().BeEqualTo(startCash - payCashAmount);
        await drawer.CurrentCash.Should().BeLessThan(0m);

        var cat = new ExpenseCategoryDefinition { Name = $"Utility-{Guid.NewGuid():N}"[..16], NormalizedName = $"UTILITY-{Guid.NewGuid():N}"[..16] };
        db.ExpenseCategories.Add(cat);
        await db.SaveChangesAsync();

        var startBank = page.BankBalance!.Value;
        var payBankAmount = Math.Max(0m, startBank) + 250m;

        var expenseResult = await entries.SaveAsync(AdminUser, "expenses", new MoneyEntryCommand(
            Guid.NewGuid(),
            page.WorkingDate,
            [
                new MoneyEntryInput
                {
                    CategoryId = cat.Id,
                    Amount = payBankAmount,
                    Method = PaymentMethod.BankTransfer,
                    Notes = "Bank expense beyond current balance"
                }
            ]));

        await expenseResult.Ids.Count.Should().BeEqualTo(1);
        await expenseResult.Warnings.Any(w => w.Contains("Bank balance", StringComparison.OrdinalIgnoreCase) && w.Contains("negative", StringComparison.OrdinalIgnoreCase)).Should().BeEqualTo(true);

        var bank = await db.BankAccounts.AsNoTracking().SingleAsync(b => b.Code == "MAIN");
        await bank.CurrentBalance.Should().BeEqualTo(startBank - payBankAmount);
        await bank.CurrentBalance.Should().BeLessThan(0m);
    }

    [Test]
    public async Task CashDrawer_OwnerWithdrawalBeyondBalance_AllowsNegativeLocationCashBalance()
    {
        await using var scope = CreateScope();
        var drawerService = scope.ServiceProvider.GetRequiredService<CashDrawerService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var before = await db.CashDrawers.AsNoTracking().SingleAsync(d => d.StockLocationId == 1);
        var withdrawAmount = Math.Max(0m, before.CurrentCash) + 1500m;

        await drawerService.AdjustAsync(AdminUser, new CashAdjustmentInput
        {
            RequestId = Guid.NewGuid(),
            LocationId = 1,
            Payout = true,
            Amount = withdrawAmount,
            Notes = "Owner withdrawal beyond cash balance"
        });

        var drawer = await db.CashDrawers.AsNoTracking().SingleAsync(d => d.StockLocationId == 1);
        await drawer.CurrentCash.Should().BeEqualTo(before.CurrentCash - withdrawAmount);
        await drawer.CurrentCash.Should().BeLessThan(0m);
    }

    [Test]
    public async Task MoneyEntryAndFinanceServices_ShowAdminAddedExpensesInCashierUi()
    {
        await using var scope = CreateScope();
        var entries = scope.ServiceProvider.GetRequiredService<MoneyEntryService>();
        var finance = scope.ServiceProvider.GetRequiredService<FinanceService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var categoryName = $"Utilities-{Guid.NewGuid():N}";
        var category = await db.ExpenseCategories.FirstOrDefaultAsync(c => !c.IsArchived);
        if (category is null)
        {
            category = new ExpenseCategoryDefinition
            {
                Name = categoryName,
                NormalizedName = categoryName.ToUpperInvariant(),
                IsArchived = false
            };
            db.ExpenseCategories.Add(category);
            await db.SaveChangesAsync();
        }
        var today = AccountingCalendar.Today(null);

        var adminExpense = await entries.SaveAsync(AdminUser, "expenses", new MoneyEntryCommand(
            RequestId: Guid.NewGuid(),
            WorkingDate: today,
            Rows: [new MoneyEntryInput
            {
                RequestId = Guid.NewGuid(),
                CategoryId = category.Id,
                Amount = 250m,
                Method = PaymentMethod.Cash,
                Notes = "Admin paid electricity bill"
            }]));
        var adminExpenseId = adminExpense.Ids.Single();

        var cashierExpense = await entries.SaveAsync(InventoryUser, "expenses", new MoneyEntryCommand(
            RequestId: Guid.NewGuid(),
            WorkingDate: today,
            Rows: [new MoneyEntryInput
            {
                RequestId = Guid.NewGuid(),
                CategoryId = category.Id,
                Amount = 150m,
                Method = PaymentMethod.Cash,
                Notes = "Cashier bought stationary"
            }]));
        var cashierExpenseId = cashierExpense.Ids.Single();

        var cashierPage = await entries.ReadAsync(InventoryUser, "expenses", date: today);
        await cashierPage.Rows.Any(r => r.Id == adminExpenseId && !r.CanEdit).Should().BeTrue();
        await cashierPage.Rows.Any(r => r.Id == cashierExpenseId).Should().BeTrue();
        await cashierPage.Total.Should().BeGreaterThanOrEqualTo(400m);

        var cashierFinance = await finance.ReadAsync(InventoryUser, "today", today, today);
        await cashierFinance.Expenses.Any(e => e.Id == adminExpenseId).Should().BeTrue();
        await cashierFinance.Expenses.Any(e => e.Id == cashierExpenseId).Should().BeTrue();
    }

    [Test]
    public async Task DynamicPolicies_PayrollPaymentClearingExpensesAndReports_FollowRolePermissions()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var entries = scope.ServiceProvider.GetRequiredService<MoneyEntryService>();
        var employees = scope.ServiceProvider.GetRequiredService<EmployeeService>();
        var finance = scope.ServiceProvider.GetRequiredService<FinanceService>();
        var clearing = scope.ServiceProvider.GetRequiredService<PaymentClearingService>();
        var statements = scope.ServiceProvider.GetRequiredService<StatementService>();

        var today = AccountingCalendar.Today(null);
        var originalMatrix = await POSApp.Security.RolePermissionService.GetMatrixAsync(db);

        try
        {
            // By default, SalesAssociate does not have ManagePayroll, ManagePaymentClearing, ViewFinancialReports, or RecordExpense
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => entries.ReadAsync(SalesUser, "expenses", today));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => employees.SaveAsync(SalesUser, new EmployeeInput { Name = "Denied Staff", MonthlySalary = 10000m }));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => finance.ProfitAsync(SalesUser, "today", today, today, null));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => statements.ReadAsync(SalesUser, "cash", "today"));

            var defaultFinance = await finance.ReadAsync(SalesUser, "today", today, today, payrollOnly: true);
            await defaultFinance.CanManagePayroll.Should().BeFalse();

            var defaultClearing = await clearing.GetPageDataAsync(SalesUser);
            await defaultClearing.CanManagePayouts.Should().BeFalse();

            // Admin grants ManagePayroll, ManagePaymentClearing, ViewFinancialReports, and RecordExpense to SalesAssociate
            var granted = new HashSet<(string RoleName, string PolicyName)>();
            foreach (var row in originalMatrix)
            {
                if (row.CashierGranted) granted.Add((POSApp.Client.Security.AppRoles.InventoryManager, row.PolicyName));
                if (row.SalesAssociateGranted) granted.Add((POSApp.Client.Security.AppRoles.SalesAssociate, row.PolicyName));
                if (row.InventoryViewerGranted) granted.Add((POSApp.Client.Security.AppRoles.InventoryViewer, row.PolicyName));
            }
            granted.Add((POSApp.Client.Security.AppRoles.SalesAssociate, POSApp.Security.AppPolicies.RecordExpense));
            granted.Add((POSApp.Client.Security.AppRoles.SalesAssociate, POSApp.Security.AppPolicies.ManagePayroll));
            granted.Add((POSApp.Client.Security.AppRoles.SalesAssociate, POSApp.Security.AppPolicies.ManagePaymentClearing));
            granted.Add((POSApp.Client.Security.AppRoles.SalesAssociate, POSApp.Security.AppPolicies.ViewFinancialReports));
            await POSApp.Security.RolePermissionService.SaveMatrixAsync(db, 1, granted);

            var empId = await employees.SaveAsync(SalesUser, new EmployeeInput { Name = $"Custom Staff {Guid.NewGuid():N}"[..24], MonthlySalary = 15000m });
            await empId.Should().BeGreaterThan(0);

            var customFinance = await finance.ReadAsync(SalesUser, "today", today, today, payrollOnly: true);
            await customFinance.CanManagePayroll.Should().BeTrue();

            var customClearing = await clearing.GetPageDataAsync(SalesUser);
            await customClearing.CanManagePayouts.Should().BeTrue();

            var expensePage = await entries.ReadAsync(SalesUser, "expenses", today);
            await expensePage.Should().NotBeNull();

            var statement = await statements.ReadAsync(SalesUser, "cash", "today");
            await statement.Should().NotBeNull();
        }
        finally
        {
            var restore = new HashSet<(string RoleName, string PolicyName)>();
            foreach (var row in originalMatrix)
            {
                if (row.CashierGranted) restore.Add((POSApp.Client.Security.AppRoles.InventoryManager, row.PolicyName));
                if (row.SalesAssociateGranted) restore.Add((POSApp.Client.Security.AppRoles.SalesAssociate, row.PolicyName));
                if (row.InventoryViewerGranted) restore.Add((POSApp.Client.Security.AppRoles.InventoryViewer, row.PolicyName));
            }
            await POSApp.Security.RolePermissionService.SaveMatrixAsync(db, 1, restore);
        }
    }
}
