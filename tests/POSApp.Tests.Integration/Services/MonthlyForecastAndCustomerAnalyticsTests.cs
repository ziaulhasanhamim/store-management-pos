using System.Net;
using ClosedXML.Excel;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using POSApp.Client.DTOs;
using POSApp.Client.Enums;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using POSApp.Services;
using POSApp.Tests.Integration.Infrastructure;

namespace POSApp.Tests.Integration.Services;

public class MonthlyForecastAndCustomerAnalyticsTests : PosIntegrationTestBase
{
    [Test]
    public async Task MonthlyFinance_IncludesForecastAndExcelForecastSheet()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var closing = scope.ServiceProvider.GetRequiredService<ClosingService>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var today = AccountingCalendar.Today(config);
        var monthStart = new DateOnly(today.Year, today.Month, 1);

        var product = new Product
        {
            Name = "Forecast Laptop",
            NormalizedName = "FORECAST LAPTOP",
            Barcode = "FC-1001",
            Unit = "pcs",
            CostPrice = 600m,
            SellingPrice = 1000m,
            CategoryId = 1,
            SupplierId = 1,
            ReorderLevel = 2
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();

        var sale = new Sale
        {
            StockLocationId = 1,
            CashierId = 1,
            CustomerId = 1,
            SoldAt = AccountingCalendar.At(today, new TimeOnly(11, 0), config),
            Subtotal = 1000m,
            DeliveryCharge = 150m,
            RequiresDelivery = true,
            TotalAmount = 1150m,
            ReceiptNumber = "FC-SALE-1",
            Status = SaleStatus.Completed
        };
        db.Sales.Add(sale);
        await db.SaveChangesAsync();

        db.SaleItems.Add(new SaleItem
        {
            SaleId = sale.Id,
            ProductId = product.Id,
            Quantity = 1m,
            UnitPrice = 1000m,
            UnitCost = 600m
        });
        await db.SaveChangesAsync();

        var totals = await closing.ReadAsync(AdminUser, monthStart, ClosingKind.Month);
        await totals.Monthly.Should().NotBeNull();
        await totals.Monthly!.Forecast.Should().NotBeNull();
        await totals.Monthly.Forecast!.ActualMtdSales.Should().BeEqualTo(1000m);
        await totals.Monthly.Forecast.CumulativeSeries.Count.Should().BeEqualTo(DateTime.DaysInMonth(today.Year, today.Month));
        await totals.Monthly.Forecast.Insights.Count.Should().BeGreaterThan(0);

        var excelBytes = FinanceExportService.GenerateMonthExcel(totals);
        using var stream = new MemoryStream(excelBytes);
        using var workbook = new XLWorkbook(stream);
        await workbook.Worksheets.Contains("Forecast & Pace").Should().BeTrue();
    }

    [Test]
    public async Task DashboardAsync_PopulatesMonthPaceAndBusinessAlerts()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var today = AccountingCalendar.Today(config);

        db.Products.Add(new Product
        {
            Name = "Out Of Stock Router",
            NormalizedName = "OUT OF STOCK ROUTER",
            Barcode = "OOS-99",
            Unit = "pcs",
            CostPrice = 100m,
            SellingPrice = 150m,
            CategoryId = 1,
            SupplierId = 1,
            ReorderLevel = 5
        });

        db.Sales.Add(new Sale
        {
            StockLocationId = 1,
            CashierId = 1,
            CustomerId = 1,
            SoldAt = AccountingCalendar.At(today, new TimeOnly(10, 0), config),
            Subtotal = 800m,
            TotalAmount = 800m,
            ReceiptNumber = "DASH-SALE-1",
            Status = SaleStatus.Completed
        });
        await db.SaveChangesAsync();

        var dashboard = await inventory.DashboardAsync(AdminUser);
        await dashboard.MonthPace.Should().NotBeNull();
        await dashboard.MonthPace!.MtdSales.Should().BeEqualTo(800m);
        await dashboard.BusinessAlerts.Any(a => a.Kind == "stock" && a.ActionHref == "/items?stock=low").Should().BeTrue();
    }

    [Test]
    public async Task CustomerService_GetAnalyticsAsync_ComputesSegmentsRepeatRateAndExcludesDelivery()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var customers = scope.ServiceProvider.GetRequiredService<CustomerService>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var today = AccountingCalendar.Today(config);

        var secondCustomer = new Customer
        {
            Name = "Nadia Karim",
            NormalizedName = "NADIA KARIM",
            Phone = "01799000111"
        };
        db.Customers.Add(secondCustomer);

        var product = new Product
        {
            Name = "Analytics Switch",
            NormalizedName = "ANALYTICS SWITCH",
            Barcode = "ANA-10",
            Unit = "pcs",
            CostPrice = 400m,
            SellingPrice = 700m,
            CategoryId = 1,
            SupplierId = 1
        };
        db.Products.Add(product);
        await db.SaveChangesAsync();

        var s1 = new Sale
        {
            StockLocationId = 1,
            CashierId = 1,
            CustomerId = 1,
            SoldAt = AccountingCalendar.At(today, new TimeOnly(12, 0), config),
            Subtotal = 700m,
            DeliveryCharge = 100m,
            RequiresDelivery = true,
            TotalAmount = 800m,
            ReceiptNumber = "ANA-S1",
            Status = SaleStatus.Completed
        };
        var s2 = new Sale
        {
            StockLocationId = 1,
            CashierId = 1,
            CustomerId = 1,
            SoldAt = AccountingCalendar.At(today, new TimeOnly(13, 0), config),
            Subtotal = 700m,
            TotalAmount = 700m,
            ReceiptNumber = "ANA-S2",
            Status = SaleStatus.Completed
        };
        var s3 = new Sale
        {
            StockLocationId = 1,
            CashierId = 1,
            CustomerId = secondCustomer.Id,
            SoldAt = AccountingCalendar.At(today, new TimeOnly(14, 0), config),
            Subtotal = 500m,
            TotalAmount = 500m,
            ReceiptNumber = "ANA-S3",
            Status = SaleStatus.Completed
        };
        var walkIn = new Sale
        {
            StockLocationId = 1,
            CashierId = 1,
            CustomerId = null,
            SoldAt = AccountingCalendar.At(today, new TimeOnly(15, 0), config),
            Subtotal = 500m,
            TotalAmount = 500m,
            ReceiptNumber = "ANA-WALKIN",
            Status = SaleStatus.Completed
        };
        db.Sales.AddRange(s1, s2, s3, walkIn);
        await db.SaveChangesAsync();

        db.SaleItems.AddRange(
            new SaleItem { SaleId = s1.Id, ProductId = product.Id, Quantity = 1m, UnitPrice = 700m, UnitCost = 400m },
            new SaleItem { SaleId = s2.Id, ProductId = product.Id, Quantity = 1m, UnitPrice = 700m, UnitCost = 400m },
            new SaleItem { SaleId = s3.Id, ProductId = product.Id, Quantity = 1m, UnitPrice = 500m, UnitCost = 300m },
            new SaleItem { SaleId = walkIn.Id, ProductId = product.Id, Quantity = 1m, UnitPrice = 500m, UnitCost = 300m }
        );
        await db.SaveChangesAsync();

        var report = await customers.GetAnalyticsAsync(AdminUser);
        await report.ActiveCustomers.Should().BeEqualTo(2);
        await report.RepeatCustomers.Should().BeEqualTo(1);
        await report.RepeatBuyerRatePercent.Should().BeEqualTo(50.0m);
        await report.NamedCustomerSales.Should().BeEqualTo(1900m); // excludes 100 delivery
        await report.WalkInOrders.Should().BeEqualTo(1);
        await report.WalkInSales.Should().BeEqualTo(500m);
        await report.CanSeeProfit.Should().BeTrue();

        var c1 = report.Customers.Single(c => c.CustomerId == 1);
        await c1.OrderCount.Should().BeEqualTo(2);
        await c1.TotalSpend.Should().BeEqualTo(1400m);
        await c1.EstimatedProfit.Should().BeEqualTo(600m);
    }

    [Test]
    public async Task ForecastAndCustomerAnalyticsPages_RenderSuccessfully()
    {
        var forecastResponse = await AdminClient.GetAsync("/finance/month?tab=forecast");
        await forecastResponse.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var forecastHtml = await forecastResponse.Content.ReadAsStringAsync();
        await forecastHtml.Should().Contain("How we are doing this month");
        await forecastHtml.Should().Contain("Forecast &amp; pace");

        var customerResponse = await AdminClient.GetAsync("/reports/customers");
        await customerResponse.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var customerHtml = await customerResponse.Content.ReadAsStringAsync();
        await customerHtml.Should().Contain("Customer analytics");
    }

    [Test]
    public async Task MonthlyForecast_SameCategoryDefinitionAcrossDifferentExpenseEnums_DoesNotThrow()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var closing = scope.ServiceProvider.GetRequiredService<ClosingService>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var today = AccountingCalendar.Today(config);
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        var priorMonthDay = monthStart.AddDays(-5);

        var catDef = new ExpenseCategoryDefinition
        {
            Name = "Courier / Misc Shared",
            NormalizedName = "COURIER / MISC SHARED"
        };
        db.Set<ExpenseCategoryDefinition>().Add(catDef);
        await db.SaveChangesAsync();

        db.Expenses.AddRange(
            new Expense
            {
                RequestId = Guid.NewGuid(),
                CategoryDefinitionId = catDef.Id,
                Category = ExpenseCategory.Other,
                Amount = 150m,
                Method = PaymentMethod.Cash,
                OccurredAt = AccountingCalendar.At(priorMonthDay, new TimeOnly(11, 0), config),
                Notes = "Prior month enum 1"
            },
            new Expense
            {
                RequestId = Guid.NewGuid(),
                CategoryDefinitionId = catDef.Id,
                Category = ExpenseCategory.Utilities,
                Amount = 250m,
                Method = PaymentMethod.BankTransfer,
                OccurredAt = AccountingCalendar.At(priorMonthDay, new TimeOnly(12, 0), config),
                Notes = "Prior month enum 2"
            },
            new Expense
            {
                RequestId = Guid.NewGuid(),
                CategoryDefinitionId = catDef.Id,
                Category = ExpenseCategory.Other,
                Amount = 100m,
                Method = PaymentMethod.Cash,
                OccurredAt = AccountingCalendar.At(today, new TimeOnly(11, 0), config),
                Notes = "MTD enum 1"
            },
            new Expense
            {
                RequestId = Guid.NewGuid(),
                CategoryDefinitionId = catDef.Id,
                Category = ExpenseCategory.Utilities,
                Amount = 200m,
                Method = PaymentMethod.BankTransfer,
                OccurredAt = AccountingCalendar.At(today, new TimeOnly(12, 0), config),
                Notes = "MTD enum 2"
            });
        await db.SaveChangesAsync();

        var dashboard = await inventory.DashboardAsync(AdminUser);
        await dashboard.MonthPace.Should().NotBeNull();

        var totals = await closing.ReadAsync(AdminUser, monthStart, ClosingKind.Month);
        await totals.Monthly.Should().NotBeNull();
        await totals.Monthly!.Forecast.Should().NotBeNull();
    }
}
