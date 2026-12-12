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
/// using largest-remainder cent distribution, then reconciles any per-unit rounding drift across lines
/// so the total applied extra cost matches the requested extra cost as closely as 2-decimal unit costs allow.
/// </summary>
public static class LandedCostAllocator
{
    private const int SearchWindowCap = 10_000;
    private const int MaxGreedyReduceThreshold = 5_000;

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
        var totalCents = ToCents(extraCost);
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

        var positiveCount = positiveIndices.Count;
        var quantities = new decimal[positiveCount];
        var baseUnitCents = new long[positiveCount];
        var baseLineCents = new long[positiveCount];
        var adjustedUnitCents = new long[positiveCount];
        var idealLineCents = new long[positiveCount];

        var canReconcileInCents = totalCents <= 1_000_000_000_000L;
        for (var k = 0; k < positiveCount; k++)
        {
            var line = lines[positiveIndices[k]];
            var qty = line.Quantity;
            var baseUnit = decimal.Round(Math.Max(0m, line.BaseUnitCost), 2, MidpointRounding.AwayFromZero);
            var share = allocatedCents[k] / 100m;
            var rawExtraPerUnit = qty > 0m ? share / qty : 0m;
            var adjustedUnit = decimal.Round(baseUnit + rawExtraPerUnit, 2, MidpointRounding.AwayFromZero);

            quantities[k] = qty;
            if (qty > 100_000_000m || baseUnit > 10_000_000_000m || adjustedUnit > 10_000_000_000m)
            {
                canReconcileInCents = false;
                continue;
            }

            baseUnitCents[k] = ToCents(baseUnit);
            baseLineCents[k] = LineTotalCents(qty, baseUnitCents[k]);
            adjustedUnitCents[k] = ToCents(adjustedUnit);
            idealLineCents[k] = baseLineCents[k] + allocatedCents[k];
        }

        if (canReconcileInCents && totalCents > 0)
        {
            ReconcileRoundingDrift(quantities, baseUnitCents, baseLineCents, idealLineCents, totalCents, adjustedUnitCents);
        }

        var allocationsByOriginalIndex = new LandedCostLineAllocation[lines.Count];
        var adjustedLineCents = new long[positiveCount];
        long adjustedPositiveCentsSum = 0;
        long basePositiveCentsSum = 0;

        var posLookup = new Dictionary<int, int>(positiveCount);
        for (var k = 0; k < positiveCount; k++)
        {
            posLookup[positiveIndices[k]] = k;
        }

        for (var k = 0; k < positiveCount; k++)
        {
            var qty = quantities[k];
            var adjUnit = canReconcileInCents
                ? adjustedUnitCents[k] / 100m
                : decimal.Round(decimal.Round(Math.Max(0m, lines[positiveIndices[k]].BaseUnitCost), 2, MidpointRounding.AwayFromZero)
                    + (qty > 0m ? (allocatedCents[k] / 100m) / qty : 0m), 2, MidpointRounding.AwayFromZero);

            if (canReconcileInCents)
            {
                adjustedLineCents[k] = LineTotalCents(qty, adjustedUnitCents[k]);
                adjustedPositiveCentsSum += adjustedLineCents[k];
                basePositiveCentsSum += baseLineCents[k];
            }
        }

        // If 2-decimal UnitCost math still leaves a leftover cent drift (e.g. 0.03), absorb it onto one item's line total
        if (canReconcileInCents && totalCents > 0)
        {
            var residualCents = totalCents - (adjustedPositiveCentsSum - basePositiveCentsSum);
            if (residualCents != 0)
            {
                var targetK = -1;
                for (var k = 0; k < positiveCount; k++)
                {
                    if (adjustedLineCents[k] + residualCents < 0)
                    {
                        continue;
                    }

                    if (targetK < 0 ||
                        allocatedCents[k] > allocatedCents[targetK] ||
                        (allocatedCents[k] == allocatedCents[targetK] && adjustedLineCents[k] > adjustedLineCents[targetK]))
                    {
                        targetK = k;
                    }
                }

                if (targetK >= 0)
                {
                    adjustedLineCents[targetK] += residualCents;
                }
            }
        }

        decimal allocatedTotal = 0m;
        decimal basePositiveTotal = 0m;
        decimal adjustedPositiveTotal = 0m;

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

            var adjustedUnit = canReconcileInCents
                ? adjustedUnitCents[k] / 100m
                : decimal.Round(baseUnit + (line.Quantity > 0m ? (allocatedCents[k] / 100m) / line.Quantity : 0m), 2, MidpointRounding.AwayFromZero);
            var adjustedLineTotal = canReconcileInCents
                ? adjustedLineCents[k] / 100m
                : decimal.Round(line.Quantity * adjustedUnit, 2, MidpointRounding.AwayFromZero);
            var actualExtraTotal = decimal.Round(adjustedLineTotal - baseLineTotal, 2, MidpointRounding.AwayFromZero);

            allocatedTotal += actualExtraTotal;
            basePositiveTotal += baseLineTotal;
            adjustedPositiveTotal += adjustedLineTotal;

            allocationsByOriginalIndex[i] = new LandedCostLineAllocation(
                line.Key,
                actualExtraTotal,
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

    private static void ReconcileRoundingDrift(
        decimal[] quantities,
        long[] baseUnitCents,
        long[] baseLineCents,
        long[] idealLineCents,
        long targetExtraCents,
        long[] unitCents)
    {
        var initialError = ComputeErrorCents(quantities, baseLineCents, targetExtraCents, unitCents);
        if (initialError == 0)
        {
            return;
        }

        // First try keeping every item's unit cost at or above its base unit cost
        var pass1Units = (long[])unitCents.Clone();
        var pass1Error = SolveWithinFloors(quantities, baseUnitCents, idealLineCents, baseLineCents, targetExtraCents, pass1Units, baseUnitCents);
        if (pass1Error == 0)
        {
            Array.Copy(pass1Units, unitCents, unitCents.Length);
            return;
        }

        // If exact matching requires lowering a small line slightly below base while raising another, allow down to 0
        var zeroFloors = new long[quantities.Length];
        var pass2Units = (long[])unitCents.Clone();
        var pass2Error = SolveWithinFloors(quantities, zeroFloors, idealLineCents, baseLineCents, targetExtraCents, pass2Units, baseUnitCents);

        var chosen = Math.Abs(pass2Error) < Math.Abs(pass1Error) ? pass2Units : pass1Units;
        Array.Copy(chosen, unitCents, unitCents.Length);
    }

    private static long SolveWithinFloors(
        decimal[] quantities,
        long[] floorUnitCents,
        long[] idealLineCents,
        long[] baseLineCents,
        long targetExtraCents,
        long[] unitCents,
        long[] baseUnitCents)
    {
        var error = ComputeErrorCents(quantities, baseLineCents, targetExtraCents, unitCents);
        if (error == 0)
        {
            return 0;
        }

        // Phase 1: handle large drifts (e.g., very large quantities) down into the bounded DP window
        while (Math.Abs(error) > MaxGreedyReduceThreshold)
        {
            var bestK = -1;
            long bestNewError = error;
            long bestLineResidualAbs = long.MaxValue;

            for (var k = 0; k < quantities.Length; k++)
            {
                foreach (var dir in new[] { -1, 1 })
                {
                    var nextUnit = unitCents[k] + dir;
                    if (nextUnit < floorUnitCents[k]) continue;

                    var delta = LineTotalCents(quantities[k], nextUnit) - LineTotalCents(quantities[k], unitCents[k]);
                    if (delta == 0) continue;

                    var nextError = error + delta;
                    if (Math.Abs(nextError) >= Math.Abs(error)) continue;

                    var residualAbs = Math.Abs(LineTotalCents(quantities[k], nextUnit) - idealLineCents[k]);
                    if (Math.Abs(nextError) < Math.Abs(bestNewError) ||
                        (Math.Abs(nextError) == Math.Abs(bestNewError) && residualAbs < bestLineResidualAbs))
                    {
                        bestK = k;
                        bestNewError = nextError;
                        bestLineResidualAbs = residualAbs;
                    }
                }
            }

            if (bestK < 0) break;
            unitCents[bestK] += bestNewError > error ? 1 : -1;
            error = bestNewError;
            if (error == 0) return 0;
        }

        // Phase 2: bounded A* search in signed error-cent space supporting simultaneous +/- adjustments
        var maxUsableStep = 0;
        for (var k = 0; k < quantities.Length; k++)
        {
            var approxStep = (long)decimal.Round(quantities[k], 0, MidpointRounding.AwayFromZero);
            if (approxStep is > 0 and <= 4000 && approxStep > maxUsableStep)
            {
                maxUsableStep = (int)approxStep;
            }
        }

        var window = Math.Clamp(Math.Max((int)Math.Abs(error) * 2, maxUsableStep * 2) + 200, 500, SearchWindowCap);
        if (Math.Abs(error) > window)
        {
            return error;
        }

        const int maxExpansions = 4_000;
        const int maxVisitsPerError = 4;

        var offset = window;
        var errorVisits = new int[window * 2 + 1];
        var seenSignatures = new HashSet<ulong>();

        var nodes = new List<SearchNode>(256)
        {
            new(-1, -1, 0, (int)error, 0, 0)
        };

        var pq = new PriorityQueue<int, long>();
        pq.Enqueue(0, Math.Abs(error) * 40L);

        var bestNodeIdx = 0;
        var bestNodeError = (int)error;
        var bestNodeCost = 0L;
        var expansions = 0;

        while (pq.Count > 0 && expansions < maxExpansions)
        {
            var nodeIdx = pq.Dequeue();
            var node = nodes[nodeIdx];
            var errIdx = node.Error + offset;
            if (errorVisits[errIdx] >= maxVisitsPerError)
            {
                continue;
            }
            errorVisits[errIdx]++;
            expansions++;

            if (Math.Abs(node.Error) < Math.Abs(bestNodeError) ||
                (Math.Abs(node.Error) == Math.Abs(bestNodeError) && node.Cost < bestNodeCost))
            {
                bestNodeIdx = nodeIdx;
                bestNodeError = node.Error;
                bestNodeCost = node.Cost;
            }

            if (node.Error == 0)
            {
                break;
            }

            if (node.Depth >= 250)
            {
                continue;
            }

            var usedOnPath = CollectNetNudges(nodes, nodeIdx, quantities.Length);

            for (var k = 0; k < quantities.Length; k++)
            {
                var currentLineNudge = usedOnPath[k];
                var currentLineUnit = unitCents[k] + currentLineNudge;
                var currentLineTotal = LineTotalCents(quantities[k], currentLineUnit);
                var oldResidual = Math.Abs(currentLineTotal - idealLineCents[k]);

                for (var d = 0; d < 2; d++)
                {
                    var dir = (sbyte)(d == 0 ? 1 : -1);
                    if ((currentLineNudge > 0 && dir < 0) || (currentLineNudge < 0 && dir > 0))
                    {
                        continue;
                    }

                    var nextLineUnit = currentLineUnit + dir;
                    if (nextLineUnit < floorUnitCents[k]) continue;

                    var nextLineTotal = LineTotalCents(quantities[k], nextLineUnit);
                    var stepDelta = nextLineTotal - currentLineTotal;
                    if (stepDelta == 0) continue;

                    var nextErrLong = node.Error + stepDelta;
                    if (nextErrLong < -window || nextErrLong > window) continue;

                    var nextErr = (int)nextErrLong;
                    var nextErrIdx = nextErr + offset;
                    if (errorVisits[nextErrIdx] >= maxVisitsPerError) continue;

                    usedOnPath[k] = currentLineNudge + dir;
                    var signature = HashNudges(usedOnPath);
                    usedOnPath[k] = currentLineNudge;
                    if (!seenSignatures.Add(signature))
                    {
                        continue;
                    }

                    var newResidual = Math.Abs(nextLineTotal - idealLineCents[k]);
                    var baseDeviation = Math.Abs(nextLineUnit - baseUnitCents[k]);
                    var edgeCost = 100L
                        + Math.Max(0L, newResidual - oldResidual + Math.Abs(stepDelta))
                        + Math.Min(1_000L, Math.Abs(currentLineNudge + dir) * 15L)
                        + (nextLineUnit < baseUnitCents[k] ? 500L : 0L)
                        + Math.Min(500L, baseDeviation);

                    var nextCost = node.Cost + edgeCost;
                    var childIdx = nodes.Count;
                    nodes.Add(new SearchNode(nodeIdx, k, dir, nextErr, nextCost, node.Depth + 1));
                    pq.Enqueue(childIdx, nextCost + Math.Abs(nextErr) * 40L);
                }
            }
        }

        if (bestNodeIdx > 0)
        {
            var adjustments = CollectNetNudges(nodes, bestNodeIdx, quantities.Length);
            for (var k = 0; k < quantities.Length; k++)
            {
                unitCents[k] += adjustments[k];
            }
        }

        return ComputeErrorCents(quantities, baseLineCents, targetExtraCents, unitCents);
    }

    private readonly record struct SearchNode(int ParentIndex, int LineIndex, sbyte Direction, int Error, long Cost, int Depth);

    private static long[] CollectNetNudges(List<SearchNode> nodes, int nodeIdx, int lineCount)
    {
        var nudges = new long[lineCount];
        var cursor = nodeIdx;
        while (cursor > 0)
        {
            var node = nodes[cursor];
            if (node.LineIndex >= 0)
            {
                nudges[node.LineIndex] += node.Direction;
            }
            cursor = node.ParentIndex;
        }
        return nudges;
    }

    private static ulong HashNudges(long[] nudges)
    {
        var hash = 14695981039346656037UL;
        for (var k = 0; k < nudges.Length; k++)
        {
            hash ^= (ulong)nudges[k] + (ulong)k * 0x9E3779B97F4A7C15UL;
            hash *= 1099511628211UL;
        }
        return hash;
    }

    private static long ComputeErrorCents(
        decimal[] quantities,
        long[] baseLineCents,
        long targetExtraCents,
        long[] unitCents)
    {
        long applied = 0;
        for (var k = 0; k < quantities.Length; k++)
        {
            applied += LineTotalCents(quantities[k], unitCents[k]) - baseLineCents[k];
        }
        return applied - targetExtraCents;
    }

    private static long ToCents(decimal amount) =>
        (long)decimal.Round(amount * 100m, 0, MidpointRounding.AwayFromZero);

    private static long LineTotalCents(decimal quantity, long unitCents) =>
        ToCents(decimal.Round(quantity * (unitCents / 100m), 2, MidpointRounding.AwayFromZero));
}
