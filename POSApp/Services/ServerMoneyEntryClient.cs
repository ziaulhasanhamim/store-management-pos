using POSApp.Shared.Services;

namespace POSApp.Services;

public sealed class ServerMoneyEntryClient : IMoneyEntryClient, IDisposable
{
    private readonly MoneyEntryService entries;
    private readonly CustomerService customers;
    private readonly AuthenticationStateProvider authentication;
    private Task<AuthenticationState>? state;

    public ServerMoneyEntryClient(MoneyEntryService entries, CustomerService customers, AuthenticationStateProvider authentication)
    {
        this.entries = entries;
        this.customers = customers;
        this.authentication = authentication;
        authentication.AuthenticationStateChanged += StateChanged;
    }

    private void StateChanged(Task<AuthenticationState> current)
    {
        state = current;
    }

    private Task<AuthenticationState> StateAsync() => state ?? authentication.GetAuthenticationStateAsync();

    public async Task<MoneyEntryPage> ReadAsync(string kind, DateOnly? date = null, int page = 1, int pageSize = 30, string? search = null, int? categoryId = null, string? sort = null)
    {
        return await entries.ReadAsync((await StateAsync()).User, kind, date, page: page, pageSize: pageSize, search: search, categoryId: categoryId, sort: sort);
    }

    public async Task<MoneyEntryResult> SaveAsync(string kind, MoneyEntryCommand input)
    {
        return await entries.SaveAsync((await StateAsync()).User, kind, input);
    }

    public async Task<IReadOnlyList<ExpenseCategoryOption>> GetCategoriesAsync(CancellationToken ct = default)
    {
        var page = await entries.CategoriesPageAsync((await StateAsync()).User, 1, 250, ct);
        return page.Items;
    }

    public async Task<int> SaveCategoryAsync(ExpenseCategoryInput input)
    {
        return await entries.SaveCategoryAsync((await StateAsync()).User, input);
    }

    public async Task<IReadOnlyList<CustomerOption>> SearchCustomersAsync(string? search, CancellationToken ct = default)
    {
        return await customers.SearchOptionsAsync((await StateAsync()).User, search, 25, ct);
    }

    public async Task<CustomerOption?> GetCustomerAsync(int id, CancellationToken ct = default)
    {
        return await customers.GetOptionAsync((await StateAsync()).User, id, false, ct);
    }

    public async Task DeleteAsync(string kind, int id)
    {
        await entries.DeleteAsync((await StateAsync()).User, kind, id);
    }

    public void Dispose()
    {
        authentication.AuthenticationStateChanged -= StateChanged;
    }
}
