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
        return group;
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
