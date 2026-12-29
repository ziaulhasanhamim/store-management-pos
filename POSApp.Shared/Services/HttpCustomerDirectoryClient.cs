using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public sealed class HttpCustomerDirectoryClient(HttpReceivingClient http) : ICustomerDirectoryClient
{
    public Task<CustomerDirectory> GetCustomersAsync(
        string? search = null,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default)
    {
        var query = new List<string>
        {
            $"page={page}",
            $"pageSize={pageSize}"
        };
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search)}");

        return http.ReadAsync<CustomerDirectory>("api/customers?" + string.Join("&", query), ct);
    }

    public Task<CustomerAccount?> GetCustomerAsync(
        int id,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default) =>
        http.ReadOrNotFoundAsync<CustomerAccount>($"api/customers/{id}?page={page}&pageSize={pageSize}", ct);
}
