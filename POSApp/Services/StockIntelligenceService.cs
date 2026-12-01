using System.Data;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using POSApp.Client.DTOs;
using POSApp.Client.Security;
using POSApp.Persistence;
using POSApp.Persistence.Entities;
using POSApp.Services.ML;

namespace POSApp.Services;

public sealed class StockIntelligenceService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly HybridCache _cache;
    private readonly DeadStockMLService _mlService;
    private readonly IConfiguration _configuration;
    private static readonly TimeSpan CacheDuration = TimeSpan.FromMinutes(15);

    public StockIntelligenceService(
        IServiceScopeFactory scopes,
        HybridCache cache,
        IConfiguration configuration,
        DeadStockMLService? mlService = null)
    {
        _scopes = scopes;
        _cache = cache;
        _configuration = configuration;
        _mlService = mlService ?? new DeadStockMLService();
    }

    public async Task<StockIntelligenceReportData> GetStockIntelligenceAsync(
        ClaimsPrincipal actor,
        int? locationId = null,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var actorId = await StoreAccess.RequireAsync(db, actor, AppRoles.SalesAssociate, ct);
        var canSeeCost = await RolePermissionService.HasPolicyAsync(db, actorId, AppPolicies.ViewCostPrice, ct);
        var cacheKey = $"StockIntelligence_v2_{AccountingCalendar.Today(_configuration):yyyyMMdd}_{locationId}_{canSeeCost}";

        if (forceRefresh)
        {
            await _cache.RemoveAsync(cacheKey, ct);
        }

        var entryOptions = new HybridCacheEntryOptions
        {
            Expiration = CacheDuration,
            LocalCacheExpiration = CacheDuration
        };

        var tags = new[] { "stock-intelligence", $"stock-intelligence-loc-{locationId?.ToString() ?? "all"}" };

        var computedHere = false;
        var report = await _cache.GetOrCreateAsync(
            cacheKey,
            async token =>
            {
                computedHere = true;
                return await ComputeStockIntelligenceAsync(locationId, canSeeCost, token);
            },
            entryOptions,
            tags,
            ct);

        return report with { IsCached = !computedHere };
    }

    private async Task<StockIntelligenceReportData> ComputeStockIntelligenceAsync(
        int? locationId,
        bool canSeeCost,
        CancellationToken ct)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var now = DateTimeOffset.UtcNow;
        var zone = AccountingCalendar.Zone(_configuration);
        DateOnly LocalDate(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
        var today = LocalDate(now);
        var historyStart = today.AddDays(-StockDemand.HistoryDays);
        var from = AccountingCalendar.At(historyStart, TimeOnly.MinValue, _configuration);
        var through = AccountingCalendar.At(today, TimeOnly.MinValue, _configuration);

        var locations = await db.StockLocations.AsNoTracking()
            .Where(l => !l.IsDeleted && l.CanSell)
            .OrderBy(l => l.Name)
            .Select(l => new StockLocationOption(l.Id, l.Name))
            .ToListAsync(ct);

        var categories = await db.Categories.AsNoTracking()
            .Where(c => !c.IsDeleted)
            .OrderBy(c => c.Name)
            .Select(c => new CategoryOption(c.Id, c.Name))
            .ToListAsync(ct);

        var suppliers = await db.Suppliers.AsNoTracking()
            .Where(s => !s.IsDeleted)
            .OrderBy(s => s.Name)
            .Select(s => new Lookup(s.Id, s.Name))
            .ToListAsync(ct);

        var locationIds = locations.Where(l => locationId == null || l.Id == locationId).Select(l => l.Id).ToArray();
        if (locationId.HasValue && locationIds.Length == 0)
            throw new System.ComponentModel.DataAnnotations.ValidationException("Choose an active selling location.");

        var products = await db.Products.AsNoTracking().Include(p => p.Category).Include(p => p.Supplier)
            .Where(p => !p.IsDeleted && !p.IsNonStocked).ToListAsync(ct);

        var balances = await db.InventoryBalances.AsNoTracking()
            .Where(b => locationIds.Contains(b.StockLocationId) && !b.Product!.IsDeleted && !b.Product.IsNonStocked)
            .Select(b => new { b.ProductId, b.StockLocationId, b.QuantityOnHand, b.CreatedAt }).ToListAsync(ct);
        var balancesByProduct = balances.ToLookup(b => b.ProductId);
        var moves = await db.InventoryMovements.AsNoTracking()
            .Where(m => m.OccurredAt >= from && locationIds.Contains(m.StockLocationId)
                && !m.Product!.IsDeleted && !m.Product.IsNonStocked)
            .Select(m => new { m.ProductId, m.StockLocationId, m.OccurredAt, m.Quantity }).ToListAsync(ct);
        var movesByProduct = moves.ToLookup(m => m.ProductId);
        var closures = (await db.NonTradingDays.AsNoTracking()
            .Where(d => d.Date >= historyStart && d.Date < today)
            .Select(d => new { d.Date, d.StockLocationId }).ToListAsync(ct))
            .Select(d => (d.Date, d.StockLocationId)).ToHashSet();

        var salesQuery = db.SaleItems.AsNoTracking().Where(i => !i.Sale!.IsDeleted
            && i.Sale.Status == SaleStatus.Completed && i.Sale.SoldAt <= now
            && locationIds.Contains(i.Sale.StockLocationId) && !i.Product!.IsDeleted && !i.Product.IsNonStocked);
        var recentSales = await salesQuery.Where(i => i.Quantity > 0 && i.Sale!.SoldAt >= from && i.Sale.SoldAt < through)
            .Select(i => new { i.ProductId, i.Sale!.StockLocationId, i.Sale.SoldAt, i.Quantity }).ToListAsync(ct);
        var salesByProduct = recentSales.ToLookup(s => s.ProductId);
        var salesAggregates = await salesQuery.GroupBy(i => i.ProductId)
            .Select(g => new
            {
                ProductId = g.Key,
                TotalQuantity = g.Sum(x => x.Quantity),
                TotalRevenue = g.Sum(x => x.TotalAmount),
                TotalCost = g.Sum(x => x.UnitCost * x.Quantity),
                OrderCount = g.Where(x => x.Quantity > 0).Select(x => x.SaleId).Distinct().Count(),
                LastSaleAt = g.Where(x => x.Quantity > 0).Max(x => (DateTimeOffset?)x.Sale!.SoldAt)
            }).ToDictionaryAsync(x => x.ProductId, ct);

        var purchaseLines = await db.PurchaseItems.AsNoTracking()
            .Where(i => !i.Purchase!.IsDeleted && locationIds.Contains(i.Purchase.StockLocationId)
                && (i.Purchase.Status == PurchaseStatus.Ordered
                    || (i.Purchase.Status == PurchaseStatus.Received && i.Purchase.ReceivedAt <= now)))
            .Select(i => new { i.ProductId, i.PurchaseId, i.Quantity, i.Purchase!.Status,
                i.Purchase.OrderedAt, i.Purchase.ReceivedAt }).ToListAsync(ct);
        var purchasesByProduct = purchaseLines.ToLookup(i => i.ProductId);

        // 4. Fetch user AI feedback / overrides
        var userFeedbacks = await db.ProductAiFeedbacks.AsNoTracking()
            .ToDictionaryAsync(f => f.ProductId, f => f.IsDeadStockOverride, ct);

        // 5. Build raw metrics and feature profiles for all products
        var productProfiles = new List<ProductDeadStockProfile>();
        var intermediateData = new List<IntermediateItem>();

        await snapshot.CommitAsync(ct);

        foreach (var p in products)
        {
            ct.ThrowIfCancellationRequested();
            var productId = p.Id;
            var stockRows = balancesByProduct[productId];
            var movementRows = movesByProduct[productId];
            var saleRows = salesByProduct[productId];
            var purchaseRows = purchasesByProduct[productId];
            var sites = stockRows.Select(x => x.StockLocationId).Concat(movementRows.Select(x => x.StockLocationId))
                .Concat(saleRows.Select(x => x.StockLocationId)).Distinct();
            var history = sites.Select(site =>
            {
                var balance = stockRows.FirstOrDefault(x => x.StockLocationId == site);
                var siteMoves = movementRows.Where(x => x.StockLocationId == site && x.OccurredAt <= now)
                    .GroupBy(x => LocalDate(x.OccurredAt)).ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));
                var tracked = siteMoves.Keys.Select(x => (DateOnly?)x)
                    .Append(balance == null ? null : LocalDate(balance.CreatedAt)).Min();
                var current = (balance?.QuantityOnHand ?? 0m)
                    - movementRows.Where(m => m.StockLocationId == site && m.OccurredAt > now).Sum(m => m.Quantity);
                return new StockHistoryLocation(site, current, tracked, siteMoves,
                    saleRows.Where(x => x.StockLocationId == site).GroupBy(x => LocalDate(x.SoldAt))
                        .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity)));
            }).ToArray();
            if (locationId.HasValue && history.Length == 0 && !purchaseRows.Any()
                && !salesAggregates.ContainsKey(productId))
                continue;
            var demand = StockDemand.Analyze(today, history, closures);
            var currentStock = history.Sum(x => Math.Max(0m, x.CurrentStock));
            var costPrice = canSeeCost ? p.CostPrice : 0m;
            var sales = salesAggregates.GetValueOrDefault(productId);
            var receipts = purchaseRows.Where(x => x.Status == PurchaseStatus.Received && x.Quantity > 0).ToArray();
            var leadSamples = receipts.DistinctBy(x => x.PurchaseId)
                .Select(x => (x.ReceivedAt!.Value - x.OrderedAt).TotalDays)
                .Where(days => days > 0 && days <= 365).Order().ToArray();
            var leadTimeDays = leadSamples.Length == 0 ? 3
                : (int)Math.Ceiling((leadSamples[(leadSamples.Length - 1) / 2] + leadSamples[leadSamples.Length / 2]) / 2);
            var unitsOnOrder = purchaseRows.Where(x => x.Status == PurchaseStatus.Ordered && x.Quantity > 0).Sum(x => x.Quantity);
            var userOverride = userFeedbacks.GetValueOrDefault(productId);

            var totalQtySold = sales?.TotalQuantity ?? 0m;
            var totalRev = sales?.TotalRevenue ?? 0m;
            var totalCost = canSeeCost ? (sales?.TotalCost ?? 0m) : 0m;
            var totalProfit = canSeeCost ? totalRev - totalCost : 0m;

            // Actual realized selling price (never default MRP; 0 if never sold)
            var realizedPrice = totalQtySold > 0 ? (totalRev / totalQtySold) : 0m;
            var realizedCost = totalQtySold > 0 && canSeeCost ? (totalCost / totalQtySold) : (totalQtySold > 0 ? costPrice : 0m);
            var realizedUnitProfit = canSeeCost && totalQtySold > 0 ? (realizedPrice - realizedCost) : 0m;
            var realizedMargin = canSeeCost && totalRev > 0 ? (totalProfit / totalRev * 100m) : 0m;

            var daysSinceLastSale = Math.Max(0, today.DayNumber - LocalDate(sales?.LastSaleAt ?? p.CreatedAt).DayNumber);
            var dailyVelocity = demand.DailyDemand;
            var tiedUpCapital = canSeeCost ? currentStock * costPrice : 0m;
            var restockCount = receipts.Select(x => x.PurchaseId).Distinct().Count();

            productProfiles.Add(new ProductDeadStockProfile(
                productId,
                p.Name,
                daysSinceLastSale,
                dailyVelocity,
                totalQtySold,
                tiedUpCapital,
                realizedUnitProfit,
                realizedMargin,
                restockCount,
                userOverride));

            intermediateData.Add(new IntermediateItem(
                p,
                currentStock,
                costPrice,
                realizedPrice,
                realizedMargin,
                realizedUnitProfit,
                totalQtySold,
                totalRev,
                totalProfit,
                totalCost,
                dailyVelocity,
                daysSinceLastSale,
                tiedUpCapital,
                leadTimeDays,
                userOverride,
                sales?.OrderCount ?? 0,
                demand, receipts.Sum(x => x.Quantity),
                -purchaseRows.Where(x => x.Status == PurchaseStatus.Received && x.Quantity < 0).Sum(x => x.Quantity),
                unitsOnOrder, restockCount, leadSamples.Length,
                receipts.Max(x => x.ReceivedAt)));
        }

        // 6. ML Dead Stock Classification
        var mlClassifications = _mlService.ClassifyCatalog(productProfiles);

        // 7. Statistical cutoffs for portfolio role assignment (ONLY evaluated over products with actual sales history)
        var activeItems = intermediateData.Where(x => x.TotalUnitsSold > 0).ToList();
        var activeProfits = activeItems.Select(x => x.TotalProfit).OrderBy(x => x).ToList();
        var activeGmrois = activeItems.Select(x => x.TiedUpCapital > 0 ? x.TotalProfit / x.TiedUpCapital : 0m).OrderBy(x => x).ToList();
        var activeVelocities = activeItems.Select(x => x.DailyVelocity).OrderBy(x => x).ToList();

        var topProfitCutoff = activeProfits.Count > 0 ? Math.Max(500m, GetPercentile(activeProfits, 0.70m)) : 500m;
        var topGmroiCutoff = activeGmrois.Count > 0 ? Math.Max(1.0m, GetPercentile(activeGmrois, 0.70m)) : 1.0m;
        var highVelocityCutoff = activeVelocities.Count > 0 ? Math.Max(0.10m, GetPercentile(activeVelocities, 0.65m)) : 0.10m;

        var recentTradingFraction = Enumerable.Range(1, 30).Count(offset =>
        {
            var day = today.AddDays(-offset);
            return !closures.Contains((day, null))
                && locationIds.Any(id => !closures.Contains((day, id)));
        }) / 30m;
        var rows = new List<StockIntelligenceRow>(intermediateData.Count);

        foreach (var item in intermediateData)
        {
            var p = item.Product;
            var mlResult = mlClassifications.GetValueOrDefault(item.Product.Id);
            var isDeadStock = item.CurrentStock > 0 && (item.UserOverride
                ?? (item.Demand.ObservedDays - item.Demand.StockoutDays >= 30
                    && (item.LastReceivedAt is null || item.LastReceivedAt < now.AddDays(-30))
                    && (mlResult?.IsDeadStock ?? false)));
            var deadProb = mlResult?.Probability ?? 0f;

            // This uses current stock cost as the denominator, not a historical average.
            var gmroi = item.TotalUnitsSold > 0 && item.TiedUpCapital > 0
                ? decimal.Round(item.TotalProfit / item.TiedUpCapital, 2, MidpointRounding.AwayFromZero)
                : 0m;
            var profitPerTk = item.TotalUnitsSold > 0 && item.TotalCost > 0
                ? decimal.Round(item.TotalProfit / item.TotalCost, 2, MidpointRounding.AwayFromZero)
                : 0m;

            // Days of supply
            var daysOfSupply = item.DailyVelocity > 0m
                ? decimal.Round(item.CurrentStock / item.DailyVelocity, 1, MidpointRounding.AwayFromZero)
                : (item.CurrentStock > 0 ? 999m : 0m);

            // Product Role / Segment Classification
            StockIntelligenceSegment segment;
            if (isDeadStock)
            {
                segment = StockIntelligenceSegment.DeadStockTrap;
            }
            else if (item.TotalUnitsSold > 0 && (item.DailyVelocity >= highVelocityCutoff || (item.OrderCount >= 8 && item.DailyVelocity >= 0.05m)))
            {
                segment = StockIntelligenceSegment.CashFlowAnchor; // High frequency essential / foot-traffic driver
            }
            else if (item.TotalUnitsSold > 0 && item.TotalProfit > 0 && gmroi > 0 &&
                     (gmroi >= topGmroiCutoff || profitPerTk >= 0.35m || item.TotalProfit >= topProfitCutoff))
            {
                segment = StockIntelligenceSegment.CapitalCompounder; // Top capital efficiency with verified gross profit
            }
            else if (item.TotalUnitsSold > 0 && (item.RealizedUnitProfit >= 300m || item.RealizedMarginPercent >= 40m))
            {
                segment = StockIntelligenceSegment.RareGem; // Lucrative slow mover
            }
            else
            {
                segment = StockIntelligenceSegment.StandardActive;
            }

            var bufferDays = segment switch
            {
                StockIntelligenceSegment.CashFlowAnchor => 7,
                StockIntelligenceSegment.CapitalCompounder => 5,
                _ => 3
            };
            var horizon = item.LeadTimeDays + bufferDays;
            // Convert trading-day demand to the calendar-day replenishment horizon.
            var tradingDays = horizon * Math.Clamp(recentTradingFraction, 0m, 1m);
            var demandUntilRestock = item.DailyVelocity * tradingDays;
            var safetyStock = (item.Demand.BacktestError ?? 0m) * bufferDays / 7m;
            var targetStock = isDeadStock || item.DailyVelocity == 0 ? 0m
                : RoundOrder(demandUntilRestock + safetyStock, p.AllowFractionUnit);
            var recommendedOrderQty = RoundOrder(
                Math.Max(0m, targetStock - item.CurrentStock - item.UnitsOnOrder), p.AllowFractionUnit);
            var atRisk = targetStock > 0 && (item.CurrentStock == 0 || daysOfSupply <= item.LeadTimeDays);
            var urgency = isDeadStock ? StockReorderUrgency.Liquidate
                : recommendedOrderQty > 0 && atRisk ? StockReorderUrgency.Critical
                : recommendedOrderQty > 0 ? StockReorderUrgency.OrderSoon
                : atRisk && item.UnitsOnOrder > 0 ? StockReorderUrgency.AwaitingStock
                : item.CurrentStock > 0 && item.DailyVelocity > 0 && daysOfSupply >= 90
                    ? StockReorderUrgency.Overstocked
                : StockReorderUrgency.Healthy;

            var estOrderCost = canSeeCost ? recommendedOrderQty * item.CostPrice : 0m;
            var expProfitReturn = canSeeCost ? recommendedOrderQty * item.RealizedUnitProfit : 0m;

            rows.Add(new StockIntelligenceRow(
                p.Id,
                p.Name,
                p.Barcode,
                p.Category?.Name ?? "Uncategorized",
                p.Supplier?.Name ?? "Default",
                item.CurrentStock,
                item.CostPrice,
                decimal.Round(item.RealizedPrice, 2, MidpointRounding.AwayFromZero),
                decimal.Round(item.RealizedMarginPercent, 1, MidpointRounding.AwayFromZero),
                decimal.Round(item.RealizedUnitProfit, 2, MidpointRounding.AwayFromZero),
                item.TotalUnitsSold,
                item.TotalRevenue,
                item.TotalProfit,
                decimal.Round(item.DailyVelocity, 3, MidpointRounding.AwayFromZero),
                daysOfSupply,
                item.DaysSinceLastSale,
                item.TiedUpCapital,
                gmroi,
                profitPerTk,
                segment,
                urgency,
                recommendedOrderQty,
                estOrderCost,
                expProfitReturn,
                isDeadStock,
                item.UserOverride,
                deadProb,
                item.LeadTimeDays)
            {
                UnitsSoldLast30Days = item.Demand.Sold30,
                UnitsSoldLast90Days = item.Demand.Sold90,
                UnitsReceived = item.UnitsReceived,
                UnitsReturnedToSupplier = item.UnitsReturnedToSupplier,
                UnitsOnOrder = item.UnitsOnOrder,
                ReceiptCount = item.ReceiptCount,
                ObservedTradingDays = item.Demand.ObservedDays,
                StockoutDays = item.Demand.StockoutDays,
                CurrentStockoutDays = item.Demand.CurrentStockoutDays,
                ForecastUnitsNext30TradingDays = decimal.Round(item.DailyVelocity * 30, 2),
                ForecastWeeklyError = item.Demand.BacktestError is { } error ? decimal.Round(error, 2) : null,
                ForecastMethod = item.Demand.Method,
                LeadTimeSamples = item.LeadTimeSamples,
                TargetStock = targetStock
            });
        }

        // Order rows by urgency and opportunity
        var sortedRows = rows
            .OrderBy(r => r.ReorderUrgency == StockReorderUrgency.Critical ? 0 :
                          r.ReorderUrgency == StockReorderUrgency.OrderSoon ? 1 :
                          r.ReorderUrgency == StockReorderUrgency.AwaitingStock ? 2 :
                          r.Segment == StockIntelligenceSegment.CapitalCompounder ? 2 :
                          r.Segment == StockIntelligenceSegment.CashFlowAnchor ? 3 :
                          r.ReorderUrgency == StockReorderUrgency.Liquidate ? 4 : 5)
            .ThenByDescending(r => r.EstimatedOrderCost)
            .ToList();

        var totalTiedCapital = rows.Sum(r => r.TiedUpCapital);
        var urgentReorderValue = rows.Where(r => r.ReorderUrgency == StockReorderUrgency.Critical || r.ReorderUrgency == StockReorderUrgency.OrderSoon).Sum(r => r.EstimatedOrderCost);
        var urgentSkuCount = rows.Count(r => r.ReorderUrgency == StockReorderUrgency.Critical || r.ReorderUrgency == StockReorderUrgency.OrderSoon);
        var deadCapitalValue = rows.Where(r => r.IsDeadStock).Sum(r => r.TiedUpCapital);
        var deadSkuCount = rows.Count(r => r.IsDeadStock);
        var cashFlowCount = rows.Count(r => r.Segment == StockIntelligenceSegment.CashFlowAnchor);
        var compounderCount = rows.Count(r => r.Segment == StockIntelligenceSegment.CapitalCompounder);
        var rareGemCount = rows.Count(r => r.Segment == StockIntelligenceSegment.RareGem);

        return new StockIntelligenceReportData(
            totalTiedCapital,
            urgentReorderValue,
            urgentSkuCount,
            deadCapitalValue,
            deadSkuCount,
            cashFlowCount,
            compounderCount,
            rareGemCount,
            now,
            IsCached: false,
            sortedRows,
            locations,
            categories)
        {
            Suppliers = suppliers
        };
    }

    public async Task SetUserDeadStockOverrideAsync(
        ClaimsPrincipal actor,
        int productId,
        bool? isDeadStockOverride,
        string? reason = null,
        CancellationToken ct = default)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppPolicies.ManageInventory, ct);

        var existing = await db.ProductAiFeedbacks
            .FirstOrDefaultAsync(f => f.ProductId == productId, ct);

        if (existing == null)
        {
            if (isDeadStockOverride.HasValue)
            {
                db.ProductAiFeedbacks.Add(new ProductAiFeedback
                {
                    ProductId = productId,
                    IsDeadStockOverride = isDeadStockOverride.Value,
                    Reason = reason,
                    MarkedBy = actor.Identity?.Name ?? "User"
                });
            }
        }
        else
        {
            if (isDeadStockOverride.HasValue)
            {
                existing.IsDeadStockOverride = isDeadStockOverride.Value;
                existing.Reason = reason;
                existing.MarkedBy = actor.Identity?.Name ?? "User";
                existing.UpdatedAt = DateTimeOffset.UtcNow;
            }
            else
            {
                // Reset override to let ML classify
                db.ProductAiFeedbacks.Remove(existing);
            }
        }

        await db.SaveChangesAsync(ct);
        await InvalidateCacheAsync(ct);
    }

    public async Task InvalidateCacheAsync(CancellationToken ct = default)
    {
        await _cache.RemoveByTagAsync("stock-intelligence", ct);
    }

    private static decimal RoundOrder(decimal quantity, bool fractional) =>
        fractional ? Math.Ceiling(quantity * 1000m) / 1000m : Math.Ceiling(quantity);

    private static decimal GetPercentile(List<decimal> sorted, decimal percentile)
    {
        if (sorted.Count == 0) return 0m;
        var index = (int)Math.Clamp(Math.Floor((sorted.Count - 1) * (double)percentile), 0, sorted.Count - 1);
        return sorted[index];
    }

    private sealed record IntermediateItem(
        Product Product,
        decimal CurrentStock,
        decimal CostPrice,
        decimal RealizedPrice,
        decimal RealizedMarginPercent,
        decimal RealizedUnitProfit,
        decimal TotalUnitsSold,
        decimal TotalRevenue,
        decimal TotalProfit,
        decimal TotalCost,
        decimal DailyVelocity,
        int DaysSinceLastSale,
        decimal TiedUpCapital,
        int LeadTimeDays,
        bool? UserOverride,
        int OrderCount,
        StockDemand Demand,
        decimal UnitsReceived,
        decimal UnitsReturnedToSupplier,
        decimal UnitsOnOrder,
        int ReceiptCount,
        int LeadTimeSamples,
        DateTimeOffset? LastReceivedAt);
}
