using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using POSApp.Services;
using POSApp.Tests.Integration.Infrastructure;

namespace POSApp.Tests.Integration.Services;

public class BusinessReportTests : PosIntegrationTestBase
{
    [Test]
    public async Task SalesTiming_UsesBusinessHoursAndSeparatesReturnsFromSales()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var reports = scope.ServiceProvider.GetRequiredService<ReportService>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var monday = new DateOnly(2026, 11, 30);
        var sale = new Sale { StockLocationId = 1, CashierId = 1, SoldAt = AccountingCalendar.At(monday, new TimeOnly(1, 30), config),
            TotalAmount = 125m, ReceiptNumber = "Timing sale", Status = SaleStatus.Completed };
        db.Sales.Add(sale);
        db.Sales.Add(new Sale { StockLocationId = 1, CashierId = 1, SoldAt = AccountingCalendar.At(monday, new TimeOnly(2, 30), config),
            TotalAmount = -25m, OriginalSale = sale, ReceiptNumber = "Timing return", Status = SaleStatus.Completed });
        db.Sales.Add(new Sale { StockLocationId = 1, CashierId = 1, SoldAt = sale.SoldAt,
            TotalAmount = 900m, ReceiptNumber = "Timing void", Status = SaleStatus.Voided });
        await db.SaveChangesAsync();

        var report = await reports.SalesTimingAsync(AdminUser, monday, monday, 1, default);
        await report.Hours[1].Sales.Should().BeEqualTo(1);
        await report.Hours[2].Returns.Should().BeEqualTo(1);
        await report.Weekdays[0].NetSales.Should().BeEqualTo(100m);
        await report.Hours.Sum(row => row.NetSales).Should().BeEqualTo(100m);
    }

    [Test]
    public async Task OutstandingAccounts_DoesNotOffsetReceivablesWithCredits()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var reports = scope.ServiceProvider.GetRequiredService<ReportService>();
        db.CustomerBalances.Add(new CustomerBalance { CustomerId = 1, CurrentBalance = 425m });
        var creditCustomer = new Customer { Name = "Credit customer", NormalizedName = "CREDIT CUSTOMER" };
        db.CustomerBalances.Add(new CustomerBalance { Customer = creditCustomer, CustomerId = 0, CurrentBalance = -100m });
        await db.SaveChangesAsync();

        var owed = await reports.OutstandingAccountsAsync(AdminUser, false, false, null, 1, default);
        var credits = await reports.OutstandingAccountsAsync(AdminUser, false, true, null, 1, default);
        await owed.Due.Should().BeEqualTo(425m);
        await owed.Credit.Should().BeEqualTo(100m);
        await owed.Rows.Items.Single().Id.Should().BeEqualTo(1);
        await credits.Rows.Items.Single().Id.Should().BeEqualTo(creditCustomer.Id);
    }
}
