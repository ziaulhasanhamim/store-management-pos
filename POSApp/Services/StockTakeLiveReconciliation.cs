using System.ComponentModel.DataAnnotations;

namespace POSApp.Services;

public static class StockTakeLiveReconciliation
{
    public sealed record LiveMovementRecord(int Id, InventoryMovementType Type, decimal Quantity);

    public sealed record LiveStockSnapshot(
        decimal Quantity,
        decimal Cost,
        int MovementId,
        bool AllowFractionUnit,
        string Name,
        string? Barcode,
        string Unit);

    public sealed record ItemReconciliationOutcome(
        bool RolledForward,
        bool FlaggedForRecount,
        decimal AppliedDelta,
        string? RecountReason);

    public static bool IsPhysicalMovement(InventoryMovementType type) => type is
        InventoryMovementType.Sale or
        InventoryMovementType.SaleReturn or
        InventoryMovementType.Purchase or
        InventoryMovementType.PurchaseReturn or
        InventoryMovementType.TransferOut or
        InventoryMovementType.TransferIn;

    public static bool IsValidCount(decimal count, decimal expectedQuantity, decimal unitCost, bool allowFractionUnit) =>
        count >= 0m
        && count <= 999999999999999.999m
        && decimal.Round(count, 3) == count
        && (allowFractionUnit || decimal.Truncate(count) == count)
        && (unitCost == 0m || Math.Abs(count - expectedQuantity) <= 9999999999999999.99m / unitCost);

    public static void StampLiveCount(StockTakeItem item, LiveStockSnapshot live, decimal quantity, DateTimeOffset now, int actorId)
    {
        item.ProductName = live.Name;
        item.Barcode = live.Barcode;
        item.Unit = live.Unit;
        item.AllowFractionUnit = live.AllowFractionUnit;
        item.ExpectedQuantity = live.Quantity;
        item.UnitCost = live.Cost;
        item.LastMovementId = live.MovementId;

        if (!IsValidCount(quantity, live.Quantity, live.Cost, live.AllowFractionUnit))
        {
            throw new ValidationException($"Enter a valid nonnegative count for {item.ProductName}. Fractional counts must be allowed by the product.");
        }

        item.BaselineExpectedQuantity = live.Quantity;
        item.CountedQuantity = quantity;
        item.BaselineCountedQuantity = quantity;
        item.PostCountMovementDelta = 0m;
        item.CountedAt = now;
        item.CountedByUserId = actorId;
        item.NeedsRecount = false;
        item.RecountReason = null;
        item.IsIncluded = true;
    }

    public static void ClearCount(StockTakeItem item, LiveStockSnapshot? live)
    {
        item.CountedQuantity = null;
        item.BaselineExpectedQuantity = null;
        item.BaselineCountedQuantity = null;
        item.PostCountMovementDelta = 0m;
        item.CountedAt = null;
        item.CountedByUserId = null;
        item.NeedsRecount = false;
        item.RecountReason = null;

        if (live is not null)
        {
            item.ProductName = live.Name;
            item.Barcode = live.Barcode;
            item.Unit = live.Unit;
            item.AllowFractionUnit = live.AllowFractionUnit;
            item.ExpectedQuantity = live.Quantity;
            item.UnitCost = live.Cost;
            item.LastMovementId = live.MovementId;
        }
    }

    public static ItemReconciliationOutcome ReconcileItem(
        StockTakeItem item,
        LiveStockSnapshot? live,
        IReadOnlyList<LiveMovementRecord> movementsAfterLastCheck)
    {
        if (live is null)
        {
            if (item.CountedQuantity is not null)
            {
                const string reason = "Product is no longer active or stocked at this location. Please review or recount.";
                item.NeedsRecount = true;
                item.CountedQuantity = null;
                item.PostCountMovementDelta = 0m;
                item.RecountReason = reason;
                return new(RolledForward: false, FlaggedForRecount: true, AppliedDelta: 0m, RecountReason: reason);
            }

            return new(RolledForward: false, FlaggedForRecount: false, AppliedDelta: 0m, RecountReason: item.NeedsRecount ? item.RecountReason : null);
        }

        item.ProductName = live.Name;
        item.Barcode = live.Barcode;
        item.Unit = live.Unit;
        item.AllowFractionUnit = live.AllowFractionUnit;
        item.UnitCost = live.Cost;

        if (item.CountedQuantity is null)
        {
            item.ExpectedQuantity = live.Quantity;
            item.LastMovementId = live.MovementId;
            return new(RolledForward: false, FlaggedForRecount: false, AppliedDelta: 0m, RecountReason: item.NeedsRecount ? item.RecountReason : null);
        }

        var currentCounted = item.CountedQuantity.Value;
        var movements = movementsAfterLastCheck.Where(m => m.Id > item.LastMovementId).ToArray();

        if (movements.Length == 0 && live.Quantity == item.ExpectedQuantity && live.MovementId == item.LastMovementId)
        {
            if (!IsValidCount(currentCounted, item.ExpectedQuantity, item.UnitCost, item.AllowFractionUnit))
            {
                const string reason = "Product unit or cost rules changed, making the saved count invalid. Please recount.";
                item.NeedsRecount = true;
                item.CountedQuantity = null;
                item.PostCountMovementDelta = 0m;
                item.RecountReason = reason;
                return new(RolledForward: false, FlaggedForRecount: true, AppliedDelta: 0m, RecountReason: reason);
            }

            return new(RolledForward: false, FlaggedForRecount: false, AppliedDelta: 0m, RecountReason: null);
        }

        var nonPhysical = movements.Where(m => !IsPhysicalMovement(m.Type)).ToArray();
        var totalDelta = movements.Sum(m => m.Quantity);
        var expectedAfterMovements = item.ExpectedQuantity + totalDelta;

        if (nonPhysical.Length > 0)
        {
            var typesText = string.Join(", ", nonPhysical.Select(m => FormatMovementType(m.Type)).Distinct());
            var reason = $"Non-physical stock movement ({typesText}) occurred after counting. Please recount.";
            FlagForRecount(item, live, reason);
            return new(RolledForward: false, FlaggedForRecount: true, AppliedDelta: 0m, RecountReason: reason);
        }

        if (movements.Length == 0 || expectedAfterMovements != live.Quantity)
        {
            var reason = $"Live stock ({live.Quantity:0.###}) does not match post-count ledger movements (expected {expectedAfterMovements:0.###}). Please recount.";
            FlagForRecount(item, live, reason);
            return new(RolledForward: false, FlaggedForRecount: true, AppliedDelta: 0m, RecountReason: reason);
        }

        var nextCounted = currentCounted + totalDelta;
        if (nextCounted < 0m || !IsValidCount(nextCounted, live.Quantity, item.UnitCost, item.AllowFractionUnit))
        {
            var reason = nextCounted < 0m
                ? $"Post-count live movements ({totalDelta:+0.###;-0.###;0}) would make counted quantity negative ({nextCounted:0.###}). Please recount."
                : "Post-count live movements produced an invalid count under current product rules. Please recount.";
            FlagForRecount(item, live, reason);
            return new(RolledForward: false, FlaggedForRecount: true, AppliedDelta: 0m, RecountReason: reason);
        }

        item.BaselineExpectedQuantity ??= item.ExpectedQuantity;
        item.BaselineCountedQuantity ??= currentCounted;
        item.CountedQuantity = nextCounted;
        item.ExpectedQuantity = live.Quantity;
        item.PostCountMovementDelta += totalDelta;
        item.LastMovementId = live.MovementId;
        item.NeedsRecount = false;
        item.RecountReason = null;

        return new(RolledForward: totalDelta != 0m, FlaggedForRecount: false, AppliedDelta: totalDelta, RecountReason: null);
    }

    private static void FlagForRecount(StockTakeItem item, LiveStockSnapshot live, string reason)
    {
        item.NeedsRecount = true;
        item.CountedQuantity = null;
        item.PostCountMovementDelta = 0m;
        item.RecountReason = reason.Length <= 500 ? reason : reason[..500];
        item.ExpectedQuantity = live.Quantity;
        item.LastMovementId = live.MovementId;
    }

    private static string FormatMovementType(InventoryMovementType type) => type switch
    {
        InventoryMovementType.Adjustment => "Adjustment",
        InventoryMovementType.TransactionReversal => "Void / Reversal",
        InventoryMovementType.Opening => "Opening Stock",
        _ => type.ToString()
    };
}
