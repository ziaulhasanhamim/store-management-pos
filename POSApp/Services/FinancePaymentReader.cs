using Microsoft.EntityFrameworkCore;
using POSApp.Client.Enums;
using POSApp.Persistence;
using POSApp.Persistence.Entities;

namespace POSApp.Services;

internal static class FinancePaymentReader
{
    public static IQueryable<SupplierPayment> LegacySupplierPayments(AppDbContext db,
        DateTimeOffset from, DateTimeOffset through, int? locationId) =>
        db.SupplierPayments.AsNoTracking()
            .Where(payment => !payment.IsVoided && payment.PaidAt >= from && payment.PaidAt < through
                && (locationId == null || (payment.Purchase != null && payment.Purchase.StockLocationId == locationId.Value))
                && !db.CashMovements.Any(move => move.SupplierPaymentId == payment.Id)
                && !db.BankMovements.Any(move => move.SupplierPaymentId == payment.Id));

    public static async Task<FinanceVariance[]> CashVariancesAsync(AppDbContext db,
        DateTimeOffset from, DateTimeOffset through, int? locationId, CancellationToken ct)
    {
        var movements = db.CashMovements.AsNoTracking().Where(move => move.Kind == CashMovementKind.Variance);
        var posted = await movements
            .Where(move => move.OccurredAt >= from && move.OccurredAt < through
                && move.ReversesMovementId == null && !db.CashMovements.Any(reverse => reverse.ReversesMovementId == move.Id)
                && (locationId == null || (move.CashDrawer != null && move.CashDrawer.StockLocationId == locationId)
                    || (move.CashSession != null && move.CashSession.StockLocationId == locationId)))
            .Select(move => new FinanceVariance(move.OccurredAt, move.Amount,
                move.CashDrawer != null && move.CashDrawer.StockLocation != null ? move.CashDrawer.StockLocation.Name
                    : move.CashSession != null && move.CashSession.StockLocation != null ? move.CashSession.StockLocation.Name : "Unassigned",
                "Posted adjustment"))
            .ToArrayAsync(ct);

        var counts = db.CashCounts.AsNoTracking().Where(count => !count.IsDeleted
            && (count.Status == CashCountStatus.Completed || count.Status == CashCountStatus.VarianceAccepted));
        var unpostedCounts = await counts
            .Where(count => count.CountedAt >= from && count.CountedAt < through && count.VarianceMovementId == null
                && (locationId == null || count.StockLocationId == locationId)
                && !movements.Any(move => move.CashDrawerId == count.CashDrawerId && move.OccurredAt == count.CountedAt))
            .Select(count => new FinanceVariance(count.CountedAt, count.AcceptedVariance ?? (count.CountedCash - count.ExpectedCash),
                count.StockLocation!.Name, "Completed cash count"))
            .ToArrayAsync(ct);

        var legacySessions = await db.CashSessions.AsNoTracking()
            .Where(session => session.ClosedAt >= from && session.ClosedAt < through && session.Difference != null
                && (locationId == null || session.StockLocationId == locationId
                    || (session.CashDrawer != null && session.CashDrawer.StockLocationId == locationId))
                && !counts.Any(count => count.CashDrawerId == session.CashDrawerId && count.CountedAt == session.ClosedAt)
                && !movements.Any(move => move.OccurredAt == session.ClosedAt
                    && (move.CashSessionId == session.Id || move.CashDrawerId == session.CashDrawerId)))
            .Select(session => new FinanceVariance(session.ClosedAt!.Value, session.Difference!.Value,
                session.StockLocation != null ? session.StockLocation.Name
                    : session.CashDrawer != null && session.CashDrawer.StockLocation != null ? session.CashDrawer.StockLocation.Name : "Unassigned",
                "Legacy drawer session"))
            .ToArrayAsync(ct);

        return posted.Concat(unpostedCounts).Concat(legacySessions).ToArray();
    }

    internal sealed record FinanceVariance(DateTimeOffset At, decimal Amount, string Location, string Source);
}
