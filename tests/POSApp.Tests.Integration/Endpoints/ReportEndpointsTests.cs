using System.Net;
using POSApp.Tests.Integration.Infrastructure;

namespace POSApp.Tests.Integration.Endpoints;

public class ReportEndpointsTests : PosIntegrationTestBase
{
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
        var response = await AdminClient.GetAsync("/reports/stock-intelligence");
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
