using Microsoft.Extensions.DependencyInjection;
using POSApp.Client.DTOs;
using POSApp.Client.Enums;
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
    public async Task RefreshAsync_ClearsCountOnlyForMovedItemsAndReportsRecountIds()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var takes = scope.ServiceProvider.GetRequiredService<StockTakeService>();

        var cat = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput { Name = "ST Refresh Cat" });
        var sup = await inventory.AddSupplierAsync(InventoryUser, "ST Refresh Sup", null, 0m);
        var movedId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "ST Moved Item", CategoryId = cat, SupplierId = sup, Unit = "pcs", CostPrice = 10m, SellingPrice = 20m
        });
        var stableId = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "ST Stable Item", CategoryId = cat, SupplierId = sup, Unit = "pcs", CostPrice = 10m, SellingPrice = 20m
        });
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            Guid.NewGuid(), sup, 1, [new(movedId, 5m, 10m), new(stableId, 4m, 10m)], 0m, PaymentMethod.Cash, null, "Seed"));

        var takeId = await takes.StartAsync(InventoryUser, new StockTakeStartInput { LocationId = 1 });
        var page = await takes.ReadAsync(InventoryUser, takeId);
        var saved = await takes.SaveAsync(InventoryUser, takeId, new StockTakeSave(
            page.Revision,
            "Audit",
            page.Items.Select(item => new StockTakeCount(
                item.ProductId,
                item.ProductId == movedId ? 5m : item.ProductId == stableId ? 4m : null)
            {
                Snapshot = item
            }).ToArray()));

        // Live sale changes stock for movedId only
        await sales.SaveAsync(SalesUser, new(Guid.NewGuid(), 1, 1, [new(movedId, 1m, 20m)],
            0m, 20m, PaymentMethod.Cash, "Live sale during count"), complete: true);

        var refreshed = await takes.RefreshAsync(InventoryUser, takeId, new StockTakeRefresh(saved.Revision));
        await refreshed.RecountProductIds.Contains(movedId).Should().BeTrue();
        await refreshed.RecountProductIds.Contains(stableId).Should().BeFalse();

        var movedItem = refreshed.Items.Single(i => i.ProductId == movedId);
        var stableItem = refreshed.Items.Single(i => i.ProductId == stableId);
        await movedItem.Counted.Should().BeNull();
        await movedItem.Expected.Should().BeEqualTo(4m);
        await stableItem.Counted.Should().BeEqualTo(4m);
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
        var page = await takes.ReadAsync(InventoryUser, takeId);
        await takes.SaveAsync(InventoryUser, takeId, new StockTakeSave(
            page.Revision,
            "",
            page.Items.Select(item =>
            {
                decimal? qty = item.ProductId == pMatch ? 5m
                    : item.ProductId == pShort ? 3m
                    : item.ProductId == pExtra ? 8m
                    : null;
                return new StockTakeCount(item.ProductId, qty) { Snapshot = item };
            }).ToArray()));

        var list = await takes.BrowseAsync(InventoryUser, takeId, status: "differences", categoryId: cat);
        await list.TotalScoped.Should().BeEqualTo(4);
        await list.Counted.Should().BeEqualTo(3);
        await list.Uncounted.Should().BeEqualTo(1);
        await list.Matched.Should().BeEqualTo(1);
        await list.Shortages.Should().BeEqualTo(1);
        await list.Extras.Should().BeEqualTo(1);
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
        await takes.DiscardDraftAsync(InventoryUser, draftId);
        await Assert.ThrowsAsync<System.ComponentModel.DataAnnotations.ValidationException>(
            () => takes.ReadAsync(InventoryUser, draftId));

        var appliedId = await takes.StartAsync(InventoryUser, new StockTakeStartInput { LocationId = 1 });
        var page = await takes.ReadAsync(InventoryUser, appliedId);
        var saved = await takes.SaveAsync(InventoryUser, appliedId, new StockTakeSave(
            page.Revision,
            "Applied audit",
            page.Items.Select(item => new StockTakeCount(item.ProductId, item.ProductId == p ? 5m : null)
            {
                Snapshot = item
            }).ToArray()));
        await takes.ApplyAsync(InventoryUser, appliedId, new StockTakeApply(Guid.NewGuid(), saved.Revision, true));

        await Assert.ThrowsAsync<System.ComponentModel.DataAnnotations.ValidationException>(
            () => takes.DiscardDraftAsync(InventoryUser, appliedId));
    }
}
