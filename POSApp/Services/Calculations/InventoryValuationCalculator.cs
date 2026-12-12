namespace POSApp.Services.Calculations;

public static class InventoryValuationCalculator
{
    public static decimal CalculateMovingAverageCost(decimal existingStock, decimal currentCost, decimal incomingQuantity, decimal incomingUnitCost, decimal? incomingTotalValue = null)
    {
        if (incomingQuantity <= 0)
        {
            return currentCost;
        }

        var lineTotalValue = incomingTotalValue ?? (incomingQuantity * incomingUnitCost);
        var effectiveUnitCost = incomingTotalValue.HasValue ? lineTotalValue / incomingQuantity : incomingUnitCost;

        var totalQuantity = existingStock + incomingQuantity;
        if (totalQuantity <= 0)
        {
            return decimal.Round(effectiveUnitCost, 2, MidpointRounding.AwayFromZero);
        }

        var totalValue = (existingStock * currentCost) + lineTotalValue;
        if (totalValue <= 0)
        {
            return decimal.Round(effectiveUnitCost, 2, MidpointRounding.AwayFromZero);
        }

        var newAverage = totalValue / totalQuantity;
        return decimal.Round(newAverage, 2, MidpointRounding.AwayFromZero);
    }
}
