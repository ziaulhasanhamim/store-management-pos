using System.ComponentModel.DataAnnotations;
using System.Net;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using POSApp.Client.DTOs;
using POSApp.Client.Enums;
using POSApp.Persistence;
using POSApp.Services;
using POSApp.Tests.Integration.Infrastructure;
using TUnit.Assertions.Should;

namespace POSApp.Tests.Integration.Services;

public class AppSettingsIntegrationTests : PosIntegrationTestBase
{
    [Test]
    public async Task AppSettings_DefaultsOff_AdminOnlySave_PersistsAcrossScopesAndWritesAuditLog()
    {
        await using (var scope = CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<AppSettingsService>();
            var initial = await settings.GetAsync();
            await initial.OnlineDeliveryEnabled.Should().BeFalse();
            await initial.DefaultDeliveryCharge.Should().BeEqualTo(0m);

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => settings.SaveAsync(SalesUser,
                new AppCustomizationInput { OnlineDeliveryEnabled = true, DefaultDeliveryCharge = 100m }));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => settings.SaveAsync(InventoryUser,
                new AppCustomizationInput { OnlineDeliveryEnabled = true, DefaultDeliveryCharge = 100m }));

            var saved = await settings.SaveAsync(AdminUser,
                new AppCustomizationInput { OnlineDeliveryEnabled = true, DefaultDeliveryCharge = 130m });
            await saved.OnlineDeliveryEnabled.Should().BeTrue();
            await saved.DefaultDeliveryCharge.Should().BeEqualTo(130m);
        }

        // Fresh scope reads persisted PostgreSQL settings and exposes them via SalesOptions & audit log
        await using (var verifyScope = CreateScope())
        {
            var settings = verifyScope.ServiceProvider.GetRequiredService<AppSettingsService>();
            var sales = verifyScope.ServiceProvider.GetRequiredService<SalesService>();
            var db = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();

            var loaded = await settings.GetAsync();
            await loaded.OnlineDeliveryEnabled.Should().BeTrue();
            await loaded.DefaultDeliveryCharge.Should().BeEqualTo(130m);

            var options = await sales.OptionsAsync(SalesUser);
            await options.OnlineDeliveryEnabled.Should().BeTrue();
            await options.DefaultDeliveryCharge.Should().BeEqualTo(130m);

            var auditCount = await db.RecordChanges.AsNoTracking().CountAsync(r => r.RecordType == "AppSetting");
            await auditCount.Should().BeEqualTo(1);
        }
    }

    [Test]
    public async Task OnlineDeliveryDisabled_GuardsPosDeliveryEndpointsAndHidesReportsNonDestructively()
    {
        // Step 1: Default state is disabled — POS rejects delivery/COD, clearing endpoints return 404, UI hides delivery links
        await using (var scope = CreateScope())
        {
            var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
            var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
            var delivery = scope.ServiceProvider.GetRequiredService<DeliveryClearingService>();

            var productId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
            {
                Name = $"Toggle Test Product {Guid.NewGuid():N}",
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
                Lines: [new ReceiveLine(productId, Quantity: 3m, UnitCost: 500m)],
                Payment: 1500m,
                Method: PaymentMethod.BankTransfer,
                Invoice: "PO-TOGGLE-1",
                Notes: "Stock"));

            var customerId = await sales.AddCustomerAsync(SalesUser, new CustomerInput("Toggle Buyer", "01788889999", 0m)
            {
                Address = "Banani, Dhaka"
            });

            var optionsDisabled = await sales.OptionsAsync(SalesUser);
            await optionsDisabled.OnlineDeliveryEnabled.Should().BeFalse();

            await Assert.ThrowsAsync<ValidationException>(() => sales.SaveAsync(SalesUser, new SalesCommand(
                RequestId: Guid.NewGuid(),
                LocationId: 1,
                CustomerId: customerId,
                Lines: [new SalesLine(productId, Quantity: 1m, UnitPrice: 1000m)],
                Discount: 0m,
                Payment: 0m,
                Method: PaymentMethod.Cash,
                Notes: "Rejected when disabled")
            {
                RequiresDelivery = true,
                DeliveryCharge = 150m,
                Payments = [new PaymentInput(PaymentMethod.CashOnDelivery, 1150m)]
            }, complete: true));

            await Assert.ThrowsAsync<ValidationException>(() => delivery.GetPageDataAsync(AdminUser));

            // Direct routes / API checks while disabled
            var settingsPageHtml = await (await AdminClient.GetAsync("/administration/settings")).Content.ReadAsStringAsync();
            await Assert.That(settingsPageHtml).Contains("Online Delivery &amp; COD Clearing");

            var apiResp = await AdminClient.GetAsync("/api/delivery/clearing");
            await Assert.That(apiResp.StatusCode).IsEqualTo(HttpStatusCode.NotFound);

            var codPageResp = await AdminClient.GetAsync("/finance/cod-clearing");
            var codPageHtml = await codPageResp.Content.ReadAsStringAsync();
            await Assert.That(codPageResp.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(codPageHtml).Contains("Feature Disabled");

            var salesHtml = await (await AdminClient.GetAsync("/sales")).Content.ReadAsStringAsync();
            await Assert.That(salesHtml).DoesNotContain("This sale requires delivery");

            // Step 2: Enable feature, record delivery sale (delivered COD 1,000 + delivery 150 + advance 150)
            var settings = scope.ServiceProvider.GetRequiredService<AppSettingsService>();
            await settings.SaveAsync(AdminUser, new AppCustomizationInput { OnlineDeliveryEnabled = true, DefaultDeliveryCharge = 150m });

            var order = await sales.SaveAsync(SalesUser, new SalesCommand(
                RequestId: Guid.NewGuid(),
                LocationId: 1,
                CustomerId: customerId,
                Lines: [new SalesLine(productId, Quantity: 1m, UnitPrice: 1000m)],
                Discount: 0m,
                Payment: 0m,
                Method: PaymentMethod.BankTransfer,
                Notes: "Delivery order")
            {
                RequiresDelivery = true,
                DeliveryCharge = 150m,
                DeliveryCourier = "Steadfast",
                Payments =
                [
                    new PaymentInput(PaymentMethod.BankTransfer, 150m),
                    new PaymentInput(PaymentMethod.CashOnDelivery, 1000m)
                ]
            }, complete: true);

            var today = AccountingCalendar.Today(null);
            await delivery.MarkDeliveredAsync(AdminUser, new MarkDeliveredInput { SaleId = order.Id, DeliveryDate = today });
        }

        // Step 3: Verify delivery data shows when enabled, disappears cleanly when disabled, and reappears intact when re-enabled
        await using (var enabledScope = CreateScope())
        {
            var closing = enabledScope.ServiceProvider.GetRequiredService<ClosingService>();
            var finance = enabledScope.ServiceProvider.GetRequiredService<FinanceService>();
            var inventory = enabledScope.ServiceProvider.GetRequiredService<InventoryService>();
            var settings = enabledScope.ServiceProvider.GetRequiredService<AppSettingsService>();
            var today = AccountingCalendar.Today(null);

            var dayOn = await closing.ReadAsync(AdminUser, today, ClosingKind.Day);
            await dayOn.DeliveryIncome.Should().BeEqualTo(150m);
            await dayOn.Daily!.AwaitingPayout!.CodAmount.Should().BeEqualTo(1000m);

            var profitOn = await finance.ProfitAsync(AdminUser, "custom", today, today, "day");
            await profitOn.DeliveryIncome.Should().BeEqualTo(150m);

            var dashOn = await inventory.DashboardAsync(AdminUser);
            await dashOn.CodAwaitingClearing.Should().BeEqualTo(1000m);

            // Turn OFF
            await settings.SaveAsync(AdminUser, new AppCustomizationInput { OnlineDeliveryEnabled = false, DefaultDeliveryCharge = 150m });
        }

        await using (var disabledScope = CreateScope())
        {
            var closing = disabledScope.ServiceProvider.GetRequiredService<ClosingService>();
            var finance = disabledScope.ServiceProvider.GetRequiredService<FinanceService>();
            var inventory = disabledScope.ServiceProvider.GetRequiredService<InventoryService>();
            var settings = disabledScope.ServiceProvider.GetRequiredService<AppSettingsService>();
            var today = AccountingCalendar.Today(null);

            var dayOff = await closing.ReadAsync(AdminUser, today, ClosingKind.Day);
            await dayOff.Revenue.Should().BeEqualTo(1000m);
            await dayOff.DeliveryIncome.Should().BeEqualTo(0m);
            await dayOff.DeliveryFines.Should().BeEqualTo(0m);
            await dayOff.Daily!.AwaitingPayout!.CodAmount.Should().BeEqualTo(0m);

            var monthOff = await closing.ReadAsync(AdminUser, today, ClosingKind.Month);
            await monthOff.Monthly!.DeliveryIncome.Should().BeEqualTo(0m);
            await monthOff.Monthly.ClosingAssets.InTransitStock.Should().BeEqualTo(0m);
            await monthOff.Monthly.ClosingAssets.PendingDeliveryAdvances.Should().BeEqualTo(0m);

            var profitOff = await finance.ProfitAsync(AdminUser, "custom", today, today, "day");
            await profitOff.Revenue.Should().BeEqualTo(1000m);
            await profitOff.DeliveryIncome.Should().BeEqualTo(0m);

            var dashOff = await inventory.DashboardAsync(AdminUser);
            await dashOff.CodAwaitingClearing.Should().BeEqualTo(0m);
            await dashOff.PendingDeliveryCount.Should().BeEqualTo(0);

            // Export omits Delivery Income / Delivery Return Fines when disabled
            var excelBytes = FinanceExportService.GenerateDayExcel(dayOff, includeDelivery: false);
            using var wb = new XLWorkbook(new MemoryStream(excelBytes));
            var overviewCells = wb.Worksheet("Day Overview").Column(1).CellsUsed().Select(c => c.GetString()).ToList();
            await overviewCells.Contains("Delivery Income").Should().BeFalse();
            await overviewCells.Contains("Delivery Return Fines").Should().BeFalse();

            // Re-enable -> historical data intact immediately
            await settings.SaveAsync(AdminUser, new AppCustomizationInput { OnlineDeliveryEnabled = true, DefaultDeliveryCharge = 150m });
        }

        await using (var restoredScope = CreateScope())
        {
            var closing = restoredScope.ServiceProvider.GetRequiredService<ClosingService>();
            var inventory = restoredScope.ServiceProvider.GetRequiredService<InventoryService>();
            var today = AccountingCalendar.Today(null);

            var dayRestored = await closing.ReadAsync(AdminUser, today, ClosingKind.Day);
            await dayRestored.DeliveryIncome.Should().BeEqualTo(150m);
            await dayRestored.Daily!.AwaitingPayout!.CodAmount.Should().BeEqualTo(1000m);

            var dashRestored = await inventory.DashboardAsync(AdminUser);
            await dashRestored.CodAwaitingClearing.Should().BeEqualTo(1000m);
        }
    }

    [Test]
    public async Task SettingsPage_HttpPostForm_TogglesOnlineDeliveryOnAndOff()
    {
        var postOn = await AdminClient.PostAsync("/administration/settings", new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("_handler", "app-customization"),
            new KeyValuePair<string, string>("Input.OnlineDeliveryEnabled", "true"),
            new KeyValuePair<string, string>("Input.DefaultDeliveryCharge", "140.00")
        ]));
        await Assert.That(postOn.IsSuccessStatusCode || postOn.StatusCode == HttpStatusCode.Found).IsTrue();

        await using (var scope = CreateScope())
        {
            var loaded = await scope.ServiceProvider.GetRequiredService<AppSettingsService>().GetAsync();
            await loaded.OnlineDeliveryEnabled.Should().BeTrue();
            await loaded.DefaultDeliveryCharge.Should().BeEqualTo(140m);
        }

        var postOff = await AdminClient.PostAsync("/administration/settings", new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("_handler", "app-customization"),
            new KeyValuePair<string, string>("Input.DefaultDeliveryCharge", "140.00")
        ]));
        await Assert.That(postOff.IsSuccessStatusCode || postOff.StatusCode == HttpStatusCode.Found).IsTrue();

        await using (var scope = CreateScope())
        {
            var loaded = await scope.ServiceProvider.GetRequiredService<AppSettingsService>().GetAsync();
            await loaded.OnlineDeliveryEnabled.Should().BeFalse();
            await loaded.DefaultDeliveryCharge.Should().BeEqualTo(140m);
        }
    }

    [Test]
    public async Task SettingsPage_HttpPostForm_OverridesStoreBrandingCurrencyAndResetsToDefaults()
    {
        var postResp = await AdminClient.PostAsync("/administration/settings", new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("_handler", "app-customization"),
            new KeyValuePair<string, string>("Input.StoreName", "Nova Tech Hub"),
            new KeyValuePair<string, string>("Input.StoreSubtitle", "Enterprise POS"),
            new KeyValuePair<string, string>("Input.StoreAddress", "Level 4, Gulshan Avenue"),
            new KeyValuePair<string, string>("Input.StoreCity", "Dhaka 1212, Bangladesh"),
            new KeyValuePair<string, string>("Input.StorePhone", "01800001122"),
            new KeyValuePair<string, string>("Input.StoreEmail", "sales@novatech.bd"),
            new KeyValuePair<string, string>("Input.StoreWebsite", "www.novatech.bd"),
            new KeyValuePair<string, string>("Input.InvoiceFooter", "7 days replacement warranty with original invoice."),
            new KeyValuePair<string, string>("Input.CurrencyCode", "USD"),
            new KeyValuePair<string, string>("Input.BusinessTimeZone", "UTC"),
            new KeyValuePair<string, string>("Input.DefaultDeliveryCharge", "0.00")
        ]));
        await Assert.That(postResp.IsSuccessStatusCode || postResp.StatusCode == HttpStatusCode.Found).IsTrue();

        var config = Services.GetRequiredService<IConfiguration>();
        await config["StoreName"].Should().BeEqualTo("Nova Tech Hub");
        await config["StoreSubtitle"].Should().BeEqualTo("Enterprise POS");
        await config["Store:Address"].Should().BeEqualTo("Level 4, Gulshan Avenue");
        await config["Store:City"].Should().BeEqualTo("Dhaka 1212, Bangladesh");
        await config["Store:Phone"].Should().BeEqualTo("01800001122");
        await config["Store:Email"].Should().BeEqualTo("sales@novatech.bd");
        await config["Store:Website"].Should().BeEqualTo("www.novatech.bd");
        await config["Store:InvoiceFooter"].Should().BeEqualTo("7 days replacement warranty with original invoice.");
        await config["CurrencyCode"].Should().BeEqualTo("USD");
        await config["BusinessTimeZone"].Should().BeEqualTo("UTC");

        int saleId;
        await using (var scope = CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<AppSettingsService>();
            var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
            var sales = scope.ServiceProvider.GetRequiredService<SalesService>();

            var loaded = await settings.GetAsync();
            await loaded.HasCustomOverrides.Should().BeTrue();

            await Assert.ThrowsAsync<ValidationException>(() => settings.SaveAsync(AdminUser,
                new AppCustomizationInput { StoreName = "   " }));
            await Assert.ThrowsAsync<ValidationException>(() => settings.SaveAsync(AdminUser,
                new AppCustomizationInput { BusinessTimeZone = "Invalid/Zone" }));

            var productId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
            {
                Name = $"Custom Brand Item {Guid.NewGuid():N}",
                Unit = "piece",
                CostPrice = 50m,
                SellingPrice = 100m,
                SupplierId = 1,
                CategoryId = 1
            });
            await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
                RequestId: Guid.NewGuid(),
                SupplierId: 1,
                LocationId: 1,
                Lines: [new ReceiveLine(productId, Quantity: 2m, UnitCost: 50m)],
                Payment: 100m,
                Method: PaymentMethod.Cash,
                Invoice: "PO-BRAND-1",
                Notes: "Stock"));

            var result = await sales.SaveAsync(SalesUser, new SalesCommand(
                RequestId: Guid.NewGuid(),
                LocationId: 1,
                CustomerId: null,
                Lines: [new SalesLine(productId, Quantity: 1m, UnitPrice: 100m)],
                Discount: 0m,
                Payment: 100m,
                Method: PaymentMethod.Cash,
                Notes: "Brand override bill check"), complete: true);
            saleId = result.Id;
        }

        var billHtml = await (await AdminClient.GetAsync($"/sales/{saleId}/bill")).Content.ReadAsStringAsync();
        await Assert.That(billHtml).Contains("Nova Tech Hub");
        await Assert.That(billHtml).Contains("Level 4, Gulshan Avenue");
        await Assert.That(billHtml).Contains("01800001122");
        await Assert.That(billHtml).Contains("www.novatech.bd");
        await Assert.That(billHtml).Contains("7 days replacement warranty with original invoice.");

        var resetResp = await AdminClient.PostAsync("/administration/settings", new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("_handler", "reset-customization")
        ]));
        await Assert.That(resetResp.IsSuccessStatusCode || resetResp.StatusCode == HttpStatusCode.Found).IsTrue();

        await config["StoreName"].Should().BeEqualTo("RetailPOS");
        await config["CurrencyCode"].Should().BeEqualTo("BDT");
        await config["BusinessTimeZone"].Should().BeEqualTo("Asia/Dhaka");

        await using (var afterResetScope = CreateScope())
        {
            var settings = afterResetScope.ServiceProvider.GetRequiredService<AppSettingsService>();
            var reloaded = await settings.GetAsync();
            await reloaded.HasCustomOverrides.Should().BeFalse();
            await reloaded.StoreName.Should().BeEqualTo("RetailPOS");
        }
    }

    [Test]
    public async Task Bill_PaymentMethodBreakdown_RespectsAppSettingAndRendersUnderPayment()
    {
        int saleId;
        await using (var scope = CreateScope())
        {
            var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
            var sales = scope.ServiceProvider.GetRequiredService<SalesService>();

            var productId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
            {
                Name = $"Split Payment Item {Guid.NewGuid():N}",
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
                Method: PaymentMethod.Cash,
                Invoice: "PO-SPLIT-1",
                Notes: "Stock"));

            var result = await sales.SaveAsync(SalesUser, new SalesCommand(
                RequestId: Guid.NewGuid(),
                LocationId: 1,
                CustomerId: null,
                Lines: [new SalesLine(productId, Quantity: 1m, UnitPrice: 1000m)],
                Discount: 0m,
                Payment: 0m,
                Method: PaymentMethod.Cash,
                Notes: "Split payment showcase test")
            {
                Payments =
                [
                    new PaymentInput(PaymentMethod.Cash, 400m),
                    new PaymentInput(PaymentMethod.BankTransfer, 600m)
                ]
            }, complete: true);
            saleId = result.Id;
        }

        // Default OFF: PAYMENT shown without payment method sub-category breakdown
        var billOff = await (await AdminClient.GetAsync($"/sales/{saleId}/bill")).Content.ReadAsStringAsync();
        await Assert.That(billOff).Contains("PAYMENT");
        await Assert.That(billOff).DoesNotContain("Bank transfer");
        await Assert.That(billOff).DoesNotContain("Paid via");

        // Enable via Admin Settings form
        var enableResp = await AdminClient.PostAsync("/administration/settings", new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("_handler", "app-customization"),
            new KeyValuePair<string, string>("Input.ShowPaymentBreakdownOnBill", "true"),
            new KeyValuePair<string, string>("Input.DefaultDeliveryCharge", "0.00")
        ]));
        await Assert.That(enableResp.IsSuccessStatusCode || enableResp.StatusCode == HttpStatusCode.Found).IsTrue();

        var billOn = await (await AdminClient.GetAsync($"/sales/{saleId}/bill")).Content.ReadAsStringAsync();
        await Assert.That(billOn).Contains("PAYMENT");
        await Assert.That(billOn).Contains("Bank transfer");
        await Assert.That(billOn).Contains("Cash");
        await Assert.That(billOn).Contains("600.00");
        await Assert.That(billOn).Contains("400.00");
        await Assert.That(billOn).DoesNotContain("Paid via");
        var paymentIdx = billOn.IndexOf("PAYMENT", StringComparison.Ordinal);
        var bankIdx = billOn.IndexOf("Bank transfer", StringComparison.Ordinal);
        await Assert.That(paymentIdx >= 0 && bankIdx > paymentIdx).IsTrue();

        // Disable again via Admin Settings form -> sub-rows hidden
        var disableResp = await AdminClient.PostAsync("/administration/settings", new FormUrlEncodedContent(
        [
            new KeyValuePair<string, string>("_handler", "app-customization"),
            new KeyValuePair<string, string>("Input.DefaultDeliveryCharge", "0.00")
        ]));
        await Assert.That(disableResp.IsSuccessStatusCode || disableResp.StatusCode == HttpStatusCode.Found).IsTrue();

        var billOffAgain = await (await AdminClient.GetAsync($"/sales/{saleId}/bill")).Content.ReadAsStringAsync();
        await Assert.That(billOffAgain).Contains("PAYMENT");
        await Assert.That(billOffAgain).DoesNotContain("Bank transfer");
    }
}
