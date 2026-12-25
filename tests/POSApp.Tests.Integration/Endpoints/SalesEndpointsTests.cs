using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using POSApp.Client.DTOs;
using POSApp.Client.Enums;
using POSApp.Client.Security;
using POSApp.Services;
using POSApp.Tests.Integration.Infrastructure;

namespace POSApp.Tests.Integration.Endpoints;

public class SalesEndpointsTests : PosIntegrationTestBase
{
    [Test]
    public async Task GetOptions_WhenAnonymous_ReturnsUnauthorized()
    {
        var response = await AnonymousClient.GetAsync("/api/sales/options");

        await response.StatusCode.Should().BeEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task GetOptions_WhenAuthenticatedAsSales_ReturnsOptions()
    {
        var response = await SalesClient.GetAsync("/api/sales/options");

        await response.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var options = await response.Content.ReadFromJsonAsync<SalesOptions>();
        await options.Should().NotBeNull();
        await options!.Locations.Length.Should().BeGreaterThanOrEqualTo(1);
        await options.Customers.Length.Should().BeEqualTo(0);
    }

    [Test]
    public async Task SearchCustomers_MatchesNamePhoneDigitsAndIdAndRespectsLimit()
    {
        await using var scope = CreateScope();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var id1 = await sales.AddCustomerAsync(AdminUser, new CustomerInput("Karim Mia", "01711-998877", 150m));
        var id2 = await sales.AddCustomerAsync(AdminUser, new CustomerInput("Rahim Uddin", "+880 1812 334455", 0m));

        var byName = await SalesClient.GetFromJsonAsync<CustomerOption[]>("/api/sales/customers?search=karim");
        await byName.Should().NotBeNull();
        await byName!.Length.Should().BeEqualTo(1);
        await byName[0].Id.Should().BeEqualTo(id1);
        await byName[0].Phone.Should().BeEqualTo("01711-998877");
        await byName[0].Balance.Should().BeEqualTo(150m);

        var byDigits = await SalesClient.GetFromJsonAsync<CustomerOption[]>("/api/sales/customers?search=017119988");
        await byDigits!.Length.Should().BeEqualTo(1);
        await byDigits[0].Id.Should().BeEqualTo(id1);

        var byPartialPhone = await SalesClient.GetFromJsonAsync<CustomerOption[]>("/api/sales/customers?search=334455");
        await byPartialPhone!.Length.Should().BeEqualTo(1);
        await byPartialPhone[0].Id.Should().BeEqualTo(id2);

        var byId = await SalesClient.GetFromJsonAsync<CustomerOption[]>($"/api/sales/customers?search=%23{id2}");
        await byId!.Any(c => c.Id == id2).Should().BeTrue();

        var limited = await SalesClient.GetFromJsonAsync<CustomerOption[]>("/api/sales/customers?limit=1");
        await limited!.Length.Should().BeEqualTo(1);
    }

    [Test]
    public async Task GetCustomer_ReturnsSingleOptionOrNotFound()
    {
        await using var scope = CreateScope();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var id = await sales.AddCustomerAsync(AdminUser, new CustomerInput("Single Lookup", "01999111222", 25m));

        var found = await SalesClient.GetAsync($"/api/sales/customers/{id}");
        await found.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var dto = await found.Content.ReadFromJsonAsync<CustomerOption>();
        await dto.Should().NotBeNull();
        await dto!.Name.Should().BeEqualTo("Single Lookup");
        await dto.Phone.Should().BeEqualTo("01999111222");
        await dto.Balance.Should().BeEqualTo(25m);

        var missing = await SalesClient.GetAsync("/api/sales/customers/999999");
        await missing.StatusCode.Should().BeEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task CustomerServices_DoNotLoadAllCustomersUpfront()
    {
        await using var scope = CreateScope();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var entries = scope.ServiceProvider.GetRequiredService<MoneyEntryService>();
        var accounts = scope.ServiceProvider.GetRequiredService<PartyAccountService>();

        var id1 = await sales.AddCustomerAsync(SalesUser, new CustomerInput("Lazy One", "01700111111", 0m));
        await sales.AddCustomerAsync(SalesUser, new CustomerInput("Lazy Two", "01700222222", 0m));

        var emptyEntries = await entries.ReadAsync(SalesUser, "customer-payments");
        await emptyEntries.Parties.Count.Should().BeEqualTo(0);

        var selectedEntries = await entries.ReadAsync(SalesUser, "customer-payments", partyId: id1);
        await selectedEntries.Parties.Count.Should().BeEqualTo(1);
        await selectedEntries.Parties[0].Id.Should().BeEqualTo(id1);
        await selectedEntries.Parties[0].Phone.Should().BeEqualTo("01700111111");

        var emptyAccounts = await accounts.ReadAsync(AdminUser, suppliers: false, partyId: null);
        await emptyAccounts.AllParties!.Count.Should().BeEqualTo(0);

        var selectedAccounts = await accounts.ReadAsync(AdminUser, suppliers: false, partyId: id1);
        await selectedAccounts.AllParties!.Count.Should().BeEqualTo(1);
        await selectedAccounts.AllParties[0].Id.Should().BeEqualTo(id1);
    }

    [Test]
    public async Task AddCustomer_CreatesCustomerAndReturnsId()
    {
        var input = new CustomerInput("Alice Green", "01700000000", 0m);

        var response = await SalesClient.PostAsJsonAsync("/api/sales/customers", input);

        await response.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var customerId = await response.Content.ReadFromJsonAsync<int>();
        await customerId.Should().BeGreaterThan(0);
    }

    [Test]
    public async Task SaveDraft_SavesDraftSuccessfullyAndCanBeRetrieved()
    {
        var draftId = Guid.NewGuid();
        var command = new SalesCommand(
            RequestId: draftId,
            LocationId: 1,
            CustomerId: 1,
            Lines: [new SalesLine(ProductId: 1, Quantity: 1, UnitPrice: 150m)],
            Discount: 0m,
            Payment: 0m,
            Method: PaymentMethod.Cash,
            Notes: "Draft for later review");

        var saveResponse = await SalesClient.PostAsJsonAsync("/api/sales/drafts", command);
        await saveResponse.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);

        var getResponse = await SalesClient.GetAsync($"/api/sales/drafts/{draftId}");
        await getResponse.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);

        var retrieved = await getResponse.Content.ReadFromJsonAsync<SalesDraft>();
        await retrieved.Should().NotBeNull();
        await retrieved!.RequestId.Should().BeEqualTo(draftId);
        await retrieved.Notes.Should().BeEqualTo("Draft for later review");
    }

    [Test]
    public async Task CompleteSale_WhenValid_DecrementsStockAndReturnsCompletedResult()
    {
        // 1. Create a product first via InventoryClient
        var productInput = new ProductInput
        {
            Name = "Smartphone Charger 65W",
            Unit = "piece",
            CostPrice = 200m,
            SellingPrice = 350m,
            SupplierId = 1,
            CategoryId = 1
        };

        var itemResponse = await InventoryClient.PostAsJsonAsync("/api/inventory/items", productInput);
        await itemResponse.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var item = await itemResponse.Content.ReadFromJsonAsync<ItemRow>();
        await item.Should().NotBeNull();

        // 2. Receive 10 units of stock
        var receiveCommand = new ReceiveCommand(
            RequestId: Guid.NewGuid(),
            SupplierId: 1,
            LocationId: 1,
            Lines: [new ReceiveLine(item!.Id, Quantity: 10, UnitCost: 200m)],
            Payment: 2000m,
            Method: PaymentMethod.Cash,
            Invoice: "INV-TEST-001",
            Notes: "Initial batch");

        var receiveResponse = await InventoryClient.PostAsJsonAsync("/api/inventory/receipts", receiveCommand);
        await receiveResponse.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);

        // 3. Complete sale of 2 units via SalesClient
        var saleCommand = new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: 1,
            Lines: [new SalesLine(item.Id, Quantity: 2, UnitPrice: 350m)],
            Discount: 0m,
            Payment: 700m,
            Method: PaymentMethod.Cash,
            Notes: "Walk-in sale");

        var saleResponse = await SalesClient.PostAsJsonAsync("/api/sales/complete", saleCommand);
        await saleResponse.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);

        var result = await saleResponse.Content.ReadFromJsonAsync<SalesResult>();
        await result.Should().NotBeNull();
        await result!.Completed.Should().BeEqualTo(true);
        await result.Total.Should().BeEqualTo(700m);
        await result.Paid.Should().BeEqualTo(700m);
        await result.Due.Should().BeEqualTo(0m);

        // 4. Verify stock remaining at location is now 8 units
        var itemsResponse = await InventoryClient.GetAsync($"/api/inventory/items?locationId=1&search={item.Id}");
        await itemsResponse.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var items = await itemsResponse.Content.ReadFromJsonAsync<ItemRow[]>();
        await items.Should().NotBeNull();
        var updatedItem = items!.First(i => i.Id == item.Id);
        await updatedItem.Stock.Should().BeEqualTo(8);
    }

    [Test]
    public async Task VoidSale_ReversesStockAndMarksBillAsVoided()
    {
        // 1. Create a product first via InventoryClient
        var productInput = new ProductInput
        {
            Name = "Bluetooth Mouse",
            Unit = "piece",
            CostPrice = 100m,
            SellingPrice = 200m,
            SupplierId = 1,
            CategoryId = 1
        };

        var itemResponse = await InventoryClient.PostAsJsonAsync("/api/inventory/items", productInput);
        await itemResponse.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var item = await itemResponse.Content.ReadFromJsonAsync<ItemRow>();

        // 2. Receive 5 units
        var receiveCommand = new ReceiveCommand(
            RequestId: Guid.NewGuid(),
            SupplierId: 1,
            LocationId: 1,
            Lines: [new ReceiveLine(item!.Id, Quantity: 5, UnitCost: 100m)],
            Payment: 500m,
            Method: PaymentMethod.Cash,
            Invoice: "INV-MOUSE-001",
            Notes: "Mouse delivery");

        var receiveResponse = await InventoryClient.PostAsJsonAsync("/api/inventory/receipts", receiveCommand);
        await receiveResponse.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);

        // 3. Complete sale of 2 units
        var saleCommand = new SalesCommand(
            RequestId: Guid.NewGuid(),
            LocationId: 1,
            CustomerId: 1,
            Lines: [new SalesLine(item.Id, Quantity: 2, UnitPrice: 200m)],
            Discount: 0m,
            Payment: 400m,
            Method: PaymentMethod.Cash,
            Notes: "Sale to be voided");

        var saleResponse = await SalesClient.PostAsJsonAsync("/api/sales/complete", saleCommand);
        await saleResponse.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var saleResult = await saleResponse.Content.ReadFromJsonAsync<SalesResult>();
        await saleResult.Should().NotBeNull();

        // 4. Void the sale via RecordAdministration
        using var scope = Services.CreateScope();
        var records = scope.ServiceProvider.GetRequiredService<RecordAdministration>();
        var salesService = scope.ServiceProvider.GetRequiredService<SalesService>();
        var adminUser = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, "1"),
            new Claim(ClaimTypes.Name, "Admin"),
            new Claim(ClaimTypes.Role, AppRoles.Admin)
        ], "TestAuth"));

        var recordData = await records.FindAsync(adminUser, "sale", saleResult!.Id);
        await recordData.Should().NotBeNull();

        var voidInput = new RecordCorrectionInput
        {
            PartyId = recordData!.PartyId,
            Reason = "Customer returned item immediately, sale voided",
            ExpectedRevision = recordData.Revision
        };

        await records.ChangeAsync(adminUser, "sale", saleResult.Id, voidInput, delete: true);

        // 5. Verify stock was restored to 5 units
        var itemsResponse = await InventoryClient.GetAsync($"/api/inventory/items?locationId=1&search={item.Id}");
        await itemsResponse.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var items = await itemsResponse.Content.ReadFromJsonAsync<ItemRow[]>();
        var updatedItem = items!.First(i => i.Id == item.Id);
        await updatedItem.Stock.Should().BeEqualTo(5);

        // 6. Verify Bill reflects IsVoided
        var bill = await salesService.BillAsync(adminUser, saleResult.Id);
        await bill.Should().NotBeNull();
        await bill!.IsVoided.Should().BeEqualTo(true);
    }

    [Test]
    public async Task GetSalesPage_WhenSalesUser_ReturnsOk()
    {
        var response = await SalesClient.GetAsync("/sales");
        await response.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
    }
}
