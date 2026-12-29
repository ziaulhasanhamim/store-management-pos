using System.Net;
using System.Net.Http.Json;
using System.Text;
using POSApp.Shared.DTOs;
using POSApp.Shared.Security;
using POSApp.Shared.Services;

namespace POSApp.Tests.Unit.Services;

public class Wave1ClientTests
{
    private static AuthSessionDto CreateSession(string[] roles, string[] permissions, bool mustChangePassword = false) =>
        new(
            UserId: 7,
            Username: "cashier1",
            Roles: roles,
            Permissions: permissions,
            MustChangePassword: mustChangePassword,
            CashLocationId: 2,
            StoreName: "RetailPOS",
            CurrencyCode: "BDT",
            SupportsServicing: false,
            ServerTimeUtc: new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero));

    [Test]
    public async Task AuthSessionDto_HasPermission_ChecksAdminAndExplicitPoliciesCaseInsensitively()
    {
        var admin = CreateSession([AppRoles.Admin], []);
        await admin.HasPermission("ManageUsers").Should().BeTrue();
        await admin.HasPermission("any-policy").Should().BeTrue();
        await admin.SupportsServicing.Should().BeFalse();

        var staff = CreateSession([AppRoles.SalesAssociate], ["MakeSales"]);
        await staff.HasPermission("MakeSales").Should().BeTrue();
        await staff.HasPermission("makesales").Should().BeTrue();
        await staff.HasPermission("ManageInventory").Should().BeFalse();
    }

    [Test]
    public async Task HttpAuthClient_LoginAsync_ReturnsSessionOnSuccess()
    {
        var expected = CreateSession([AppRoles.InventoryManager], ["ManageInventory"]);
        HttpRequestMessage? captured = null;
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            captured = req;
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, expected));
        });

        var client = new HttpAuthClient(CreateHttpClient(handler));
        var session = await client.LoginAsync(new LoginRequest("cashier1", "Pass1234"));

        await captured!.Method.Should().BeEqualTo(HttpMethod.Post);
        await captured.RequestUri!.PathAndQuery.Should().BeEqualTo("/api/auth/login");
        await session.UserId.Should().BeEqualTo(7);
        await session.Username.Should().BeEqualTo("cashier1");
        await session.SupportsServicing.Should().BeFalse();
    }

    [Test]
    public async Task HttpAuthClient_LoginAsync_ThrowsParsedMessageOn401And423()
    {
        var handler401 = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.Unauthorized, new InventoryApiError("Bad credentials."))));
        var client401 = new HttpAuthClient(CreateHttpClient(handler401));
        var ex401 = await Assert.ThrowsAsync<InventoryRequestException>(
            () => client401.LoginAsync(new LoginRequest("u", "p")));
        await ex401!.Message.Should().BeEqualTo("Bad credentials.");

        var handler423 = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.Locked, new InventoryApiError("Locked out for 15 minutes."))));
        var client423 = new HttpAuthClient(CreateHttpClient(handler423));
        var ex423 = await Assert.ThrowsAsync<InventoryRequestException>(
            () => client423.LoginAsync(new LoginRequest("u", "p")));
        await ex423!.Message.Should().BeEqualTo("Locked out for 15 minutes.");
    }

    [Test]
    public async Task HttpAuthClient_GetCurrentSessionAsync_ReturnsNullOn401AndSessionOn200()
    {
        var handler401 = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        var client401 = new HttpAuthClient(CreateHttpClient(handler401));
        await (await client401.GetCurrentSessionAsync()).Should().BeNull();

        var expected = CreateSession([AppRoles.SalesAssociate], ["MakeSales"]);
        var handler200 = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.OK, expected)));
        var client200 = new HttpAuthClient(CreateHttpClient(handler200));
        var actual = await client200.GetCurrentSessionAsync();
        await actual.Should().NotBeNull();
        await actual!.Username.Should().BeEqualTo("cashier1");
    }

    [Test]
    public async Task HttpAuthClient_LogoutAsync_SucceedsOn204AndThrowsOnFailure()
    {
        HttpRequestMessage? captured = null;
        var okHandler = new StubHttpMessageHandler((req, _) =>
        {
            captured = req;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
        });
        var okClient = new HttpAuthClient(CreateHttpClient(okHandler));
        await okClient.LogoutAsync();
        await captured!.Method.Should().BeEqualTo(HttpMethod.Post);
        await captured.RequestUri!.PathAndQuery.Should().BeEqualTo("/api/auth/logout");

        var failHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.InternalServerError, new InventoryApiError("Sign-out failed."))));
        var failClient = new HttpAuthClient(CreateHttpClient(failHandler));
        var ex = await Assert.ThrowsAsync<InventoryRequestException>(() => failClient.LogoutAsync());
        await ex!.Message.Should().BeEqualTo("Sign-out failed.");
    }

    [Test]
    public async Task HttpAuthClient_ChangePasswordAsync_ReturnsUpdatedSessionAndThrowsOn400()
    {
        var updated = CreateSession([AppRoles.SalesAssociate], ["MakeSales"], mustChangePassword: false);
        var okHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.OK, updated)));
        var okClient = new HttpAuthClient(CreateHttpClient(okHandler));
        var session = await okClient.ChangePasswordAsync(new ChangePasswordRequest("OldPass1", "NewPass2"));
        await session.MustChangePassword.Should().BeFalse();

        var failHandler = new StubHttpMessageHandler((_, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.BadRequest, new InventoryApiError("Password too short."))));
        var failClient = new HttpAuthClient(CreateHttpClient(failHandler));
        var ex = await Assert.ThrowsAsync<InventoryRequestException>(
            () => failClient.ChangePasswordAsync(new ChangePasswordRequest("OldPass1", "short")));
        await ex!.Message.Should().BeEqualTo("Password too short.");
    }

    [Test]
    public async Task HttpCatalogClient_FindByBarcodeAsync_ReturnsNullOn404AndEscapesBarcode()
    {
        string? requestedPath = null;
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            requestedPath = req.RequestUri!.OriginalString;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var client = new HttpCatalogClient(new HttpReceivingClient(CreateHttpClient(handler)));
        var result = await client.FindByBarcodeAsync("AB/C 12+3");

        await result.Should().BeNull();
        await requestedPath.Should().BeEqualTo("https://store.local/api/catalog/barcode/AB%2FC%2012%2B3");
    }

    [Test]
    public async Task HttpCatalogClient_GetItemsAsync_EscapesQueryParameters()
    {
        string? requestedPath = null;
        var page = new CatalogPageDto(
            [new ItemRow(1, "Rice & Oil", "123", "kg", "Grocery", 120m, 90m, 10m)],
            TotalCount: 1,
            Page: 2,
            PageSize: 15);
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            requestedPath = req.RequestUri!.OriginalString;
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, page));
        });

        var client = new HttpCatalogClient(new HttpReceivingClient(CreateHttpClient(handler)));
        var result = await client.GetItemsAsync(
            search: "Rice & Oil",
            page: 2,
            pageSize: 15,
            locationId: 4,
            categoryId: 9,
            stockedOnly: true,
            sort: "name desc");

        await result.TotalCount.Should().BeEqualTo(1);
        await result.Items.Count.Should().BeEqualTo(1);
        await requestedPath.Should().BeEqualTo(
            "https://store.local/api/catalog/items?page=2&pageSize=15&search=Rice%20%26%20Oil&locationId=4&categoryId=9&stockedOnly=true&sort=name%20desc");
    }

    [Test]
    public async Task HttpReportsClient_GetPurchaseItemsReportAsync_BuildsQueryAndDeserializesReport()
    {
        string? requestedPath = null;
        var report = new PurchaseItemsReport(
            Rows: [],
            Range: new ReportRange(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 29), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow),
            Count: 0,
            Page: 2,
            TotalReceipts: 3,
            DistinctSuppliers: 2,
            TotalPurchasedQuantity: 10m,
            TotalReturnedQuantity: 1m,
            TotalNetQuantity: 9m,
            TotalPurchasedValue: 1000m,
            TotalReturnedValue: 100m,
            TotalNetValue: 900m);

        var handler = new StubHttpMessageHandler((req, _) =>
        {
            requestedPath = req.RequestUri!.OriginalString;
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, report));
        });

        var client = new HttpReportsClient(new HttpReceivingClient(CreateHttpClient(handler)));
        var result = await client.GetPurchaseItemsReportAsync(
            period: "custom",
            start: new DateOnly(2026, 12, 1),
            end: new DateOnly(2026, 12, 29),
            locationId: 3,
            supplierId: 5,
            categoryId: 7,
            search: "rice & oil",
            sort: "value-desc",
            page: 2,
            pageSize: 25);

        await requestedPath.Should().BeEqualTo(
            "https://store.local/api/reports/purchase-items?page=2&pageSize=25&period=custom&start=2026-12-01&end=2026-12-29&locationId=3&supplierId=5&categoryId=7&search=rice%20%26%20oil&sort=value-desc");
        await result.TotalNetValue.Should().BeEqualTo(900m);
        await result.DistinctSuppliers.Should().BeEqualTo(2);
    }

    [Test]
    public async Task HttpReportsClient_GetStockIntelligenceAsync_BuildsPathAndDeserializesReport()
    {
        string? requestedPath = null;
        var report = new StockIntelligenceReportData(
            TotalInventoryInvestment: 5000m,
            UrgentReorderValue: 1200m,
            UrgentReorderSkuCount: 4,
            TrappedDeadStockValue: 300m,
            DeadStockSkuCount: 1,
            CashFlowAnchorCount: 2,
            CapitalCompounderCount: 3,
            RareGemCount: 1,
            ModelTrainedAt: new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero),
            IsCached: true,
            Items: [],
            Locations: [],
            Categories: []);

        var handler = new StubHttpMessageHandler((req, _) =>
        {
            requestedPath = req.RequestUri!.OriginalString;
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, report));
        });

        var client = new HttpReportsClient(new HttpReceivingClient(CreateHttpClient(handler)));

        var defaultResult = await client.GetStockIntelligenceAsync();
        await requestedPath.Should().BeEqualTo("https://store.local/api/reports/stock-intelligence");
        await defaultResult.UrgentReorderSkuCount.Should().BeEqualTo(4);

        var filteredResult = await client.GetStockIntelligenceAsync(locationId: 2, forceRefresh: true);
        await requestedPath.Should().BeEqualTo("https://store.local/api/reports/stock-intelligence?locationId=2&forceRefresh=true");
        await filteredResult.IsCached.Should().BeTrue();
    }

    private static HttpClient CreateHttpClient(HttpMessageHandler handler) =>
        new(handler) { BaseAddress = new Uri("https://store.local/") };

    private static HttpResponseMessage JsonResponse<T>(HttpStatusCode statusCode, T payload) =>
        new(statusCode)
        {
            Content = JsonContent.Create(payload)
        };

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }
}
