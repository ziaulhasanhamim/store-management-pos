using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;
using POSApp.Persistence;

namespace POSApp.Endpoints;

public static class MoneyEntryEndpoints
{
    public static RouteGroupBuilder MapMoneyEntryEndpoints(this RouteGroupBuilder group)
    {
        group.RequireAuthorization();
        group.AddEndpointFilter<StoreRequestFilter>();
        group.MapGet("/antiforgery", GetToken);
        group.MapGet("/categories", GetCategoriesAsync).RequireAuthorization(AppPolicies.RecordExpense);
        group.MapGet("/{kind}", ReadAsync);
        group.MapPost("/{kind}", SaveAsync);
        group.MapDelete("/{kind}/{id:int}", DeleteAsync);
        group.MapPost("/categories", SaveCategoryAsync).RequireAuthorization(AppPolicies.RecordExpense);
        return group;
    }

    public static async Task<IReadOnlyList<ExpenseCategoryOption>> GetCategoriesAsync(HttpContext context, AppDbContext db)
    {
        await StoreAccess.RequireAsync(db, context.User, AppPolicies.RecordExpense, context.RequestAborted);
        return await db.ExpenseCategories.AsNoTracking()
            .OrderBy(category => category.Name)
            .ThenBy(category => category.Id)
            .Select(category => new ExpenseCategoryOption(category.Id, category.Name, category.IsArchived))
            .ToListAsync(context.RequestAborted);
    }

    public static AntiforgeryResponse GetToken(HttpContext context, IAntiforgery antiforgery)
    {
        context.Response.Headers.CacheControl = "no-store";
        return new(antiforgery.GetAndStoreTokens(context).RequestToken!);
    }

    public static Task<MoneyEntryPage> ReadAsync(
        string kind,
        DateOnly? date,
        HttpContext context,
        MoneyEntryService entries,
        int page = 1,
        int pageSize = 30,
        string? search = null,
        int? categoryId = null,
        string? sort = null)
    {
        return entries.ReadAsync(context.User, kind, date, context.RequestAborted, page, pageSize, search: search, categoryId: categoryId, sort: sort);
    }

    public static Task<MoneyEntryResult> SaveAsync(string kind, MoneyEntryCommand input, HttpContext context, MoneyEntryService entries)
    {
        return entries.SaveAsync(context.User, kind, input, context.RequestAborted);
    }

    public static async Task<IResult> DeleteAsync(string kind, int id, HttpContext context, MoneyEntryService entries)
    {
        await entries.DeleteAsync(context.User, kind, id, context.RequestAborted);
        return Results.NoContent();
    }

    public static Task<int> SaveCategoryAsync(ExpenseCategoryInput input, HttpContext context, MoneyEntryService entries)
    {
        return entries.SaveCategoryAsync(context.User, input, context.RequestAborted);
    }
}
