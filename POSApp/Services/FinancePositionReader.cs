using Microsoft.EntityFrameworkCore;
using POSApp.Persistence;

namespace POSApp.Services;

internal static class FinancePositionReader
{
    public static async Task<(decimal SupplierDue, decimal CustomerDue)> DuesAtAsync(
        AppDbContext db, DateTimeOffset before, CancellationToken ct)
    {
        // Stored balances include imported opening dues. Undo later operational postings rather
        // than subtracting the initial opening balance, and exclude accounts opened on/after the target date.
        var suppliers = await db.SupplierBalances.AsNoTracking()
            .Where(balance => balance.OpenedAt == null || balance.OpenedAt < before)
            .Select(balance => balance.CurrentBalance
                - (balance.Entries.Where(entry => entry.OccurredAt >= before)
                    .Select(entry => (decimal?)entry.Amount).Sum() ?? 0))
            .ToArrayAsync(ct);
        var customers = await db.CustomerBalances.AsNoTracking()
            .Where(balance => balance.OpenedAt == null || balance.OpenedAt < before)
            .Select(balance => balance.CurrentBalance
                - (balance.Entries.Where(entry => entry.OccurredAt >= before)
                    .Select(entry => (decimal?)entry.Amount).Sum() ?? 0))
            .ToArrayAsync(ct);

        return (suppliers.Sum(), customers.Sum());
    }

    public static async Task<decimal> StockValueAtAsync(
        AppDbContext db, DateTimeOffset before, CancellationToken ct, int? locationId = null)
    {
        var products = await db.Products.AsNoTracking()
            .Select(product => new
            {
                product.Id,
                product.CostPrice,
                Quantity = product.InventoryBalances
                    .Where(balance => locationId == null || balance.StockLocationId == locationId.Value)
                    .Select(balance => (decimal?)balance.QuantityOnHand).Sum() ?? 0
            })
            .ToArrayAsync(ct);
        var laterQuantities = await db.InventoryMovements.AsNoTracking()
            .Where(move => move.OccurredAt >= before && (locationId == null || move.StockLocationId == locationId.Value))
            .GroupBy(move => move.ProductId)
            .Select(group => new { ProductId = group.Key, Quantity = group.Sum(move => move.Quantity) })
            .ToDictionaryAsync(row => row.ProductId, row => row.Quantity, ct);

        // Latest stock uses the same quantity × average cost as the inventory report,
        // across every location. Reversals and transfers must also undo their quantity
        // effects when viewing a date before those movements.
        var costs = products.ToDictionary(product => product.Id, product => product.CostPrice);
        var activeMovements = db.InventoryMovements.AsNoTracking()
            .Where(move => move.Type != InventoryMovementType.TransactionReversal
                && (move.PurchaseItem == null || !move.PurchaseItem.Purchase!.IsDeleted)
                && (move.SaleItem == null || !move.SaleItem.Sale!.IsDeleted)
                && (move.StockAdjustmentItem == null || !move.StockAdjustmentItem.StockAdjustment!.IsVoided)
                && (move.StockTakeItem == null || !move.StockTakeItem.StockTake!.IsVoided)
                && (move.StockTransfer == null || !move.StockTransfer.IsVoided)
                && (locationId == null || move.StockLocationId == locationId.Value));
        var revaluedIds = await activeMovements
            .Where(move => move.OccurredAt >= before && move.Quantity > 0
                && (move.Type == InventoryMovementType.Opening
                    || move.Type == InventoryMovementType.Purchase
                    || move.Type == InventoryMovementType.Adjustment))
            .Select(move => move.ProductId)
            .Distinct()
            .ToArrayAsync(ct);

        if (revaluedIds.Length > 0)
        {
            var history = await activeMovements.Where(move => revaluedIds.Contains(move.ProductId))
                .OrderBy(move => move.Id)
                .Select(move => new { move.ProductId, move.OccurredAt, move.Type, move.Quantity, move.UnitCost })
                .ToArrayAsync(ct);

            foreach (var group in history.GroupBy(move => move.ProductId))
            {
                var product = products.Single(product => product.Id == group.Key);
                var quantity = product.Quantity - group.Sum(move => move.Quantity);
                var cost = quantity == 0 ? 0 : product.CostPrice;

                foreach (var move in group.Where(move => move.OccurredAt < before))
                {
                    if (move.Quantity > 0 && quantity + move.Quantity > 0
                        && move.Type is InventoryMovementType.Opening or InventoryMovementType.Purchase or InventoryMovementType.Adjustment)
                    {
                        cost = decimal.Round(cost + (move.UnitCost - cost)
                            * (move.Quantity / (quantity + move.Quantity)), 2, MidpointRounding.AwayFromZero);
                    }

                    quantity += move.Quantity;
                }

                costs[group.Key] = cost;
            }
        }

        return products.Sum(product =>
            (product.Quantity - laterQuantities.GetValueOrDefault(product.Id)) * costs[product.Id]);
    }

    public static async Task<decimal> InTransitStockAtAsync(
        AppDbContext db, DateTimeOffset before, CancellationToken ct, int? locationId = null)
    {
        var rows = await db.InventoryMovements.AsNoTracking()
            .Where(m => m.SaleItem != null
                && m.Type == InventoryMovementType.Sale
                && m.Quantity < 0
                && m.OccurredAt < before
                && (locationId == null || m.StockLocationId == locationId.Value)
                && m.SaleItem.Sale != null
                && !m.SaleItem.Sale.IsDeleted
                && m.SaleItem.Sale.RequiresDelivery
                && (m.SaleItem.Sale.Status == SaleStatus.PendingDelivery
                    || (m.SaleItem.Sale.Status == SaleStatus.Completed && m.SaleItem.Sale.DeliveredAt != null && m.SaleItem.Sale.SoldAt >= before)
                    || (m.SaleItem.Sale.Status == SaleStatus.DeliveryReturned && (m.SaleItem.Sale.DeliveryReturnedAt ?? m.SaleItem.Sale.SoldAt) >= before)))
            .Select(m => new { m.Quantity, m.UnitCost })
            .ToArrayAsync(ct);

        return rows.Sum(r => decimal.Round((-r.Quantity) * r.UnitCost, 2, MidpointRounding.AwayFromZero));
    }

    public static async Task<decimal> PendingAdvancesAtAsync(
        AppDbContext db, DateTimeOffset before, CancellationToken ct, int? locationId = null)
    {
        return await db.Payments.AsNoTracking()
            .Where(p => !p.IsVoided
                && p.Method != PaymentMethod.CashOnDelivery
                && p.PaidAt < before
                && p.Sale != null
                && !p.Sale.IsDeleted
                && p.Sale.RequiresDelivery
                && (locationId == null || p.Sale.StockLocationId == locationId.Value)
                && (p.Sale.Status == SaleStatus.PendingDelivery
                    || (p.Sale.Status == SaleStatus.Completed && p.Sale.DeliveredAt != null && p.Sale.SoldAt >= before)
                    || (p.Sale.Status == SaleStatus.DeliveryReturned && (p.Sale.DeliveryReturnedAt ?? p.Sale.SoldAt) >= before)))
            .Select(p => (decimal?)p.Amount)
            .SumAsync(ct) ?? 0m;
    }

    public static async Task<decimal> AwaitingClearingAtAsync(
        AppDbContext db, DateTimeOffset before, CancellationToken ct, int? locationId = null, bool includeCod = true)
    {
        return await db.PaymentClearingEntries.AsNoTracking()
            .Where(e => e.CreatedAt < before
                && (includeCod || e.Method != PaymentMethod.CashOnDelivery)
                && (locationId == null || e.StockLocationId == locationId.Value)
                && (e.Payment == null || (!e.Payment.IsVoided && (e.Payment.SaleId == null || (!e.Payment.Sale!.IsDeleted && e.Payment.Sale.Status != SaleStatus.Voided))))
                && (e.Status == PaymentClearingStatus.Unsettled
                    || (e.Status == PaymentClearingStatus.Settled
                        && e.Payout != null
                        && (e.Payout.BankMovement != null ? e.Payout.BankMovement.OccurredAt >= before : e.SettledAt >= before))))
            .Select(e => (decimal?)e.GrossAmount)
            .SumAsync(ct) ?? 0m;
    }
}
