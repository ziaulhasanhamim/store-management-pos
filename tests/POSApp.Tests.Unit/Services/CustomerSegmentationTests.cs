using POSApp.Client.DTOs;
using POSApp.Services;

namespace POSApp.Tests.Unit.Services;

public class CustomerSegmentationTests
{
    [Test]
    public async Task ClassifySegment_CoversAllCustomerSegments()
    {
        await CustomerService.ClassifySegment(0, 0m, null, 5000m).Should().BeEqualTo(CustomerSegment.NoOrders);
        await CustomerService.ClassifySegment(4, 15000m, 120, 5000m).Should().BeEqualTo(CustomerSegment.Dormant);
        await CustomerService.ClassifySegment(3, 8000m, 60, 5000m).Should().BeEqualTo(CustomerSegment.AtRisk);
        await CustomerService.ClassifySegment(2, 6000m, 10, 5000m).Should().BeEqualTo(CustomerSegment.Vip);
        await CustomerService.ClassifySegment(8, 2000m, 10, 0m).Should().BeEqualTo(CustomerSegment.Vip);
        await CustomerService.ClassifySegment(4, 3000m, 10, 5000m).Should().BeEqualTo(CustomerSegment.Loyal);
        await CustomerService.ClassifySegment(1, 1000m, 7, 5000m).Should().BeEqualTo(CustomerSegment.New);
        await CustomerService.ClassifySegment(2, 1500m, 35, 5000m).Should().BeEqualTo(CustomerSegment.Regular);
    }
}
