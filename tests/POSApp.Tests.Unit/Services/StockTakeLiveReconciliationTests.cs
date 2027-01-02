using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using POSApp.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Security;

namespace POSApp.Tests.Unit.Services;

public class StockTakeLiveReconciliationTests
{
    private static StockTakeItem MakeItem(int productId = 1, string name = "Widget", decimal expected = 5m, decimal unitCost = 10m, int lastMovementId = 10) =>
        new()
        {
            ProductId = productId,
            ProductName = name,
            Unit = "pcs",
            AllowFractionUnit = false,
            ExpectedQuantity = expected,
            UnitCost = unitCost,
            LastMovementId = lastMovementId,
            IsIncluded = true
        };

    private static StockTakeLiveReconciliation.LiveStockSnapshot Snapshot(decimal qty, int movementId, decimal cost = 10m, bool allowFraction = false, string name = "Widget") =>
        new(qty, cost, movementId, allowFraction, name, "BC-1", "pcs");

    [Test]
    public async Task IsPhysicalMovement_ClassifiesPhysicalAndNonPhysicalTypesAccurately()
    {
        await StockTakeLiveReconciliation.IsPhysicalMovement(InventoryMovementType.Sale).Should().BeTrue();
        await StockTakeLiveReconciliation.IsPhysicalMovement(InventoryMovementType.SaleReturn).Should().BeTrue();
        await StockTakeLiveReconciliation.IsPhysicalMovement(InventoryMovementType.Purchase).Should().BeTrue();
        await StockTakeLiveReconciliation.IsPhysicalMovement(InventoryMovementType.PurchaseReturn).Should().BeTrue();
        await StockTakeLiveReconciliation.IsPhysicalMovement(InventoryMovementType.TransferOut).Should().BeTrue();
        await StockTakeLiveReconciliation.IsPhysicalMovement(InventoryMovementType.TransferIn).Should().BeTrue();

        await StockTakeLiveReconciliation.IsPhysicalMovement(InventoryMovementType.Adjustment).Should().BeFalse();
        await StockTakeLiveReconciliation.IsPhysicalMovement(InventoryMovementType.TransactionReversal).Should().BeFalse();
        await StockTakeLiveReconciliation.IsPhysicalMovement(InventoryMovementType.Opening).Should().BeFalse();
    }

    [Test]
    public async Task Scenario1_Count3ThenSell1_RollsForwardTo2Vs2WithZeroVariance()
    {
        var item = MakeItem(expected: 3m, lastMovementId: 10);
        var now = new DateTimeOffset(2027, 1, 1, 9, 0, 0, TimeSpan.Zero);
        StockTakeLiveReconciliation.StampLiveCount(item, Snapshot(3m, 10), 3m, now, actorId: 2);

        var outcome = StockTakeLiveReconciliation.ReconcileItem(
            item,
            Snapshot(2m, 11),
            [new(11, InventoryMovementType.Sale, -1m)]);

        await outcome.RolledForward.Should().BeTrue();
        await outcome.FlaggedForRecount.Should().BeFalse();
        await outcome.AppliedDelta.Should().BeEqualTo(-1m);
        await item.ExpectedQuantity.Should().BeEqualTo(2m);
        await item.CountedQuantity.Should().BeEqualTo(2m);
        await item.BaselineExpectedQuantity.Should().BeEqualTo(3m);
        await item.BaselineCountedQuantity.Should().BeEqualTo(3m);
        await item.PostCountMovementDelta.Should().BeEqualTo(-1m);
        await item.LastMovementId.Should().BeEqualTo(11);
        await item.NeedsRecount.Should().BeFalse();
    }

    [Test]
    public async Task Scenario2_RealShortagePlusPostCountSale_PreservesExactVariance()
    {
        var item = MakeItem(expected: 5m, lastMovementId: 20);
        var now = new DateTimeOffset(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);
        // Book = 5, actual physical = 3 (real shortage of -2)
        StockTakeLiveReconciliation.StampLiveCount(item, Snapshot(5m, 20), 3m, now, actorId: 2);

        // Customer buys 1 unit after count -> book drops to 4, shelf drops to 2
        var outcome = StockTakeLiveReconciliation.ReconcileItem(
            item,
            Snapshot(4m, 21),
            [new(21, InventoryMovementType.Sale, -1m)]);

        await outcome.RolledForward.Should().BeTrue();
        await outcome.FlaggedForRecount.Should().BeFalse();
        await item.ExpectedQuantity.Should().BeEqualTo(4m);
        await item.CountedQuantity.Should().BeEqualTo(2m);
        await (item.CountedQuantity!.Value - item.ExpectedQuantity).Should().BeEqualTo(-2m);
        await item.BaselineExpectedQuantity.Should().BeEqualTo(5m);
        await item.BaselineCountedQuantity.Should().BeEqualTo(3m);
        await item.PostCountMovementDelta.Should().BeEqualTo(-1m);
    }

    [Test]
    public async Task Scenario3_PostCountReceivingAndMultiStepPhysicalMovements_RollForwardCumulatively()
    {
        var item = MakeItem(expected: 5m, lastMovementId: 30);
        var now = new DateTimeOffset(2027, 1, 1, 11, 0, 0, TimeSpan.Zero);
        StockTakeLiveReconciliation.StampLiveCount(item, Snapshot(5m, 30), 5m, now, actorId: 2);

        // First sync: Purchase receives +10
        var first = StockTakeLiveReconciliation.ReconcileItem(
            item,
            Snapshot(15m, 31),
            [new(31, InventoryMovementType.Purchase, 10m)]);

        await first.RolledForward.Should().BeTrue();
        await item.ExpectedQuantity.Should().BeEqualTo(15m);
        await item.CountedQuantity.Should().BeEqualTo(15m);
        await item.PostCountMovementDelta.Should().BeEqualTo(10m);
        await item.BaselineCountedQuantity.Should().BeEqualTo(5m);

        // Second sync: Sale -3 and TransferIn +2 (net -1)
        var second = StockTakeLiveReconciliation.ReconcileItem(
            item,
            Snapshot(14m, 33),
            [
                new(32, InventoryMovementType.Sale, -3m),
                new(33, InventoryMovementType.TransferIn, 2m)
            ]);

        await second.RolledForward.Should().BeTrue();
        await item.ExpectedQuantity.Should().BeEqualTo(14m);
        await item.CountedQuantity.Should().BeEqualTo(14m);
        await item.PostCountMovementDelta.Should().BeEqualTo(9m);
        await item.BaselineExpectedQuantity.Should().BeEqualTo(5m);
        await item.BaselineCountedQuantity.Should().BeEqualTo(5m);
        await item.LastMovementId.Should().BeEqualTo(33);
    }

    [Test]
    public async Task Scenario4_Day1StartDay2SaleDay3Count_SnapshotsLiveStockAtCountTime()
    {
        // Day 1: item added with Expected=5, Counted=null
        var item = MakeItem(expected: 5m, lastMovementId: 40);

        // Day 2: uncounted item silently refreshes on sync (sale of -2 brings live stock to 3)
        var day2 = StockTakeLiveReconciliation.ReconcileItem(item, Snapshot(3m, 41), []);
        await day2.RolledForward.Should().BeFalse();
        await day2.FlaggedForRecount.Should().BeFalse();
        await item.ExpectedQuantity.Should().BeEqualTo(3m);
        await item.CountedQuantity.Should().BeNull();
        await item.LastMovementId.Should().BeEqualTo(41);

        // Day 3: another sale of -1 happened (live=2, movementId=42), staff counts 2 on shelf
        var day3Time = new DateTimeOffset(2027, 1, 3, 14, 0, 0, TimeSpan.Zero);
        StockTakeLiveReconciliation.StampLiveCount(item, Snapshot(2m, 42), 2m, day3Time, actorId: 7);

        await item.ExpectedQuantity.Should().BeEqualTo(2m);
        await item.BaselineExpectedQuantity.Should().BeEqualTo(2m);
        await item.CountedQuantity.Should().BeEqualTo(2m);
        await item.BaselineCountedQuantity.Should().BeEqualTo(2m);
        await item.PostCountMovementDelta.Should().BeEqualTo(0m);
        await item.LastMovementId.Should().BeEqualTo(42);
        await item.CountedAt.Should().BeEqualTo(day3Time);
        await item.CountedByUserId.Should().BeEqualTo(7);
        await item.NeedsRecount.Should().BeFalse();
    }

    [Test]
    public async Task Scenario5_NegativeRollForwardGuard_FlagsNeedsRecountAndClearsCount()
    {
        var item = MakeItem(expected: 5m, lastMovementId: 50);
        StockTakeLiveReconciliation.StampLiveCount(item, Snapshot(5m, 50), 1m, DateTimeOffset.UtcNow, actorId: 2);

        // Sale of 3 after counting only 1 would roll counted to 1 - 3 = -2 (physically impossible)
        var outcome = StockTakeLiveReconciliation.ReconcileItem(
            item,
            Snapshot(2m, 51),
            [new(51, InventoryMovementType.Sale, -3m)]);

        await outcome.RolledForward.Should().BeFalse();
        await outcome.FlaggedForRecount.Should().BeTrue();
        await item.NeedsRecount.Should().BeTrue();
        await item.CountedQuantity.Should().BeNull();
        await item.ExpectedQuantity.Should().BeEqualTo(2m);
        await item.LastMovementId.Should().BeEqualTo(51);
        await item.PostCountMovementDelta.Should().BeEqualTo(0m);
        await (item.RecountReason ?? "").Contains("negative", StringComparison.OrdinalIgnoreCase).Should().BeTrue();
    }

    [Test]
    public async Task Scenario6_NonPhysicalMovementsOrLedgerMismatch_FlagNeedsRecount()
    {
        // 6a: Adjustment
        var adjItem = MakeItem(productId: 1, expected: 5m, lastMovementId: 60);
        StockTakeLiveReconciliation.StampLiveCount(adjItem, Snapshot(5m, 60), 5m, DateTimeOffset.UtcNow, actorId: 2);
        var adjOutcome = StockTakeLiveReconciliation.ReconcileItem(
            adjItem,
            Snapshot(7m, 61),
            [new(61, InventoryMovementType.Adjustment, 2m)]);

        await adjOutcome.FlaggedForRecount.Should().BeTrue();
        await adjItem.NeedsRecount.Should().BeTrue();
        await adjItem.CountedQuantity.Should().BeNull();
        await adjItem.ExpectedQuantity.Should().BeEqualTo(7m);
        await (adjItem.RecountReason ?? "").Contains("Adjustment", StringComparison.OrdinalIgnoreCase).Should().BeTrue();

        // 6b: TransactionReversal (void)
        var voidItem = MakeItem(productId: 2, expected: 5m, lastMovementId: 70);
        StockTakeLiveReconciliation.StampLiveCount(voidItem, Snapshot(5m, 70), 5m, DateTimeOffset.UtcNow, actorId: 2);
        var voidOutcome = StockTakeLiveReconciliation.ReconcileItem(
            voidItem,
            Snapshot(6m, 71),
            [new(71, InventoryMovementType.TransactionReversal, 1m)]);

        await voidOutcome.FlaggedForRecount.Should().BeTrue();
        await voidItem.NeedsRecount.Should().BeTrue();
        await voidItem.CountedQuantity.Should().BeNull();
        await (voidItem.RecountReason ?? "").Contains("Reversal", StringComparison.OrdinalIgnoreCase).Should().BeTrue();

        // 6c: Ledger delta mismatch vs live balance
        var mismatchItem = MakeItem(productId: 3, expected: 5m, lastMovementId: 80);
        StockTakeLiveReconciliation.StampLiveCount(mismatchItem, Snapshot(5m, 80), 5m, DateTimeOffset.UtcNow, actorId: 2);
        var mismatchOutcome = StockTakeLiveReconciliation.ReconcileItem(
            mismatchItem,
            Snapshot(9m, 81),
            [new(81, InventoryMovementType.Sale, -1m)]); // 5 - 1 = 4 != 9

        await mismatchOutcome.FlaggedForRecount.Should().BeTrue();
        await mismatchItem.NeedsRecount.Should().BeTrue();
        await mismatchItem.CountedQuantity.Should().BeNull();
        await mismatchItem.ExpectedQuantity.Should().BeEqualTo(9m);
    }

    [Test]
    public async Task Scenario7_IndependentMultiUserStampsAndClearCount_PreservePerItemAuditAndValidateFractions()
    {
        var itemA = MakeItem(productId: 101, name: "Item A", expected: 8m, lastMovementId: 90);
        var itemB = MakeItem(productId: 102, name: "Item B", expected: 4m, lastMovementId: 91);
        var t1 = new DateTimeOffset(2027, 1, 2, 8, 15, 0, TimeSpan.Zero);
        var t2 = new DateTimeOffset(2027, 1, 2, 8, 16, 0, TimeSpan.Zero);

        StockTakeLiveReconciliation.StampLiveCount(itemA, Snapshot(8m, 90, name: "Item A"), 8m, t1, actorId: 1);
        StockTakeLiveReconciliation.StampLiveCount(itemB, Snapshot(4m, 91, name: "Item B"), 3m, t2, actorId: 2);

        await itemA.CountedByUserId.Should().BeEqualTo(1);
        await itemA.CountedAt.Should().BeEqualTo(t1);
        await itemB.CountedByUserId.Should().BeEqualTo(2);
        await itemB.CountedAt.Should().BeEqualTo(t2);

        // Clearing itemB resets all live-tracking fields and refreshes Expected/LastMovementId
        StockTakeLiveReconciliation.ClearCount(itemB, Snapshot(6m, 95, name: "Item B"));
        await itemB.CountedQuantity.Should().BeNull();
        await itemB.BaselineExpectedQuantity.Should().BeNull();
        await itemB.BaselineCountedQuantity.Should().BeNull();
        await itemB.PostCountMovementDelta.Should().BeEqualTo(0m);
        await itemB.CountedAt.Should().BeNull();
        await itemB.CountedByUserId.Should().BeNull();
        await itemB.NeedsRecount.Should().BeFalse();
        await itemB.RecountReason.Should().BeNull();
        await itemB.ExpectedQuantity.Should().BeEqualTo(6m);
        await itemB.LastMovementId.Should().BeEqualTo(95);

        // Non-fractional product rejects fractional count
        await Assert.ThrowsAsync<ValidationException>(() =>
        {
            StockTakeLiveReconciliation.StampLiveCount(itemA, Snapshot(8m, 90, allowFraction: false, name: "Item A"), 2.5m, t1, actorId: 1);
            return Task.CompletedTask;
        });
    }

    [Test]
    public async Task NameAndNote_StartValidateUpdateIndependentlyAndReturnInQueries()
    {
        var dbName = Guid.NewGuid().ToString();
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(options =>
            options.UseInMemoryDatabase(dbName)
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));

        await using var provider = services.BuildServiceProvider();
        var scopes = provider.GetRequiredService<IServiceScopeFactory>();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["BusinessTimeZone"] = "Asia/Dhaka",
            ["StoreName"] = "RetailPOS"
        }).Build();

        await using (var seedScope = scopes.CreateAsyncScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Roles.Add(new() { Id = 1, Name = AppRoles.Admin, NormalizedName = "ADMIN" });
            db.Users.Add(new() { Id = 1, UserName = "manager", NormalizedUserName = "MANAGER" });
            db.UserRoles.Add(new() { RoleId = 1, UserId = 1 });
            db.StockLocations.Add(new() { Id = 1, Name = "Main Store", Code = "MAIN", CanSell = true });
            db.Categories.Add(new() { Id = 1, Name = "General" });
            db.Suppliers.Add(new() { Id = 1, Name = "Default Supplier" });
            db.Products.Add(new()
            {
                Id = 1,
                Name = "Test Widget",
                Unit = "pcs",
                CategoryId = 1,
                SupplierId = 1,
                CostPrice = 10m,
                SellingPrice = 20m
            });
            await db.SaveChangesAsync();
        }

        var actor = new ClaimsPrincipal(new ClaimsIdentity([
            new(ClaimTypes.NameIdentifier, "1"),
            new(ClaimTypes.Name, "manager"),
            new(ClaimTypes.Role, AppRoles.Admin)
        ], "test"));

        var service = new StockTakeService(scopes, config);

        // Oversized Name / Note rejected on StartAsync
        await Assert.ThrowsAsync<ValidationException>(() =>
            service.StartAsync(actor, new StockTakeStartInput
            {
                LocationId = 1,
                Name = new string('A', 161)
            }));
        await Assert.ThrowsAsync<ValidationException>(() =>
            service.StartAsync(actor, new StockTakeStartInput
            {
                LocationId = 1,
                Note = new string('B', 2001)
            }));

        // StartAsync stores trimmed Name and Note
        var takeId = await service.StartAsync(actor, new StockTakeStartInput
        {
            LocationId = 1,
            Name = "  Yearly Stock Take 2027  ",
            Note = "  Aisles A-C full count  "
        });

        var readInitial = await service.ReadAsync(actor, takeId);
        await readInitial.Name.Should().BeEqualTo("Yearly Stock Take 2027");
        await readInitial.Note.Should().BeEqualTo("Aisles A-C full count");

        var historyInitial = await service.HistoryPageAsync(actor);
        var histRow = historyInitial.Items.Single(r => r.Id == takeId);
        await histRow.Name.Should().BeEqualTo("Yearly Stock Take 2027");
        await histRow.Note.Should().BeEqualTo("Aisles A-C full count");

        var browseInitial = await service.BrowseAsync(actor, takeId);
        await browseInitial.Name.Should().BeEqualTo("Yearly Stock Take 2027");
        await browseInitial.Note.Should().BeEqualTo("Aisles A-C full count");

        // Oversized Name / Note rejected on UpsertCountsAsync when UpdateMetadata is true
        await Assert.ThrowsAsync<ValidationException>(() =>
            service.UpsertCountsAsync(actor, takeId, new StockTakeDeltaSave(
                null, [], UpdateReason: false, Name: new string('X', 161), Note: "ok", UpdateMetadata: true)));
        await Assert.ThrowsAsync<ValidationException>(() =>
            service.UpsertCountsAsync(actor, takeId, new StockTakeDeltaSave(
                null, [], UpdateReason: false, Name: "ok", Note: new string('Y', 2001), UpdateMetadata: true)));

        // UpsertCountsAsync updates Name & Note independently of counts (Counts empty)
        var updated = await service.UpsertCountsAsync(actor, takeId, new StockTakeDeltaSave(
            null, [], UpdateReason: false, Name: "  Q1 Audit 2027  ", Note: "  Updated scope  ", UpdateMetadata: true));
        await updated.Name.Should().BeEqualTo("Q1 Audit 2027");
        await updated.Note.Should().BeEqualTo("Updated scope");
        await updated.Reason.Should().BeEqualTo("");
        await updated.Revision.Should().BeEqualTo(readInitial.Revision + 1);

        var readAfter = await service.ReadAsync(actor, takeId);
        await readAfter.Name.Should().BeEqualTo("Q1 Audit 2027");
        await readAfter.Note.Should().BeEqualTo("Updated scope");

        var historyAfter = await service.HistoryPageAsync(actor);
        var histAfterRow = historyAfter.Items.Single(r => r.Id == takeId);
        await histAfterRow.Name.Should().BeEqualTo("Q1 Audit 2027");
        await histAfterRow.Note.Should().BeEqualTo("Updated scope");

        var browseAfter = await service.BrowseAsync(actor, takeId);
        await browseAfter.Name.Should().BeEqualTo("Q1 Audit 2027");
        await browseAfter.Note.Should().BeEqualTo("Updated scope");

        // When UpdateMetadata is false, Name and Note remain unchanged
        var ignoredMeta = await service.UpsertCountsAsync(actor, takeId, new StockTakeDeltaSave(
            null, [new StockTakeCount(1, 3m)], UpdateReason: false, Name: "Should Not Apply", Note: "Ignored", UpdateMetadata: false));
        await ignoredMeta.Name.Should().BeEqualTo("Q1 Audit 2027");
        await ignoredMeta.Note.Should().BeEqualTo("Updated scope");
        await ignoredMeta.Items.Single(i => i.ProductId == 1).Counted.Should().BeEqualTo(3m);
    }
}
