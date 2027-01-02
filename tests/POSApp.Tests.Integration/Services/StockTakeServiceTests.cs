using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using POSApp.Persistence;
using POSApp.Shared.DTOs;
using POSApp.Shared.Enums;
using POSApp.Services;
using POSApp.Tests.Integration.Infrastructure;

namespace POSApp.Tests.Integration.Services;

public sealed class StockTakeServiceTests : PosIntegrationTestBase
{
    [Test]
    public async Task StartAsync_IncludesAllActiveStockedItemsAsUncountedWithCategoryMetadata()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var takes = scope.ServiceProvider.GetRequiredService<StockTakeService>();

        var cat = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput { Name = "ST Single Cat" });
        var sup = await inventory.AddSupplierAsync(InventoryUser, "ST Single Sup", null, 0m);

        var p1 = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "ST Single Item 1", CategoryId = cat, SupplierId = sup, Unit = "pcs", CostPrice = 10m, SellingPrice = 20m
        });
        var p2 = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "ST Single Item 2", CategoryId = cat, SupplierId = sup, Unit = "pcs", CostPrice = 15m, SellingPrice = 30m
        });
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            Guid.NewGuid(), sup, 1, [new(p1, 5m, 10m)], 0m, PaymentMethod.Cash, null, "Initial stock"));

        var takeId = await takes.StartAsync(InventoryUser, new StockTakeStartInput { LocationId = 1 });
        var page = await takes.ReadAsync(InventoryUser, takeId);

        var item1 = page.Items.Single(i => i.ProductId == p1);
        var item2 = page.Items.Single(i => i.ProductId == p2);
        await item1.Counted.Should().BeNull();
        await item1.Expected.Should().BeEqualTo(5m);
        await item1.Category.Should().BeEqualTo("ST Single Cat");
        await item2.Counted.Should().BeNull();
        await item2.Expected.Should().BeEqualTo(0m);
    }

    [Test]
    public async Task LiveStockTake_Count3ThenSell1_RollsForwardTo2Vs2AndAppliesZeroAdjustment()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var takes = scope.ServiceProvider.GetRequiredService<StockTakeService>();

        var cat = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput { Name = "ST Roll Cat" });
        var sup = await inventory.AddSupplierAsync(InventoryUser, "ST Roll Sup", null, 0m);
        var prodId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "ST Roll Item", CategoryId = cat, SupplierId = sup, Unit = "pcs", CostPrice = 10m, SellingPrice = 20m
        });
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            Guid.NewGuid(), sup, 1, [new(prodId, 3m, 10m)], 0m, PaymentMethod.Cash, null, "Seed"));

        var takeId = await takes.StartAsync(InventoryUser, new StockTakeStartInput { LocationId = 1 });
        var saved = await takes.UpsertCountsAsync(InventoryUser, takeId,
            new StockTakeDeltaSave("Live audit", [new(prodId, 3m)], UpdateReason: true));

        // Live sale sells 1 unit after counting 3
        await sales.SaveAsync(SalesUser, new(Guid.NewGuid(), 1, 1, [new(prodId, 1m, 20m)],
            0m, 20m, PaymentMethod.Cash, "Live sale after count"), complete: true);

        // Apply directly without manual refresh — auto-reconciles to 2 vs 2 (0 adjustment!)
        var applied = await takes.ApplyAsync(InventoryUser, takeId, new StockTakeApply(Guid.NewGuid(), saved.Revision, true));
        await applied.RolledForwardCount.Should().BeEqualTo(1);
        await applied.NeedsRecountCount.Should().BeEqualTo(0);

        var line = applied.Items.Single(i => i.ProductId == prodId);
        await line.Expected.Should().BeEqualTo(2m);
        await line.Counted.Should().BeEqualTo(2m);
        await line.BaselineExpected.Should().BeEqualTo(3m);
        await line.BaselineCounted.Should().BeEqualTo(3m);
        await line.PostCountDelta.Should().BeEqualTo(-1m);
        await line.Difference.Should().BeEqualTo(0m);

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var balance = await db.InventoryBalances.AsNoTracking()
            .SingleAsync(b => b.StockLocationId == 1 && b.ProductId == prodId);
        await balance.QuantityOnHand.Should().BeEqualTo(2m);
    }

    [Test]
    public async Task LiveStockTake_RealShortagePlusPostCountSale_PreservesExactVarianceOnApply()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var takes = scope.ServiceProvider.GetRequiredService<StockTakeService>();

        var cat = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput { Name = "ST Shortage Cat" });
        var sup = await inventory.AddSupplierAsync(InventoryUser, "ST Shortage Sup", null, 0m);
        var prodId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "ST Shortage Item", CategoryId = cat, SupplierId = sup, Unit = "pcs", CostPrice = 10m, SellingPrice = 20m
        });
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            Guid.NewGuid(), sup, 1, [new(prodId, 5m, 10m)], 0m, PaymentMethod.Cash, null, "Seed"));

        var takeId = await takes.StartAsync(InventoryUser, new StockTakeStartInput { LocationId = 1 });
        // Real shortage of 2 (book = 5, physical = 3)
        var saved = await takes.UpsertCountsAsync(InventoryUser, takeId,
            new StockTakeDeltaSave("Shortage audit", [new(prodId, 3m)], UpdateReason: true));

        // Live sale of 1 -> live book drops to 4, physical shelf drops to 2
        await sales.SaveAsync(SalesUser, new(Guid.NewGuid(), 1, 1, [new(prodId, 1m, 20m)],
            0m, 20m, PaymentMethod.Cash, "Sale after shortage count"), complete: true);

        var applied = await takes.ApplyAsync(InventoryUser, takeId, new StockTakeApply(Guid.NewGuid(), saved.Revision, true));
        var line = applied.Items.Single(i => i.ProductId == prodId);
        await line.Expected.Should().BeEqualTo(4m);
        await line.Counted.Should().BeEqualTo(2m);
        await line.Difference.Should().BeEqualTo(-2m);
        await line.BaselineExpected.Should().BeEqualTo(5m);
        await line.BaselineCounted.Should().BeEqualTo(3m);
        await line.PostCountDelta.Should().BeEqualTo(-1m);

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var balance = await db.InventoryBalances.AsNoTracking()
            .SingleAsync(b => b.StockLocationId == 1 && b.ProductId == prodId);
        await balance.QuantityOnHand.Should().BeEqualTo(2m);
    }

    [Test]
    public async Task LiveStockTake_PostCountReceiving_RollsForwardCountedAndExpected()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var takes = scope.ServiceProvider.GetRequiredService<StockTakeService>();

        var cat = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput { Name = "ST Receive Cat" });
        var sup = await inventory.AddSupplierAsync(InventoryUser, "ST Receive Sup", null, 0m);
        var prodId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "ST Receive Item", CategoryId = cat, SupplierId = sup, Unit = "pcs", CostPrice = 10m, SellingPrice = 20m
        });
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            Guid.NewGuid(), sup, 1, [new(prodId, 5m, 10m)], 0m, PaymentMethod.Cash, null, "Initial"));

        var takeId = await takes.StartAsync(InventoryUser, new StockTakeStartInput { LocationId = 1 });
        var saved = await takes.UpsertCountsAsync(InventoryUser, takeId,
            new StockTakeDeltaSave("Receiving audit", [new(prodId, 5m)], UpdateReason: true));

        // Receive 10 more units after counting + add a brand new product to catalog
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            Guid.NewGuid(), sup, 1, [new(prodId, 10m, 10m)], 0m, PaymentMethod.Cash, null, "Post-count delivery"));
        var newProdId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "ST Brand New Item", CategoryId = cat, SupplierId = sup, Unit = "pcs", CostPrice = 12m, SellingPrice = 25m
        });

        var refreshed = await takes.RefreshAsync(InventoryUser, takeId, new StockTakeRefresh(saved.Revision));
        await refreshed.RolledForwardCount.Should().BeEqualTo(1);
        await refreshed.AddedProductsCount.Should().BeEqualTo(1);
        await refreshed.NeedsRecountCount.Should().BeEqualTo(0);

        var line = refreshed.Items.Single(i => i.ProductId == prodId);
        await line.Expected.Should().BeEqualTo(15m);
        await line.Counted.Should().BeEqualTo(15m);
        await line.BaselineCounted.Should().BeEqualTo(5m);
        await line.PostCountDelta.Should().BeEqualTo(10m);
        await refreshed.Items.Any(i => i.ProductId == newProdId).Should().BeTrue();
    }

    [Test]
    public async Task LiveStockTake_Day1StartDay2SaleDay3Count_SnapshotsLiveBalanceAtCountTime()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var takes = scope.ServiceProvider.GetRequiredService<StockTakeService>();

        var cat = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput { Name = "ST MultiDay Cat" });
        var sup = await inventory.AddSupplierAsync(InventoryUser, "ST MultiDay Sup", null, 0m);
        var prodId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "ST MultiDay Item", CategoryId = cat, SupplierId = sup, Unit = "pcs", CostPrice = 10m, SellingPrice = 20m
        });
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            Guid.NewGuid(), sup, 1, [new(prodId, 5m, 10m)], 0m, PaymentMethod.Cash, null, "Day 1 seed"));

        // Day 1: start take (Expected=5, uncounted)
        var takeId = await takes.StartAsync(InventoryUser, new StockTakeStartInput { LocationId = 1 });

        // Day 2: sell 2 -> live balance becomes 3
        await sales.SaveAsync(SalesUser, new(Guid.NewGuid(), 1, 1, [new(prodId, 2m, 20m)],
            0m, 40m, PaymentMethod.Cash, "Day 2 sale"), complete: true);

        // BrowseAsync shows live balance (3) for uncounted item
        var browse = await takes.BrowseAsync(InventoryUser, takeId, categoryId: cat);
        await browse.Rows.Single(r => r.Item.ProductId == prodId).Item.Expected.Should().BeEqualTo(3m);

        // Day 3: staff counts 3 on shelf -> UpsertCountsAsync stamps live Expected=3, Counted=3, Diff=0
        var upserted = await takes.UpsertCountsAsync(InventoryUser, takeId,
            new StockTakeDeltaSave("Multi-day audit", [new(prodId, 3m)], UpdateReason: true));
        var line = upserted.Items.Single(i => i.ProductId == prodId);
        await line.Expected.Should().BeEqualTo(3m);
        await line.BaselineExpected.Should().BeEqualTo(3m);
        await line.Counted.Should().BeEqualTo(3m);
        await line.BaselineCounted.Should().BeEqualTo(3m);
        await line.PostCountDelta.Should().BeEqualTo(0m);
        await line.Difference.Should().BeEqualTo(0m);
        await line.CountedAt.HasValue.Should().BeTrue();
        await line.CountedBy.Should().NotBeNull();
    }

    [Test]
    public async Task LiveStockTake_NegativeRollForwardGuard_FlagsNeedsRecountAndBlocksApply()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var takes = scope.ServiceProvider.GetRequiredService<StockTakeService>();

        var cat = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput { Name = "ST Neg Cat" });
        var sup = await inventory.AddSupplierAsync(InventoryUser, "ST Neg Sup", null, 0m);
        var prodId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "ST Neg Item", CategoryId = cat, SupplierId = sup, Unit = "pcs", CostPrice = 10m, SellingPrice = 20m
        });
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            Guid.NewGuid(), sup, 1, [new(prodId, 5m, 10m)], 0m, PaymentMethod.Cash, null, "Seed"));

        var takeId = await takes.StartAsync(InventoryUser, new StockTakeStartInput { LocationId = 1 });
        var saved = await takes.UpsertCountsAsync(InventoryUser, takeId,
            new StockTakeDeltaSave("Neg guard", [new(prodId, 1m)], UpdateReason: true));

        // Sell 3 -> rolling forward 1 - 3 = -2 (impossible)
        await sales.SaveAsync(SalesUser, new(Guid.NewGuid(), 1, 1, [new(prodId, 3m, 20m)],
            0m, 60m, PaymentMethod.Cash, "Sell 3"), complete: true);

        var ex = await Assert.ThrowsAsync<ValidationException>(
            () => takes.ApplyAsync(InventoryUser, takeId, new StockTakeApply(Guid.NewGuid(), saved.Revision, true)));
        await ex!.Message.Contains("ST Neg Item", StringComparison.Ordinal).Should().BeTrue();

        // Flag persisted in DB even though ApplyAsync threw!
        var reloaded = await takes.ReadAsync(InventoryUser, takeId);
        await reloaded.NeedsRecountCount.Should().BeEqualTo(1);
        var line = reloaded.Items.Single(i => i.ProductId == prodId);
        await line.NeedsRecount.Should().BeTrue();
        await line.Counted.Should().BeNull();
        await line.Expected.Should().BeEqualTo(2m);
        await (line.RecountReason ?? "").Contains("negative", StringComparison.OrdinalIgnoreCase).Should().BeTrue();

        var browseRecount = await takes.BrowseAsync(InventoryUser, takeId, status: "recount", categoryId: cat);
        await browseRecount.NeedsRecount.Should().BeEqualTo(1);
        await browseRecount.Rows.Count.Should().BeEqualTo(1);
    }

    [Test]
    public async Task LiveStockTake_AdjustmentAfterCount_FlagsNeedsRecountPersistsAndBlocksApply()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var adjustments = scope.ServiceProvider.GetRequiredService<StockAdjustmentService>();
        var takes = scope.ServiceProvider.GetRequiredService<StockTakeService>();

        var cat = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput { Name = "ST Adj Cat" });
        var sup = await inventory.AddSupplierAsync(InventoryUser, "ST Adj Sup", null, 0m);
        var prodId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "ST Adj Item", CategoryId = cat, SupplierId = sup, Unit = "pcs", CostPrice = 10m, SellingPrice = 20m
        });
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            Guid.NewGuid(), sup, 1, [new(prodId, 5m, 10m)], 0m, PaymentMethod.Cash, null, "Seed"));

        var takeId = await takes.StartAsync(InventoryUser, new StockTakeStartInput { LocationId = 1 });
        var saved = await takes.UpsertCountsAsync(InventoryUser, takeId,
            new StockTakeDeltaSave("Adj guard", [new(prodId, 5m)], UpdateReason: true));

        // Non-physical book adjustment posted after count
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        await adjustments.CreateAsync(AdminUser, new StockAdjustmentCommand(
            Guid.NewGuid(), 1, today, "Manual adjustment", [new(prodId, 2m, 10m)]));

        var ex = await Assert.ThrowsAsync<ValidationException>(
            () => takes.ApplyAsync(InventoryUser, takeId, new StockTakeApply(Guid.NewGuid(), saved.Revision, true)));
        await ex!.Message.Contains("ST Adj Item", StringComparison.Ordinal).Should().BeTrue();

        var reloaded = await takes.ReadAsync(InventoryUser, takeId);
        var line = reloaded.Items.Single(i => i.ProductId == prodId);
        await line.NeedsRecount.Should().BeTrue();
        await line.Counted.Should().BeNull();
        await line.Expected.Should().BeEqualTo(7m);
        await (line.RecountReason ?? "").Contains("Adjustment", StringComparison.OrdinalIgnoreCase).Should().BeTrue();

        // Recounting clears the NeedsRecount flag and allows applying cleanly
        var recounted = await takes.UpsertCountsAsync(InventoryUser, takeId,
            new StockTakeDeltaSave(null, [new(prodId, 7m)], UpdateReason: false));
        await recounted.NeedsRecountCount.Should().BeEqualTo(0);
        var applied = await takes.ApplyAsync(InventoryUser, takeId, new StockTakeApply(Guid.NewGuid(), recounted.Revision, true));
        await applied.CompletedAt.HasValue.Should().BeTrue();
    }

    [Test]
    public async Task LiveStockTake_MultiUserConcurrentUpsert_SavesBothCountsWithNoRevisionCollision()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var takes = scope.ServiceProvider.GetRequiredService<StockTakeService>();

        var cat = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput { Name = "ST MultiUser Cat" });
        var sup = await inventory.AddSupplierAsync(InventoryUser, "ST MultiUser Sup", null, 0m);
        var p1 = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "ST Concurrent Item A", CategoryId = cat, SupplierId = sup, Unit = "pcs", CostPrice = 10m, SellingPrice = 20m
        });
        var p2 = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "ST Concurrent Item B", CategoryId = cat, SupplierId = sup, Unit = "pcs", CostPrice = 15m, SellingPrice = 30m
        });
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            Guid.NewGuid(), sup, 1, [new(p1, 5m, 10m), new(p2, 8m, 15m)], 0m, PaymentMethod.Cash, null, "Seed"));

        var takeId = await takes.StartAsync(InventoryUser, new StockTakeStartInput { LocationId = 1 });

        // AdminUser and InventoryUser upsert different products concurrently
        var taskA = takes.UpsertCountsAsync(AdminUser, takeId, new StockTakeDeltaSave(null, [new(p1, 5m)]));
        var taskB = takes.UpsertCountsAsync(InventoryUser, takeId, new StockTakeDeltaSave(null, [new(p2, 7m)]));
        await Task.WhenAll(taskA, taskB);

        var finalPage = await takes.ReadAsync(InventoryUser, takeId);
        var lineA = finalPage.Items.Single(i => i.ProductId == p1);
        var lineB = finalPage.Items.Single(i => i.ProductId == p2);
        await lineA.Counted.Should().BeEqualTo(5m);
        await lineB.Counted.Should().BeEqualTo(7m);
        await lineA.CountedBy.Should().NotBeNull();
        await lineB.CountedBy.Should().NotBeNull();
        await lineA.CountedBy.Should().NotBeEqualTo(lineB.CountedBy);
    }

    [Test]
    public async Task BrowseAsync_ReturnsAccurateGlobalTabCountsAcrossFilters()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var takes = scope.ServiceProvider.GetRequiredService<StockTakeService>();

        var cat = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput { Name = "ST Browse Cat" });
        var sup = await inventory.AddSupplierAsync(InventoryUser, "ST Browse Sup", null, 0m);
        var pMatch = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "ST Browse Match", CategoryId = cat, SupplierId = sup, Unit = "pcs", CostPrice = 10m, SellingPrice = 20m
        });
        var pShort = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "ST Browse Short", CategoryId = cat, SupplierId = sup, Unit = "pcs", CostPrice = 10m, SellingPrice = 20m
        });
        var pExtra = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "ST Browse Extra", CategoryId = cat, SupplierId = sup, Unit = "pcs", CostPrice = 10m, SellingPrice = 20m
        });
        await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "ST Browse Uncounted", CategoryId = cat, SupplierId = sup, Unit = "pcs", CostPrice = 10m, SellingPrice = 20m
        });
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            Guid.NewGuid(), sup, 1, [new(pMatch, 5m, 10m), new(pShort, 5m, 10m), new(pExtra, 5m, 10m)], 0m, PaymentMethod.Cash, null, "Seed"));

        var takeId = await takes.StartAsync(InventoryUser, new StockTakeStartInput { LocationId = 1 });
        await takes.UpsertCountsAsync(InventoryUser, takeId, new StockTakeDeltaSave(
            null,
            [new(pMatch, 5m), new(pShort, 3m), new(pExtra, 8m)]));

        var list = await takes.BrowseAsync(InventoryUser, takeId, status: "differences", categoryId: cat);
        await list.TotalScoped.Should().BeEqualTo(4);
        await list.Counted.Should().BeEqualTo(3);
        await list.Uncounted.Should().BeEqualTo(1);
        await list.Matched.Should().BeEqualTo(1);
        await list.Shortages.Should().BeEqualTo(1);
        await list.Extras.Should().BeEqualTo(1);
        await list.NeedsRecount.Should().BeEqualTo(0);
        await list.Count.Should().BeEqualTo(2); // differences = shortage + extra
    }

    [Test]
    public async Task DiscardDraftAsync_DeletesUnappliedDraftAndRejectsCompletedTake()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var takes = scope.ServiceProvider.GetRequiredService<StockTakeService>();

        var cat = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput { Name = "ST Delete Cat" });
        var sup = await inventory.AddSupplierAsync(InventoryUser, "ST Delete Sup", null, 0m);
        var p = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "ST Delete Item", CategoryId = cat, SupplierId = sup, Unit = "pcs", CostPrice = 10m, SellingPrice = 20m
        });
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            Guid.NewGuid(), sup, 1, [new(p, 6m, 10m)], 0m, PaymentMethod.Cash, null, "Seed"));

        var draftId = await takes.StartAsync(InventoryUser, new StockTakeStartInput { LocationId = 1 });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => takes.DiscardDraftAsync(InventoryUser, draftId));

        await takes.DiscardDraftAsync(AdminUser, draftId);
        await Assert.ThrowsAsync<ValidationException>(
            () => takes.ReadAsync(InventoryUser, draftId));

        var appliedId = await takes.StartAsync(InventoryUser, new StockTakeStartInput { LocationId = 1 });
        var saved = await takes.UpsertCountsAsync(InventoryUser, appliedId, new StockTakeDeltaSave(
            "Applied audit",
            [new(p, 5m)],
            UpdateReason: true));
        await takes.ApplyAsync(InventoryUser, appliedId, new StockTakeApply(Guid.NewGuid(), saved.Revision, true));

        await Assert.ThrowsAsync<ValidationException>(
            () => takes.DiscardDraftAsync(AdminUser, appliedId));
    }
}
