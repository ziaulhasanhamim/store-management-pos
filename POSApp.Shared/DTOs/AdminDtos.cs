namespace POSApp.Shared.DTOs;

public sealed record RecordLookupOptionDto(int Id, string Name);

public sealed record RecordEditSnapshotDto(
    string Kind,
    int Id,
    string Name,
    DateTimeOffset At,
    int? PartyId,
    bool Deleted,
    bool IsSetupKind,
    bool CanEditParty,
    bool CanEditTimestamp,
    string Revision,
    IReadOnlyList<RecordLookupOptionDto> Parties,
    IReadOnlyList<RecordChangeRow> History)
{
    public decimal? Total { get; init; }
    public decimal? Paid { get; init; }
    public IReadOnlyList<RecordStockEffect> StockEffects { get; init; } = [];
}

public sealed record RecordEditRequest(
    int? PartyId = null,
    DateTimeOffset? NewTimestamp = null,
    string Reason = "",
    string ExpectedRevision = "",
    bool ConfirmRemoval = false);

public sealed record RecordActionResultDto(
    string Kind,
    int Id,
    string Action,
    bool Deleted,
    string Revision,
    string Message);
