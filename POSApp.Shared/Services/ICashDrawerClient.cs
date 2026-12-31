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
    Task CloseAsync(CloseCashInput input, CancellationToken ct = default);
    Task TransferAsync(CashTransferInput input, CancellationToken ct = default);
    Task AdjustAsync(CashAdjustmentInput input, CancellationToken ct = default);
    Task AcceptVarianceAsync(AcceptVarianceInput input, CancellationToken ct = default);
    Task DeleteCountAsync(int id, CancellationToken ct = default);
    Task AssignAsync(AssignCashDrawerInput input, CancellationToken ct = default);
    Task<decimal> GetExpectedAtAsync(int locationId, DateTimeOffset asOf, CancellationToken ct = default);
}
