namespace POSApp.Client.Services;

public enum LandedCostStrategy
{
    ByValue = 0,
    ByQuantity = 1,
    EqualPerLine = 2
}

public sealed record LandedCostLineInput(
    Guid Key,
    decimal Quantity,
    decimal BaseUnitCost);

public sealed record LandedCostLineAllocation(
    Guid Key,
    decimal ExtraTotal,
    decimal ExtraPerUnit,
    decimal AdjustedUnitCost,
    decimal AdjustedLineTotal);

public sealed record LandedCostAllocationResult(
    decimal RequestedExtraCost,
    decimal AllocatedTotal,
    decimal EffectiveAppliedTotal,
    decimal RoundingDifference,
    IReadOnlyList<LandedCostLineAllocation> Lines);

/// <summary>
/// Allocates extra receiving costs (freight, customs, labor) across positive-quantity purchase lines
/// using largest-remainder cent distribution.
/// </summary>
public static class LandedCostAllocator
{
    public static LandedCostAllocationResult Allocate(
        IReadOnlyList<LandedCostLineInput> lines,
        decimal extraCost,
        LandedCostStrategy strategy)
    {
        if (lines.Count == 0 || extraCost <= 0m)
        {
            var untouched = lines
                .Select(l =>
                {
                    var roundedBase = decimal.Round(l.BaseUnitCost, 2, MidpointRounding.AwayFromZero);
                    return new LandedCostLineAllocation(
                        l.Key,
                        0m,
                        0m,
                        roundedBase,
                        decimal.Round(l.Quantity * roundedBase, 2, MidpointRounding.AwayFromZero));
                })
                .ToList();
            return new LandedCostAllocationResult(0m, 0m, 0m, 0m, untouched);
        }

        var positiveIndices = new List<int>();
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Quantity > 0m)
            {
                positiveIndices.Add(i);
            }
        }

        if (positiveIndices.Count == 0)
        {
            var noPos = lines
                .Select(l =>
                {
                    var roundedBase = decimal.Round(l.BaseUnitCost, 2, MidpointRounding.AwayFromZero);
                    return new LandedCostLineAllocation(
                        l.Key,
                        0m,
                        0m,
                        roundedBase,
                        decimal.Round(l.Quantity * roundedBase, 2, MidpointRounding.AwayFromZero));
                })
                .ToList();
            return new LandedCostAllocationResult(decimal.Round(extraCost, 2, MidpointRounding.AwayFromZero), 0m, 0m, 0m, noPos);
        }

        var weights = new decimal[positiveIndices.Count];
        for (var k = 0; k < positiveIndices.Count; k++)
        {
            var line = lines[positiveIndices[k]];
            weights[k] = strategy switch
            {
                LandedCostStrategy.ByValue => line.Quantity * Math.Max(0m, line.BaseUnitCost),
                LandedCostStrategy.ByQuantity => line.Quantity,
                LandedCostStrategy.EqualPerLine => 1m,
                _ => line.Quantity
            };
        }

        // Fall back to quantity weighting when ByValue is chosen before base costs are entered
        if (strategy == LandedCostStrategy.ByValue && weights.Sum() <= 0m)
        {
            for (var k = 0; k < positiveIndices.Count; k++)
            {
                weights[k] = lines[positiveIndices[k]].Quantity;
            }
        }

        var totalWeight = weights.Sum();
        var totalCents = (long)decimal.Round(extraCost * 100m, 0, MidpointRounding.AwayFromZero);
        var allocatedCents = new long[positiveIndices.Count];

        if (totalWeight > 0m && totalCents > 0)
        {
            var remainders = new (int PosIndex, decimal Remainder)[positiveIndices.Count];
            long assigned = 0;
            for (var k = 0; k < positiveIndices.Count; k++)
            {
                var exactCents = totalCents * (weights[k] / totalWeight);
                var floored = (long)Math.Floor(exactCents);
                allocatedCents[k] = floored;
                assigned += floored;
                remainders[k] = (k, exactCents - floored);
            }

            var leftover = totalCents - assigned;
            foreach (var item in remainders.OrderByDescending(r => r.Remainder).ThenBy(r => r.PosIndex))
            {
                if (leftover <= 0) break;
                allocatedCents[item.PosIndex]++;
                leftover--;
            }
        }

        var allocationsByOriginalIndex = new LandedCostLineAllocation[lines.Count];
        decimal allocatedTotal = 0m;
        decimal basePositiveTotal = 0m;
        decimal adjustedPositiveTotal = 0m;

        var posLookup = new Dictionary<int, int>(positiveIndices.Count);
        for (var k = 0; k < positiveIndices.Count; k++)
        {
            posLookup[positiveIndices[k]] = k;
        }

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var baseUnit = decimal.Round(Math.Max(0m, line.BaseUnitCost), 2, MidpointRounding.AwayFromZero);
            var baseLineTotal = decimal.Round(line.Quantity * baseUnit, 2, MidpointRounding.AwayFromZero);

            if (!posLookup.TryGetValue(i, out var k))
            {
                allocationsByOriginalIndex[i] = new LandedCostLineAllocation(
                    line.Key,
                    0m,
                    0m,
                    baseUnit,
                    baseLineTotal);
                continue;
            }

            var share = allocatedCents[k] / 100m;
            var rawExtraPerUnit = line.Quantity > 0m ? share / line.Quantity : 0m;
            var adjustedUnit = decimal.Round(baseUnit + rawExtraPerUnit, 2, MidpointRounding.AwayFromZero);
            var adjustedLineTotal = decimal.Round(line.Quantity * adjustedUnit, 2, MidpointRounding.AwayFromZero);

            allocatedTotal += share;
            basePositiveTotal += baseLineTotal;
            adjustedPositiveTotal += adjustedLineTotal;

            allocationsByOriginalIndex[i] = new LandedCostLineAllocation(
                line.Key,
                share,
                decimal.Round(adjustedUnit - baseUnit, 2, MidpointRounding.AwayFromZero),
                adjustedUnit,
                adjustedLineTotal);
        }

        var requested = totalCents / 100m;
        var effectiveApplied = decimal.Round(adjustedPositiveTotal - basePositiveTotal, 2, MidpointRounding.AwayFromZero);
        var roundingDiff = decimal.Round(effectiveApplied - requested, 2, MidpointRounding.AwayFromZero);

        return new LandedCostAllocationResult(
            requested,
            decimal.Round(allocatedTotal, 2, MidpointRounding.AwayFromZero),
            effectiveApplied,
            roundingDiff,
            allocationsByOriginalIndex);
    }
}
