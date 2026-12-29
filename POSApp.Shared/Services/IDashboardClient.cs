using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public interface IDashboardClient
{
    Task<DashboardData> GetDashboardAsync(CancellationToken ct = default);
    Task<DashboardMonthPaceResult> GetMonthPaceAsync(CancellationToken ct = default);
}
