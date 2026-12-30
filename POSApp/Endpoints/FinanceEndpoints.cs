using POSApp.Shared.DTOs;
using POSApp.Shared.Enums;
using POSApp.Services;

namespace POSApp.Endpoints;

public static class FinanceEndpoints
{
    public static RouteGroupBuilder MapFinanceEndpoints(this RouteGroupBuilder group)
    {
        group.AddEndpointFilter<StoreRequestFilter>();
        group.MapGet("/report.xlsx", ExportMonthRangeExcelAsync).RequireAuthorization(AppPolicies.ViewFinancialReports);
        group.MapGet("/month-range.xlsx", ExportMonthRangeExcelAsync).RequireAuthorization(AppPolicies.ViewFinancialReports);
        group.MapGet("/summary.xlsx", ExportClosingExcelAsync).RequireAuthorization(AppPolicies.ViewFinancialReports);
        group.MapGet("/closing.xlsx", ExportClosingExcelAsync).RequireAuthorization(AppPolicies.ViewFinancialReports);
        group.MapGet("/cash-drawer/expected-at", GetHistoricalExpectedCashAsync).RequireAuthorization(AppPolicies.ManageDrawer);
        group.MapGet("/cash-drawer", GetCashDrawerAsync).RequireAuthorization(AppPolicies.ManageDrawer);
        group.MapPost("/cash-drawer/open", OpenCashDrawerAsync).RequireAuthorization(AppPolicies.ManageDrawer);
        group.MapPost("/cash-drawer/count", SubmitCashCountAsync).RequireAuthorization(AppPolicies.ManageDrawer);
        group.MapPost("/cash-drawer/close", CloseCashDrawerAsync).RequireAuthorization(AppPolicies.ManageDrawer);
        group.MapPost("/cash-drawer/transfer", TransferCashAsync).RequireAuthorization(AppPolicies.ManageDrawer);
        group.MapPost("/cash-drawer/adjust", AdjustCashAsync).RequireAuthorization(AppPolicies.ManageDrawer);
        group.MapPost("/cash-drawer/accept-variance", AcceptVarianceAsync).RequireAuthorization(AppPolicies.ManageDrawer);
        group.MapDelete("/cash-drawer/counts/{id:int}", DeleteCashCountAsync).RequireAuthorization(AppPolicies.ManageDrawer);
        group.MapPost("/cash-drawer/assign", AssignCashDrawerAsync).RequireAuthorization(AppPolicies.ManageDrawer);

        group.MapGet("/summary", GetSummaryAsync).RequireAuthorization(AppPolicies.ViewFinancialReports);
        group.MapGet("/month-range", GetMonthRangeAsync).RequireAuthorization(AppPolicies.ViewFinancialReports);
        group.MapGet("/overview", GetOverviewAsync).RequireAuthorization(AppPolicies.ViewFinancialReports);

        group.MapGet("/bank", GetBankAsync).RequireAuthorization(AppPolicies.ManageDebtAndBanking);
        group.MapPost("/bank", SaveBankAsync).RequireAuthorization(AppPolicies.ManageDebtAndBanking);

        group.MapGet("/debts", GetDebtsAsync).RequireAuthorization(AppPolicies.ManageDebtAndBanking);
        group.MapPost("/debts/lenders", AddLenderAsync).RequireAuthorization(AppPolicies.ManageDebtAndBanking);
        group.MapPost("/debts/payments", PostDebtPaymentAsync).RequireAuthorization(AppPolicies.ManageDebtAndBanking);

        group.MapGet("/payroll", GetPayrollBoardAsync).RequireAuthorization(AppPolicies.ManagePayroll);
        group.MapPost("/employees", SaveEmployeeAsync).RequireAuthorization(AppPolicies.ManagePayroll);
        group.MapPost("/employees/salaries", CreateSalaryAsync).RequireAuthorization(AppPolicies.ManagePayroll);
        group.MapPost("/payroll", AddPayrollAsync).RequireAuthorization(AppPolicies.ManagePayroll);

        group.MapGet("/accounts/{kind}", GetPartyAccountsAsync).RequireAuthorization(AppPolicies.ManageParties);
        group.MapPost("/accounts/{kind}/adjust", AdjustPartyAccountAsync).RequireAuthorization(AppPolicies.ManageParties);

        group.MapGet("/balance-checks", GetBalanceChecksAsync).RequireAuthorization(AppPolicies.ManageUsers);
        group.MapGet("/reopen", GetReopenTargetAsync).RequireAuthorization(AppPolicies.ManageUsers);
        group.MapPost("/reopen", ReopenAsync).RequireAuthorization(AppPolicies.ManageUsers);
        return group;
    }

    public static async Task<IResult> CloseCashDrawerAsync(
        CloseCashInput input,
        HttpContext context,
        CashDrawerService drawerService)
    {
        await drawerService.CloseAsync(context.User, input, context.RequestAborted);
        return Results.NoContent();
    }

    public static async Task<IResult> TransferCashAsync(
        CashTransferInput input,
        HttpContext context,
        CashDrawerService drawerService)
    {
        await drawerService.TransferAsync(context.User, input, context.RequestAborted);
        return Results.NoContent();
    }

    public static async Task<IResult> AdjustCashAsync(
        CashAdjustmentInput input,
        HttpContext context,
        CashDrawerService drawerService)
    {
        await drawerService.AdjustAsync(context.User, input, context.RequestAborted);
        return Results.NoContent();
    }

    public static async Task<IResult> AcceptVarianceAsync(
        AcceptVarianceInput input,
        HttpContext context,
        CashDrawerService drawerService)
    {
        await drawerService.AcceptVarianceAsync(context.User, input, context.RequestAborted);
        return Results.NoContent();
    }

    public static async Task<IResult> DeleteCashCountAsync(
        int id,
        HttpContext context,
        CashDrawerService drawerService)
    {
        await drawerService.DeleteCountAsync(context.User, id, context.RequestAborted);
        return Results.NoContent();
    }

    public static async Task<IResult> AssignCashDrawerAsync(
        AssignCashDrawerInput input,
        HttpContext context,
        CashDrawerService drawerService)
    {
        await drawerService.AssignAsync(context.User, input, context.RequestAborted);
        return Results.NoContent();
    }

    public static Task<ClosingTotals> GetSummaryAsync(
        DateOnly? date,
        string? period,
        int? locationId,
        bool? includeForecast,
        HttpContext context,
        ClosingService closings,
        IConfiguration configuration)
    {
        var effectiveDate = date ?? AccountingCalendar.Today(configuration);
        var kind = string.Equals(period, "month", StringComparison.OrdinalIgnoreCase)
            ? ClosingKind.Month
            : ClosingKind.Day;
        return closings.ReadAsync(
            context.User,
            effectiveDate,
            kind,
            context.RequestAborted,
            locationId,
            includeForecast ?? true);
    }

    public static async Task<IResult> GetMonthRangeAsync(
        string from,
        string to,
        int? locationId,
        HttpContext context,
        ClosingService closings)
    {
        if (!FinancialMonthRange.TryParseMonth(from, out var first) || !FinancialMonthRange.TryParseMonth(to, out var last))
        {
            return Results.BadRequest(new InventoryApiError("Enter both months in the YYYY-MM format."));
        }
        var data = await closings.ReadMonthRangeAsync(context.User, first, last, locationId, context.RequestAborted);
        return Results.Ok(data);
    }

    public static Task<DayOverview> GetOverviewAsync(
        HttpContext context,
        ClosingService closings) =>
        closings.OverviewAsync(context.User, context.RequestAborted);

    public static Task<BankPage> GetBankAsync(
        HttpContext context,
        BankService bankService) =>
        bankService.ReadAsync(context.User, context.RequestAborted);

    public static async Task<IResult> SaveBankAsync(
        BankInput input,
        HttpContext context,
        BankService bankService)
    {
        await bankService.SaveAsync(context.User, input, context.RequestAborted);
        return Results.NoContent();
    }

    public static Task<DebtPage> GetDebtsAsync(
        int? lenderId,
        int? page,
        int? pageSize,
        int? historyPage,
        DateOnly? date,
        HttpContext context,
        DebtService debtService) =>
        debtService.ReadAsync(
            context.User,
            lenderId,
            context.RequestAborted,
            page,
            Math.Clamp(pageSize ?? 30, 1, 250),
            historyPage,
            date);

    public static Task<int> AddLenderAsync(
        LenderInput input,
        HttpContext context,
        DebtService debtService) =>
        debtService.AddLenderAsync(context.User, input, context.RequestAborted);

    public static Task<int> PostDebtPaymentAsync(
        DebtPaymentInput input,
        HttpContext context,
        DebtService debtService) =>
        debtService.PostAsync(context.User, input, context.RequestAborted);

    public static async Task<PayrollBoardData> GetPayrollBoardAsync(
        string? period,
        DateOnly? start,
        DateOnly? end,
        DateOnly? month,
        int? page,
        int? pageSize,
        string? search,
        HttpContext context,
        FinanceService financeService,
        EmployeeService employeeService,
        IConfiguration configuration)
    {
        var today = AccountingCalendar.Today(configuration);
        var targetMonth = month ?? new DateOnly(today.Year, today.Month, 1);
        var effectivePage = Math.Max(1, page ?? 1);
        var effectivePageSize = Math.Clamp(pageSize ?? 30, 1, 250);
        var finance = await financeService.ReadAsync(
            context.User,
            period ?? "month",
            start,
            end,
            effectivePage,
            context.RequestAborted,
            payrollMonth: targetMonth,
            payrollOnly: true);
        var setup = await employeeService.ReadAsync(
            context.User,
            targetMonth,
            context.RequestAborted,
            effectivePage,
            effectivePageSize,
            search);
        return new PayrollBoardData(finance, setup);
    }

    public static Task<int> SaveEmployeeAsync(
        EmployeeInput input,
        HttpContext context,
        EmployeeService employeeService) =>
        employeeService.SaveAsync(context.User, input, context.RequestAborted);

    public static async Task<IResult> CreateSalaryAsync(
        SalaryInput input,
        HttpContext context,
        EmployeeService employeeService)
    {
        await employeeService.CreateSalaryAsync(context.User, input, context.RequestAborted);
        return Results.NoContent();
    }

    public static Task<int> AddPayrollAsync(
        PayrollInput input,
        HttpContext context,
        FinanceService financeService) =>
        financeService.AddPayrollAsync(context.User, input, context.RequestAborted);

    public static async Task<IResult> GetPartyAccountsAsync(
        string kind,
        int? partyId,
        int? page,
        int? pageSize,
        int? historyPage,
        HttpContext context,
        PartyAccountService partyAccounts)
    {
        if (!TryParsePartyKind(kind, out var suppliers))
        {
            return Results.BadRequest(new InventoryApiError("Choose either customers or suppliers."));
        }
        var data = await partyAccounts.ReadAsync(
            context.User,
            suppliers,
            partyId,
            context.RequestAborted,
            page,
            Math.Clamp(pageSize ?? 30, 1, 250),
            historyPage);
        return Results.Ok(data);
    }

    public static async Task<IResult> AdjustPartyAccountAsync(
        string kind,
        BalanceAdjustmentInput input,
        HttpContext context,
        PartyAccountService partyAccounts)
    {
        if (!TryParsePartyKind(kind, out var suppliers))
        {
            return Results.BadRequest(new InventoryApiError("Choose either customers or suppliers."));
        }
        await partyAccounts.ChangeAsync(context.User, suppliers, input, context.RequestAborted);
        return Results.NoContent();
    }

    public static Task<IReadOnlyList<BalanceIssue>> GetBalanceChecksAsync(
        HttpContext context,
        BalanceIntegrityService balanceIntegrity) =>
        balanceIntegrity.ReadAsync(context.User, context.RequestAborted);

    public static Task<ReopenTarget> GetReopenTargetAsync(
        string kind,
        int id,
        DateOnly date,
        HttpContext context,
        ClosureService closures) =>
        closures.ReadAsync(context.User, kind, id, date, context.RequestAborted);

    public static async Task<IResult> ReopenAsync(
        ReopenInput input,
        HttpContext context,
        ClosureService closures)
    {
        await closures.ReopenAsync(context.User, input, context.RequestAborted);
        return Results.NoContent();
    }

    private static bool TryParsePartyKind(string kind, out bool suppliers)
    {
        if (string.Equals(kind, "suppliers", StringComparison.OrdinalIgnoreCase)
            || string.Equals(kind, "supplier", StringComparison.OrdinalIgnoreCase))
        {
            suppliers = true;
            return true;
        }
        if (string.Equals(kind, "customers", StringComparison.OrdinalIgnoreCase)
            || string.Equals(kind, "customer", StringComparison.OrdinalIgnoreCase))
        {
            suppliers = false;
            return true;
        }
        suppliers = false;
        return false;
    }

    public static Task<CashDrawerPage> GetCashDrawerAsync(
        int? sessionId,
        int? movementPage,
        int? sessionPage,
        int? pageSize,
        HttpContext context,
        CashDrawerService drawerService) =>
        drawerService.ReadAsync(
            context.User,
            sessionId,
            context.RequestAborted,
            movementPage: Math.Max(1, movementPage ?? 1),
            sessionPage: Math.Max(1, sessionPage ?? 1),
            pageSize: Math.Clamp(pageSize ?? 30, 1, 250));

    public static Task<int> OpenCashDrawerAsync(
        OpenCashInput input,
        HttpContext context,
        CashDrawerService drawerService) =>
        drawerService.OpenAsync(context.User, input, context.RequestAborted);

    public static Task<int> SubmitCashCountAsync(
        CashCountInput input,
        HttpContext context,
        CashDrawerService drawerService) =>
        drawerService.SubmitCountAsync(context.User, input, context.RequestAborted);

    public static async Task<IResult> GetHistoricalExpectedCashAsync(
        int? locationId, string asOf, HttpContext context, CashDrawerService drawerService, IConfiguration config)
    {
        if (string.IsNullOrWhiteSpace(asOf))
        {
            return Results.BadRequest(new { error = "asOf timestamp is required." });
        }

        DateTimeOffset targetTime;
        var zone = AccountingCalendar.Zone(config);

        if (DateTimeOffset.TryParse(asOf, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsedOffset))
        {
            if (!asOf.Contains('+') && !asOf.EndsWith("Z", StringComparison.OrdinalIgnoreCase) && !(asOf.Length > 19 && (asOf[19] == '-' || asOf[19] == '+')))
            {
                var dt = DateTime.Parse(asOf, System.Globalization.CultureInfo.InvariantCulture);
                var offset = zone.GetUtcOffset(dt);
                targetTime = new DateTimeOffset(dt, offset);
            }
            else
            {
                targetTime = parsedOffset;
            }
        }
        else if (DateTime.TryParse(asOf, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var parsedDt))
        {
            var offset = zone.GetUtcOffset(parsedDt);
            targetTime = new DateTimeOffset(parsedDt, offset);
        }
        else
        {
            return Results.BadRequest(new { error = "Invalid date/time format." });
        }

        var expected = await drawerService.GetExpectedAtAsync(context.User, locationId ?? 0, targetTime, context.RequestAborted);
        return Results.Ok(new { expectedCash = expected });
    }

    public static async Task<IResult> ExportMonthRangeExcelAsync(
        string from, string to, int? locationId, HttpContext context, ClosingService closings, IConfiguration configuration)
    {
        if (!FinancialMonthRange.TryParseMonth(from, out var first) || !FinancialMonthRange.TryParseMonth(to, out var last))
        {
            return Results.BadRequest(new { error = "Enter both months in the YYYY-MM format." });
        }
        var data = await closings.ReadMonthRangeAsync(context.User, first, last, locationId, context.RequestAborted);
        var bytes = FinanceExportService.GenerateMonthRangeExcel(data, configuration["CurrencyCode"] ?? "BDT");
        return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"Finance_Report_{first:yyyy-MM}_to_{last:yyyy-MM}.xlsx");
    }

    public static async Task<IResult> ExportClosingExcelAsync(
        DateOnly date, string? period, int? locationId, HttpContext context, ClosingService closings, AppSettingsService appSettings, IConfiguration configuration)
    {
        var kind = period == "month" ? ClosingKind.Month : ClosingKind.Day;
        var settings = await appSettings.GetAsync(context.RequestAborted);
        var data = await closings.ReadAsync(context.User, date, kind, context.RequestAborted, locationId);
        var currency = configuration["CurrencyCode"] ?? "BDT";
        var storeName = configuration["StoreName"] ?? "RetailPOS";
        var bytes = kind == ClosingKind.Month
            ? FinanceExportService.GenerateMonthExcel(data, currency, storeName, settings.OnlineDeliveryEnabled)
            : FinanceExportService.GenerateDayExcel(data, currency, storeName, settings.OnlineDeliveryEnabled);
        var locationSuffix = data.SelectedLocationName != null
            ? $"_{NameNormalization.Normalize(data.SelectedLocationName).Replace(' ', '_')}"
            : "";
        var storePrefix = storeName.Replace(" ", "");
        var filename = $"{storePrefix}_Finance_{kind}_{date:yyyy-MM-dd}{locationSuffix}.xlsx";
        return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", filename);
    }
}
