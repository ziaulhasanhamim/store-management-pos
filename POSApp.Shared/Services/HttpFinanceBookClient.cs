using POSApp.Shared.DTOs;

namespace POSApp.Shared.Services;

public sealed class HttpFinanceBookClient(HttpReceivingClient http) : IFinanceBookClient
{
    public Task<ClosingTotals> GetSummaryAsync(
        DateOnly? date = null,
        string? period = null,
        int? locationId = null,
        bool includeForecast = true,
        CancellationToken ct = default)
    {
        var query = new List<string> { $"includeForecast={(includeForecast ? "true" : "false")}" };
        if (date.HasValue) query.Add($"date={date.Value:yyyy-MM-dd}");
        if (!string.IsNullOrWhiteSpace(period)) query.Add($"period={Uri.EscapeDataString(period)}");
        if (locationId.HasValue) query.Add($"locationId={locationId.Value}");
        return http.ReadAsync<ClosingTotals>("api/finance/summary?" + string.Join("&", query), ct);
    }

    public Task<FinancialMonthRange> GetMonthRangeAsync(
        string from,
        string to,
        int? locationId = null,
        CancellationToken ct = default)
    {
        var query = new List<string>
        {
            $"from={Uri.EscapeDataString(from)}",
            $"to={Uri.EscapeDataString(to)}"
        };
        if (locationId.HasValue) query.Add($"locationId={locationId.Value}");
        return http.ReadAsync<FinancialMonthRange>("api/finance/month-range?" + string.Join("&", query), ct);
    }

    public Task<DayOverview> GetOverviewAsync(CancellationToken ct = default) =>
        http.ReadAsync<DayOverview>("api/finance/overview", ct);

    public Task<BankPage> GetBankAsync(CancellationToken ct = default) =>
        http.ReadAsync<BankPage>("api/finance/bank", ct);

    public Task SaveBankAsync(BankInput input, CancellationToken ct = default) =>
        http.WriteNoContentAsync("api/finance/bank", input, HttpMethod.Post, "api/auth/antiforgery");

    public Task<DebtPage> GetDebtsAsync(
        int? lenderId = null,
        int? page = null,
        int pageSize = 30,
        int? historyPage = null,
        DateOnly? date = null,
        CancellationToken ct = default)
    {
        var query = new List<string> { $"pageSize={pageSize}" };
        if (lenderId.HasValue) query.Add($"lenderId={lenderId.Value}");
        if (page.HasValue) query.Add($"page={page.Value}");
        if (historyPage.HasValue) query.Add($"historyPage={historyPage.Value}");
        if (date.HasValue) query.Add($"date={date.Value:yyyy-MM-dd}");
        return http.ReadAsync<DebtPage>("api/finance/debts?" + string.Join("&", query), ct);
    }

    public Task<int> AddLenderAsync(LenderInput input, CancellationToken ct = default) =>
        http.WriteAsync<LenderInput, int>("api/finance/debts/lenders", input, "api/auth/antiforgery");

    public Task<int> PostDebtPaymentAsync(DebtPaymentInput input, CancellationToken ct = default) =>
        http.WriteAsync<DebtPaymentInput, int>("api/finance/debts/payments", input, "api/auth/antiforgery");

    public Task<PayrollBoardData> GetPayrollBoardAsync(
        string? period = null,
        DateOnly? start = null,
        DateOnly? end = null,
        DateOnly? month = null,
        int page = 1,
        int pageSize = 30,
        string? search = null,
        CancellationToken ct = default)
    {
        var query = new List<string> { $"page={page}", $"pageSize={pageSize}" };
        if (!string.IsNullOrWhiteSpace(period)) query.Add($"period={Uri.EscapeDataString(period)}");
        if (start.HasValue) query.Add($"start={start.Value:yyyy-MM-dd}");
        if (end.HasValue) query.Add($"end={end.Value:yyyy-MM-dd}");
        if (month.HasValue) query.Add($"month={month.Value:yyyy-MM-dd}");
        if (!string.IsNullOrWhiteSpace(search)) query.Add($"search={Uri.EscapeDataString(search)}");
        return http.ReadAsync<PayrollBoardData>("api/finance/payroll?" + string.Join("&", query), ct);
    }

    public Task<int> SaveEmployeeAsync(EmployeeInput input, CancellationToken ct = default) =>
        http.WriteAsync<EmployeeInput, int>("api/finance/employees", input, "api/auth/antiforgery");

    public Task CreateSalaryAsync(SalaryInput input, CancellationToken ct = default) =>
        http.WriteNoContentAsync("api/finance/employees/salaries", input, HttpMethod.Post, "api/auth/antiforgery");

    public Task<int> AddPayrollAsync(PayrollInput input, CancellationToken ct = default) =>
        http.WriteAsync<PayrollInput, int>("api/finance/payroll", input, "api/auth/antiforgery");

    public Task<PartyPage> GetPartyAccountsAsync(
        string kind,
        int? partyId = null,
        int? page = null,
        int pageSize = 30,
        int? historyPage = null,
        CancellationToken ct = default)
    {
        var query = new List<string> { $"pageSize={pageSize}" };
        if (partyId.HasValue) query.Add($"partyId={partyId.Value}");
        if (page.HasValue) query.Add($"page={page.Value}");
        if (historyPage.HasValue) query.Add($"historyPage={historyPage.Value}");
        return http.ReadAsync<PartyPage>($"api/finance/accounts/{Uri.EscapeDataString(kind)}?" + string.Join("&", query), ct);
    }

    public Task AdjustPartyAccountAsync(string kind, BalanceAdjustmentInput input, CancellationToken ct = default) =>
        http.WriteNoContentAsync($"api/finance/accounts/{Uri.EscapeDataString(kind)}/adjust", input, HttpMethod.Post, "api/auth/antiforgery");

    public Task<IReadOnlyList<BalanceIssue>> GetBalanceChecksAsync(CancellationToken ct = default) =>
        http.ReadAsync<IReadOnlyList<BalanceIssue>>("api/finance/balance-checks", ct);

    public Task<ReopenTarget> GetReopenTargetAsync(string kind, int id, DateOnly date, CancellationToken ct = default) =>
        http.ReadAsync<ReopenTarget>($"api/finance/reopen?kind={Uri.EscapeDataString(kind)}&id={id}&date={date:yyyy-MM-dd}", ct);

    public Task ReopenAsync(ReopenInput input, CancellationToken ct = default) =>
        http.WriteNoContentAsync("api/finance/reopen", input, HttpMethod.Post, "api/auth/antiforgery");

    public Task<(byte[] Bytes, string FileName)> DownloadExcelAsync(string path, CancellationToken ct = default) =>
        http.ReadBytesAsync(path, ct);
}
