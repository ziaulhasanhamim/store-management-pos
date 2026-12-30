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
}
