using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public sealed class HttpAdminClient(HttpReceivingClient http) : IAdminClient
{
    public Task<AppCustomizationSettings> GetSettingsAsync(CancellationToken ct = default) =>
        http.ReadAsync<AppCustomizationSettings>("api/admin/settings", ct);

    public Task<AppCustomizationSettings> SaveSettingsAsync(AppCustomizationInput input, CancellationToken ct = default) =>
        http.PutAsync<AppCustomizationInput, AppCustomizationSettings>("api/admin/settings", input, "api/auth/antiforgery");

    public Task<AppCustomizationSettings> ResetSettingsAsync(CancellationToken ct = default) =>
        http.WriteAsync<object, AppCustomizationSettings>("api/admin/settings/reset", new { }, "api/auth/antiforgery");

    public Task<PagedResult<UserListItem>> GetUsersAsync(int page = 1, int pageSize = 50, CancellationToken ct = default) =>
        http.ReadAsync<PagedResult<UserListItem>>($"api/admin/users?page={page}&pageSize={pageSize}", ct);

    public Task<IReadOnlyList<Lookup>> GetSellingLocationsAsync(CancellationToken ct = default) =>
        http.ReadAsync<IReadOnlyList<Lookup>>("api/admin/users/locations", ct);

    public Task<UserListItem> CreateUserAsync(AdminUserInput input, CancellationToken ct = default) =>
        http.WriteAsync<AdminUserInput, UserListItem>("api/admin/users", input, "api/auth/antiforgery");

    public Task<UserListItem> UpdateUserAsync(int id, AdminUserInput input, CancellationToken ct = default) =>
        http.PutAsync<AdminUserInput, UserListItem>($"api/admin/users/{id}", input, "api/auth/antiforgery");

    public Task<IReadOnlyList<RolePermissionMatrixRow>> GetRolePermissionsAsync(CancellationToken ct = default) =>
        http.ReadAsync<IReadOnlyList<RolePermissionMatrixRow>>("api/admin/roles/permissions", ct);

    public Task SaveRolePermissionsAsync(SaveRolePermissionsInput input, CancellationToken ct = default) =>
        http.WriteNoContentAsync("api/admin/roles/permissions", input, HttpMethod.Put, "api/auth/antiforgery");

    public Task<TradingCalendarPageData> GetCalendarAsync(int? year = null, CancellationToken ct = default)
    {
        var path = year.HasValue ? $"api/admin/calendar?year={year.Value}" : "api/admin/calendar";
        return http.ReadAsync<TradingCalendarPageData>(path, ct);
    }

    public Task<NonTradingDayDto> MarkClosedDayAsync(MarkNonTradingDayInput input, CancellationToken ct = default) =>
        http.WriteAsync<MarkNonTradingDayInput, NonTradingDayDto>("api/admin/calendar/closed-days", input, "api/auth/antiforgery");

    public Task RemoveClosedDayAsync(int id, CancellationToken ct = default) =>
        http.DeleteAsync($"api/admin/calendar/closed-days/{id}", "api/auth/antiforgery");

    public Task<PagedResult<AuditRow>> GetAuditLogAsync(
        string? search = null,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default)
    {
        var query = new List<string> { $"page={page}", $"pageSize={pageSize}" };
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search)}");
        return http.ReadAsync<PagedResult<AuditRow>>("api/admin/audit?" + string.Join("&", query), ct);
    }

    public Task<IReadOnlyList<DateCorrectionCandidate>> SearchDateCorrectionsAsync(
        string recordType = "sale",
        string? query = null,
        DateOnly? from = null,
        DateOnly? to = null,
        int limit = 50,
        CancellationToken ct = default)
    {
        var qs = new List<string>
        {
            $"recordType={Uri.EscapeDataString(recordType)}",
            $"limit={limit}"
        };
        if (!string.IsNullOrWhiteSpace(query)) qs.Add($"query={Uri.EscapeDataString(query)}");
        if (from.HasValue) qs.Add($"from={from.Value:yyyy-MM-dd}");
        if (to.HasValue) qs.Add($"to={to.Value:yyyy-MM-dd}");
        return http.ReadAsync<IReadOnlyList<DateCorrectionCandidate>>("api/admin/date-corrections?" + string.Join("&", qs), ct);
    }

    public Task<int> BulkDateCorrectionsAsync(BulkDateCorrectionInput input, CancellationToken ct = default) =>
        http.WriteAsync<BulkDateCorrectionInput, int>("api/admin/date-corrections/bulk", input, "api/auth/antiforgery");

    public Task<RecordEditSnapshotDto?> GetRecordAsync(string kind, int id, CancellationToken ct = default) =>
        http.ReadOrNotFoundAsync<RecordEditSnapshotDto>($"api/admin/records/{Uri.EscapeDataString(kind)}/{id}", ct);

    public Task<RecordActionResultDto> UpdateRecordAsync(string kind, int id, RecordEditRequest request, CancellationToken ct = default) =>
        http.PutAsync<RecordEditRequest, RecordActionResultDto>($"api/admin/records/{Uri.EscapeDataString(kind)}/{id}", request, "api/auth/antiforgery");

    public Task<RecordActionResultDto> DeleteRecordAsync(string kind, int id, RecordEditRequest request, CancellationToken ct = default)
    {
        var qs = new List<string>
        {
            $"confirmRemoval={(request.ConfirmRemoval ? "true" : "false")}"
        };
        if (!string.IsNullOrWhiteSpace(request.Reason)) qs.Add($"reason={Uri.EscapeDataString(request.Reason)}");
        if (!string.IsNullOrWhiteSpace(request.ExpectedRevision)) qs.Add($"expectedRevision={Uri.EscapeDataString(request.ExpectedRevision)}");
        var path = $"api/admin/records/{Uri.EscapeDataString(kind)}/{id}?{string.Join("&", qs)}";
        return http.DeleteAsync<RecordActionResultDto>(path, "api/auth/antiforgery", ct);
    }
}
