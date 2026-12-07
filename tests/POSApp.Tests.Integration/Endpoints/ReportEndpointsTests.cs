using System.Net;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using POSApp.Tests.Integration.Infrastructure;

namespace POSApp.Tests.Integration.Endpoints;

public class ReportEndpointsTests : PosIntegrationTestBase
{
    [Test]
    public async Task Reports_DefaultToSelectedLocation_AndRespectExplicitFilters()
    {
        await using var scope = CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var selected = new StockLocation
        {
            Code = "REPORTS", Name = "Reports Store", NormalizedName = "REPORTS STORE", CanSell = true
        };
        db.StockLocations.Add(selected);
        (await db.Users.SingleAsync(user => user.Id == 1)).CashLocation = selected;
        await db.SaveChangesAsync();

        using var client = AdminClient;
        using var filtered = await client.GetAsync("/reports/sales?period=month");
        await filtered.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var query = QueryHelpers.ParseQuery(filtered.RequestMessage!.RequestUri!.Query);
        await query["locationId"].ToString().Should().BeEqualTo(selected.Id.ToString());
        await query["period"].ToString().Should().BeEqualTo("month");

        using var all = await client.GetAsync("/reports/sales?locationId=");
        await all.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        await all.RequestMessage!.RequestUri!.Query.Should().BeEqualTo("?locationId=");
        var allPage = await all.Content.ReadAsStringAsync();
        await allPage.Contains("locationId=&amp;", StringComparison.Ordinal).Should().BeTrue();

        using var custom = await client.GetAsync("/finance/month?locationId=1");
        await custom.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        await custom.RequestMessage!.RequestUri!.Query.Should().BeEqualTo("?locationId=1");
    }

    [Test]
    public async Task ExportReport_WhenAnonymous_ReturnsUnauthorized()
    {
        var response = await AnonymousClient.GetAsync("/api/reports/export/products");

        await response.StatusCode.Should().BeEqualTo(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task ExportProductsReport_WhenAdmin_ReturnsCsvReport()
    {
        var response = await AdminClient.GetAsync("/api/reports/export/products");

        await response.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var csv = await response.Content.ReadAsStringAsync();
        await csv.Should().NotBeNull();
        await csv.Contains("Item ID").Should().BeEqualTo(true);
        await csv.Contains("Selling price").Should().BeEqualTo(true);
    }

    [Test]
    public async Task ExportSalesReport_WhenAdmin_ReturnsCsvReport()
    {
        var response = await AdminClient.GetAsync("/api/reports/export/sales?period=today");

        await response.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var csv = await response.Content.ReadAsStringAsync();
        await csv.Should().NotBeNull();
        await csv.Contains("Receipt").Should().BeEqualTo(true);
    }

    [Test]
    public async Task ExportStockLossReport_WhenAdmin_ReturnsCsvReport()
    {
        var response = await AdminClient.GetAsync("/api/reports/export/stock-loss?period=month");

        await response.StatusCode.Should().BeEqualTo(HttpStatusCode.OK);
        var csv = await response.Content.ReadAsStringAsync();
        await csv.Should().NotBeNull();
        await csv.Contains("Reason").Should().BeEqualTo(true);
        await csv.Contains("Total Financial Loss").Should().BeEqualTo(true);
    }

    [Test]
    public async Task GetStockLossPage_WhenAdmin_ReturnsOk()
    {
        var response = await AdminClient.GetAsync("/reports/stock-loss");
        var content = await response.Content.ReadAsStringAsync();
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"Status: {response.StatusCode}\nContent: {content}");
        }

        await content.Contains("Stock Loss & Waste Report").Should().BeEqualTo(true);
    }

    [Test]
    public async Task GetStockLossPage_WasteRoute_WhenInventoryManager_ReturnsOk()
    {
        var response = await InventoryClient.GetAsync("/reports/waste");
        var content = await response.Content.ReadAsStringAsync();
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"Status: {response.StatusCode}\nContent: {content}");
        }

        await content.Contains("Stock Loss & Waste Report").Should().BeEqualTo(true);
    }

    [Test]
    public async Task GetSalesReportPage_WhenAdmin_ReturnsOk()
    {
        var response = await AdminClient.GetAsync("/reports/sales");
        var content = await response.Content.ReadAsStringAsync();
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"Status: {response.StatusCode}\nContent: {content}");
        }
    }

    [Test]
    public async Task GetItemsReportPage_WhenAdmin_ReturnsOk()
    {
        var response = await AdminClient.GetAsync("/reports/items");
        var content = await response.Content.ReadAsStringAsync();
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"Status: {response.StatusCode}\nContent: {content}");
        }
    }

    [Test]
    public async Task GetInventoryReportPage_WhenAdmin_ReturnsOk()
    {
        var response = await AdminClient.GetAsync("/reports/inventory");
        var content = await response.Content.ReadAsStringAsync();
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"Status: {response.StatusCode}\nContent: {content}");
        }
    }

    [Test]
    public async Task GetReceivingReportPage_WhenAdmin_ReturnsOk()
    {
        var response = await AdminClient.GetAsync("/reports/receiving");
        var content = await response.Content.ReadAsStringAsync();
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"Status: {response.StatusCode}\nContent: {content}");
        }
    }

    [Test]
    public async Task GetStockIntelligencePage_WhenAdmin_UsesCompactColumnsAndInfoPopover()
    {
        var response = await AdminClient.GetAsync("/reports/stock-intelligence?locationId=");
        var content = await response.Content.ReadAsStringAsync();
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new InvalidOperationException($"Status: {response.StatusCode}\nContent: {content}");
        }

        await content.Contains("Demand/day").Should().BeEqualTo(true);
        await content.Contains("popovertarget=\"stock-info-1\"").Should().BeEqualTo(true);
        await content.Contains("id=\"stock-info-1\"").Should().BeEqualTo(true);
        await content.Contains("Demand / Trading Day").Should().BeEqualTo(false);
    }
}
