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

    [Test]
    public async Task MonthRange_CrossesYearWithEmptyMonthsAndExportsLocationFilteredActuals()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var closing = scope.ServiceProvider.GetRequiredService<ClosingService>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var today = AccountingCalendar.Today(config);
        var first = new DateOnly(today.Year - 2, 6, 1);
        var last = first.AddMonths(12);
        db.Sales.AddRange(
            HistoricalSale("RANGE-FIRST", first, 125m),
            HistoricalSale("RANGE-LAST", last.AddMonths(1).AddDays(-1), 300m),
            HistoricalSale("RANGE-EXCLUDED", last.AddMonths(1), 50m));
        var bank = new BankAccount { OpeningBalance = 500m, OpeningDate = first, CurrentBalance = 800m };
        var supplier = new SupplierBalance { SupplierId = 1, OpeningBalance = 50m, CurrentBalance = 80m,
            OpenedAt = AccountingCalendar.At(first.AddDays(-1), config) };
        db.BankMovements.AddRange(
            new BankMovement { BankAccount = bank, RequestId = Guid.NewGuid(), Kind = CashMovementKind.CashIn,
                OccurredAt = AccountingCalendar.At(first.AddDays(1), config), Amount = 100m, BalanceAfter = 600m, Notes = "Within range" },
            new BankMovement { BankAccount = bank, RequestId = Guid.NewGuid(), Kind = CashMovementKind.CashIn,
                OccurredAt = AccountingCalendar.At(last.AddMonths(1), config), Amount = 200m, BalanceAfter = 800m, Notes = "After range" });
        db.SupplierBalanceEntries.AddRange(
            new SupplierBalanceEntry { SupplierBalanceId = 0, SupplierBalance = supplier, Type = BalanceEntryType.Invoice,
                OccurredAt = AccountingCalendar.At(first.AddDays(1), config), Amount = 50m, BalanceAfter = 100m },
            new SupplierBalanceEntry { SupplierBalanceId = 0, SupplierBalance = supplier, Type = BalanceEntryType.Payment,
                OccurredAt = AccountingCalendar.At(last.AddMonths(1), config), Amount = -20m, BalanceAfter = 80m });
        await db.SaveChangesAsync();

        var range = await closing.ReadMonthRangeAsync(AdminUser, first, last, 1);
        await range.Months.Count.Should().BeEqualTo(13);
        await range.Months[1].Actual.Sales.Should().BeEqualTo(0m);
        await range.Actual.Sales.Should().BeEqualTo(425m);
        await range.Actual.NetProfit.Should().BeEqualTo(425m);

        await range.Details!.OpeningAssets.Bank.Should().BeEqualTo(500m);
        await range.Details.ClosingAssets.Bank.Should().BeEqualTo(600m);
        await range.Details.ClosingAssets.SupplierDue.Should().BeEqualTo(100m);
        await range.Activity.PartyBalances.Single(row => row.IsSupplier).Closing.Should().BeEqualTo(100m);

        var query = $"from={first:yyyy-MM}&to={last:yyyy-MM}&locationId=1";
        var html = await AdminClient.GetStringAsync($"/finance/report?{query}");
        await html.Should().Contain("Results by month");
        var response = await AdminClient.GetAsync($"/api/finance/report.xlsx?{query}");
        await response.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        using var workbook = new XLWorkbook(await response.Content.ReadAsStreamAsync());
        var monthSheet = workbook.Worksheet("Profit & activity");
        await monthSheet.CellsUsed().Any(cell => cell.GetString() == "Results by month").Should().BeTrue();
        await workbook.Worksheets.Count.Should().BeEqualTo(range.DeliveryEnabled ? 6 : 5);
        await Assert.ThrowsAsync<System.ComponentModel.DataAnnotations.ValidationException>(
            () => closing.ReadMonthRangeAsync(AdminUser, last, first, 1));

        Sale HistoricalSale(string receipt, DateOnly date, decimal total) => new()
        {
            StockLocationId = 1, CashierId = 1, ReceiptNumber = receipt, Status = SaleStatus.Completed,
            SoldAt = AccountingCalendar.At(date, new TimeOnly(11, 0), config), Subtotal = total, TotalAmount = total
        };
    }

    [Test]
    public async Task FinanceReport_DefaultsToCurrentYearAndLeavesFutureMonthsOutOfActuals()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var closing = scope.ServiceProvider.GetRequiredService<ClosingService>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var today = AccountingCalendar.Today(config);
        var current = new DateOnly(today.Year, today.Month, 1);
        var employee = new Employee { Name = "Forecast employee", MonthlySalary = 1000m };
        db.Employees.Add(employee);
        await db.SaveChangesAsync();

        var staff = new StaffAccount { EmployeeId = employee.Id, OutstandingAdvance = 50m };
        var salary = new MonthlySalary
        {
            EmployeeId = employee.Id, Month = current, Amount = 1000m, SettledAmount = 200m,
            OccurredAt = AccountingCalendar.At(today, config), Notes = "Scheduled"
        };
        db.AddRange(staff, salary);
        db.PayrollEntries.Add(new PayrollEntry
        {
            StaffAccount = staff, MonthlySalary = salary, Kind = PayrollKind.Salary,
            PayrollMonth = current, OccurredAt = AccountingCalendar.At(today, config), Notes = "Recorded cash",
            Amount = 200m, PaidAmount = 200m, Method = PaymentMethod.BankTransfer
        });
        await db.SaveChangesAsync();

        var full = await closing.ReadMonthRangeAsync(AdminUser, new(today.Year, 1, 1), new(today.Year, 12, 1));
        await full.Months.Count.Should().BeEqualTo(today.Month);
        await full.Through.Should().BeEqualTo(today);
        await full.Actual.Payroll.Should().BeEqualTo(200m);
        var html = await AdminClient.GetStringAsync("/finance/report?locationId=");
        await html.Should().Contain($"January {today.Year}");
        await html.Should().Contain($"December {today.Year}");
        await html.Should().Contain("Finance Report");
        await html.Contains("Estimated full-period profit").Should().BeFalse();
    }

    [Test]
    public async Task FinanceReport_ReconcilesDamageStocktakeAndSameDayCashDifferencesWithMonthlyProfit()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var closing = scope.ServiceProvider.GetRequiredService<ClosingService>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var today = AccountingCalendar.Today(config);
        var year = today.Year - 1;
        var month = new DateOnly(year, 6, 1);
        var date = month.AddDays(10);
        var at = AccountingCalendar.At(date, new TimeOnly(10, 0), config);
        var secondBranch = new StockLocation { Name = "Other branch", Code = "OTHER-REPORT", CanSell = true };
        db.StockLocations.Add(secondBranch);
        await db.SaveChangesAsync();
        var product = new Product
        {
            Name = "Range test item", NormalizedName = "RANGE TEST ITEM", Unit = "pcs",
            CostPrice = 60m, SellingPrice = 100m, CategoryId = 1, SupplierId = 1
        };
        var sale = new Sale
        {
            StockLocationId = 1, CashierId = 1, SoldAt = at, Subtotal = 1000m, TotalAmount = 1000m,
            Status = SaleStatus.Completed, ReceiptNumber = "RANGE-RECONCILE-1"
        };
        var take = new StockTake
        {
            RequestId = Guid.NewGuid(), StockLocationId = 1, BusinessDate = date, CompletedAt = at, Reason = "Count"
        };
        db.AddRange(product, sale, take);
        await db.SaveChangesAsync();
        db.SaleItems.Add(new SaleItem { SaleId = sale.Id, ProductId = product.Id, Quantity = 10, UnitPrice = 100, UnitCost = 60 });
        db.Expenses.Add(new Expense
        {
            RequestId = Guid.NewGuid(), StockLocationId = 1, OccurredAt = at, Amount = 100m,
            Category = ExpenseCategory.Utilities, Method = PaymentMethod.BankTransfer, Notes = "Power bill"
        });
        var damaged = new StockAdjustment { RequestId = Guid.NewGuid(), StockLocationId = 1, Date = date, Notes = "Damaged" };
        var voided = new StockAdjustment { RequestId = Guid.NewGuid(), StockLocationId = 1, Date = date, Notes = "Voided", IsVoided = true };
        var damageItem = new StockAdjustmentItem { StockAdjustment = damaged, ProductId = product.Id, ProductName = product.Name, Unit = "pcs", Quantity = -1, UnitCost = 60 };
        var voidedItem = new StockAdjustmentItem { StockAdjustment = voided, ProductId = product.Id, ProductName = product.Name, Unit = "pcs", Quantity = -1, UnitCost = 60 };
        var takeItem = new StockTakeItem
        {
            StockTake = take, ProductId = product.Id, ProductName = product.Name, Unit = "pcs",
            ExpectedQuantity = 5, CountedQuantity = 4, UnitCost = 60, IsIncluded = true
        };
        db.InventoryMovements.AddRange(
            new InventoryMovement { ProductId = product.Id, StockLocationId = 1, OccurredAt = at, Type = InventoryMovementType.Adjustment,
                Quantity = -1, UnitCost = 60, Notes = "Damaged / Broken", StockAdjustmentItem = damageItem },
            new InventoryMovement { ProductId = product.Id, StockLocationId = 1, OccurredAt = at, Type = InventoryMovementType.Adjustment,
                Quantity = -1, UnitCost = 60, Notes = "Stocktake", StockTakeItem = takeItem },
            new InventoryMovement { ProductId = product.Id, StockLocationId = 1, OccurredAt = at, Type = InventoryMovementType.Adjustment,
                Quantity = -1, UnitCost = 60, Notes = "Damaged / Broken", StockAdjustmentItem = voidedItem },
            new InventoryMovement { ProductId = product.Id, StockLocationId = secondBranch.Id, OccurredAt = at, Type = InventoryMovementType.Adjustment,
                Quantity = -2, UnitCost = 60, Notes = "Expired" });
        db.CashCounts.AddRange(
            new CashCount { RequestId = Guid.NewGuid(), CashDrawerId = 1, StockLocationId = 1, BusinessDate = date, CountedByUserId = 1,
                CountedAt = at, ExpectedCash = 100, CountedCash = 80, Status = CashCountStatus.VarianceAccepted, AcceptedVariance = -20 },
            new CashCount { RequestId = Guid.NewGuid(), CashDrawerId = 1, StockLocationId = 1, BusinessDate = date, CountedByUserId = 1,
                CountedAt = at.AddHours(1), ExpectedCash = 100, CountedCash = 115, Status = CashCountStatus.VarianceAccepted, AcceptedVariance = 15 },
            new CashCount { RequestId = Guid.NewGuid(), CashDrawerId = 1, StockLocationId = 1, BusinessDate = date, CountedByUserId = 1,
                CountedAt = at.AddHours(2), ExpectedCash = 100, CountedCash = 50, Status = CashCountStatus.PendingReview });
        await db.SaveChangesAsync();

        var report = await closing.ReadMonthRangeAsync(AdminUser, new(year, 1, 1), new(year, 12, 1), 1);
        var monthReport = await closing.ReadAsync(AdminUser, month, ClosingKind.Month, locationId: 1);
        await report.Activity.DamageAndWaste.Should().BeEqualTo(60m);
        await report.Activity.StocktakeShortages.Should().BeEqualTo(60m);
        await report.Activity.Stocktakes.Single().ItemsCounted.Should().BeEqualTo(1);
        await report.Activity.CashCounts.Count.Should().BeEqualTo(3);
        await report.Activity.CashShortages.Should().BeEqualTo(20m);
        await report.Activity.CashOverages.Should().BeEqualTo(15m);
        await report.Actual.NetProfit.Should().BeEqualTo(175m);
        await report.Actual.NetProfit.Should().BeEqualTo(monthReport.Monthly!.NetProfit);

        var query = $"from={year}-01&to={year}-12&locationId=1";
        var cashHtml = await AdminClient.GetStringAsync($"/finance/report?{query}&view=cash");
        await WebUtility.HtmlDecode(cashHtml).Should().Contain("Pending review · shortages");
        await cashHtml.Should().Contain("Recorded cash overages");
        var stockHtml = await AdminClient.GetStringAsync($"/finance/report?{query}&view=stock");
        await stockHtml.Should().Contain("Completed stocktakes");
        await stockHtml.Should().Contain("Damaged / Broken");
        var printHtml = await AdminClient.GetStringAsync($"/finance/report?{query}&view=print");
        await printHtml.Should().Contain("Profit and loss");
        await printHtml.Should().Contain("Completed stocktakes");
        await printHtml.Should().Contain("Drawer cash counts");
    }

    [Test]
    public async Task FinanceReport_OnlineContributionCountsPostedCourierCostsOnceAndHonorsToggle()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var closing = scope.ServiceProvider.GetRequiredService<ClosingService>();
        var settings = scope.ServiceProvider.GetRequiredService<AppSettingsService>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var year = AccountingCalendar.Today(config).Year - 1;
        var june = new DateOnly(year, 6, 1);
        var july = june.AddMonths(1);
        var sold = AccountingCalendar.At(june.AddDays(20), config);
        var returned = AccountingCalendar.At(july.AddDays(5), config);
        await settings.SaveAsync(AdminUser, new AppCustomizationInput { OnlineDeliveryEnabled = true });
        var product = new Product
        {
            Name = "Online report test item", NormalizedName = "ONLINE REPORT TEST ITEM", Unit = "pcs",
            CostPrice = 600m, SellingPrice = 1000m, CategoryId = 1, SupplierId = 1
        };
        var delivered = new Sale
        {
            StockLocationId = 1, CashierId = 1, SoldAt = sold, Subtotal = 1000m, TotalAmount = 1150m,
            DeliveryCharge = 150m, RequiresDelivery = true, DeliveryCourier = "Courier A",
            Status = SaleStatus.Completed, ReceiptNumber = "FIN-ONLINE-1"
        };
        db.AddRange(product, delivered,
            new Sale { StockLocationId = 1, CashierId = 1, SoldAt = sold, Subtotal = 75m, TotalAmount = 75m,
                Status = SaleStatus.Completed, ReceiptNumber = "FIN-PHYSICAL-1" },
            new Sale { StockLocationId = 1, CashierId = 1, SoldAt = sold, Subtotal = 1000m, TotalAmount = 1150m,
                RequiresDelivery = true, DeliveryCharge = 150m, Status = SaleStatus.DeliveryReturned,
                DeliveryReturnedAt = returned, DeliveryReturnFine = 20m, DeliveryReturnRefund = 130m,
                DeliveryReturnCourierCost = 40m, ReceiptNumber = "FIN-RETURN-1" });
        await db.SaveChangesAsync();
        var productReturn = new Sale { OriginalSaleId = delivered.Id, StockLocationId = 1, CashierId = 1,
            SoldAt = returned, Subtotal = -100m, TotalAmount = -100m, Status = SaleStatus.Completed, ReceiptNumber = "FIN-ONLINE-REFUND" };
        db.Sales.Add(productReturn);
        await db.SaveChangesAsync();
        db.SaleItems.Add(new SaleItem { SaleId = productReturn.Id, ProductId = product.Id, Quantity = -1m, UnitPrice = 100m, UnitCost = 60m });
        db.SaleItems.Add(new SaleItem { SaleId = delivered.Id, ProductId = product.Id, Quantity = 1m, UnitPrice = 1000m, UnitCost = 600m });

        var category = new ExpenseCategoryDefinition
        {
            Name = DeliveryClearingService.CourierExpenseCategoryName,
            NormalizedName = NameNormalization.Normalize(DeliveryClearingService.CourierExpenseCategoryName)
        };
        var payoutFee = CourierCost(120m, "Courier / delivery charge · COD settlement");
        db.PaymentPayouts.Add(new PaymentPayout
        {
            RequestId = Guid.NewGuid(), BusinessDate = july.AddDays(5), SettledAt = returned, StockLocationId = 1,
            BankAccount = new BankAccount(), Method = PaymentMethod.CashOnDelivery, Notes = "Courier payout",
            GrossAmount = 1150m, FeeAmount = 120m, NetAmount = 1030m, Expense = payoutFee
        });
        db.Expenses.AddRange(CourierCost(40m, "Delivery return courier charge · FIN-RETURN-1"),
            CourierCost(30m, "Bulk courier invoice"),
            new Expense { RequestId = Guid.NewGuid(), StockLocationId = 1, OccurredAt = returned, Amount = 10m,
                Method = PaymentMethod.BankTransfer, Category = ExpenseCategory.Utilities, Notes = "Electricity" });
        await db.SaveChangesAsync();

        var report = await closing.ReadMonthRangeAsync(AdminUser, june, july, 1);
        var online = report.Activity.Delivery!;
        await online.Orders.Count.Should().BeEqualTo(3);
        await online.Orders.Count(row => row.ProductReturn).Should().BeEqualTo(1);
        await online.ProductSales.Should().BeEqualTo(900m);
        await online.ProductCost.Should().BeEqualTo(540m);
        await online.DeliveryCharges.Should().BeEqualTo(150m);
        await online.Costs.Sum(row => row.Amount).Should().BeEqualTo(190m);
        await online.Costs.Single(row => row.Source == "COD payout deductions").Amount.Should().BeEqualTo(120m);
        await online.ShippingResult.Should().BeEqualTo(-20m);
        await online.NetContribution.Should().BeEqualTo(340m);
        await report.Actual.NetProfit.Should().BeEqualTo(405m);

        var qs = $"from={june:yyyy-MM}&to={july:yyyy-MM}&locationId=1";
        var html = await AdminClient.GetStringAsync($"/finance/report?{qs}&view=deliveries");
        await html.Should().Contain("Online delivery profit and loss");
        await html.Should().Contain("Posted courier expenses");
        await settings.SaveAsync(AdminUser, new AppCustomizationInput { OnlineDeliveryEnabled = false });
        var disabled = await closing.ReadMonthRangeAsync(AdminUser, june, july, 1);
        await (disabled.Activity.Delivery is null).Should().BeTrue();
        var disabledHtml = await AdminClient.GetStringAsync($"/finance/report?{qs}&view=deliveries");
        await disabledHtml.Contains("Online delivery profit and loss").Should().BeFalse();

        Expense CourierCost(decimal amount, string notes) => new()
        {
            RequestId = Guid.NewGuid(), StockLocationId = 1, OccurredAt = returned, CategoryDefinition = category,
            Amount = amount, Method = PaymentMethod.BankTransfer, Notes = notes
        };
    }
}
