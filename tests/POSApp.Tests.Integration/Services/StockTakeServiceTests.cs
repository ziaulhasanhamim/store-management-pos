using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.DependencyInjection;
using POSApp.Client.DTOs;
using POSApp.Client.Enums;
using POSApp.Services;
using POSApp.Tests.Integration.Infrastructure;

namespace POSApp.Tests.Integration.Services;

public sealed class StockTakeServiceTests : PosIntegrationTestBase
{
    [Test]
    public async Task StartAsync_SupportsFullPartialAndQuickScopes()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var takes = scope.ServiceProvider.GetRequiredService<StockTakeService>();

        var catA = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput { Name = "ST Cat Alpha" });
        var catB = await inventory.SaveCategoryAsync(InventoryUser, new CategoryInput { Name = "ST Cat Beta" });
        var supA = await inventory.AddSupplierAsync(InventoryUser, "ST Supplier A", null, 0m);
        var supB = await inventory.AddSupplierAsync(InventoryUser, "ST Supplier B", null, 0m);

        var p1 = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "ST Scope Item 1", CategoryId = catA, SupplierId = supA, Unit = "pcs", CostPrice = 10m, SellingPrice = 20m
        });
        var p2 = await inventory.SaveProductAsync(InventoryUser, null, new ProductInput
        {
            Name = "ST Scope Item 2", CategoryId = catB, SupplierId = supB, Unit = "pcs", CostPrice = 15m, SellingPrice = 30m
        });
        await inventory.ReceiveAsync(InventoryUser, new ReceiveCommand(
            Guid.NewGuid(), supA, 1, [new(p1, 5m, 10m)], 0m, PaymentMethod.Cash, null, "Initial stock"));

        // Partial requires at least one filter
        await Assert.ThrowsAsync<ValidationException>(() => takes.StartAsync(InventoryUser, new StockTakeStartInput
        {
            LocationId = 1,
            Scope = "partial"
        }));

        // Quick starts with zero pre-populated rows
        var quickId = await takes.StartAsync(InventoryUser, new StockTakeStartInput
        {
            LocationId = 1,
            Scope = "quick"
        });
        var quickPage = await takes.ReadAsync(InventoryUser, quickId);
        await quickPage.Items.Count.Should().BeEqualTo(0);

        // Partial by category scopes only catA items
        var catTakeId = await takes.StartAsync(InventoryUser, new StockTakeStartInput
        {
            LocationId = 1,
            Scope = "partial",
            CategoryId = catA
        });
        var catPage = await takes.ReadAsync(InventoryUser, catTakeId);
        await catPage.Items.Any(i => i.ProductId == p1).Should().BeTrue();
        await catPage.Items.Any(i => i.ProductId == p2).Should().BeFalse();
        await catPage.Items.Single(i => i.ProductId == p1).Category.Should().BeEqualTo("ST Cat Alpha");

        // Partial by supplier scopes only supB items
        var supTakeId = await takes.StartAsync(InventoryUser, new StockTakeStartInput
        {
            LocationId = 1,
            Scope = "partial",
            SupplierId = supB
        });
        var supPage = await takes.ReadAsync(InventoryUser, supTakeId);
        await supPage.Items.Any(i => i.ProductId == p2).Should().BeTrue();
        await supPage.Items.Any(i => i.ProductId == p1).Should().BeFalse();

        // Full includes both
        var fullId = await takes.StartAsync(InventoryUser, new StockTakeStartInput
        {
            LocationId = 1,
            Scope = "full"
        });
        var fullPage = await takes.ReadAsync(InventoryUser, fullId);
        await fullPage.Items.Any(i => i.ProductId == p1).Should().BeTrue();
        await fullPage.Items.Any(i => i.ProductId == p2).Should().BeTrue();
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

        var takeId = await takes.StartAsync(InventoryUser, new StockTakeStartInput
        {
            LocationId = 1,
            Scope = "partial",
            CategoryId = cat
        });
        var page = await takes.ReadAsync(InventoryUser, takeId);
        var saved = await takes.SaveAsync(InventoryUser, takeId, new StockTakeSave(
            page.Revision,
            "Audit",
            page.Items.Select(item => new StockTakeCount(item.ProductId, item.ProductId == movedId ? 5m : 4m)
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

        var takeId = await takes.StartAsync(InventoryUser, new StockTakeStartInput
        {
            LocationId = 1,
            Scope = "partial",
            CategoryId = cat
        });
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

        var list = await takes.BrowseAsync(InventoryUser, takeId, status: "differences");
        await list.TotalScoped.Should().BeEqualTo(4);
        await list.Counted.Should().BeEqualTo(3);
        await list.Uncounted.Should().BeEqualTo(1);
        await list.Matched.Should().BeEqualTo(1);
        await list.Shortages.Should().BeEqualTo(1);
        await list.Extras.Should().BeEqualTo(1);
        await list.Count.Should().BeEqualTo(2); // differences = shortage + extra
    }
}
