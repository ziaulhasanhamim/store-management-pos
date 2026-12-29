using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public interface ICashDrawerClient
{
    Task<CashDrawerPage> GetCashDrawerAsync(
        int? sessionId = null,
        int movementPage = 1,
        int sessionPage = 1,
        int pageSize = 30,
        CancellationToken ct = default);

    Task<int> OpenAsync(OpenCashInput input, CancellationToken ct = default);
    Task<int> SubmitCountAsync(CashCountInput input, CancellationToken ct = default);
}
