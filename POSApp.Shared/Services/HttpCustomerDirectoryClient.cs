using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public sealed class HttpCustomerDirectoryClient(HttpReceivingClient http) : ICustomerDirectoryClient
{
    public Task<CustomerDirectory> GetCustomersAsync(
        string? search = null,
        int page = 1,
        int pageSize = 30,
        bool archived = false,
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

        return http.ReadAsync<CustomerDirectory>("api/customers?" + string.Join("&", query), ct);
    }

    public Task<CustomerAccount?> GetCustomerAsync(
        int id,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default) =>
        http.ReadOrNotFoundAsync<CustomerAccount>($"api/customers/{id}?page={page}&pageSize={pageSize}", ct);

    public Task<CustomerRow> UpdateCustomerAsync(int id, PartyUpdateInput input, CancellationToken ct = default) =>
        http.PutAsync<PartyUpdateInput, CustomerRow>($"api/customers/{id}", input, "api/auth/antiforgery");

    public Task SetArchiveAsync(int id, string? action, CancellationToken ct = default) =>
        http.WriteNoContentAsync($"api/customers/{id}/archive", new ArchiveActionInput(action), HttpMethod.Post, "api/auth/antiforgery");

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
        return http.ReadAsync<PartyLedgerReport>($"api/customers/{id}/ledger{suffix}", ct);
    }
}
