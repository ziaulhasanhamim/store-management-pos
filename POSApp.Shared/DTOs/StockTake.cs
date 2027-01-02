namespace POSApp.Shared.DTOs;

public sealed class StockTakeStartInput
{
    public Guid RequestId { get; set; } = Guid.NewGuid();
    public int LocationId { get; set; }
    public string Name { get; set; } = "";
    public string Note { get; set; } = "";
}

public sealed record StockTakeCount(int ProductId, decimal? Quantity)
{
    public StockTakeLine? Snapshot { get; init; }
}
public sealed record StockTakeSave(long Revision, string Reason, IReadOnlyList<StockTakeCount> Counts);
public sealed record StockTakeDeltaSave(string? Reason, IReadOnlyList<StockTakeCount> Counts, bool UpdateReason = false,
    string? Name = null, string? Note = null, bool UpdateMetadata = false);
public sealed record StockTakeRefresh(long Revision);
public sealed record StockTakeApply(Guid RequestId, long Revision, bool Confirmed)
{
    public string? Reason { get; init; }
}

public sealed record StockTakeRow(int Id, string Location, DateOnly Date, int Counted, int Items,
    decimal VarianceValue, DateTimeOffset? CompletedAt)
{
    public string Name { get; init; } = "";
    public string Note { get; init; } = "";
}

public sealed record StockTakeLine(int ProductId, string Name, string? Barcode, string Unit,
    bool AllowFractionUnit, decimal Expected, decimal? Counted, decimal UnitCost)
{
    public int LastMovementId { get; init; }
    public int? CategoryId { get; init; }
    public string? Category { get; init; }
    public decimal? BaselineExpected { get; init; }
    public decimal? BaselineCounted { get; init; }
    public decimal PostCountDelta { get; init; }
    public DateTimeOffset? CountedAt { get; init; }
    public string? CountedBy { get; init; }
    public bool NeedsRecount { get; init; }
    public string? RecountReason { get; init; }
    public decimal? Difference => Counted - Expected;
    public decimal? Value => Difference is not null
        ? decimal.Round(Difference.Value * UnitCost, 2, MidpointRounding.AwayFromZero) : null;
}

public sealed record StockTakePage(int Id, int LocationId, string Location, DateOnly Date,
    long Revision, string Reason, DateTimeOffset? CompletedAt, string? CompletedBy,
    IReadOnlyList<StockTakeLine> Items)
{
    public string Name { get; init; } = "";
    public string Note { get; init; } = "";
    public bool CanEdit { get; init; }
    public IReadOnlyList<int> RecountProductIds { get; init; } = [];
    public int RolledForwardCount { get; init; }
    public int AddedProductsCount { get; init; }
    public int NeedsRecountCount { get; init; }
}

public sealed record StockTakeListRow(StockTakeLine Item, string? Category, bool Added);

public sealed record StockTakeList(int Id, string Location, DateOnly Date, DateTimeOffset? CompletedAt,
    IReadOnlyList<StockTakeListRow> Rows, IReadOnlyList<Lookup> Categories,
    int Count, int Counted, int Shortages, int Extras, int Page, int PageSize)
{
    public string Name { get; init; } = "";
    public string Note { get; init; } = "";
    public int TotalScoped { get; init; }
    public int Uncounted { get; init; }
    public int Matched { get; init; }
    public int TotalCatalog { get; init; }
    public int NeedsRecount { get; init; }
}

public sealed record StockTakeLocalDraft(string Version, long Revision, string Reason, IReadOnlyList<StockTakeLocalRow> Rows)
{
    public string Name { get; init; } = "";
    public string Note { get; init; } = "";
    public bool BatchMode { get; init; }
    public IReadOnlyList<StockTakeLocalRow> Batch { get; init; } = [];
}
public sealed record StockTakeLocalRow(StockTakeLine Item, string Text, decimal? Count, bool Valid);

public sealed record StockTakeFilters(string Search, string View, int? CategoryId, string Sort,
    int Page, int PageSize, string ProductSearch);
