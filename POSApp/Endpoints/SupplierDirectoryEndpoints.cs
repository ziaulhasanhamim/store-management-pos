using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using POSApp.Persistence;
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
        group.MapPut("/{id:int}", UpdateSupplierAsync).RequireAuthorization(AppPolicies.ManageParties);
        group.MapPost("/payments", PayAsync).RequireAuthorization(AppPolicies.ManageParties);
        group.MapGet("/{id:int}/ledger", GetLedgerAsync);
        group.MapPost("/{id:int}/archive", ArchiveAsync).RequireAuthorization(AppPolicies.ManageParties);
        return group;
    }

    public static async Task<IResult> UpdateSupplierAsync(
        int id,
        PartyUpdateInput input,
        HttpContext context,
        AppDbContext db)
    {
        var ct = context.RequestAborted;
        var actorId = await StoreAccess.RequireAsync(db, context.User, AppPolicies.ManageParties, ct);
        var name = input.Name?.Trim() ?? "";
        var phone = string.IsNullOrWhiteSpace(input.Phone) ? null : input.Phone.Trim();
        if (name.Length is 0 or > 200 || phone?.Length > 64)
        {
            throw new ValidationException("Enter a supplier name up to 200 characters and a phone number up to 64 characters.");
        }

        var supplier = await db.Suppliers.Include(s => s.Balance).SingleOrDefaultAsync(s => s.Id == id, ct);
        if (supplier is null)
        {
            return Results.NotFound(new InventoryApiError("Supplier not found."));
        }

        supplier.Name = name;
        supplier.NormalizedName = NameNormalization.Normalize(name);
        supplier.Phone = phone;
        supplier.UpdatedAt = DateTimeOffset.UtcNow;
        supplier.UpdatedByUserId = actorId;
        await db.SaveChangesAsync(ct);

        var stockValue = await db.Products.AsNoTracking()
            .Where(product => product.SupplierId == supplier.Id)
            .Select(product => (decimal?)(product.CostPrice * (product.InventoryBalances.Select(stock => (decimal?)stock.QuantityOnHand).Sum() ?? 0m)))
            .SumAsync(ct) ?? 0m;

        var row = new SupplierRow(
            supplier.Id,
            supplier.Name,
            supplier.Phone,
            supplier.Balance?.OpeningBalance ?? 0m,
            supplier.Balance?.CurrentBalance ?? 0m,
            stockValue)
        {
            IsArchived = supplier.IsDeleted
        };
        return Results.Ok(row);
    }

    public static Task<PagedResult<SupplierRow>> GetSuppliersAsync(
        string? search,
        bool? archived,
        int? page,
        int? pageSize,
        string? sort,
        HttpContext context,
        SupplierService suppliers) =>
        suppliers.PageAsync(
            context.User,
            search,
            Math.Max(1, page ?? 1),
            Math.Clamp(pageSize ?? 30, 1, 250),
            context.RequestAborted,
            archived: archived == true,
            sort: sort);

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

    public static Task<PartyLedgerReport> GetLedgerAsync(
        int id,
        string? period,
        DateOnly? start,
        DateOnly? end,
        bool? includeVoided,
        HttpContext context,
        LedgerService ledgers) =>
        ledgers.ReadSupplierLedgerAsync(
            context.User,
            id,
            period,
            start,
            end,
            includeVoided ?? false,
            context.RequestAborted);

    public static async Task<IResult> ArchiveAsync(
        int id,
        ArchiveActionInput input,
        HttpContext context,
        RecordAdministration records)
    {
        await records.SetArchiveAsync(context.User, "supplier", id, input.Action, context.RequestAborted);
        return Results.NoContent();
    }
}
