using POSApp.Security;
using POSApp.Services;
using POSApp.Shared.DTOs;

namespace POSApp.Endpoints;

public static class CustomerEndpoints
{
    public static RouteGroupBuilder MapCustomerEndpoints(this RouteGroupBuilder group)
    {
        group.RequireAuthorization(AppPolicies.MakeSales);
        group.AddEndpointFilter<StoreRequestFilter>();
        group.MapGet("", GetCustomersAsync);
        group.MapGet("/{id:int}", GetCustomerAsync);
        group.MapGet("/{id:int}/ledger", GetLedgerAsync);
        return group;
    }

    public static Task<CustomerDirectory> GetCustomersAsync(
        string? search,
        int? page,
        int? pageSize,
        HttpContext context,
        CustomerService customers) =>
        customers.PageAsync(
            context.User,
            search,
            Math.Max(1, page ?? 1),
            Math.Clamp(pageSize ?? 30, 1, 250),
            context.RequestAborted);

    public static async Task<IResult> GetCustomerAsync(
        int id,
        int? page,
        int? pageSize,
        HttpContext context,
        CustomerService customers)
    {
        var customer = await customers.ReadAsync(
            context.User,
            id,
            context.RequestAborted,
            Math.Max(1, page ?? 1),
            Math.Clamp(pageSize ?? 30, 1, 250));
        return customer is null
            ? Results.NotFound(new InventoryApiError("Customer not found."))
            : Results.Ok(customer);
    }

    public static Task<PartyLedgerReport> GetLedgerAsync(
        int id,
        string? period,
        DateOnly? start,
        DateOnly? end,
        bool? includeVoided,
        HttpContext context,
        LedgerService ledgers) =>
        ledgers.ReadCustomerLedgerAsync(
            context.User,
            id,
            period,
            start,
            end,
            includeVoided ?? false,
            context.RequestAborted);
}
