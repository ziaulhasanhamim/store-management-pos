using System.Text.Json.Serialization;
using POSApp.Shared.DTOs;

namespace POSApp.Maui.Services;

public sealed record StockTakeDraftPayload(long Revision, int Count);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PersistedSessionEnvelope))]
[JsonSerializable(typeof(PersistedCookie))]
[JsonSerializable(typeof(IReadOnlyList<PersistedCookie>))]
[JsonSerializable(typeof(AuthSessionDto))]
[JsonSerializable(typeof(StockTakeDraftPayload))]
internal sealed partial class SessionJsonContext : JsonSerializerContext;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true)]
[JsonSerializable(typeof(PartyLedgerReport))]
internal sealed partial class IndentedExportJsonContext : JsonSerializerContext;
