using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public sealed class HttpCashDrawerClient(HttpReceivingClient http) : ICashDrawerClient
{
    public Task<CashDrawerPage> GetCashDrawerAsync(
        int? sessionId = null,
        int movementPage = 1,
        int sessionPage = 1,
        int pageSize = 30,
        CancellationToken ct = default)
    {
        var query = new List<string>
        {
            $"movementPage={movementPage}",
            $"sessionPage={sessionPage}",
            $"pageSize={pageSize}"
        };
        if (sessionId.HasValue) query.Add($"sessionId={sessionId.Value}");

        return http.ReadAsync<CashDrawerPage>("api/finance/cash-drawer?" + string.Join("&", query), ct);
    }

    public Task<int> OpenAsync(OpenCashInput input, CancellationToken ct = default) =>
        http.WriteAsync<OpenCashInput, int>("api/finance/cash-drawer/open", input, "api/auth/antiforgery");

    public Task<int> SubmitCountAsync(CashCountInput input, CancellationToken ct = default) =>
        http.WriteAsync<CashCountInput, int>("api/finance/cash-drawer/count", input, "api/auth/antiforgery");
}
