using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public sealed class HttpSalesClient(HttpReceivingClient http) : ISalesClient
{
    public Task<IReadOnlyList<SalesProduct>> SearchAsync(int locationId, string? search, CancellationToken ct = default)
    {
        return http.ReadAsync<IReadOnlyList<SalesProduct>>($"api/sales/items?locationId={locationId}&search={Uri.EscapeDataString(search ?? "")}", ct);
    }

    public Task<SalesOptions> OptionsAsync()
    {
        return http.ReadAsync<SalesOptions>("api/sales/options");
    }

    public Task<AppCustomizationSettings> GetStoreProfileAsync(CancellationToken ct = default)
    {
        return http.ReadAsync<AppCustomizationSettings>("api/sales/store-profile", ct);
    }

    public Task<SalesResult> SaveAsync(SalesCommand command, bool complete)
    {
        return http.WriteAsync<SalesCommand, SalesResult>(complete ? "api/sales/complete" : "api/sales/drafts", command, "api/sales/antiforgery");
    }

    public Task<SalesDraft?> DraftAsync(Guid id)
    {
        return http.ReadOptionalAsync<SalesDraft>("api/sales/drafts/" + id);
    }

    public Task DiscardDraftAsync(Guid id)
    {
        return http.DeleteAsync("api/sales/drafts/" + id, "api/sales/antiforgery");
    }

    public Task<SaleBill?> FindReceiptAsync(string receiptNumber)
    {
        return http.ReadOptionalAsync<SaleBill>("api/sales/receipt/" + Uri.EscapeDataString(receiptNumber));
    }

    public Task<SaleBill?> BillAsync(int id, CancellationToken ct = default)
    {
        return http.ReadOrNotFoundAsync<SaleBill>($"api/sales/{id}/bill", ct);
    }

    public Task VoidSaleAsync(int id, RecordCorrectionInput input, CancellationToken ct = default)
    {
        return http.WriteNoContentAsync($"api/sales/{id}/void", input, HttpMethod.Post, "api/sales/antiforgery");
    }

    public Task<IReadOnlyList<CustomerOption>> SearchCustomersAsync(string? search, CancellationToken ct = default)
    {
        return http.ReadAsync<IReadOnlyList<CustomerOption>>($"api/sales/customers?search={Uri.EscapeDataString(search ?? "")}&limit=25", ct);
    }

    public Task<CustomerOption?> GetCustomerAsync(int id, CancellationToken ct = default)
    {
        return http.ReadOptionalAsync<CustomerOption>($"api/sales/customers/{id}", ct);
    }

    public Task<int> AddCustomerAsync(CustomerInput input)
    {
        return http.WriteAsync<CustomerInput, int>("api/sales/customers", input, "api/sales/antiforgery");
    }
}
