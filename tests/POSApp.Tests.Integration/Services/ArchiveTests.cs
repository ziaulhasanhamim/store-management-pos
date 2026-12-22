using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using POSApp.Client.DTOs;
using POSApp.Client.Enums;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using POSApp.Services;
using POSApp.Tests.Integration.Infrastructure;

namespace POSApp.Tests.Integration.Services;

public sealed class ArchiveTests : PosIntegrationTestBase
{
    [Test]
    public async Task SupplierArchive_RequiresZeroBalanceAndRetainsHistoryUntilRestored()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var suppliers = scope.ServiceProvider.GetRequiredService<SupplierService>();
        var records = scope.ServiceProvider.GetRequiredService<RecordAdministration>();
        var ledger = scope.ServiceProvider.GetRequiredService<LedgerService>();

        var id = await inventory.AddSupplierAsync(InventoryUser, "Archive vendor", null, 25m);
        await Assert.ThrowsAsync<ValidationException>(() => records.SetArchiveAsync(AdminUser, "supplier", id, "archive"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => records.SetArchiveAsync(InventoryUser, "supplier", id, "archive"));

        await suppliers.PayAsync(InventoryUser, new SupplierPaymentInput { SupplierId = id, Amount = 25m, Method = PaymentMethod.BankTransfer });
        var archive = await AdminClient.PostAsync($"/suppliers/{id}", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["_handler"] = "supplier-archive", ["ArchiveAction"] = "archive" }));
        archive.EnsureSuccessStatusCode();

        var detail = await suppliers.DetailAsync(InventoryUser, id);
        await detail!.Supplier.IsArchived.Should().BeTrue();
        await detail.Entries.Count.Should().BeGreaterThan(1);
        var archived = await suppliers.ListAsync(InventoryUser, archived: true);
        await archived.Any(row => row.Id == id).Should().BeTrue();
        var options = await inventory.OptionsAsync(InventoryUser);
        await options.Suppliers.Any(row => row.Id == id).Should().BeFalse();
        await Assert.ThrowsAsync<ValidationException>(() => suppliers.PayAsync(InventoryUser,
            new SupplierPaymentInput { SupplierId = id, Amount = 1m, Method = PaymentMethod.BankTransfer }));

        var statement = await ledger.ReadSupplierLedgerAsync(InventoryUser, id, "all", null, null);
        await statement.Entries.Count.Should().BeGreaterThan(0);

        var restore = await AdminClient.PostAsync($"/suppliers/{id}", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["_handler"] = "supplier-archive", ["ArchiveAction"] = "restore" }));
        restore.EnsureSuccessStatusCode();
        await (await inventory.OptionsAsync(InventoryUser)).Suppliers.Any(row => row.Id == id).Should().BeTrue();
    }

    [Test]
    public async Task ProductArchive_PausesPurchasesWhileAllowingSalesAndTransfersAndChecksEveryLocation()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var records = scope.ServiceProvider.GetRequiredService<RecordAdministration>();
        var sales = scope.ServiceProvider.GetRequiredService<SalesService>();
        var transfers = scope.ServiceProvider.GetRequiredService<StockTransferService>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var productId = await inventory.SaveProductAsync(InventoryUser, null, ProductInputFor("Pause test item"));
        await inventory.ReceiveAsync(InventoryUser, Receipt(productId, 3m));

        var pause = await AdminClient.PostAsync($"/items/{productId}", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["_handler"] = "product-archive", ["ArchiveAction"] = "pause" }));
        pause.EnsureSuccessStatusCode();
        var partial = await inventory.ListAsync(InventoryUser, "Pause test item", archive: "partial");
        await partial.Single().ReceivingArchived.Should().BeTrue();
        var receiving = await inventory.ListAsync(InventoryUser, "Pause test item", receivableOnly: true);
        await receiving.Count.Should().BeEqualTo(0);
        await Assert.ThrowsAsync<ValidationException>(() => inventory.ReceiveAsync(InventoryUser, Receipt(productId, 1m)));
        await inventory.ReceiveAsync(InventoryUser, Receipt(productId, -1m));

        var branch = await inventory.AddLocationAsync(InventoryUser, "Archive branch");
        await transfers.TransferItemsAsync(InventoryUser, new(Guid.NewGuid(), 1, branch, [new(productId, 1m)], "Transfer archived stock"));
        await sales.SaveAsync(SalesUser, new(Guid.NewGuid(), 1, 1, [new(productId, 1m, 20m)],
            0m, 20m, PaymentMethod.Cash, "Sell remaining local stock"), complete: true);
        await Assert.ThrowsAsync<ValidationException>(() => records.SetArchiveAsync(AdminUser, "product", productId, "archive"));
        await transfers.TransferItemsAsync(InventoryUser, new(Guid.NewGuid(), branch, 1, [new(productId, 1m)], "Return archive stock"));
        await sales.SaveAsync(SalesUser, new(Guid.NewGuid(), 1, 1, [new(productId, 1m, 20m)],
            0m, 20m, PaymentMethod.Cash, "Sell final unit"), complete: true);

        await records.SetArchiveAsync(AdminUser, "product", productId, "archive");
        var rows = await inventory.ListAsync(InventoryUser, "Pause test item", archive: "archived");
        await rows.Single().IsArchived.Should().BeTrue();
        var archived = await inventory.FindForLocationAsync(InventoryUser, productId, 1);
        await archived!.History.Count.Should().BeGreaterThan(0);
        var active = await inventory.ListAsync(InventoryUser, "Pause test item");
        await active.Count.Should().BeEqualTo(0);
        await (await db.InventoryBalances.AsNoTracking().Where(row => row.ProductId == productId).SumAsync(row => row.QuantityOnHand)).Should().BeEqualTo(0m);

        await records.SetArchiveAsync(AdminUser, "product", productId, "restore");
        await inventory.ReceiveAsync(InventoryUser, Receipt(productId, 1m));
    }

    [Test]
    public async Task SupplierInventory_NameSortWorksInBothDirections()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var valuation = scope.ServiceProvider.GetRequiredService<InventoryValuation>();
        var supplierId = await inventory.AddSupplierAsync(InventoryUser, "Sort vendor", null, 0m);
        await inventory.SaveProductAsync(InventoryUser, null, ProductInputFor("Zulu sort item", supplierId));
        await inventory.SaveProductAsync(InventoryUser, null, ProductInputFor("Alpha sort item", supplierId));

        var ascending = await valuation.ReadAsync(AdminUser, supplierId, sort: "name");
        var descending = await valuation.ReadAsync(AdminUser, supplierId, sort: "name-desc");
        await ascending.Rows.First().Name.Should().BeEqualTo("Alpha sort item");
        await descending.Rows.First().Name.Should().BeEqualTo("Zulu sort item");
    }


    [Test]
    public async Task BulkProductArchive_ReviewsSelectionAndAppliesChangesAtomically()
    {
        await using var scope = CreateScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryService>();
        var records = scope.ServiceProvider.GetRequiredService<RecordAdministration>();
        var inStock = await inventory.SaveProductAsync(InventoryUser, null, ProductInputFor("Batch item with stock"));
        var empty = await inventory.SaveProductAsync(InventoryUser, null, ProductInputFor("Batch empty item"));
        await inventory.ReceiveAsync(InventoryUser, Receipt(inStock, 1m));
        var url = $"/items/bulk-archive?ids={inStock},{empty}";

        var selection = await AdminClient.GetStringAsync(url);
        await selection.Should().Contain("Batch item with stock");
        await selection.Should().Contain("Batch empty item");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            records.SetProductArchivesAsync(InventoryUser, [empty], "archive"));

        var blocked = await SubmitAsync(url, "archive");
        await blocked.Should().Contain($"#{inStock}");
        await blocked.Should().Contain("Set stock to zero");
        await (await records.ReadProductArchiveSelectionAsync(AdminUser, [inStock, empty]))
            .All(product => !product.IsArchived).Should().BeTrue();

        var paused = await SubmitAsync(url, "pause");
        await paused.Should().Contain("Updated 2 products");
        await (await records.ReadProductArchiveSelectionAsync(AdminUser, [inStock, empty]))
            .All(product => product.ReceivingArchived && !product.IsArchived).Should().BeTrue();

        await inventory.ReceiveAsync(InventoryUser, Receipt(inStock, -1m));
        var archived = await SubmitAsync(url, "archive");
        await archived.Should().Contain("Updated 2 products");
        await (await records.ReadProductArchiveSelectionAsync(AdminUser, [inStock, empty]))
            .All(product => product.IsArchived).Should().BeTrue();

        var restored = await SubmitAsync(url, "restore");
        await restored.Should().Contain("Updated 2 products");
        await (await records.ReadProductArchiveSelectionAsync(AdminUser, [inStock, empty]))
            .All(product => !product.IsArchived && !product.ReceivingArchived).Should().BeTrue();

        async Task<string> SubmitAsync(string path, string change)
        {
            var response = await AdminClient.PostAsync(path, new FormUrlEncodedContent(
                new Dictionary<string, string> { ["_handler"] = "bulk-product-archive", ["ArchiveAction"] = change }));
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync();
        }
    }

    private static ProductInput ProductInputFor(string name, int supplierId = 1) => new()
    {
        Name = name, Unit = "piece", CostPrice = 10m, SellingPrice = 20m, SupplierId = supplierId, CategoryId = 1
    };

    private static ReceiveCommand Receipt(int productId, decimal quantity) =>
        new(Guid.NewGuid(), 1, 1, [new(productId, quantity, 10m)], Math.Max(0m, quantity * 10m),
            PaymentMethod.BankTransfer, null, null);
}
