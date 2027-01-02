using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using POSApp.Persistence;

namespace POSApp.Services;

public sealed partial class StockTakeService(IServiceScopeFactory scopes, IConfiguration configuration)
{
    public async Task<IReadOnlyList<StockTakeRow>> HistoryAsync(ClaimsPrincipal actor, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppRoles.InventoryManager, ct);
        var takes = await db.StockTakes.AsNoTracking().Where(take => !take.IsVoided).Include(take => take.StockLocation)
            .Include(take => take.Items.Where(item => item.IsIncluded || item.CountedQuantity != null)).OrderByDescending(take => take.Id).Take(100).ToArrayAsync(ct);
        return takes.Select(take => new StockTakeRow(take.Id, take.StockLocation!.Name, take.BusinessDate,
            take.Items.Count(item => item.CountedQuantity.HasValue), take.Items.Count,
            take.Items.Sum(item => Round(((item.CountedQuantity ?? item.ExpectedQuantity) - item.ExpectedQuantity) * item.UnitCost)),
            take.CompletedAt)
        {
            Name = take.Name,
            Note = take.Note
        }).ToArray();
    }

    public async Task<PagedResult<StockTakeRow>> HistoryPageAsync(ClaimsPrincipal actor,
        int page = 1, int pageSize = 30, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppRoles.InventoryManager, ct);
        var result = await db.StockTakes.AsNoTracking().Where(take => !take.IsVoided).Include(take => take.StockLocation)
            .Include(take => take.Items.Where(item => item.IsIncluded || item.CountedQuantity != null))
            .OrderByDescending(take => take.Id).ToPageAsync(page, pageSize, ct);
        return new(result.Items.Select(take => new StockTakeRow(take.Id, take.StockLocation!.Name, take.BusinessDate,
            take.Items.Count(item => item.CountedQuantity.HasValue), take.Items.Count,
            take.Items.Sum(item => Round(((item.CountedQuantity ?? item.ExpectedQuantity) - item.ExpectedQuantity) * item.UnitCost)),
            take.CompletedAt)
        {
            Name = take.Name,
            Note = take.Note
        }).ToArray(), result.Pagination);
    }

    public async Task<int> StartAsync(ClaimsPrincipal actor, StockTakeStartInput input, CancellationToken ct = default)
    {
        return await StoreOperation.RunAsync<int>(async () =>
        {
            if (input.RequestId == Guid.Empty)
            {
                throw new ValidationException("A stock take reference is required.");
            }
            var name = (input.Name ?? "").Trim();
            var note = (input.Note ?? "").Trim();
            if (name.Length > 160)
            {
                throw new ValidationException("Keep the stock take name within 160 characters.");
            }
            if (note.Length > 2000)
            {
                throw new ValidationException("Keep the stock take note within 2,000 characters.");
            }
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var actorId = await StoreAccess.RequireAsync(db, actor, AppRoles.InventoryManager, ct);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var previous = await db.StockTakes.SingleOrDefaultAsync(take => take.RequestId == input.RequestId, ct);
            if (previous is not null)
            {
                if (previous.StockLocationId != input.LocationId)
                {
                    throw new ValidationException("This reference was used for another location.");
                }
                return previous.Id;
            }
            var date = await AccountingCalendar.SelectedAsync(db, actorId, configuration, ct);
            await AccountingCalendar.EnsureOpenAsync(db, date, ct);
            if (!await db.StockLocations.AnyAsync(location => location.Id == input.LocationId && !location.IsDeleted, ct))
            {
                throw new ValidationException("Choose an active stock location.");
            }
            var take = new StockTake
            {
                RequestId = input.RequestId,
                StockLocationId = input.LocationId,
                BusinessDate = date,
                Name = name,
                Note = note,
                CreatedByUserId = actorId
            };
            db.StockTakes.Add(take);

            var productIds = await db.Products.AsNoTracking()
                .Where(p => !p.IsNonStocked && (!p.IsDeleted || p.InventoryBalances.Any(b => b.StockLocationId == input.LocationId && b.QuantityOnHand != 0)))
                .Select(p => p.Id)
                .ToArrayAsync(ct);

            var snapshots = await SnapshotsAsync(db, input.LocationId, productIds, ct);
            foreach (var stock in snapshots.OrderBy(s => s.Name))
            {
                take.Items.Add(new StockTakeItem
                {
                    ProductId = stock.Id,
                    ProductName = stock.Name,
                    Barcode = stock.Barcode,
                    Unit = stock.Unit,
                    AllowFractionUnit = stock.AllowFraction,
                    ExpectedQuantity = stock.Quantity,
                    UnitCost = stock.Cost,
                    LastMovementId = stock.MovementId,
                    CountedQuantity = null,
                    IsIncluded = true
                });
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return take.Id;
        }, ct);
    }

    public async Task<StockTakePage> ReadAsync(ClaimsPrincipal actor, int id, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppRoles.InventoryManager, ct);
        return await PageAsync(db, await LoadAsync(db, id, ct), ct);
    }

    public async Task<IReadOnlyList<StockTakeLine>> SearchAsync(ClaimsPrincipal actor, int id, string? search,
        CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppRoles.InventoryManager, ct);
        var locationId = await db.StockTakes.Where(take => take.Id == id)
            .Select(take => (int?)take.StockLocationId).SingleOrDefaultAsync(ct)
            ?? throw new ValidationException("Stock take not found.");
        var term = search?.Trim() ?? "";
        if (term.Length == 0)
        {
            return [];
        }
        if (term.Length > 200)
        {
            throw new ValidationException("Keep product searches within 200 characters.");
        }
        int.TryParse(term.TrimStart('#'), out var productId);
        var normalized = NameNormalization.Normalize(term);
        var ids = await db.Products.AsNoTracking()
            .Where(product => !product.IsNonStocked && (!product.IsDeleted
                || product.InventoryBalances.Any(balance => balance.StockLocationId == locationId && balance.QuantityOnHand != 0)))
            .Where(product => product.Id == productId || product.NormalizedName.Contains(normalized)
                || product.Barcode != null && product.Barcode.ToUpper().Contains(normalized))
            .OrderByDescending(product => product.Barcode != null && product.Barcode.ToUpper() == normalized)
            .ThenByDescending(product => product.Id == productId)
            .ThenBy(product => product.Name)
            .ThenBy(product => product.Id)
            .Select(product => product.Id).Take(12).ToArrayAsync(ct);
        var matches = (await SnapshotsAsync(db, locationId, ids, ct)).ToDictionary(stock => stock.Id);
        return ids.Select(product => matches[product]).Select(stock => new StockTakeLine(
            stock.Id, stock.Name, stock.Barcode, stock.Unit, stock.AllowFraction, stock.Quantity, null, stock.Cost)
        {
            LastMovementId = stock.MovementId,
            CategoryId = stock.CategoryId,
            Category = stock.Category
        }).ToArray();
    }

    public async Task<StockTakePage> UpsertCountsAsync(ClaimsPrincipal actor, int id, StockTakeDeltaSave input,
        CancellationToken ct = default)
    {
        return await StoreOperation.RunAsync<StockTakePage>(async () =>
        {
            if (input is null || input.Counts is null
                || input.Counts.Any(count => count is null)
                || input.Counts.Select(count => count.ProductId).Distinct().Count() != input.Counts.Count
                || (input.UpdateReason && (input.Reason ?? "").Length > 2000))
            {
                throw new ValidationException("Enter valid counts and keep the reason within 2,000 characters.");
            }
            var trimmedName = (input.Name ?? "").Trim();
            var trimmedNote = (input.Note ?? "").Trim();
            if (input.UpdateMetadata)
            {
                if (trimmedName.Length > 160)
                {
                    throw new ValidationException("Keep the stock take name within 160 characters.");
                }
                if (trimmedNote.Length > 2000)
                {
                    throw new ValidationException("Keep the stock take note within 2,000 characters.");
                }
            }
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var actorId = await StoreAccess.RequireAsync(db, actor, AppRoles.InventoryManager, ct);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var take = await LoadAsync(db, id, ct);
            await EnsureEditableAsync(db, take, actorId, ct);

            var submittedIds = input.Counts.Select(count => count.ProductId).ToArray();
            if (submittedIds.Length > 0)
            {
                var loadedIds = take.Items.Select(item => item.ProductId).ToHashSet();
                var missingFromLoaded = submittedIds.Where(pid => !loadedIds.Contains(pid)).ToArray();
                if (missingFromLoaded.Length > 0)
                {
                    var returningItems = await db.StockTakeItems
                        .Where(item => item.StockTakeId == id && missingFromLoaded.Contains(item.ProductId))
                        .ToArrayAsync(ct);
                    foreach (var returning in returningItems)
                    {
                        if (!take.Items.Contains(returning))
                        {
                            take.Items.Add(returning);
                        }
                    }
                }
            }

            var snapshotMap = submittedIds.Length == 0
                ? new Dictionary<int, StockSnapshot>()
                : (await SnapshotsAsync(db, take.StockLocationId, submittedIds, ct)).ToDictionary(stock => stock.Id);

            var now = DateTimeOffset.UtcNow;
            var changed = false;

            foreach (var entry in input.Counts)
            {
                var item = take.Items.SingleOrDefault(existing => existing.ProductId == entry.ProductId);
                if (entry.Quantity is null)
                {
                    if (item is null)
                    {
                        continue;
                    }
                    snapshotMap.TryGetValue(entry.ProductId, out var liveForClear);
                    StockTakeLiveReconciliation.ClearCount(item, liveForClear is null ? null : ToLiveSnapshot(liveForClear));
                    item.IsIncluded = true;
                    changed = true;
                    continue;
                }

                if (!snapshotMap.TryGetValue(entry.ProductId, out var live))
                {
                    throw new ValidationException("Choose stocked products available for this location.");
                }

                if (item is null)
                {
                    item = new StockTakeItem
                    {
                        ProductId = live.Id,
                        ProductName = live.Name,
                        Unit = live.Unit
                    };
                    take.Items.Add(item);
                }

                StockTakeLiveReconciliation.StampLiveCount(item, ToLiveSnapshot(live), entry.Quantity.Value, now, actorId);
                changed = true;
            }

            if (input.UpdateReason)
            {
                var trimmedReason = (input.Reason ?? "").Trim();
                if (take.Reason != trimmedReason)
                {
                    take.Reason = trimmedReason;
                    changed = true;
                }
            }

            if (input.UpdateMetadata)
            {
                if (take.Name != trimmedName)
                {
                    take.Name = trimmedName;
                    changed = true;
                }
                if (take.Note != trimmedNote)
                {
                    take.Note = trimmedNote;
                    changed = true;
                }
            }

            if (changed)
            {
                Touch(take, actorId);
                await db.SaveChangesAsync(ct);
            }

            await transaction.CommitAsync(ct);
            return await PageAsync(db, take, ct);
        }, ct);
    }

    public async Task<StockTakePage> SaveAsync(ClaimsPrincipal actor, int id, StockTakeSave input, CancellationToken ct = default)
    {
        return await StoreOperation.RunAsync<StockTakePage>(async () =>
        {
            if (input.Reason is null || input.Reason.Length > 2000 || input.Counts is null
                || input.Counts.Any(count => count is null)
                || input.Counts.Select(count => count.ProductId).Distinct().Count() != input.Counts.Count)
            {
                throw new ValidationException("Enter valid counts and keep the reason within 2,000 characters.");
            }
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var actorId = await StoreAccess.RequireAsync(db, actor, AppRoles.InventoryManager, ct);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var take = await LoadAsync(db, id, ct);
            await EnsureEditableAsync(db, take, actorId, ct);
            var counts = input.Counts.ToDictionary(count => count.ProductId, count => count.Quantity);
            var existingIds = take.Items.Select(item => item.ProductId).ToArray();
            var returningItems = await db.StockTakeItems.Where(item => item.StockTakeId == id
                && counts.Keys.ToArray().Contains(item.ProductId) && !existingIds.Contains(item.ProductId)).ToArrayAsync(ct);
            foreach (var item in returningItems)
            {
                if (!take.Items.Contains(item))
                {
                    take.Items.Add(item);
                }
            }

            var returningSet = returningItems.Select(item => item.ProductId).ToHashSet();
            var newIds = counts.Keys.Except(take.Items.Select(item => item.ProductId)).ToArray();
            var newIdSet = newIds.ToHashSet();
            var changedExistingIds = take.Items
                .Where(item =>
                {
                    var hasSubmitted = counts.TryGetValue(item.ProductId, out var nextQty);
                    if (!hasSubmitted)
                    {
                        return item.CountedQuantity is not null || item.NeedsRecount;
                    }
                    return item.CountedQuantity != nextQty || (nextQty is not null && item.NeedsRecount);
                })
                .Select(item => item.ProductId)
                .ToArray();

            var snapshotIds = newIds
                .Concat(returningSet)
                .Concat(changedExistingIds)
                .Distinct()
                .ToArray();
            var snapshotMap = snapshotIds.Length == 0
                ? new Dictionary<int, StockSnapshot>()
                : (await SnapshotsAsync(db, take.StockLocationId, snapshotIds, ct)).ToDictionary(stock => stock.Id);

            foreach (var pid in newIds.Concat(returningSet))
            {
                if (!snapshotMap.ContainsKey(pid))
                {
                    throw new ValidationException("Choose stocked products available for this location.");
                }
            }

            var reason = input.Reason.Trim();
            var same = newIds.Length == 0 && take.Reason == reason && take.Items.All(item =>
                item.IsIncluded == counts.ContainsKey(item.ProductId)
                && item.CountedQuantity == (counts.TryGetValue(item.ProductId, out var count) ? count : null)
                && !(counts.TryGetValue(item.ProductId, out var qty) && qty is not null && item.NeedsRecount));
            if (take.Revision != input.Revision && !same)
            {
                throw new ValidationException("Another user changed this stock take. Reload it before saving.");
            }

            if (!same)
            {
                var now = DateTimeOffset.UtcNow;

                foreach (var newId in newIds)
                {
                    var stock = snapshotMap[newId];
                    take.Items.Add(new StockTakeItem
                    {
                        ProductId = stock.Id,
                        ProductName = stock.Name,
                        Barcode = stock.Barcode,
                        Unit = stock.Unit,
                        AllowFractionUnit = stock.AllowFraction,
                        ExpectedQuantity = stock.Quantity,
                        UnitCost = stock.Cost,
                        LastMovementId = stock.MovementId,
                        CountedQuantity = null,
                        IsIncluded = true
                    });
                }

                foreach (var item in take.Items)
                {
                    var included = counts.TryGetValue(item.ProductId, out var nextCount);
                    var previousCount = item.CountedQuantity;
                    var isNewOrReturning = newIdSet.Contains(item.ProductId) || returningSet.Contains(item.ProductId);

                    if (!included || nextCount is null)
                    {
                        if (previousCount is not null || item.NeedsRecount || item.PostCountMovementDelta != 0m || isNewOrReturning)
                        {
                            snapshotMap.TryGetValue(item.ProductId, out var liveForClear);
                            StockTakeLiveReconciliation.ClearCount(item, liveForClear is null ? null : ToLiveSnapshot(liveForClear));
                        }
                        else
                        {
                            item.CountedQuantity = null;
                        }
                        item.IsIncluded = included;
                        continue;
                    }

                    if (previousCount != nextCount || item.NeedsRecount || isNewOrReturning)
                    {
                        if (!snapshotMap.TryGetValue(item.ProductId, out var live))
                        {
                            throw new ValidationException("Choose stocked products available for this location.");
                        }
                        StockTakeLiveReconciliation.StampLiveCount(item, ToLiveSnapshot(live), nextCount.Value, now, actorId);
                    }
                    else
                    {
                        if (!ValidCount(item, nextCount.Value))
                        {
                            throw new ValidationException($"Enter a valid nonnegative count for {item.ProductName}. Fractional counts must be allowed by the product.");
                        }
                        item.IsIncluded = true;
                    }
                }

                take.Reason = reason;
                Touch(take, actorId);
                await db.SaveChangesAsync(ct);
            }
            await transaction.CommitAsync(ct);
            return await PageAsync(db, take, ct);
        }, ct);
    }

    public async Task<StockTakePage> RefreshAsync(ClaimsPrincipal actor, int id, StockTakeRefresh input, CancellationToken ct = default)
    {
        return await StoreOperation.RunAsync<StockTakePage>(async () =>
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var actorId = await StoreAccess.RequireAsync(db, actor, AppRoles.InventoryManager, ct);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var take = await LoadAsync(db, id, ct);
            await EnsureEditableAsync(db, take, actorId, ct);
            CheckRevision(take, input.Revision);

            var reconciliation = await ReconcileLiveMovementsAsync(db, take, includeNewProducts: true, ct);

            Touch(take, actorId);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return await PageAsync(
                db,
                take,
                ct,
                rolledForwardCount: reconciliation.RolledForwardCount,
                addedProductsCount: reconciliation.AddedProductsCount);
        }, ct);
    }

    public async Task<StockTakePage> ApplyAsync(ClaimsPrincipal actor, int id, StockTakeApply input, CancellationToken ct = default)
    {
        return await StoreOperation.RunAsync<StockTakePage>(async () =>
        {
            if (!input.Confirmed || input.RequestId == Guid.Empty)
            {
                throw new ValidationException("Review and confirm the stock adjustments first.");
            }
            if (input.Reason is not null && input.Reason.Length > 2000)
            {
                throw new ValidationException("Keep the reason within 2,000 characters.");
            }
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var actorId = await StoreAccess.RequireAsync(db, actor, AppRoles.InventoryManager, ct);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var take = await LoadAsync(db, id, ct);
            if (take.CompletedAt is not null && take.CompletionRequestId == input.RequestId)
            {
                return await PageAsync(db, take, ct);
            }
            await EnsureEditableAsync(db, take, actorId, ct);
            CheckRevision(take, input.Revision);

            if (!string.IsNullOrWhiteSpace(input.Reason))
            {
                take.Reason = input.Reason.Trim();
            }

            var reconciliation = await ReconcileLiveMovementsAsync(db, take, includeNewProducts: false, ct);
            if (reconciliation.RecountItems.Length > 0)
            {
                Touch(take, actorId);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);

                var names = string.Join(", ", reconciliation.RecountItems.Take(5).Select(item => item.ProductName));
                var more = reconciliation.RecountItems.Length > 5 ? $" (+{reconciliation.RecountItems.Length - 5} more)" : "";
                throw new ValidationException($"Recount required before applying for: {names}{more}. Review the flagged items, recount them, and apply again.");
            }

            var counted = take.Items.Where(item => item.CountedQuantity.HasValue).ToArray();
            if (counted.Length == 0 || string.IsNullOrWhiteSpace(take.Reason))
            {
                throw new ValidationException("Count at least one item and give a reason for this stock take.");
            }
            foreach (var item in counted)
            {
                if (!ValidCount(item, item.CountedQuantity!.Value))
                {
                    throw new ValidationException($"Invalid count for {item.ProductName}. Review the count before confirming.");
                }
            }

            var activeDate = await AccountingCalendar.SelectedAsync(db, actorId, configuration, ct);
            await AccountingCalendar.EnsureOpenAsync(db, activeDate, ct);
            take.BusinessDate = activeDate;
            var occurredAt = AccountingCalendar.At(activeDate, configuration);

            var countedIds = counted.Select(item => item.ProductId).ToArray();
            var balances = await db.InventoryBalances.Where(balance => balance.StockLocationId == take.StockLocationId
                    && countedIds.Contains(balance.ProductId))
                .ToDictionaryAsync(balance => balance.ProductId, ct);
            var productCosts = await db.Products.AsNoTracking()
                .Where(p => countedIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.CostPrice, ct);
            var now = DateTimeOffset.UtcNow;
            foreach (var item in counted.Where(item => item.CountedQuantity != item.ExpectedQuantity))
            {
                var difference = item.CountedQuantity!.Value - item.ExpectedQuantity;
                if (!balances.TryGetValue(item.ProductId, out var balance))
                {
                    balance = new InventoryBalance
                    {
                        ProductId = item.ProductId,
                        StockLocationId = take.StockLocationId,
                        CreatedByUserId = actorId,
                        QuantityOnHand = 0
                    };
                    db.InventoryBalances.Add(balance);
                }
                balance.QuantityOnHand += difference;
                balance.UpdatedAt = now;
                balance.UpdatedByUserId = actorId;
                db.InventoryMovements.Add(new InventoryMovement
                {
                    StockTakeItem = item,
                    ProductId = item.ProductId,
                    StockLocationId = take.StockLocationId,
                    Type = InventoryMovementType.Adjustment,
                    Quantity = difference,
                    UnitCost = item.UnitCost > 0 ? item.UnitCost : (productCosts.TryGetValue(item.ProductId, out var c) ? c : 0),
                    OccurredAt = occurredAt,
                    Notes = $"Stock take #{take.Id} · {(difference < 0 ? "Shortage" : "Extra stock")} · {take.Reason}",
                    CreatedByUserId = actorId
                });
            }
            take.CompletedAt = now;
            take.CompletedByUserId = actorId;
            take.CompletionRequestId = input.RequestId;
            Touch(take, actorId);
            db.RecordChanges.Add(new RecordChange
            {
                RecordType = "stocktake",
                RecordId = take.Id,
                Action = "Complete",
                Reason = take.Reason,
                Before = JsonSerializer.Serialize(counted.Select(item => new
                {
                    item.ProductId,
                    item.ExpectedQuantity,
                    item.BaselineExpectedQuantity,
                    item.PostCountMovementDelta,
                    item.UnitCost
                })),
                After = JsonSerializer.Serialize(counted.Select(item => new
                {
                    item.ProductId,
                    item.CountedQuantity,
                    item.BaselineCountedQuantity,
                    item.PostCountMovementDelta,
                    item.CountedAt,
                    item.CountedByUserId,
                    item.UnitCost
                })),
                CreatedByUserId = actorId
            });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return await PageAsync(db, take, ct, rolledForwardCount: reconciliation.RolledForwardCount);
        }, ct);
    }

    public async Task DiscardDraftAsync(ClaimsPrincipal actor, int id, CancellationToken ct = default)
    {
        await StoreOperation.RunAsync(async () =>
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await StoreAccess.RequireAsync(db, actor, AppRoles.Admin, ct);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var take = await db.StockTakes.Include(item => item.Items).SingleOrDefaultAsync(item => item.Id == id, ct);
            if (take is null)
            {
                return;
            }
            if (take.CompletedAt is not null || take.IsVoided)
            {
                throw new ValidationException("Completed stock takes cannot be deleted. Void the completed stock take to reverse its stock variances.");
            }
            db.StockTakeItems.RemoveRange(take.Items);
            db.StockTakes.Remove(take);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }, ct);
    }

    private async Task<ReconciliationSummary> ReconcileLiveMovementsAsync(
        AppDbContext db,
        StockTake take,
        bool includeNewProducts,
        CancellationToken ct)
    {
        var existingItems = take.Items.ToArray();
        var addedProductsCount = 0;

        if (includeNewProducts)
        {
            var allActiveIds = await db.Products.AsNoTracking()
                .Where(p => !p.IsNonStocked && (!p.IsDeleted || p.InventoryBalances.Any(b => b.StockLocationId == take.StockLocationId && b.QuantityOnHand != 0)))
                .Select(p => p.Id)
                .ToArrayAsync(ct);
            var existingDbProductIds = await db.StockTakeItems.AsNoTracking()
                .Where(item => item.StockTakeId == take.Id)
                .Select(item => item.ProductId)
                .ToHashSetAsync(ct);
            var missingIds = allActiveIds.Where(pid => !existingDbProductIds.Contains(pid)).ToArray();
            if (missingIds.Length > 0)
            {
                var newSnapshots = await SnapshotsAsync(db, take.StockLocationId, missingIds, ct);
                foreach (var stock in newSnapshots.OrderBy(s => s.Name))
                {
                    take.Items.Add(new StockTakeItem
                    {
                        ProductId = stock.Id,
                        ProductName = stock.Name,
                        Barcode = stock.Barcode,
                        Unit = stock.Unit,
                        AllowFractionUnit = stock.AllowFraction,
                        ExpectedQuantity = stock.Quantity,
                        UnitCost = stock.Cost,
                        LastMovementId = stock.MovementId,
                        CountedQuantity = null,
                        IsIncluded = true
                    });
                    addedProductsCount++;
                }
            }
        }

        var existingProductIds = existingItems.Select(item => item.ProductId).ToArray();
        var snapshots = existingProductIds.Length == 0
            ? new Dictionary<int, StockSnapshot>()
            : (await SnapshotsAsync(db, take.StockLocationId, existingProductIds, ct)).ToDictionary(stock => stock.Id);

        var countedItems = existingItems.Where(item => item.CountedQuantity.HasValue).ToArray();
        var movementsByProduct = new Dictionary<int, StockTakeLiveReconciliation.LiveMovementRecord[]>();
        if (countedItems.Length > 0)
        {
            var countedProductIds = countedItems.Select(item => item.ProductId).ToArray();
            var minLastMovementId = countedItems.Min(item => item.LastMovementId);
            var rawMovements = await db.InventoryMovements.AsNoTracking()
                .Where(move => move.StockLocationId == take.StockLocationId
                    && countedProductIds.Contains(move.ProductId)
                    && move.Id > minLastMovementId)
                .OrderBy(move => move.Id)
                .Select(move => new { move.ProductId, move.Id, move.Type, move.Quantity })
                .ToArrayAsync(ct);

            movementsByProduct = rawMovements
                .GroupBy(move => move.ProductId)
                .ToDictionary(
                    group => group.Key,
                    group => group.Select(m => new StockTakeLiveReconciliation.LiveMovementRecord(m.Id, m.Type, m.Quantity)).ToArray());
        }

        var rolledForwardCount = 0;
        foreach (var item in existingItems)
        {
            snapshots.TryGetValue(item.ProductId, out var stock);
            movementsByProduct.TryGetValue(item.ProductId, out var itemMovements);
            var outcome = StockTakeLiveReconciliation.ReconcileItem(
                item,
                stock is null ? null : ToLiveSnapshot(stock),
                itemMovements ?? []);
            if (outcome.RolledForward)
            {
                rolledForwardCount++;
            }
        }

        var recountItems = take.Items
            .Where(item => item.NeedsRecount)
            .OrderBy(item => item.ProductName)
            .ThenBy(item => item.ProductId)
            .ToArray();

        return new ReconciliationSummary(rolledForwardCount, addedProductsCount, recountItems);
    }

    private static StockTakeLiveReconciliation.LiveStockSnapshot ToLiveSnapshot(StockSnapshot stock) =>
        new(stock.Quantity, stock.Cost, stock.MovementId, stock.AllowFraction, stock.Name, stock.Barcode, stock.Unit);

    private static Task EnsureEditableAsync(AppDbContext db, StockTake take, int actorId, CancellationToken ct)
    {
        if (take.IsVoided)
        {
            throw new ValidationException("This stock take was voided.");
        }
        if (take.CompletedAt is not null)
        {
            throw new ValidationException("This stock take is completed. Start a new stock take to record another count.");
        }
        if (take.StockLocation!.IsDeleted)
        {
            throw new ValidationException("This stock location is archived.");
        }
        return Task.CompletedTask;
    }

    private static void CheckRevision(StockTake take, long revision)
    {
        if (take.Revision != revision)
        {
            throw new ValidationException("This stock take changed. Reload it before continuing.");
        }
    }

    private static void Touch(StockTake take, int actorId)
    {
        take.Revision++;
        take.UpdatedAt = DateTimeOffset.UtcNow;
        take.UpdatedByUserId = actorId;
    }

    private static async Task<StockTake> LoadAsync(AppDbContext db, int id, CancellationToken ct)
    {
        var take = await db.StockTakes.Include(take => take.StockLocation)
            .Include(take => take.Items.Where(item => item.IsIncluded || item.CountedQuantity != null))
            .SingleOrDefaultAsync(take => take.Id == id, ct)
            ?? throw new ValidationException("Stock take not found.");
        // Existing counts predate explicit inclusion; retain them when a refresh clears their quantity.
        foreach (var item in take.Items)
        {
            item.IsIncluded = true;
        }
        return take;
    }

    private async Task<StockTakePage> PageAsync(
        AppDbContext db,
        StockTake take,
        CancellationToken ct,
        IReadOnlyList<int>? recountIds = null,
        int rolledForwardCount = 0,
        int addedProductsCount = 0)
    {
        var included = take.Items.Where(item => item.IsIncluded || item.CountedQuantity.HasValue)
            .OrderBy(item => item.ProductName).ThenBy(item => item.ProductId).ToArray();
        var productIds = included.Select(item => item.ProductId).ToArray();
        var categoryMap = productIds.Length == 0
            ? new Dictionary<int, (int? CategoryId, string? Category)>()
            : await db.Products.AsNoTracking()
                .Where(p => productIds.Contains(p.Id))
                .Select(p => new { p.Id, p.CategoryId, CategoryName = p.Category == null ? null : p.Category.Name })
                .ToDictionaryAsync(p => p.Id, p => (CategoryId: (int?)p.CategoryId, Category: p.CategoryName), ct);

        var userIds = included
            .Where(item => item.CountedByUserId.HasValue)
            .Select(item => item.CountedByUserId!.Value)
            .Concat(take.CompletedByUserId.HasValue ? [take.CompletedByUserId.Value] : [])
            .Distinct()
            .ToArray();
        var userMap = userIds.Length == 0
            ? new Dictionary<int, string?>()
            : await db.Users.AsNoTracking()
                .Where(user => userIds.Contains(user.Id))
                .ToDictionaryAsync(user => user.Id, user => user.UserName, ct);

        string? completedBy = take.CompletedByUserId is { } cid && userMap.TryGetValue(cid, out var cName) ? cName : null;
        var persistedRecountIds = included.Where(item => item.NeedsRecount).Select(item => item.ProductId).ToArray();

        return new(take.Id, take.StockLocationId, take.StockLocation!.Name, take.BusinessDate, take.Revision, take.Reason,
            take.CompletedAt, completedBy,
            included.Select(item =>
            {
                categoryMap.TryGetValue(item.ProductId, out var cat);
                string? countedBy = item.CountedByUserId is { } uid && userMap.TryGetValue(uid, out var uName) ? uName : null;
                return new StockTakeLine(item.ProductId, item.ProductName, item.Barcode, item.Unit, item.AllowFractionUnit,
                    item.ExpectedQuantity, item.CountedQuantity, item.UnitCost)
                {
                    LastMovementId = item.LastMovementId,
                    CategoryId = cat.CategoryId,
                    Category = cat.Category,
                    BaselineExpected = item.BaselineExpectedQuantity,
                    BaselineCounted = item.BaselineCountedQuantity,
                    PostCountDelta = item.PostCountMovementDelta,
                    CountedAt = item.CountedAt,
                    CountedBy = countedBy,
                    NeedsRecount = item.NeedsRecount,
                    RecountReason = item.RecountReason
                };
            }).ToArray())
        {
            Name = take.Name,
            Note = take.Note,
            CanEdit = take.CompletedAt is null && !take.StockLocation.IsDeleted,
            RecountProductIds = recountIds is { Count: > 0 } ? recountIds : persistedRecountIds,
            RolledForwardCount = rolledForwardCount,
            AddedProductsCount = addedProductsCount,
            NeedsRecountCount = persistedRecountIds.Length
        };
    }

    private static Task<StockSnapshot[]> SnapshotsAsync(AppDbContext db, int locationId, int[] productIds, CancellationToken ct) =>
        db.Products.AsNoTracking().Where(product => productIds.Contains(product.Id) && !product.IsNonStocked
                && (!product.IsDeleted || product.InventoryBalances.Any(balance => balance.StockLocationId == locationId && balance.QuantityOnHand != 0)))
            .Select(product => new StockSnapshot(product.Id, product.Name, product.Barcode, product.Unit, product.AllowFractionUnit,
                product.InventoryBalances.Where(balance => balance.StockLocationId == locationId)
                    .Select(balance => (decimal?)balance.QuantityOnHand).Sum() ?? 0,
                product.CostPrice, db.InventoryMovements.Where(move => move.StockLocationId == locationId && move.ProductId == product.Id)
                    .Select(move => (int?)move.Id).Max() ?? 0,
                product.CategoryId, product.Category == null ? null : product.Category.Name)).ToArrayAsync(ct);

    private static decimal Round(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
    private static bool ValidCount(StockTakeItem item, decimal count) =>
        StockTakeLiveReconciliation.IsValidCount(count, item.ExpectedQuantity, item.UnitCost, item.AllowFractionUnit);

    private sealed record StockSnapshot(int Id, string Name, string? Barcode, string Unit, bool AllowFraction,
        decimal Quantity, decimal Cost, int MovementId, int? CategoryId, string? Category);

    private sealed record ReconciliationSummary(int RolledForwardCount, int AddedProductsCount, StockTakeItem[] RecountItems);
}
