using POSApp.Security;
using POSApp.Services;
using POSApp.Shared.DTOs;

namespace POSApp.Endpoints;

public static class SupplierDirectoryEndpoints
{
    public static RouteGroupBuilder MapSupplierDirectoryEndpoints(this RouteGroupBuilder group)
    {
        group.RequireAuthorization(AppPolicies.ManageInventory);
        group.AddEndpointFilter<StoreRequestFilter>();
        group.MapGet("", GetSuppliersAsync);
        group.MapGet("/{id:int}", GetSupplierAsync);
        group.MapPost("/payments", PayAsync).RequireAuthorization(AppPolicies.ManageParties);
        return group;
    }

    public static Task<PagedResult<SupplierRow>> GetSuppliersAsync(
        string? search,
        bool? archived,
        int? page,
        int? pageSize,
        HttpContext context,
        SupplierService suppliers) =>
        suppliers.PageAsync(
            context.User,
            search,
            Math.Max(1, page ?? 1),
            Math.Clamp(pageSize ?? 30, 1, 250),
            context.RequestAborted,
            archived: archived == true);

    public static async Task<IResult> GetSupplierAsync(
        int id,
        int? page,
        int? pageSize,
        HttpContext context,
        SupplierService suppliers)
    {
        var supplier = await suppliers.DetailAsync(
            context.User,
            id,
            context.RequestAborted,
            Math.Max(1, page ?? 1),
            Math.Clamp(pageSize ?? 30, 1, 250));
        return supplier is null
            ? Results.NotFound(new InventoryApiError("Supplier not found."))
            : Results.Ok(supplier);
    }

    public static Task<int> PayAsync(
        SupplierPaymentInput input,
        HttpContext context,
        SupplierService suppliers) =>
        suppliers.PayAsync(context.User, input, context.RequestAborted);
}
