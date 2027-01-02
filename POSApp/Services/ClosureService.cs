using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using POSApp.Persistence;

namespace POSApp.Services;

public sealed class ClosureService(IServiceScopeFactory scopes, IConfiguration configuration)
{
    public async Task<IReadOnlyList<AuditRow>> HistoryAsync(ClaimsPrincipal actor, string? search = null, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppRoles.Admin, ct);
        var query = db.RecordChanges.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            var id = int.TryParse(term.TrimStart('#'), out var value) ? value : -1;
            query = query.Where(change => change.RecordId == id || change.RecordType.ToLower().Contains(term)
                || change.Action.ToLower().Contains(term) || change.Reason.ToLower().Contains(term));
        }
        return await query.OrderByDescending(change => change.Id).Take(100)
            .Select(change => new AuditRow(change.CreatedAt,
                db.Users.Where(user => user.Id == change.CreatedByUserId).Select(user => user.UserName).FirstOrDefault() ?? "System",
                change.RecordType, change.RecordId, change.Action, change.Reason, change.Before, change.After)).ToArrayAsync(ct);
    }

    public async Task<PagedResult<AuditRow>> HistoryPageAsync(ClaimsPrincipal actor, string? search = null, int page = 1, int pageSize = 30, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppRoles.Admin, ct);
        var query = db.RecordChanges.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            var id = int.TryParse(term.TrimStart('#'), out var value) ? value : -1;
            query = query.Where(change => change.RecordId == id || change.RecordType.ToLower().Contains(term)
                || change.Action.ToLower().Contains(term) || change.Reason.ToLower().Contains(term));
        }
        return await query.OrderByDescending(change => change.Id)
            .Select(change => new AuditRow(change.CreatedAt,
                db.Users.Where(user => user.Id == change.CreatedByUserId).Select(user => user.UserName).FirstOrDefault() ?? "System",
                change.RecordType, change.RecordId, change.Action, change.Reason, change.Before, change.After)).ToPageAsync(page, pageSize, ct);
    }

    public async Task<OperatingDay> OperatingDayAsync(ClaimsPrincipal actor, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppRoles.SalesAssociate, ct);
        var date = AccountingCalendar.Today(configuration);

        return new(date, true, false, 0, 0, 0, false);
    }

    public static string Revision(ClosingTotals totals) => Hash(JsonSerializer.Serialize(new
    {
        totals.Start, totals.End, totals.OpeningCash, totals.OpeningBank, totals.CashIn, totals.CashOut,
        totals.BankIn, totals.BankOut, totals.ClosingCash, totals.ClosingBank, totals.Revenue, totals.Cogs,
        totals.Expenses, totals.Salaries, totals.SupplierPaid, totals.PayrollPaid, totals.SupplierDue,
        totals.CustomerDue, totals.StockValue, totals.DebtBorrowed, totals.DebtRepaid, totals.OutstandingDebt,
        totals.CashVariance, totals.StockVariance, totals.Monthly
    }));

    internal static string DrawerSnapshot(CashSession session) => JsonSerializer.Serialize(new
    {
        session.Id, session.CashDrawerId, session.OpeningCash, session.ExpectedCash,
        session.ExpectedClosingCash, session.ActualClosingCash, session.Difference, session.ClosedAt,
        session.ClosingNotes, session.UpdatedAt, CurrentCash = session.CashDrawer?.CurrentCash
    });

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
