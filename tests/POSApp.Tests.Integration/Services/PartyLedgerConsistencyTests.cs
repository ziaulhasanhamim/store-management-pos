using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using POSApp.Services;
using POSApp.Shared.DTOs;
using POSApp.Tests.Integration.Infrastructure;

namespace POSApp.Tests.Integration.Services;

public class PartyLedgerConsistencyTests : PosIntegrationTestBase
{
    private static DateTimeOffset At(int month, int day, int hour = 12) =>
        new(2026, month, day, hour, 0, 0, TimeSpan.FromHours(6));

    private async Task SeedHistoryAsync(bool supplier)
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Same signed posting history and stale historical snapshots as the reported account.
        var amounts = new[] { -3480m, 3030m, -3030m, 3030m, 2200m, -500m, 102280m, 0m, 36080m, -24390m };
        var dates = Enumerable.Range(0, 8).Select(i => At(10, 31).AddMinutes(i))
            .Concat([At(11, 4), At(11, 30)]).ToArray();
        if (supplier)
        {
            var cancelled = new Purchase { PurchaseNumber = "VOIDED-LEDGER-REGRESSION", SupplierId = 1, StockLocationId = 1, TotalAmount = 3030m, Status = PurchaseStatus.Cancelled, IsDeleted = true };
            var balance = new SupplierBalance { SupplierId = 1, OpeningBalance = 102280m, CurrentBalance = 115220m, OpenedAt = At(10, 30) };
            db.SupplierBalances.Add(balance);
            for (var i = 0; i < amounts.Length; i++)
                balance.Entries.Add(new SupplierBalanceEntry { SupplierBalance = balance, SupplierBalanceId = 0,
                    Type = i == 6 ? BalanceEntryType.OpeningBalance : i == 7 ? BalanceEntryType.Adjustment : BalanceEntryType.Invoice,
                    Amount = amounts[i], BalanceAfter = i == 7 ? 98800m : 0m, OccurredAt = dates[i],
                    Purchase = i == 1 ? cancelled : null, Notes = i == 7 ? "Purchase void #5: historical correction" : "Ledger regression" });
        }
        else
        {
            var cancelled = new Sale { ReceiptNumber = "VOIDED-LEDGER-REGRESSION", CashierId = 1, StockLocationId = 1, TotalAmount = 3030m, Status = SaleStatus.Voided, IsDeleted = true };
            var balance = new CustomerBalance { CustomerId = 1, OpeningBalance = 102280m, CurrentBalance = 115220m, OpenedAt = At(10, 30) };
            db.CustomerBalances.Add(balance);
            for (var i = 0; i < amounts.Length; i++)
                balance.Entries.Add(new CustomerBalanceEntry { CustomerBalance = balance, CustomerBalanceId = 0,
                    Type = i == 6 ? BalanceEntryType.OpeningBalance : i == 7 ? BalanceEntryType.Adjustment : BalanceEntryType.Invoice,
                    Amount = amounts[i], BalanceAfter = i == 7 ? 98800m : 0m, OccurredAt = dates[i],
                    Sale = i == 1 ? cancelled : null, Notes = i == 7 ? "Sale void #5: historical correction" : "Ledger regression" });
        }
        await db.SaveChangesAsync();
    }

    private async Task<PartyLedgerReport> ReadAsync(bool supplier, bool voided, DateOnly start, DateOnly end)
    {
        await using var scope = CreateScope();
        var ledger = scope.ServiceProvider.GetRequiredService<LedgerService>();
        return supplier ? await ledger.ReadSupplierLedgerAsync(AdminUser, 1, "custom", start, end, voided)
            : await ledger.ReadCustomerLedgerAsync(AdminUser, 1, "custom", start, end, voided);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task VoidedVisibility_ChangesRowsOnly_AndPreservesVerifiedBalance(bool supplier)
    {
        await SeedHistoryAsync(supplier);
        var clean = await ReadAsync(supplier, false, new(2026, 10, 1), new(2026, 12, 1));
        var audit = await ReadAsync(supplier, true, new(2026, 10, 1), new(2026, 12, 1));
        await Assert.That(clean.OpeningBalance).IsEqualTo(0m);
        await Assert.That(clean.ClosingBalance).IsEqualTo(115220m);
        await Assert.That(audit.ClosingBalance).IsEqualTo(115220m);
        await Assert.That(clean.TotalDebit).IsEqualTo(146620m);
        await Assert.That(clean.TotalCredit).IsEqualTo(31400m);
        await Assert.That(audit.TotalDebit).IsEqualTo(clean.TotalDebit);
        await Assert.That(audit.TotalCredit).IsEqualTo(clean.TotalCredit);
        await Assert.That(clean.Entries.Count).IsEqualTo(8);
        await Assert.That(audit.Entries.Count).IsEqualTo(10);
        await Assert.That(clean.VoidedCount).IsEqualTo(2);
        await Assert.That(clean.Entries.Last().Balance).IsEqualTo(115220m);
        var visibleAudit = audit.Entries.Where(e => !e.IsVoided).ToArray();
        await Assert.That(clean.Entries.Select(e => e.Balance).SequenceEqual(visibleAudit.Select(e => e.Balance))).IsTrue();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task NovemberStatement_RebuildsOpeningFromPostings_AndClosesAt115220(bool supplier)
    {
        await SeedHistoryAsync(supplier);
        foreach (var includeVoided in new[] { false, true })
        {
            var report = await ReadAsync(supplier, includeVoided, new(2026, 11, 1), new(2026, 11, 30));
            await Assert.That(report.OpeningBalance).IsEqualTo(103530m);
            await Assert.That(report.TotalDebit).IsEqualTo(36080m);
            await Assert.That(report.TotalCredit).IsEqualTo(24390m);
            await Assert.That(report.ClosingBalance).IsEqualTo(115220m);
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task BalanceIntegrity_DoesNotTrustStalePostingSnapshots(bool supplier)
    {
        await SeedHistoryAsync(supplier);
        await using var scope = CreateScope();
        var integrity = scope.ServiceProvider.GetRequiredService<BalanceIntegrityService>();
        var issues = await integrity.ReadAsync(AdminUser);
        await Assert.That(issues.Any(i => i.Account == (supplier ? "Supplier" : "Customer"))).IsFalse();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (supplier) (await db.SupplierBalances.SingleAsync()).CurrentBalance += 10m;
        else (await db.CustomerBalances.SingleAsync()).CurrentBalance += 10m;
        await db.SaveChangesAsync();
        issues = await integrity.ReadAsync(AdminUser);
        var issue = issues.Single(i => i.Account == (supplier ? "Supplier" : "Customer"));
        await Assert.That(issue.Expected).IsEqualTo(115220m);
        await Assert.That(issue.Stored).IsEqualTo(115230m);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task NovemberClosing_ExcludesDecemberPostings(bool supplier)
    {
        await SeedHistoryAsync(supplier);
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (supplier)
        {
            var b = await db.SupplierBalances.SingleAsync(); b.CurrentBalance = 115000m;
            b.Entries.Add(new SupplierBalanceEntry { SupplierBalanceId = b.Id, Type = BalanceEntryType.Payment, Amount = -220m, BalanceAfter = 115000m, OccurredAt = At(12, 1) });
        }
        else
        {
            var b = await db.CustomerBalances.SingleAsync(); b.CurrentBalance = 115000m;
            b.Entries.Add(new CustomerBalanceEntry { CustomerBalanceId = b.Id, Type = BalanceEntryType.Payment, Amount = -220m, BalanceAfter = 115000m, OccurredAt = At(12, 1) });
        }
        await db.SaveChangesAsync();
        foreach (var includeVoided in new[] { false, true })
        {
            var report = await ReadAsync(supplier, includeVoided, new(2026, 11, 1), new(2026, 11, 30));
            await Assert.That(report.OpeningBalance).IsEqualTo(103530m);
            await Assert.That(report.ClosingBalance).IsEqualTo(115220m);
        }
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task CrossPeriodVoid_KeepsOriginalAndReversalInTheirEffectivePeriods(bool supplier)
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (supplier)
        {
            var b = new SupplierBalance { SupplierId = 1, CurrentBalance = 100m };
            var purchase = new Purchase { SupplierId = 1, StockLocationId = 1, PurchaseNumber = "CROSS-PERIOD-VOID", TotalAmount = 200m, IsDeleted = true, Status = PurchaseStatus.Cancelled };
            b.Entries.Add(new SupplierBalanceEntry { SupplierBalanceId = 0, Type = BalanceEntryType.Invoice, Purchase = purchase, Amount = 200m, OccurredAt = At(10, 31) });
            b.Entries.Add(new SupplierBalanceEntry { SupplierBalanceId = 0, Type = BalanceEntryType.Adjustment, Amount = -200m, Notes = "Void bill #1: correction", OccurredAt = At(11, 2) });
            b.Entries.Add(new SupplierBalanceEntry { SupplierBalanceId = 0, Type = BalanceEntryType.Invoice, Amount = 100m, OccurredAt = At(11, 3) });
            db.SupplierBalances.Add(b);
        }
        else
        {
            var b = new CustomerBalance { CustomerId = 1, CurrentBalance = 100m };
            var sale = new Sale { CashierId = 1, StockLocationId = 1, ReceiptNumber = "CROSS-PERIOD-VOID", TotalAmount = 200m, IsDeleted = true, Status = SaleStatus.Voided };
            b.Entries.Add(new CustomerBalanceEntry { CustomerBalanceId = 0, Type = BalanceEntryType.Invoice, Sale = sale, Amount = 200m, OccurredAt = At(10, 31) });
            b.Entries.Add(new CustomerBalanceEntry { CustomerBalanceId = 0, Type = BalanceEntryType.Adjustment, Amount = -200m, Notes = "Void sale #1: correction", OccurredAt = At(11, 2) });
            b.Entries.Add(new CustomerBalanceEntry { CustomerBalanceId = 0, Type = BalanceEntryType.Invoice, Amount = 100m, OccurredAt = At(11, 3) });
            db.CustomerBalances.Add(b);
        }
        await db.SaveChangesAsync();
        var clean = await ReadAsync(supplier, false, new(2026, 11, 1), new(2026, 11, 30));
        var audit = await ReadAsync(supplier, true, new(2026, 11, 1), new(2026, 11, 30));
        await Assert.That(clean.OpeningBalance).IsEqualTo(200m);
        await Assert.That(clean.ClosingBalance).IsEqualTo(100m);
        await Assert.That(audit.ClosingBalance).IsEqualTo(100m);
        await Assert.That(clean.TotalCredit).IsEqualTo(200m);
        await Assert.That(clean.TotalDebit).IsEqualTo(100m);
        await Assert.That(clean.Entries.Single().Balance).IsEqualTo(100m);
        await Assert.That(audit.Entries.Count).IsEqualTo(2);
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task EmptyStatement_PreservesImplicitOpeningWithoutAnOpeningEntry(bool supplier)
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        if (supplier) db.SupplierBalances.Add(new SupplierBalance { SupplierId = 1, OpeningBalance = 500m, CurrentBalance = 500m });
        else db.CustomerBalances.Add(new CustomerBalance { CustomerId = 1, OpeningBalance = 500m, CurrentBalance = 500m });
        await db.SaveChangesAsync();
        var report = await ReadAsync(supplier, false, new(2026, 11, 1), new(2026, 11, 30));
        await Assert.That(report.OpeningBalance).IsEqualTo(500m);
        await Assert.That(report.ClosingBalance).IsEqualTo(500m);
        await Assert.That(report.TotalDebit).IsEqualTo(0m);
        await Assert.That(report.TotalCredit).IsEqualTo(0m);
        await Assert.That(report.Entries.Count).IsEqualTo(0);
        var issues = await scope.ServiceProvider.GetRequiredService<BalanceIntegrityService>().ReadAsync(AdminUser);
        await Assert.That(issues.Any(i => i.Account == (supplier ? "Supplier" : "Customer"))).IsFalse();
    }
}
