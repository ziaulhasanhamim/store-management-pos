namespace POSApp.Client.DTOs;

public enum CustomerSegment
{
    Vip = 0,
    Loyal = 1,
    Regular = 2,
    New = 3,
    AtRisk = 4,
    Dormant = 5,
    NoOrders = 6
}

public sealed record CustomerAnalyticsRow(
    int CustomerId,
    string Name,
    string? Phone,
    int OrderCount,
    decimal TotalSpend,
    decimal? EstimatedProfit,
    decimal AverageOrderValue,
    DateTimeOffset? FirstOrderAt,
    DateTimeOffset? LastOrderAt,
    int? DaysSinceLastOrder,
    decimal CurrentBalance,
    CustomerSegment Segment);

public sealed record CustomerSegmentSummary(
    CustomerSegment Segment,
    string Label,
    int CustomerCount,
    decimal TotalSpend,
    decimal SharePercent);

public sealed record CustomerAnalyticsReport
{
    public DateOnly? StartDate { get; init; }
    public DateOnly? EndDate { get; init; }
    public bool CanSeeProfit { get; init; }
    public int TotalCustomers { get; init; }
    public int ActiveCustomers { get; init; }
    public int RepeatCustomers { get; init; }
    public decimal RepeatBuyerRatePercent { get; init; }
    public decimal NamedCustomerSales { get; init; }
    public decimal WalkInSales { get; init; }
    public int WalkInOrders { get; init; }
    public decimal WalkInSharePercent { get; init; }
    public decimal TotalOutstandingDue { get; init; }
    public decimal AverageCustomerLifetimeValue { get; init; }
    public IReadOnlyList<CustomerSegmentSummary> Segments { get; init; } = [];
    public IReadOnlyList<CustomerAnalyticsRow> Customers { get; init; } = [];
}
