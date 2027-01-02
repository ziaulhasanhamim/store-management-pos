using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public sealed class HttpMoneyEntryClient(HttpReceivingClient http) : IMoneyEntryClient
{
    public Task<MoneyEntryPage> ReadAsync(string kind, DateOnly? date = null, int page = 1, int pageSize = 30, string? search = null, int? categoryId = null, string? sort = null)
    {
        var path = $"api/entries/{kind}?page={page}&pageSize={pageSize}";
        if (date is not null)
        {
            path += $"&date={date:yyyy-MM-dd}";
        }
        if (!string.IsNullOrWhiteSpace(search))
        {
            path += $"&search={Uri.EscapeDataString(search)}";
        }
        if (categoryId.HasValue)
        {
            path += $"&categoryId={categoryId.Value}";
        }
        if (!string.IsNullOrWhiteSpace(sort))
        {
            path += $"&sort={Uri.EscapeDataString(sort)}";
        }
        return http.ReadAsync<MoneyEntryPage>(path);
    }

    public Task<MoneyEntryResult> SaveAsync(string kind, MoneyEntryCommand input)
    {
        return http.WriteAsync<MoneyEntryCommand, MoneyEntryResult>($"api/entries/{kind}", input, "api/entries/antiforgery");
    }

    public Task<IReadOnlyList<ExpenseCategoryOption>> GetCategoriesAsync(CancellationToken ct = default)
    {
        return http.ReadAsync<IReadOnlyList<ExpenseCategoryOption>>("api/entries/categories", ct);
    }

    public Task<int> SaveCategoryAsync(ExpenseCategoryInput input)
    {
        return http.WriteAsync<ExpenseCategoryInput, int>("api/entries/categories", input, "api/entries/antiforgery");
    }

    public Task<IReadOnlyList<CustomerOption>> SearchCustomersAsync(string? search, CancellationToken ct = default)
    {
        return http.ReadAsync<IReadOnlyList<CustomerOption>>($"api/sales/customers?search={Uri.EscapeDataString(search ?? "")}&limit=25", ct);
    }

    public Task<CustomerOption?> GetCustomerAsync(int id, CancellationToken ct = default)
    {
        return http.ReadOptionalAsync<CustomerOption>($"api/sales/customers/{id}", ct);
    }

    public Task DeleteAsync(string kind, int id)
    {
        return http.DeleteAsync($"api/entries/{kind}/{id}", "api/entries/antiforgery");
    }
}
