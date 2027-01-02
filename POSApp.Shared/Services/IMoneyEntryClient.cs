using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public interface IMoneyEntryClient
{
    Task<MoneyEntryPage> ReadAsync(string kind, DateOnly? date = null, int page = 1, int pageSize = 30, string? search = null, int? categoryId = null, string? sort = null);
    Task<MoneyEntryResult> SaveAsync(string kind, MoneyEntryCommand input);
    Task<IReadOnlyList<ExpenseCategoryOption>> GetCategoriesAsync(CancellationToken ct = default);
    Task<int> SaveCategoryAsync(ExpenseCategoryInput input);
    Task<IReadOnlyList<CustomerOption>> SearchCustomersAsync(string? search, CancellationToken ct = default);
    Task<CustomerOption?> GetCustomerAsync(int id, CancellationToken ct = default);
    Task DeleteAsync(string kind, int id);
}
