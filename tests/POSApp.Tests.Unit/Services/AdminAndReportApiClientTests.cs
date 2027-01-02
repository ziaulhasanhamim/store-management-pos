using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using POSApp.Endpoints;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using POSApp.Security;
using POSApp.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Security;
using POSApp.Shared.Services;

namespace POSApp.Tests.Unit.Services;

[NotInParallel]
public class AdminAndReportApiClientTests
{
    private static (IServiceScopeFactory Scopes, IConfiguration Config, AppDbContext Db) CreateTestEnvironment(string dbName)
    {
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(options =>
            options.UseInMemoryDatabase(dbName)
                   .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)));

        var provider = services.BuildServiceProvider();
        var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();
        var db = provider.GetRequiredService<AppDbContext>();

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BusinessTimeZone"] = "Asia/Dhaka",
            ["StoreName"] = "RetailPOS"
        }).Build();

        return (scopeFactory, config, db);
    }

    private static async Task SeedAdminAsync(AppDbContext db)
    {
        db.Roles.Add(new() { Id = 1, Name = AppRoles.Admin, NormalizedName = "ADMIN" });
        db.Users.Add(new() { Id = 1, UserName = "admin", NormalizedUserName = "ADMIN" });
        db.UserRoles.Add(new() { RoleId = 1, UserId = 1 });
        await db.SaveChangesAsync();
    }

    private static ClaimsPrincipal CreateAdminPrincipal() =>
        new(new ClaimsIdentity([
            new(ClaimTypes.NameIdentifier, "1"),
            new(ClaimTypes.Name, "admin"),
            new(ClaimTypes.Role, AppRoles.Admin)
        ], "test"));

    private static DefaultHttpContext CreateHttpContext() =>
        new() { User = CreateAdminPrincipal() };

    [Test]
    public async Task CustomerService_And_Endpoint_FilterActiveAndArchivedCustomers()
    {
        var (scopes, config, db) = CreateTestEnvironment(Guid.NewGuid().ToString());
        await SeedAdminAsync(db);

        var active = new Customer
        {
            Name = "Active Buyer",
            NormalizedName = NameNormalization.Normalize("Active Buyer"),
            Phone = "01711111111",
            IsDeleted = false,
            Balance = new CustomerBalance { CustomerId = 0, OpeningBalance = 0m, CurrentBalance = 250m, OpenedAt = DateTimeOffset.UtcNow }
        };
        var archived = new Customer
        {
            Name = "Archived Buyer",
            NormalizedName = NameNormalization.Normalize("Archived Buyer"),
            Phone = "01722222222",
            IsDeleted = true,
            DeletedAt = DateTimeOffset.UtcNow,
            Balance = new CustomerBalance { CustomerId = 0, OpeningBalance = 0m, CurrentBalance = 700m, OpenedAt = DateTimeOffset.UtcNow }
        };
        db.Customers.AddRange(active, archived);
        await db.SaveChangesAsync();

        var service = new CustomerService(scopes, config);
        var context = CreateHttpContext();

        var activeDir = await CustomerEndpoints.GetCustomersAsync(null, archived: null, page: 1, pageSize: 30, sort: null, context, service);
        await activeDir.Listing.Items.Count.Should().BeEqualTo(1);
        await activeDir.Listing.Items[0].Name.Should().BeEqualTo("Active Buyer");
        await activeDir.Listing.Items[0].IsArchived.Should().BeFalse();
        await activeDir.Due.Should().BeEqualTo(250m);

        var archivedDir = await CustomerEndpoints.GetCustomersAsync(null, archived: true, page: 1, pageSize: 30, sort: null, context, service);
        await archivedDir.Listing.Items.Count.Should().BeEqualTo(1);
        await archivedDir.Listing.Items[0].Name.Should().BeEqualTo("Archived Buyer");
        await archivedDir.Listing.Items[0].IsArchived.Should().BeTrue();
        await archivedDir.Due.Should().BeEqualTo(700m);
    }

    [Test]
    public async Task AdminEndpoints_GetRecord_ReturnsSnapshotAndNotFoundAppropriately()
    {
        var (scopes, config, db) = CreateTestEnvironment(Guid.NewGuid().ToString());
        await SeedAdminAsync(db);

        var supplier = new Supplier { Name = "Acme Supply", NormalizedName = NameNormalization.Normalize("Acme Supply") };
        var category = new Category { Name = "Electronics", NormalizedName = NameNormalization.Normalize("Electronics") };
        var product = new Product
        {
            Name = "USB Cable",
            NormalizedName = NameNormalization.Normalize("USB Cable"),
            Barcode = "USB-01",
            Unit = "pcs",
            SellingPrice = 150m,
            CostPrice = 90m,
            Supplier = supplier,
            Category = category
        };
        db.AddRange(supplier, category, product);
        await db.SaveChangesAsync();

        var location = new StockLocation { Code = "MAIN", Name = "Main Store", NormalizedName = NameNormalization.Normalize("Main Store"), CanSell = true };
        db.StockLocations.Add(location);
        await db.SaveChangesAsync();

        var sale = new Sale
        {
            ReceiptNumber = "R-0001",
            SoldAt = DateTimeOffset.UtcNow,
            Status = SaleStatus.Completed,
            StockLocationId = location.Id,
            CashierId = 1,
            TotalAmount = 150m,
            Subtotal = 150m,
            CreatedByUserId = 1
        };
        db.Sales.Add(sale);
        await db.SaveChangesAsync();

        var records = new RecordAdministration(scopes, config);
        var context = CreateHttpContext();

        var missing = await AdminEndpoints.GetRecordAsync("sale", 9999, context, records);
        await (missing is NotFound<InventoryApiError>).Should().BeTrue();

        var saleResult = await AdminEndpoints.GetRecordAsync("sale", sale.Id, context, records);
        var saleOk = saleResult as Ok<RecordEditSnapshotDto>;
        await saleOk.Should().NotBeNull();
        await saleOk!.Value!.Kind.Should().BeEqualTo("sale");
        await saleOk.Value.CanEditParty.Should().BeTrue();
        await saleOk.Value.CanEditTimestamp.Should().BeTrue();
        await saleOk.Value.IsSetupKind.Should().BeFalse();
        await saleOk.Value.Total.Should().BeEqualTo(150m);

        var prodResult = await AdminEndpoints.GetRecordAsync("product", product.Id, context, records);
        var prodOk = prodResult as Ok<RecordEditSnapshotDto>;
        await prodOk.Should().NotBeNull();
        await prodOk!.Value!.Kind.Should().BeEqualTo("product");
        await prodOk.Value.CanEditParty.Should().BeFalse();
        await prodOk.Value.CanEditTimestamp.Should().BeFalse();
        await prodOk.Value.IsSetupKind.Should().BeTrue();
    }

    [Test]
    public async Task AdminEndpoints_UpdateAndDelete_ValidateAndArchiveSetupRecord()
    {
        var (scopes, config, db) = CreateTestEnvironment(Guid.NewGuid().ToString());
        await SeedAdminAsync(db);

        var customer = new Customer
        {
            Name = "Temp Customer",
            NormalizedName = NameNormalization.Normalize("Temp Customer"),
            CreatedByUserId = 1
        };
        db.Customers.Add(customer);
        await db.SaveChangesAsync();

        var records = new RecordAdministration(scopes, config);
        var dateCorrections = new DateCorrectionService(scopes, config);
        var context = CreateHttpContext();

        await Assert.ThrowsAsync<ValidationException>(() =>
            AdminEndpoints.UpdateRecordAsync("customer", customer.Id, new RecordEditRequest(Reason: "edit"), context, records, dateCorrections));

        await Assert.ThrowsAsync<ValidationException>(() =>
            AdminEndpoints.UpdateRecordAsync("sale", 1, new RecordEditRequest(Reason: "   "), context, records, dateCorrections));

        await Assert.ThrowsAsync<ValidationException>(() =>
            AdminEndpoints.DeleteRecordAsync("customer", customer.Id, "cleanup", null, confirmRemoval: false, context, records));

        await Assert.ThrowsAsync<ValidationException>(() =>
            AdminEndpoints.DeleteRecordAsync("customer", customer.Id, "", null, confirmRemoval: true, context, records));

        var snapshotResult = await AdminEndpoints.GetRecordAsync("customer", customer.Id, context, records);
        var snapshot = ((Ok<RecordEditSnapshotDto>)snapshotResult).Value!;

        var deleteResult = await AdminEndpoints.DeleteRecordAsync(
            "customer",
            customer.Id,
            "Duplicate test customer",
            snapshot.Revision,
            confirmRemoval: true,
            context,
            records);
        var deleteOk = deleteResult as Ok<RecordActionResultDto>;
        await deleteOk.Should().NotBeNull();
        await deleteOk!.Value!.Action.Should().BeEqualTo("archived");
        await deleteOk.Value.Deleted.Should().BeTrue();
    }

    [Test]
    public async Task RecordAdminDtos_ExposeExpectedPropertiesOnly()
    {
        await typeof(RecordLookupOptionDto).GetProperties().Select(p => p.Name).Order().ToArray()
            .Should().BeEquivalentTo(new[] { "Id", "Name" });

        await typeof(RecordEditSnapshotDto).GetProperties().Select(p => p.Name).Order().ToArray()
            .Should().BeEquivalentTo(new[]
            {
                "At", "CanEditParty", "CanEditTimestamp", "Deleted", "History", "Id",
                "IsSetupKind", "Kind", "Name", "Paid", "Parties", "PartyId",
                "Revision", "StockEffects", "Total"
            });

        await typeof(RecordEditRequest).GetProperties().Select(p => p.Name).Order().ToArray()
            .Should().BeEquivalentTo(new[]
            {
                "ConfirmRemoval", "ExpectedRevision", "NewTimestamp", "PartyId", "Reason"
            });

        await typeof(RecordActionResultDto).GetProperties().Select(p => p.Name).Order().ToArray()
            .Should().BeEquivalentTo(new[]
            {
                "Action", "Deleted", "Id", "Kind", "Message", "Revision"
            });
    }

    [Test]
    public async Task HttpClients_SendExpectedQueryParametersAndRoutes()
    {
        var requests = new List<HttpRequestMessage>();
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            requests.Add(req);
            var url = req.RequestUri!.PathAndQuery;
            if (url.StartsWith("/api/auth/antiforgery"))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new AntiforgeryResponse("csrf-token")));
            }
            if (url.StartsWith("/api/customers"))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK,
                    new CustomerDirectory(new PagedResult<CustomerRow>([], new PageInfo(1, 30, 0)), 0m, 0m)));
            }
            if (url.StartsWith("/api/admin/records/") && req.Method == HttpMethod.Get)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            if (url.StartsWith("/api/admin/records/") && req.Method is { } m && (m == HttpMethod.Put || m == HttpMethod.Delete))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK,
                    new RecordActionResultDto("sale", 12, m == HttpMethod.Delete ? "voided" : "updated", m == HttpMethod.Delete, "rev2", "ok")));
            }
            if (url.StartsWith("/api/catalog/items/"))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            if (url.StartsWith("/api/reports/export/"))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("a,b"u8.ToArray()) });
            }
            if (url.StartsWith("/api/reports/categories"))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new CategoryPerformanceReportData(
                    new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), null,
                    0m, 0m, 0m, 0m, [], [])));
            }
            if (url.StartsWith("/api/reports/stock-loss"))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new StockLossReportPage(
                    [], new ReportRange(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow),
                    0m, 0m, [], 1)));
            }
            return Task.FromResult(JsonResponse(HttpStatusCode.OK, new ReportPage(
                [], 0, 0m, 0m,
                new ReportRange(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow),
                1)));
        });

        var transport = new HttpReceivingClient(new HttpClient(handler) { BaseAddress = new Uri("https://store.local/") });

        var customerClient = new HttpCustomerDirectoryClient(transport);
        await customerClient.GetCustomersAsync();
        await customerClient.GetCustomersAsync(search: "bob", archived: true);
        await requests[0].RequestUri!.PathAndQuery.Should().BeEqualTo("/api/customers?page=1&pageSize=30");
        await requests[1].RequestUri!.PathAndQuery.Should().BeEqualTo("/api/customers?page=1&pageSize=30&search=bob&archived=true");

        var adminClient = new HttpAdminClient(transport);
        await (await adminClient.GetRecordAsync("sale", 99)).Should().BeNull();
        var updated = await adminClient.UpdateRecordAsync("sale", 12, new RecordEditRequest(PartyId: 5, Reason: "fix", ExpectedRevision: "rev1"));
        await updated.Action.Should().BeEqualTo("updated");
        var deleted = await adminClient.DeleteRecordAsync("sale", 12, new RecordEditRequest(Reason: "bad entry", ExpectedRevision: "rev2", ConfirmRemoval: true));
        await deleted.Action.Should().BeEqualTo("voided");
        var deleteReq = requests.Last(r => r.Method == HttpMethod.Delete);
        await deleteReq.RequestUri!.PathAndQuery.Should().BeEqualTo("/api/admin/records/sale/12?confirmRemoval=true&reason=bad%20entry&expectedRevision=rev2");
        await deleteReq.Headers.Contains("X-CSRF-TOKEN").Should().BeTrue();

        var catalogClient = new HttpCatalogClient(transport);
        await (await catalogClient.GetItemAsync(7)).Should().BeNull();
        await (await catalogClient.GetItemAsync(7, locationId: 3, page: 2, pageSize: 25)).Should().BeNull();
        var itemReqs = requests.Where(r => r.RequestUri!.PathAndQuery.StartsWith("/api/catalog/items/")).ToList();
        await itemReqs[0].RequestUri!.PathAndQuery.Should().BeEqualTo("/api/catalog/items/7");
        await itemReqs[1].RequestUri!.PathAndQuery.Should().BeEqualTo("/api/catalog/items/7?locationId=3&page=2&pageSize=25");

        var reportsClient = new HttpReportsClient(transport);
        await reportsClient.GetSalesReportAsync(period: "month", sort: "total-desc", supplierId: 2, categoryId: 3, cashier: "alice", paymentMethod: "cash", status: "paid");
        await requests.Last().RequestUri!.PathAndQuery.Should().BeEqualTo("/api/reports/sales?page=1&pageSize=30&period=month&sort=total-desc&supplierId=2&categoryId=3&cashier=alice&paymentMethod=cash&status=paid");

        await reportsClient.GetPurchasesReportAsync(period: "month", status: "due");
        await requests.Last().RequestUri!.PathAndQuery.Should().BeEqualTo("/api/reports/purchases?page=1&pageSize=30&period=month&status=due");

        await reportsClient.GetCategoryPerformanceAsync(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), locationId: 1, supplierId: 4, sort: "revenue-desc");
        await requests.Last().RequestUri!.PathAndQuery.Should().BeEqualTo("/api/reports/categories?startDate=2026-12-01&endDate=2026-12-31&locationId=1&supplierId=4&sort=revenue-desc");

        await reportsClient.GetStockLossReportAsync(period: "month", reason: "Expired", categoryId: 2, supplierId: 5);
        await requests.Last().RequestUri!.PathAndQuery.Should().BeEqualTo("/api/reports/stock-loss?page=1&pageSize=30&period=month&reason=Expired&categoryId=2&supplierId=5");

        await reportsClient.DownloadExportAsync("sales", columns: ["Sale ID", "Total"], reason: "Expired");
        await requests.Last().RequestUri!.PathAndQuery.Should().BeEqualTo("/api/reports/export/sales?reason=Expired&columns=Sale%20ID&columns=Total");
    }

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
