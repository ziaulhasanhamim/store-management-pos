using System.ComponentModel.DataAnnotations;
using POSApp.Security;
using POSApp.Services;
using POSApp.Shared.DTOs;

namespace POSApp.Endpoints;

public static class AdminEndpoints
{
    public static RouteGroupBuilder MapAdminEndpoints(this RouteGroupBuilder group)
    {
        group.RequireAuthorization(AppPolicies.ManageUsers);
        group.AddEndpointFilter<StoreRequestFilter>();

        group.MapGet("/settings", GetSettingsAsync);
        group.MapPut("/settings", SaveSettingsAsync);
        group.MapPost("/settings/reset", ResetSettingsAsync);

        group.MapGet("/users", GetUsersAsync);
        group.MapGet("/users/locations", GetSellingLocationsAsync);
        group.MapPost("/users", CreateUserAsync);
        group.MapPut("/users/{id:int}", UpdateUserAsync);
        group.MapGet("/roles/permissions", GetRolePermissionsAsync);
        group.MapPut("/roles/permissions", SaveRolePermissionsAsync);

        group.MapGet("/calendar", GetCalendarAsync);
        group.MapPost("/calendar/closed-days", MarkClosedDayAsync);
        group.MapDelete("/calendar/closed-days/{id:int}", RemoveClosedDayAsync);

        group.MapGet("/audit", GetAuditLogAsync);

        group.MapGet("/date-corrections", SearchDateCorrectionsAsync);
        group.MapPost("/date-corrections/bulk", BulkDateCorrectionsAsync);

        group.MapGet("/records/{kind}/{id:int}", GetRecordAsync);
        group.MapPut("/records/{kind}/{id:int}", UpdateRecordAsync);
        group.MapDelete("/records/{kind}/{id:int}", DeleteRecordAsync);

        return group;
    }

    public static Task<AppCustomizationSettings> GetSettingsAsync(
        HttpContext context,
        AppSettingsService settings) =>
        settings.GetAsync(context.RequestAborted);

    public static Task<AppCustomizationSettings> SaveSettingsAsync(
        AppCustomizationInput input,
        HttpContext context,
        AppSettingsService settings) =>
        settings.SaveAsync(context.User, input, context.RequestAborted);

    public static Task<AppCustomizationSettings> ResetSettingsAsync(
        HttpContext context,
        AppSettingsService settings) =>
        settings.ResetToDefaultsAsync(context.User, context.RequestAborted);

    public static Task<PagedResult<UserListItem>> GetUsersAsync(
        int? page,
        int? pageSize,
        HttpContext context,
        UserAdministration users) =>
        users.PageAsync(
            context.User,
            Math.Max(1, page ?? 1),
            Math.Clamp(pageSize ?? 50, 1, 250),
            context.RequestAborted);

    public static Task<IReadOnlyList<Lookup>> GetSellingLocationsAsync(
        HttpContext context,
        UserAdministration users) =>
        users.SellingLocationsAsync(context.User, context.RequestAborted);

    public static async Task<IResult> CreateUserAsync(
        AdminUserInput input,
        HttpContext context,
        UserAdministration users)
    {
        var result = await users.SaveAsync(
            context.User,
            null,
            input.Username,
            input.Password,
            input.Role,
            input.MustChangePassword,
            input.CashLocationId);
        if (!result.Succeeded)
        {
            var message = string.Join(" ", result.Errors.Select(e => e.Description));
            return Results.BadRequest(new InventoryApiError(string.IsNullOrWhiteSpace(message) ? "Could not create user." : message));
        }

        var list = await users.ListAsync(context.User, context.RequestAborted);
        var created = list.FirstOrDefault(u => string.Equals(u.Username, input.Username.Trim(), StringComparison.OrdinalIgnoreCase));
        return created is null ? Results.Ok() : Results.Ok(created);
    }

    public static async Task<IResult> UpdateUserAsync(
        int id,
        AdminUserInput input,
        HttpContext context,
        UserAdministration users)
    {
        var result = await users.SaveAsync(
            context.User,
            id,
            input.Username,
            input.Password,
            input.Role,
            input.MustChangePassword,
            input.CashLocationId);
        if (!result.Succeeded)
        {
            var message = string.Join(" ", result.Errors.Select(e => e.Description));
            return Results.BadRequest(new InventoryApiError(string.IsNullOrWhiteSpace(message) ? "Could not update user." : message));
        }

        var updated = await users.FindAsync(context.User, id, context.RequestAborted);
        return updated is null ? Results.NotFound(new InventoryApiError("User not found.")) : Results.Ok(updated);
    }

    public static Task<IReadOnlyList<RolePermissionMatrixRow>> GetRolePermissionsAsync(
        HttpContext context,
        UserAdministration users) =>
        users.GetRolePermissionsAsync(context.User, context.RequestAborted);

    public static async Task<IResult> SaveRolePermissionsAsync(
        SaveRolePermissionsInput input,
        HttpContext context,
        UserAdministration users)
    {
        var granted = (input.Granted ?? [])
            .Select(entry => (entry.RoleName, entry.PolicyName))
            .ToHashSet();
        await users.SaveRolePermissionsAsync(context.User, granted, context.RequestAborted);
        return Results.NoContent();
    }

    public static Task<TradingCalendarPageData> GetCalendarAsync(
        int? year,
        HttpContext context,
        TradingCalendarService calendar) =>
        calendar.GetTradingCalendarPageDataAsync(context.User, year, context.RequestAborted);

    public static Task<NonTradingDayDto> MarkClosedDayAsync(
        MarkNonTradingDayInput input,
        HttpContext context,
        TradingCalendarService calendar) =>
        calendar.MarkNonTradingDayAsync(context.User, input, context.RequestAborted);

    public static async Task<IResult> RemoveClosedDayAsync(
        int id,
        HttpContext context,
        TradingCalendarService calendar)
    {
        await calendar.RemoveNonTradingDayAsync(context.User, id, context.RequestAborted);
        return Results.NoContent();
    }

    public static Task<PagedResult<AuditRow>> GetAuditLogAsync(
        string? search,
        int? page,
        int? pageSize,
        HttpContext context,
        ClosureService closures) =>
        closures.HistoryPageAsync(
            context.User,
            search,
            Math.Max(1, page ?? 1),
            Math.Clamp(pageSize ?? 30, 1, 250),
            context.RequestAborted);

    public static Task<IReadOnlyList<DateCorrectionCandidate>> SearchDateCorrectionsAsync(
        string? recordType,
        string? query,
        DateOnly? from,
        DateOnly? to,
        int? limit,
        HttpContext context,
        DateCorrectionService dateCorrections) =>
        dateCorrections.SearchCandidatesAsync(
            context.User,
            recordType ?? "sale",
            query,
            from,
            to,
            Math.Clamp(limit ?? 50, 1, 200),
            context.RequestAborted);

    public static Task<int> BulkDateCorrectionsAsync(
        BulkDateCorrectionInput input,
        HttpContext context,
        DateCorrectionService dateCorrections) =>
        dateCorrections.BulkChangeDateAsync(
            context.User,
            input.RecordType,
            input.RecordIds ?? [],
            input.NewTimestamp,
            input.Reason,
            context.RequestAborted);

    public static async Task<IResult> GetRecordAsync(
        string kind,
        int id,
        HttpContext context,
        RecordAdministration records)
    {
        var record = await records.FindAsync(context.User, kind, id, context.RequestAborted);
        return record is null
            ? Results.NotFound(new InventoryApiError("Record not found."))
            : Results.Ok(ToSnapshot(record));
    }

    public static async Task<IResult> UpdateRecordAsync(
        string kind,
        int id,
        RecordEditRequest input,
        HttpContext context,
        RecordAdministration records,
        DateCorrectionService dateCorrections)
    {
        var ct = context.RequestAborted;
        if (string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 2000)
        {
            throw new ValidationException("Enter a reason of up to 2,000 characters.");
        }
        if (kind is not ("sale" or "purchase"))
        {
            throw new ValidationException("Only sale or receiving records can be edited here.");
        }

        var existing = await records.FindAsync(context.User, kind, id, ct);
        if (existing is null)
        {
            return Results.NotFound(new InventoryApiError("Record not found."));
        }

        var correction = new RecordCorrectionInput
        {
            PartyId = input.PartyId,
            Reason = input.Reason,
            ExpectedRevision = input.ExpectedRevision
        };

        if (input.NewTimestamp is DateTimeOffset newTimestamp)
        {
            var utcTimestamp = newTimestamp.ToUniversalTime();
            if (Math.Abs((utcTimestamp - existing.At.ToUniversalTime()).TotalMinutes) > 1)
            {
                await dateCorrections.ChangeDateAsync(context.User, kind, id, utcTimestamp, input.Reason.Trim(), ct);
            }
        }

        await records.ChangeAsync(context.User, kind, id, correction, delete: false, ct);
        var updated = await records.FindAsync(context.User, kind, id, ct);
        return Results.Ok(new RecordActionResultDto(
            kind,
            id,
            "updated",
            updated?.Deleted ?? false,
            updated?.Revision ?? "",
            "Record updated."));
    }

    public static async Task<IResult> DeleteRecordAsync(
        string kind,
        int id,
        string? reason,
        string? expectedRevision,
        bool? confirmRemoval,
        HttpContext context,
        RecordAdministration records)
    {
        var ct = context.RequestAborted;
        if (confirmRemoval != true)
        {
            throw new ValidationException("Review and confirm the transaction reversal first.");
        }
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 2000)
        {
            throw new ValidationException("Enter a reason of up to 2,000 characters.");
        }

        var existing = await records.FindAsync(context.User, kind, id, ct);
        if (existing is null)
        {
            return Results.NotFound(new InventoryApiError("Record not found."));
        }

        var correction = new RecordCorrectionInput
        {
            Reason = reason,
            ExpectedRevision = expectedRevision ?? ""
        };
        await records.ChangeAsync(context.User, kind, id, correction, delete: true, ct);
        var updated = await records.FindAsync(context.User, kind, id, ct);
        var isSetup = IsSetupKind(kind);
        return Results.Ok(new RecordActionResultDto(
            kind,
            id,
            isSetup ? "archived" : "voided",
            updated?.Deleted ?? true,
            updated?.Revision ?? "",
            isSetup ? "Record archived or deleted." : "Record voided."));
    }

    private static bool IsSetupKind(string kind) =>
        kind is "product" or "category" or "customer" or "supplier" or "employee" or "lender";

    private static RecordEditSnapshotDto ToSnapshot(EditableRecord record)
    {
        var isSetup = IsSetupKind(record.Kind);
        var canEdit = record.Kind is "sale" or "purchase";
        return new RecordEditSnapshotDto(
            record.Kind,
            record.Id,
            record.Name,
            record.At,
            record.PartyId,
            record.Deleted,
            isSetup,
            CanEditParty: canEdit,
            CanEditTimestamp: canEdit,
            record.Revision,
            record.Parties.Select(p => new RecordLookupOptionDto(p.Id, p.Name)).ToArray(),
            record.History)
        {
            Total = record.Total,
            Paid = record.Paid,
            StockEffects = record.StockEffects
        };
    }
}
