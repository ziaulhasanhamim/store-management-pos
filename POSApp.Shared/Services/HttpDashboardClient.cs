using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public sealed class HttpDashboardClient(HttpReceivingClient http) : IDashboardClient
{
    public Task<DashboardData> GetDashboardAsync(CancellationToken ct = default) =>
        http.ReadAsync<DashboardData>("api/dashboard", ct);

    public Task<DashboardMonthPaceResult> GetMonthPaceAsync(CancellationToken ct = default) =>
        http.ReadAsync<DashboardMonthPaceResult>("api/dashboard/pace", ct);
}
