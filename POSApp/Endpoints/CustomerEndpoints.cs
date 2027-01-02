using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using POSApp.Persistence;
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
        group.MapPut("/{id:int}", UpdateCustomerAsync).RequireAuthorization(AppPolicies.ManageParties);
        group.MapPost("/{id:int}/archive", ArchiveCustomerAsync).RequireAuthorization(AppPolicies.ManageParties);
        group.MapGet("/{id:int}/ledger", GetLedgerAsync);
        return group;
    }

    public static async Task<IResult> UpdateCustomerAsync(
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
            throw new ValidationException("Enter a customer name up to 200 characters and a phone number up to 64 characters.");
        }

        var customer = await db.Customers.Include(c => c.Balance).SingleOrDefaultAsync(c => c.Id == id, ct);
        if (customer is null)
        {
            return Results.NotFound(new InventoryApiError("Customer not found."));
        }

        customer.Name = name;
        customer.NormalizedName = NameNormalization.Normalize(name);
        customer.Phone = phone;
        if (input.Address is not null)
        {
            var addr = string.IsNullOrWhiteSpace(input.Address) ? null : input.Address.Trim();
            if (addr?.Length > 500)
            {
                throw new ValidationException("Address must be up to 500 characters.");
            }
            customer.Address = addr;
        }
        customer.UpdatedAt = DateTimeOffset.UtcNow;
        customer.UpdatedByUserId = actorId;
        await db.SaveChangesAsync(ct);

        var row = new CustomerRow(
            customer.Id,
            customer.Name,
            customer.Phone,
            customer.Balance?.OpeningBalance ?? 0m,
            customer.Balance?.CurrentBalance ?? 0m)
        {
            IsArchived = customer.IsDeleted,
            Address = customer.Address
        };
        return Results.Ok(row);
    }

    public static async Task<IResult> ArchiveCustomerAsync(
        int id,
        ArchiveActionInput input,
        HttpContext context,
        RecordAdministration records)
    {
        await records.SetArchiveAsync(context.User, "customer", id, input.Action, context.RequestAborted);
        return Results.NoContent();
    }

    public static Task<CustomerDirectory> GetCustomersAsync(
        string? search,
        bool? archived,
        int? page,
        int? pageSize,
        string? sort,
        HttpContext context,
        CustomerService customers) =>
        customers.PageAsync(
            context.User,
            search,
            Math.Max(1, page ?? 1),
            Math.Clamp(pageSize ?? 30, 1, 250),
            context.RequestAborted,
            archived: archived == true,
            sort: sort);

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
