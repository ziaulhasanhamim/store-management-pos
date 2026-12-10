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
}
