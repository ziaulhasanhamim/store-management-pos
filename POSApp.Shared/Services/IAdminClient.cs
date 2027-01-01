using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public interface IAdminClient
{
    Task<AppCustomizationSettings> GetSettingsAsync(CancellationToken ct = default);
    Task<AppCustomizationSettings> SaveSettingsAsync(AppCustomizationInput input, CancellationToken ct = default);
    Task<AppCustomizationSettings> ResetSettingsAsync(CancellationToken ct = default);

    Task<PagedResult<UserListItem>> GetUsersAsync(int page = 1, int pageSize = 50, CancellationToken ct = default);
    Task<IReadOnlyList<Lookup>> GetSellingLocationsAsync(CancellationToken ct = default);
    Task<UserListItem> CreateUserAsync(AdminUserInput input, CancellationToken ct = default);
    Task<UserListItem> UpdateUserAsync(int id, AdminUserInput input, CancellationToken ct = default);
    Task<IReadOnlyList<RolePermissionMatrixRow>> GetRolePermissionsAsync(CancellationToken ct = default);
    Task SaveRolePermissionsAsync(SaveRolePermissionsInput input, CancellationToken ct = default);

    Task<TradingCalendarPageData> GetCalendarAsync(int? year = null, CancellationToken ct = default);
    Task<NonTradingDayDto> MarkClosedDayAsync(MarkNonTradingDayInput input, CancellationToken ct = default);
    Task RemoveClosedDayAsync(int id, CancellationToken ct = default);

    Task<PagedResult<AuditRow>> GetAuditLogAsync(
        string? search = null,
        int page = 1,
        int pageSize = 30,
        CancellationToken ct = default);

    Task<IReadOnlyList<DateCorrectionCandidate>> SearchDateCorrectionsAsync(
        string recordType = "sale",
        string? query = null,
        DateOnly? from = null,
        DateOnly? to = null,
        int limit = 50,
        CancellationToken ct = default);

    Task<int> BulkDateCorrectionsAsync(BulkDateCorrectionInput input, CancellationToken ct = default);

    Task<RecordEditSnapshotDto?> GetRecordAsync(string kind, int id, CancellationToken ct = default);
    Task<RecordActionResultDto> UpdateRecordAsync(string kind, int id, RecordEditRequest request, CancellationToken ct = default);
    Task<RecordActionResultDto> DeleteRecordAsync(string kind, int id, RecordEditRequest request, CancellationToken ct = default);
}
