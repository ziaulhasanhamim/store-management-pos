using POSApp.Client.Services;

namespace POSApp.Tests.Unit.Services;

public class LandedCostAllocatorTests
{
    [Test]
    public async Task Allocate_ByQuantityAndByValueAndEqualPerLine_ComputesExpectedUnitCosts()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        LandedCostLineInput[] lines =
        [
            new(a, 10m, 100m), // value 1000
            new(b, 5m, 600m)   // value 3000
        ];

        var byValue = LandedCostAllocator.Allocate(lines, 400m, LandedCostStrategy.ByValue);
        await byValue.AllocatedTotal.Should().BeEqualTo(400m);
        await byValue.Lines[0].ExtraTotal.Should().BeEqualTo(100m);
        await byValue.Lines[0].AdjustedUnitCost.Should().BeEqualTo(110m);
        await byValue.Lines[1].ExtraTotal.Should().BeEqualTo(300m);
        await byValue.Lines[1].AdjustedUnitCost.Should().BeEqualTo(660m);

        var byQty = LandedCostAllocator.Allocate(lines, 300m, LandedCostStrategy.ByQuantity);
        await byQty.Lines[0].ExtraTotal.Should().BeEqualTo(200m);
        await byQty.Lines[0].AdjustedUnitCost.Should().BeEqualTo(120m);
        await byQty.Lines[1].ExtraTotal.Should().BeEqualTo(100m);
        await byQty.Lines[1].AdjustedUnitCost.Should().BeEqualTo(620m);

        var equal = LandedCostAllocator.Allocate(lines, 200m, LandedCostStrategy.EqualPerLine);
        await equal.Lines[0].ExtraTotal.Should().BeEqualTo(100m);
        await equal.Lines[0].AdjustedUnitCost.Should().BeEqualTo(110m);
        await equal.Lines[1].ExtraTotal.Should().BeEqualTo(100m);
        await equal.Lines[1].AdjustedUnitCost.Should().BeEqualTo(620m);
    }

    [Test]
    public async Task Allocate_UnevenSplitAndReturnLines_HandlesRemaindersAndSkipsReturns()
    {
        var pos1 = Guid.NewGuid();
        var pos2 = Guid.NewGuid();
        var pos3 = Guid.NewGuid();
        var ret = Guid.NewGuid();

        LandedCostLineInput[] lines =
        [
            new(pos1, 1m, 50m),
            new(pos2, 1m, 50m),
            new(pos3, 1m, 50m),
            new(ret, -2m, 80m)
        ];

        var result = LandedCostAllocator.Allocate(lines, 100m, LandedCostStrategy.EqualPerLine);
        await result.AllocatedTotal.Should().BeEqualTo(100m);
        await result.Lines[3].ExtraTotal.Should().BeEqualTo(0m);
        await result.Lines[3].AdjustedUnitCost.Should().BeEqualTo(80m);
        await result.RoundingDifference.Should().BeEqualTo(0m);

        // Zero base costs fallback to quantity weighting
        LandedCostLineInput[] zeroCostLines =
        [
            new(pos1, 2m, 0m),
            new(pos2, 3m, 0m)
        ];
        var zeroCostResult = LandedCostAllocator.Allocate(zeroCostLines, 50m, LandedCostStrategy.ByValue);
        await zeroCostResult.Lines[0].ExtraTotal.Should().BeEqualTo(20m);
        await zeroCostResult.Lines[1].ExtraTotal.Should().BeEqualTo(30m);
    }

    [Test]
    public async Task Allocate_WhenPerUnitRoundingLeavesDrift_AdjustsLinesToMatchExactExtraCost()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();

        // Case 1: symmetric quantities whose initial per-unit rounding overshoots by 0.20 (100.02 * 20 * 2 -> +0.80 vs 0.60)
        LandedCostLineInput[] qty20Lines =
        [
            new(a, 20m, 100m),
            new(b, 20m, 100m)
        ];
        var exact20 = LandedCostAllocator.Allocate(qty20Lines, 0.60m, LandedCostStrategy.ByQuantity);
        await exact20.EffectiveAppliedTotal.Should().BeEqualTo(0.60m);
        await exact20.AllocatedTotal.Should().BeEqualTo(0.60m);
        await exact20.RoundingDifference.Should().BeEqualTo(0m);
        await exact20.Lines.All(l => l.AdjustedUnitCost >= 100m).Should().BeEqualTo(true);

        // Case 2: coprime quantities requiring increasing one line and decreasing another (+0.05 - 0.03 = +0.02)
        LandedCostLineInput[] coprimeLines =
        [
            new(a, 3m, 100m),
            new(b, 5m, 100m)
        ];
        var exactCoprime = LandedCostAllocator.Allocate(coprimeLines, 0.02m, LandedCostStrategy.EqualPerLine);
        await exactCoprime.EffectiveAppliedTotal.Should().BeEqualTo(0.02m);
        await exactCoprime.RoundingDifference.Should().BeEqualTo(0m);

        // Case 3: multi-line batch (Qty 25 and Qty 15, ExtraCost 1.40) stays above base cost and matches 0.00 difference
        LandedCostLineInput[] mixedQtyLines =
        [
            new(a, 25m, 100m),
            new(b, 15m, 100m)
        ];
        var exactMixed = LandedCostAllocator.Allocate(mixedQtyLines, 1.40m, LandedCostStrategy.ByQuantity);
        await exactMixed.EffectiveAppliedTotal.Should().BeEqualTo(1.40m);
        await exactMixed.RoundingDifference.Should().BeEqualTo(0m);
        await exactMixed.Lines.All(l => l.AdjustedUnitCost >= 100m).Should().BeEqualTo(true);
    }

    [Test]
    public async Task Allocate_FractionalQuantitiesAndSingleImpossibleLine_MinimizesRoundingError()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();

        // Fractional weights (gcd = 0.01 possible): reconciles to exact total
        LandedCostLineInput[] fractional =
        [
            new(a, 2.5m, 100m),
            new(b, 1.5m, 80m)
        ];
        var fracResult = LandedCostAllocator.Allocate(fractional, 1.07m, LandedCostStrategy.ByValue);
        await fracResult.EffectiveAppliedTotal.Should().BeEqualTo(1.07m);
        await fracResult.RoundingDifference.Should().BeEqualTo(0m);

        // Single line Qty = 3 with 1.00 extra cost leaves +0.01 at 2 decimals; absorbs onto line total so total matches exact 1.00
        LandedCostLineInput[] singleLine = [new(a, 3m, 100m)];
        var exactSingle = LandedCostAllocator.Allocate(singleLine, 1.00m, LandedCostStrategy.ByValue);
        await exactSingle.EffectiveAppliedTotal.Should().BeEqualTo(1.00m);
        await exactSingle.AllocatedTotal.Should().BeEqualTo(1.00m);
        await exactSingle.RoundingDifference.Should().BeEqualTo(0m);
        await exactSingle.Lines[0].AdjustedUnitCost.Should().BeEqualTo(100.33m);
        await exactSingle.Lines[0].AdjustedLineTotal.Should().BeEqualTo(301.00m);

        // Two Qty = 10 lines with 10.03 extra cost leave 0.03 at 2 decimals; adds 0.03 to one line total with 0 rounding difference
        LandedCostLineInput[] tenEachLines =
        [
            new(a, 10m, 100m),
            new(b, 10m, 200m)
        ];
        var exact03 = LandedCostAllocator.Allocate(tenEachLines, 10.03m, LandedCostStrategy.ByValue);
        await exact03.EffectiveAppliedTotal.Should().BeEqualTo(10.03m);
        await exact03.AllocatedTotal.Should().BeEqualTo(10.03m);
        await exact03.RoundingDifference.Should().BeEqualTo(0m);
        await exact03.Lines.Sum(l => l.AdjustedLineTotal).Should().BeEqualTo(3010.03m);
    }
}
