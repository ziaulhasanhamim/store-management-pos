namespace POSApp.Shared.DTOs;

public sealed record ArchiveActionInput(string? Action);

public sealed record BulkArchiveInput(int[] Ids, string? Action);

public sealed record BarcodeLabelsInput(int[] Ids);

public sealed record LocationSellingInput(bool CanSell);

public sealed record PartyLedgerReport(
    int PartyId,
    string PartyName,
    string? Phone,
    string? Address,
    bool IsSupplier,
    DateOnly Start,
    DateOnly End,
    string Period,
    decimal OpeningBalance,
    decimal TotalDebit,
    decimal TotalCredit,
    decimal ClosingBalance,
    IReadOnlyList<PartyLedgerRow> Entries,
    bool IncludeVoided = false,
    int VoidedCount = 0
);

public sealed record PartyLedgerRow(
    DateTimeOffset Date,
    string Subject,
    string? Reference,
    decimal? Debit,
    decimal? Credit,
    decimal Balance,
    string? Remarks,
    bool IsVoided = false
);
