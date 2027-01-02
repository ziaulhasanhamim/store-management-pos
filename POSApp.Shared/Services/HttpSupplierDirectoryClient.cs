using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public sealed class HttpSupplierDirectoryClient(HttpReceivingClient http) : ISupplierDirectoryClient
{
    public Task<PagedResult<SupplierRow>> GetSuppliersAsync(
        string? search = null,
        bool archived = false,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default,
        string? sort = null)
    {
        var query = new List<string>
        {
            $"page={page}",
            $"pageSize={pageSize}"
        };
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search)}");
        if (archived) query.Add("archived=true");
        if (!string.IsNullOrWhiteSpace(sort)) query.Add($"sort={Uri.EscapeDataString(sort)}");

        return http.ReadAsync<PagedResult<SupplierRow>>("api/suppliers?" + string.Join("&", query), ct);
    }

    public Task<SupplierDetail?> GetSupplierAsync(
        int id,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default) =>
        http.ReadOrNotFoundAsync<SupplierDetail>($"api/suppliers/{id}?page={page}&pageSize={pageSize}", ct);

    public Task<SupplierRow> UpdateSupplierAsync(int id, PartyUpdateInput input, CancellationToken ct = default) =>
        http.PutAsync<PartyUpdateInput, SupplierRow>($"api/suppliers/{id}", input, "api/auth/antiforgery");

    public Task<int> PayAsync(SupplierPaymentInput input, CancellationToken ct = default) =>
        http.WriteAsync<SupplierPaymentInput, int>("api/suppliers/payments", input, "api/auth/antiforgery");

    public Task<PartyLedgerReport> GetLedgerAsync(
        int id,
        string? period = null,
        DateOnly? start = null,
        DateOnly? end = null,
        bool includeVoided = false,
        CancellationToken ct = default)
    {
        var query = new List<string>();
        if (!string.IsNullOrWhiteSpace(period)) query.Add($"period={Uri.EscapeDataString(period)}");
        if (start.HasValue) query.Add($"start={start.Value:yyyy-MM-dd}");
        if (end.HasValue) query.Add($"end={end.Value:yyyy-MM-dd}");
        if (includeVoided) query.Add("includeVoided=true");
        var suffix = query.Count > 0 ? "?" + string.Join("&", query) : string.Empty;
        return http.ReadAsync<PartyLedgerReport>($"api/suppliers/{id}/ledger{suffix}", ct);
    }

    public Task SetArchiveAsync(int id, string? action, CancellationToken ct = default) =>
        http.WriteNoContentAsync($"api/suppliers/{id}/archive", new ArchiveActionInput(action), HttpMethod.Post, "api/auth/antiforgery");
}
