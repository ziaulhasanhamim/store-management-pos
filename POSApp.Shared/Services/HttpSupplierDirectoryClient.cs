using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public sealed class HttpSupplierDirectoryClient(HttpReceivingClient http) : ISupplierDirectoryClient
{
    public Task<PagedResult<SupplierRow>> GetSuppliersAsync(
        string? search = null,
        bool archived = false,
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
        if (archived) query.Add("archived=true");

        return http.ReadAsync<PagedResult<SupplierRow>>("api/suppliers?" + string.Join("&", query), ct);
    }

    public Task<SupplierDetail?> GetSupplierAsync(
        int id,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default) =>
        http.ReadOrNotFoundAsync<SupplierDetail>($"api/suppliers/{id}?page={page}&pageSize={pageSize}", ct);

    public Task<int> PayAsync(SupplierPaymentInput input, CancellationToken ct = default) =>
        http.WriteAsync<SupplierPaymentInput, int>("api/suppliers/payments", input, "api/auth/antiforgery");
}
