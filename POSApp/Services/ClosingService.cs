using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using POSApp.Client.DTOs;
using POSApp.Client.Enums;
using POSApp.Client.Security;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using POSApp.Security;

namespace POSApp.Services;

public class ClosingService(IServiceScopeFactory scopes, IConfiguration configuration, HybridCache? cache = null)
{
    public Task<DateOnly> SelectedAsync(ClaimsPrincipal actor, CancellationToken ct = default) =>
        Task.FromResult(AccountingCalendar.Today(configuration));

    private static async Task RequireReportOrSalesAccessAsync(AppDbContext db, ClaimsPrincipal actor, CancellationToken ct)
    {
        if (actor.Identity?.IsAuthenticated != true ||
            !int.TryParse(actor.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
        {
            throw new UnauthorizedAccessException("Your account no longer has access to this operation.");
        }

        var roles = await db.UserRoles.AsNoTracking()
            .Where(ur => ur.UserId == userId)
            .Join(db.Roles, ur => ur.RoleId, r => r.Id, (ur, r) => r.Name!)
            .Where(name => name != null)
            .ToArrayAsync(ct);

        if (roles.Length == 0 ||
            (!await RolePermissionService.HasPolicyForRolesAsync(db, roles, AppPolicies.ViewFinancialReports, ct)
             && !await RolePermissionService.HasPolicyForRolesAsync(db, roles, AppRoles.SalesAssociate, ct)))
        {
            throw new UnauthorizedAccessException("Your account no longer has access to this operation.");
        }
    }

    public async Task<IReadOnlyList<StockLocationOption>> LocationsAsync(ClaimsPrincipal actor, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await RequireReportOrSalesAccessAsync(db, actor, ct);
        return await db.StockLocations.AsNoTracking()
            .Where(l => !l.IsDeleted)
            .OrderBy(l => l.Name)
            .Select(l => new StockLocationOption(l.Id, l.Name))
            .ToArrayAsync(ct);
    }

    public async Task<DayOverview> OverviewAsync(ClaimsPrincipal actor, CancellationToken ct = default)
    {
        return await StoreOperation.RunAsync<DayOverview>(async () =>
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var actorId = await StoreAccess.RequireAsync(db, actor, AppPolicies.ViewFinancialReports, ct);
            var today = AccountingCalendar.Today(configuration);
            var from = Utc(today);
            var through = Utc(today.AddDays(1));
            var opening = await db.CashDrawers.Select(d => (decimal?)d.CurrentCash).SumAsync(ct) ?? 0m;
            var cash = await db.CashMovements.Where(move => move.OccurredAt >= from && move.OccurredAt < through && move.CashTransferId == null && move.ReversesMovementId == null
                    && !db.CashMovements.Any(reverse => reverse.ReversesMovementId == move.Id))
                .GroupBy(move => 1).Select(group => new
                {
                    In = group.Sum(move => move.Amount > 0 ? move.Amount : 0),
                    Out = -group.Sum(move => move.Amount < 0 ? move.Amount : 0)
                }).SingleOrDefaultAsync(ct);
            var cashIn = cash?.In ?? 0;
            var cashOut = cash?.Out ?? 0;
            return new(today, opening, cashIn, cashOut, opening + cashIn - cashOut, null, null);
        }, ct);
    }

    public Task SelectAsync(ClaimsPrincipal actor, DateOnly date, CancellationToken ct = default, decimal? openingCash = null)
    {
        // Continuous timeline: days are always continuous, no explicit day opening required.
        return Task.CompletedTask;
    }

    public Task DeleteWorkingDayAsync(ClaimsPrincipal actor, DateOnly date, CancellationToken ct = default)
    {
        // Continuous timeline: working day concept is removed.
        return Task.CompletedTask;
    }

    public async Task<ClosingTotals> ReadAsync(ClaimsPrincipal actor, DateOnly date, ClosingKind kind, CancellationToken ct = default, int? locationId = null, bool includeForecast = true)
    {
        return await StoreOperation.RunAsync<ClosingTotals>(async () =>
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await RequireReportOrSalesAccessAsync(db, actor, ct);

            if (date == default || !Enum.IsDefined(kind))
            {
                date = AccountingCalendar.Today(configuration);
            }

            var availableLocations = await db.StockLocations.AsNoTracking()
                .Where(l => !l.IsDeleted)
                .OrderBy(l => l.Name)
                .Select(l => new StockLocationOption(l.Id, l.Name))
                .ToArrayAsync(ct);
            var selectedLocationName = availableLocations.FirstOrDefault(l => l.Id == locationId)?.Name;

            var normalized = Normalize(date, kind);
            var from = Utc(normalized);
            var through = Utc(End(normalized, kind).AddDays(1));

            var drawers = await db.CashDrawers.AsNoTracking()
                .Where(d => locationId == null || d.StockLocationId == locationId.Value)
                .ToArrayAsync(ct);

            var opening = await CashDrawerService.CalculateTotalLiveBalanceAsync(db, drawers, from, ct, configuration);

            var appSettings = await AppSettingsService.ReadAsync(db, configuration, ct);
            var includeDelivery = appSettings.OnlineDeliveryEnabled;

            var totals = await BuildAsync(db, normalized, kind, opening, null, ct, locationId, includeDelivery);

            var dayBreakdown = (kind == ClosingKind.Day && locationId == null)
                ? await MonthlyFinanceBuilder.BuildLocationBreakdownAsync(db, from, through, ct, normalized, normalized, includeDelivery)
                : totals.Monthly?.LocationBreakdown ?? [];

            return totals with
            {
                SelectedLocationId = locationId,
                SelectedLocationName = selectedLocationName,
                AvailableLocations = availableLocations,
                LocationBreakdown = dayBreakdown,
                Locations = kind == ClosingKind.Day ? await LocationClosingsAsync(db, normalized, ct, locationId) : [],
                Daily = kind == ClosingKind.Day ? await DailyFinanceBuilder.BuildAsync(db, configuration, normalized, ct, locationId, includeDelivery) : null,
                Monthly = kind == ClosingKind.Month ? await MonthlyFinanceBuilder.BuildAsync(db, configuration, totals, ct, locationId, includeDelivery, includeForecast: includeForecast, cache: cache) : null,
                DayOpened = true,
                OpeningLocked = false,
                IsWorkingDay = true
            };
        }, ct);
    }

    public async Task<MonthlyProjectionSummary?> LoadForecastAsync(
        ClaimsPrincipal actor,
        DateOnly monthStart,
        int? locationId,
        bool includeDelivery,
        decimal stockVariance,
        decimal cashVariance,
        CancellationToken ct = default)
    {
        return await StoreOperation.RunAsync<MonthlyProjectionSummary?>(async () =>
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await RequireReportOrSalesAccessAsync(db, actor, ct);
            return await MonthlyForecastLoader.LoadAsync(
                db,
                configuration,
                monthStart,
                AccountingCalendar.Today(configuration),
                locationId,
                includeDelivery,
                ct,
                stockVariance: stockVariance,
                cashVariance: cashVariance,
                cache: cache);
        }, ct);
    }

    public async Task<FinancialMonthRange> ReadMonthRangeAsync(ClaimsPrincipal actor, DateOnly first, DateOnly last,
        int? locationId = null, CancellationToken ct = default)
    {
        first = new DateOnly(first.Year, first.Month, 1);
        last = new DateOnly(last.Year, last.Month, 1);
        var monthCount = (last.Year - first.Year) * 12 + last.Month - first.Month + 1;
        if (first.Year < 3 || last.Year >= 9999 || monthCount is < 1 or > 36)
        {
            throw new ValidationException("Choose a month range in chronological order, up to 36 months.");
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppPolicies.ViewFinancialReports, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, ct);
        var settings = await AppSettingsService.ReadAsync(db, configuration, ct);
        var today = AccountingCalendar.Today(configuration);
        var currentMonth = new DateOnly(today.Year, today.Month, 1);
        var end = last.AddMonths(1).AddDays(-1);
        var actualEnd = end <= today ? end : today;
        var locationName = locationId is int id
            ? await db.StockLocations.AsNoTracking().Where(l => l.Id == id && !l.IsDeleted)
                .Select(l => l.Name).SingleOrDefaultAsync(ct)
                ?? throw new ValidationException("Choose an existing stock location.")
            : "All locations";

        if (first > actualEnd)
        {
            return new(first, last, today, locationId, locationName, [], null, new(), settings.OnlineDeliveryEnabled);
        }

        var from = Utc(first);
        var through = Utc(actualEnd.AddDays(1));
        var drawers = await db.CashDrawers.AsNoTracking()
            .Where(drawer => locationId == null || drawer.StockLocationId == locationId).ToArrayAsync(ct);
        var openingCash = await CashDrawerService.CalculateTotalLiveBalanceAsync(db, drawers, from, ct, configuration);

        var totals = await BuildAsync(db, first, ClosingKind.Month, openingCash, null, ct,
            locationId, settings.OnlineDeliveryEnabled, actualEnd);
        var details = await MonthlyFinanceBuilder.BuildAsync(db, configuration, totals, ct, locationId,
            settings.OnlineDeliveryEnabled, includeForecast: false);
        var (openingBank, closingBank) = await FinanceReportReader.BankBalancesAsync(db, first, actualEnd, from, through, ct);
        details = details with
        {
            OpeningAssets = details.OpeningAssets with { Bank = openingBank },
            ClosingAssets = details.ClosingAssets with { Cash = totals.ClosingCash, Bank = closingBank }
        };
        var byMonth = details.Days.ToLookup(day => new DateOnly(day.Date.Year, day.Date.Month, 1));
        var months = Enumerable.Range(0, monthCount).Select(first.AddMonths)
            .Where(month => month <= actualEnd)
            .Select(month => new FinancialMonthRow(month, FinancialMonthValues.FromDays(byMonth[month]))).ToArray();
        var activity = await FinanceReportReader.ReadAsync(db, configuration, first, actualEnd, locationId, settings.OnlineDeliveryEnabled, ct);
        await transaction.CommitAsync(ct);
        return new(first, last, today, locationId, locationName, months, details, activity, settings.OnlineDeliveryEnabled);
    }

    public Task SaveAsync(ClaimsPrincipal actor, ClosingInput input, bool close, CancellationToken ct = default)
    {
        // Continuous timeline: manual day/month locking is eliminated.
        return Task.CompletedTask;
    }

    private async Task<ClosingTotals> BuildAsync(
        AppDbContext db, DateOnly start, ClosingKind kind, decimal openingCash, string? notes, CancellationToken ct, int? locationId = null, bool includeDelivery = true, DateOnly? endDate = null)
    {
        var end = endDate ?? End(start, kind);
        var from = Utc(start);
        var through = Utc(end.AddDays(1));

        var cash = await db.CashMovements.AsNoTracking().Where(move => move.OccurredAt >= from && move.OccurredAt < through
                && move.CashTransferId == null
                && move.ReversesMovementId == null && !db.CashMovements.Any(reverse => reverse.ReversesMovementId == move.Id)
                && (locationId == null || (move.CashDrawer != null && move.CashDrawer.StockLocationId == locationId.Value) || (move.CashSession != null && move.CashSession.StockLocationId == locationId.Value)))
            .GroupBy(move => new { move.Kind, IsCollection = move.Payment != null && move.Payment.SaleId == null })
            .Select(group => new
            {
                group.Key.Kind,
                group.Key.IsCollection,
                Amount = group.Sum(move => move.Amount),
                In = group.Sum(move => move.Amount > 0 ? move.Amount : 0m),
                Out = -group.Sum(move => move.Amount < 0 ? move.Amount : 0m)
            })
            .ToArrayAsync(ct);

        var bank = locationId == null
            ? await db.BankMovements.AsNoTracking().Where(move => move.OccurredAt >= from && move.OccurredAt < through
                    && move.Kind != CashMovementKind.OpeningBalance && move.ReversesMovementId == null
                    && !db.BankMovements.Any(reverse => reverse.ReversesMovementId == move.Id))
                .GroupBy(move => new { move.Kind, IsCollection = move.Payment != null && move.Payment.SaleId == null })
                .Select(group => new
                {
                    group.Key.Kind,
                    group.Key.IsCollection,
                    Amount = group.Sum(move => move.Amount),
                    In = group.Sum(move => move.Amount > 0 ? move.Amount : 0m),
                    Out = -group.Sum(move => move.Amount < 0 ? move.Amount : 0m)
                })
                .ToArrayAsync(ct)
            : [];

        var account = await db.BankAccounts.AsNoTracking().SingleOrDefaultAsync(a => a.Code == "MAIN", ct);
        var bankOpening = (account?.OpeningDate <= end ? account.OpeningBalance : 0)
            + (await db.BankMovements.Where(move => move.OccurredAt < from && move.Kind != CashMovementKind.OpeningBalance)
                .Select(move => (decimal?)move.Amount).SumAsync(ct) ?? 0);

        var saleTotals = await db.Sales.AsNoTracking()
            .Where(sale => !sale.IsDeleted && sale.Status == SaleStatus.Completed && sale.SoldAt >= from && sale.SoldAt < through
                && (locationId == null || sale.StockLocationId == locationId.Value))
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Revenue = g.Sum(sale => sale.TotalAmount - sale.DeliveryCharge),
                Delivery = g.Sum(sale => sale.DeliveryCharge)
            })
            .SingleOrDefaultAsync(ct);
        var revenue = saleTotals?.Revenue ?? 0m;
        var deliveryIncome = includeDelivery ? (saleTotals?.Delivery ?? 0m) : 0m;
        var deliveryFines = includeDelivery
            ? (await db.Sales.AsNoTracking().Where(sale => !sale.IsDeleted && sale.Status == SaleStatus.DeliveryReturned
                    && sale.DeliveryReturnFine > 0
                    && (sale.DeliveryReturnedAt ?? sale.SoldAt) >= from && (sale.DeliveryReturnedAt ?? sale.SoldAt) < through
                    && (locationId == null || sale.StockLocationId == locationId.Value))
                .Select(sale => (decimal?)sale.DeliveryReturnFine).SumAsync(ct) ?? 0m)
            : 0m;

        var cogs = await db.SaleItems.AsNoTracking().Where(item => !item.Sale!.IsDeleted && item.Sale.Status == SaleStatus.Completed
                && item.Sale.SoldAt >= from && item.Sale.SoldAt < through
                && (locationId == null || item.Sale.StockLocationId == locationId.Value))
            .Select(item => (decimal?)Math.Round(item.UnitCost * item.Quantity, 2))
            .SumAsync(ct) ?? 0m;

        var expenses = await db.Expenses.AsNoTracking().Where(expense => !expense.IsVoided && expense.OccurredAt >= from && expense.OccurredAt < through
                && (locationId == null || expense.StockLocationId == locationId.Value))
            .Select(expense => (decimal?)expense.Amount).SumAsync(ct) ?? 0;

        var payrollTotals = await db.PayrollEntries.AsNoTracking()
            .Where(entry => !entry.IsVoided && entry.OccurredAt >= from && entry.OccurredAt < through)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Salaries = g.Sum(entry => entry.PaidAmount),
                Advances = g.Where(entry => entry.AdvanceCreated > 0).Sum(entry => entry.AdvanceCreated)
            })
            .SingleOrDefaultAsync(ct);
        var salaries = payrollTotals?.Salaries ?? 0m;
        var advances = payrollTotals?.Advances ?? 0m;

        var purchaseTotal = await db.Purchases.AsNoTracking().Where(purchase => !purchase.IsDeleted && purchase.ReceivedAt >= from && purchase.ReceivedAt < through
                && (locationId == null || purchase.StockLocationId == locationId.Value))
            .Select(purchase => (decimal?)purchase.TotalAmount).SumAsync(ct) ?? 0;

        var unpostedSupplierPayments = await FinancePaymentReader.LegacySupplierPayments(db, from, through, locationId)
            .SumAsync(payment => payment.Amount, ct);

        var supplierPaidLedger = -(cash.Where(move => move.Kind == CashMovementKind.SupplierPayment).Sum(move => move.Amount)
            + bank.Where(move => move.Kind == CashMovementKind.SupplierPayment).Sum(move => move.Amount));

        var supplierPaid = supplierPaidLedger + unpostedSupplierPayments;

        var (supplierDue, customerDue) = await FinancePositionReader.DuesAtAsync(db, through, ct);
        var stockValue = await FinancePositionReader.StockValueAtAsync(db, through, ct, locationId);

        var variance = (await FinancePaymentReader.CashVariancesAsync(db, from, through, locationId, ct))
            .Sum(row => row.Amount);

        var drawers = await db.CashDrawers.AsNoTracking()
            .Where(d => locationId == null || d.StockLocationId == locationId.Value)
            .ToArrayAsync(ct);

        var now = DateTimeOffset.UtcNow;
        var effectiveEnd = through > now ? null : (DateTimeOffset?)through;
        var closingCash = await CashDrawerService.CalculateTotalLiveBalanceAsync(db, drawers, effectiveEnd, ct, configuration);

        var cashIn = cash.Sum(move => move.In);
        var cashOut = cash.Sum(move => move.Out);
        var bankIn = bank.Sum(move => move.In);
        var bankOut = bank.Sum(move => move.Out);

        var stockVariance = await FinanceReportReader.StockMovements(db, from, through, locationId)
            .Select(move => (decimal?)Math.Round(move.Quantity * move.UnitCost, 2))
            .SumAsync(ct) ?? 0m;

        var totals = new ClosingTotals(start, end, openingCash, bankOpening, cashIn, cashOut, bankIn, bankOut,
            closingCash, bankOpening + bankIn - bankOut, revenue, cogs, expenses, salaries,
            supplierPaid,
            -(cash.Where(move => move.Kind == CashMovementKind.Payroll).Sum(move => move.Amount)
                + bank.Where(move => move.Kind == CashMovementKind.Payroll).Sum(move => move.Amount)),
            supplierDue, customerDue, stockValue, null, notes)
        {
            OwnerContributions = cash.Where(move => move.Kind == CashMovementKind.OwnerContribution).Sum(move => move.Amount)
                + bank.Where(move => move.Kind == CashMovementKind.OwnerContribution).Sum(move => move.Amount),
            OwnerWithdrawals = -(cash.Where(move => move.Kind == CashMovementKind.OwnerWithdrawal).Sum(move => move.Amount)
                + bank.Where(move => move.Kind == CashMovementKind.OwnerWithdrawal).Sum(move => move.Amount)),
            SalesReceipts = cash.Where(move => move.Kind == CashMovementKind.Sale && !move.IsCollection).Sum(move => move.Amount)
                + bank.Where(move => move.Kind == CashMovementKind.Sale && !move.IsCollection).Sum(move => move.Amount),
            CustomerCollections = cash.Where(move => move.IsCollection).Sum(move => move.Amount)
                + bank.Where(move => move.IsCollection).Sum(move => move.Amount),
            DebtBorrowed = cash.Where(move => move.Kind == CashMovementKind.DebtBorrowing).Sum(move => move.Amount)
                + bank.Where(move => move.Kind == CashMovementKind.DebtBorrowing).Sum(move => move.Amount),
            DebtRepaid = -(cash.Where(move => move.Kind == CashMovementKind.DebtRepayment).Sum(move => move.Amount)
                + bank.Where(move => move.Kind == CashMovementKind.DebtRepayment).Sum(move => move.Amount)),
            OutstandingDebt = await DebtService.OutstandingBeforeAsync(db, end.AddDays(1), ct),
            PurchaseTotal = purchaseTotal,
            AdvancesPaid = advances,
            CashVariance = variance,
            DeliveryIncome = deliveryIncome,
            DeliveryFines = deliveryFines,
            StockVariance = stockVariance
        };

        return totals;
    }

    private async Task<IReadOnlyList<LocationCashClosing>> LocationClosingsAsync(
        AppDbContext db, DateOnly date, CancellationToken ct, int? locationId = null)
    {
        var from = Utc(date);
        var through = Utc(date.AddDays(1));
        var drawers = await db.CashDrawers.AsNoTracking()
            .Where(drawer => drawer.OpeningDate <= date && (locationId == null || drawer.StockLocationId == locationId.Value))
            .OrderBy(drawer => drawer.StockLocation!.Name)
            .Include(drawer => drawer.StockLocation)
            .ToArrayAsync(ct);
        var counts = await db.CashCounts.AsNoTracking()
            .Where(count => count.CountedAt >= from && count.CountedAt < through && !count.IsDeleted
                && (count.Status == CashCountStatus.Completed || count.Status == CashCountStatus.VarianceAccepted
                    || count.Status == CashCountStatus.PendingReview)
                && (locationId == null || count.StockLocationId == locationId.Value))
            .OrderByDescending(count => count.CountedAt).ThenByDescending(count => count.Id)
            .Select(count => new { count.CashDrawerId, count.Status, count.ExpectedCash, count.CountedCash, count.AcceptedVariance })
            .ToArrayAsync(ct);
        var sessions = await db.CashSessions.AsNoTracking()
            .Where(session => session.BusinessDate == date && (locationId == null || session.StockLocationId == locationId.Value))
            .OrderByDescending(session => session.OpenedAt).ThenByDescending(session => session.Id)
            .Select(session => new { session.Id, session.CashDrawerId, session.OpeningCash, session.ExpectedCash, session.ActualClosingCash, session.Difference, session.ClosedAt })
            .ToArrayAsync(ct);

        var now = DateTimeOffset.UtcNow;
        var end = through > now ? now : through.AddTicks(-10);
        var rows = new List<LocationCashClosing>(drawers.Length);
        foreach (var drawer in drawers)
        {
            var name = drawer.StockLocation?.Name ?? "Legacy / unassigned";
            var count = counts.FirstOrDefault(count => count.CashDrawerId == drawer.Id);
            var session = sessions.FirstOrDefault(session => session.CashDrawerId == drawer.Id);
            if (count is null && session is not null)
            {
                rows.Add(new(name, session.Id, session.ClosedAt is null ? "Open" : "Counted and closed",
                    session.OpeningCash, session.ExpectedCash, session.ActualClosingCash, session.Difference));
                continue;
            }

            var opening = drawer.OpeningDate == date ? drawer.OpeningBalance
                : await CashDrawerService.CalculateLiveBalanceAsync(db, drawer, from.AddTicks(-10), ct, configuration);
            if (count is not null)
            {
                var status = count.Status == CashCountStatus.PendingReview ? "Count pending review" : "Count recorded";
                rows.Add(new(name, null, status, opening, count.ExpectedCash, count.CountedCash,
                    count.AcceptedVariance ?? (count.CountedCash - count.ExpectedCash)));
                continue;
            }

            var expected = end < from ? opening : await CashDrawerService.CalculateLiveBalanceAsync(db, drawer, end, ct, configuration);
            rows.Add(new(name, null, "No count recorded", opening, expected, null, null));
        }
        return rows;
    }

    private DateTimeOffset Utc(DateOnly date)
    {
        var zone = AccountingCalendar.Zone(configuration);
        return new(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), zone), TimeSpan.Zero);
    }

    private static DateOnly Normalize(DateOnly date, ClosingKind kind) => kind == ClosingKind.Month ? new(date.Year, date.Month, 1) : date;
    private static DateOnly End(DateOnly date, ClosingKind kind) => kind == ClosingKind.Month ? date.AddMonths(1).AddDays(-1) : date;
}

public sealed class FinancialSummaryService(IServiceScopeFactory scopes, IConfiguration configuration, HybridCache? cache = null)
    : ClosingService(scopes, configuration, cache);
