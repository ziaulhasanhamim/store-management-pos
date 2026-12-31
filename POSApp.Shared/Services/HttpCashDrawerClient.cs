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

    public Task CloseAsync(CloseCashInput input, CancellationToken ct = default) =>
        http.WriteNoContentAsync("api/finance/cash-drawer/close", input, HttpMethod.Post, "api/auth/antiforgery");

    public Task TransferAsync(CashTransferInput input, CancellationToken ct = default) =>
        http.WriteNoContentAsync("api/finance/cash-drawer/transfer", input, HttpMethod.Post, "api/auth/antiforgery");

    public Task AdjustAsync(CashAdjustmentInput input, CancellationToken ct = default) =>
        http.WriteNoContentAsync("api/finance/cash-drawer/adjust", input, HttpMethod.Post, "api/auth/antiforgery");

    public Task AcceptVarianceAsync(AcceptVarianceInput input, CancellationToken ct = default) =>
        http.WriteNoContentAsync("api/finance/cash-drawer/accept-variance", input, HttpMethod.Post, "api/auth/antiforgery");

    public Task DeleteCountAsync(int id, CancellationToken ct = default) =>
        http.DeleteAsync($"api/finance/cash-drawer/counts/{id}", "api/auth/antiforgery");

    public Task AssignAsync(AssignCashDrawerInput input, CancellationToken ct = default) =>
        http.WriteNoContentAsync("api/finance/cash-drawer/assign", input, HttpMethod.Post, "api/auth/antiforgery");

    private sealed record HistoricalExpectedCashResponse(decimal ExpectedCash);

    public async Task<decimal> GetExpectedAtAsync(int locationId, DateTimeOffset asOf, CancellationToken ct = default)
    {
        var iso = Uri.EscapeDataString(asOf.ToString("O", System.Globalization.CultureInfo.InvariantCulture));
        var res = await http.ReadAsync<HistoricalExpectedCashResponse>($"api/finance/cash-drawer/expected-at?locationId={locationId}&asOf={iso}", ct);
        return res.ExpectedCash;
    }
}
