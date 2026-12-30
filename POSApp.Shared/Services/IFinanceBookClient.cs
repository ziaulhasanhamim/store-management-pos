using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public interface IFinanceBookClient
{
    Task<ClosingTotals> GetSummaryAsync(
        DateOnly? date = null,
        string? period = null,
        int? locationId = null,
        bool includeForecast = true,
        CancellationToken ct = default);

    Task<FinancialMonthRange> GetMonthRangeAsync(
        string from,
        string to,
        int? locationId = null,
        CancellationToken ct = default);

    Task<DayOverview> GetOverviewAsync(CancellationToken ct = default);

    Task<BankPage> GetBankAsync(CancellationToken ct = default);
    Task SaveBankAsync(BankInput input, CancellationToken ct = default);

    Task<DebtPage> GetDebtsAsync(
        int? lenderId = null,
        int? page = null,
        int pageSize = 30,
        int? historyPage = null,
        DateOnly? date = null,
        CancellationToken ct = default);

    Task<int> AddLenderAsync(LenderInput input, CancellationToken ct = default);
    Task<int> PostDebtPaymentAsync(DebtPaymentInput input, CancellationToken ct = default);

    Task<PayrollBoardData> GetPayrollBoardAsync(
        string? period = null,
        DateOnly? start = null,
        DateOnly? end = null,
        DateOnly? month = null,
        int page = 1,
        int pageSize = 30,
        string? search = null,
        CancellationToken ct = default);

    Task<int> SaveEmployeeAsync(EmployeeInput input, CancellationToken ct = default);
    Task CreateSalaryAsync(SalaryInput input, CancellationToken ct = default);
    Task<int> AddPayrollAsync(PayrollInput input, CancellationToken ct = default);

    Task<PartyPage> GetPartyAccountsAsync(
        string kind,
        int? partyId = null,
        int? page = null,
        int pageSize = 30,
        int? historyPage = null,
        CancellationToken ct = default);

    Task AdjustPartyAccountAsync(string kind, BalanceAdjustmentInput input, CancellationToken ct = default);

    Task<IReadOnlyList<BalanceIssue>> GetBalanceChecksAsync(CancellationToken ct = default);
    Task<ReopenTarget> GetReopenTargetAsync(string kind, int id, DateOnly date, CancellationToken ct = default);
    Task ReopenAsync(ReopenInput input, CancellationToken ct = default);

    Task<(byte[] Bytes, string FileName)> DownloadExcelAsync(string path, CancellationToken ct = default);
}
