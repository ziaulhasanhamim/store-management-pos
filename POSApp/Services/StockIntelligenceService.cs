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
    private static readonly TimeSpan OrderCacheDuration = TimeSpan.FromMinutes(10);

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

    public async Task<SupplierOrderIntelligenceData> GetSupplierOrderIntelligenceAsync(
        ClaimsPrincipal actor,
        int? supplierId,
        int? locationId = null,
        bool includeAllPurchased = false,
        bool forceRefresh = false,
        CancellationToken ct = default)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var actorId = await StoreAccess.RequireAsync(db, actor, AppRoles.SalesAssociate, ct);
        var canSeeCost = await RolePermissionService.HasPolicyAsync(db, actorId, AppPolicies.ViewCostPrice, ct);
        var today = AccountingCalendar.Today(_configuration);

        var catalogReport = await GetStockIntelligenceAsync(actor, locationId, forceRefresh, ct);
        var cacheKey = $"SupplierOrderIntel_v2_{today:yyyyMMdd}_{supplierId?.ToString() ?? "none"}_{locationId?.ToString() ?? "all"}_{includeAllPurchased}_{canSeeCost}";

        if (forceRefresh)
        {
            await _cache.RemoveAsync(cacheKey, ct);
        }

        var entryOptions = new HybridCacheEntryOptions
        {
            Expiration = OrderCacheDuration,
            LocalCacheExpiration = OrderCacheDuration
        };
        var tags = new[] { "stock-intelligence", "supplier-order-intel" };

        return await _cache.GetOrCreateAsync(
            cacheKey,
            async token => await ComputeSupplierOrderIntelligenceAsync(
                catalogReport, supplierId, locationId, includeAllPurchased, canSeeCost, today, token),
            entryOptions,
            tags,
            ct);
    }

    public async Task<ReceivingEditorState?> BuildReceivingPrefillAsync(
        ClaimsPrincipal actor,
        int supplierId,
        int? locationId,
        CancellationToken ct = default)
    {
        var orderData = await GetSupplierOrderIntelligenceAsync(
            actor, supplierId, locationId, includeAllPurchased: false, forceRefresh: false, ct);

        var selectedItems = orderData.Items
            .Where(i => i.RecommendedOrderQty > 0m)
            .Take(100)
            .ToList();

        if (selectedItems.Count == 0)
        {
            return null;
        }

        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppPolicies.ManageInventory, ct);

        var targetLocationId = locationId
            ?? (orderData.Locations.Count == 1 ? orderData.Locations[0].Id : 0);

        var productIds = selectedItems.Select(i => i.ProductId).Distinct().ToArray();
        var products = await db.Products.AsNoTracking()
            .Where(p => productIds.Contains(p.Id) && !p.IsDeleted && !p.IsNonStocked)
            .Select(p => new
            {
                p.Id,
                p.Name,
                p.Barcode,
                p.Unit,
                CategoryName = p.Category != null ? p.Category.Name : null,
                p.SellingPrice,
                p.CostPrice,
                p.AllowFractionUnit,
                p.SupplierId,
                SupplierName = p.Supplier != null ? p.Supplier.Name : "",
                p.IsNonStocked,
                p.ReorderLevel,
                Stock = db.InventoryBalances
                    .Where(b => b.ProductId == p.Id && (targetLocationId <= 0 || b.StockLocationId == targetLocationId))
                    .Sum(b => (decimal?)b.QuantityOnHand) ?? 0m
            })
            .ToDictionaryAsync(p => p.Id, ct);

        var lines = new List<ReceivingEditorLine>(selectedItems.Count);
        foreach (var rec in selectedItems)
        {
            if (!products.TryGetValue(rec.ProductId, out var p)) continue;
            var unitCost = orderData.CanSeeCost
                ? (rec.LastUnitCostFromSupplier > 0m ? rec.LastUnitCostFromSupplier : p.CostPrice)
                : 0m;
            var row = new ItemRow(
                p.Id,
                p.Name,
                p.Barcode,
                p.Unit,
                p.CategoryName,
                p.SellingPrice,
                orderData.CanSeeCost ? unitCost : null,
                p.Stock,
                p.AllowFractionUnit,
                p.SupplierId,
                p.SupplierName,
                p.IsNonStocked,
                p.ReorderLevel);

            var qty = p.AllowFractionUnit ? rec.RecommendedOrderQty : decimal.Truncate(rec.RecommendedOrderQty);
            if (qty <= 0m) continue;

            lines.Add(new ReceivingEditorLine(row, qty, unitCost, QuantityValid: true, CostValid: unitCost >= 0m));
        }

        if (lines.Count == 0)
        {
            return null;
        }

        return new ReceivingEditorState(
            Guid.NewGuid(),
            supplierId,
            targetLocationId,
            WorkingDate: null,
            Invoice: null,
            AllowDuplicateInvoice: false,
            Notes: $"Order Intelligence · {orderData.SupplierName} (model {orderData.CoverageDays}d avg cover)",
            Payments: [],
            Lines: [.. lines]);
    }

    private async Task<SupplierOrderIntelligenceData> ComputeSupplierOrderIntelligenceAsync(
        StockIntelligenceReportData catalogReport,
        int? supplierId,
        int? locationId,
        bool includeAllPurchased,
        bool canSeeCost,
        DateOnly today,
        CancellationToken ct)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTimeOffset.UtcNow;
        var zone = AccountingCalendar.Zone(_configuration);
        DateOnly LocalDate(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

        // Query ALL non-deleted Received purchase lines across all locations (including warehouses where CanSell == false)
        // so supplier sourcing strictly reflects actual historical purchases, never Product.SupplierId.
        var purchaseRows = await db.PurchaseItems.AsNoTracking()
            .Where(pi => !pi.Purchase!.IsDeleted
                && pi.Purchase.Status == PurchaseStatus.Received
                && pi.Purchase.ReceivedAt <= now
                && !pi.Product!.IsDeleted
                && !pi.Product.IsNonStocked
                && !pi.Purchase.Supplier!.IsDeleted)
            .Select(pi => new
            {
                pi.PurchaseId,
                pi.Purchase!.SupplierId,
                SupplierName = pi.Purchase.Supplier!.Name,
                pi.Purchase.OrderedAt,
                ReceivedAt = pi.Purchase.ReceivedAt!.Value,
                pi.ProductId,
                ProductName = pi.Product!.Name,
                pi.Product.Barcode,
                CategoryName = pi.Product.Category != null ? pi.Product.Category.Name : "Uncategorized",
                pi.Product.Unit,
                pi.Product.AllowFractionUnit,
                pi.Product.CostPrice,
                pi.Quantity,
                pi.UnitCost
            })
            .ToListAsync(ct);

        var supplierBalances = await db.SupplierBalances.AsNoTracking()
            .Where(b => !b.Supplier!.IsDeleted)
            .Select(b => new { b.SupplierId, b.CurrentBalance })
            .ToDictionaryAsync(b => b.SupplierId, b => b.CurrentBalance, ct);

        var availableSuppliers = purchaseRows
            .Where(r => r.Quantity > 0m)
            .GroupBy(r => new { r.SupplierId, r.SupplierName })
            .Select(g => new SupplierOrderOption(
                g.Key.SupplierId,
                g.Key.SupplierName,
                g.Select(x => x.ProductId).Distinct().Count(),
                g.Select(x => x.PurchaseId).Distinct().Count(),
                LocalDate(g.Max(x => x.ReceivedAt)),
                supplierBalances.GetValueOrDefault(g.Key.SupplierId, 0m)))
            .OrderByDescending(s => s.LastReceivedDate)
            .ThenByDescending(s => s.ProductCount)
            .ThenBy(s => s.SupplierName)
            .ToList();

        var selectedSupplier = supplierId.HasValue
            ? availableSuppliers.FirstOrDefault(s => s.SupplierId == supplierId.Value)
            : null;

        if (selectedSupplier is null)
        {
            return new SupplierOrderIntelligenceData(
                null,
                null,
                0m,
                30,
                30,
                0,
                null,
                0,
                0,
                0,
                0m,
                0m,
                canSeeCost,
                [],
                availableSuppliers,
                catalogReport.Locations);
        }

        // Compute supplier overall ordering cadence & lead time from actual historical receipts
        var supplierPositiveRows = purchaseRows
            .Where(r => r.SupplierId == selectedSupplier.SupplierId && r.Quantity > 0m)
            .ToList();

        var receiptDates = supplierPositiveRows
            .Select(r => LocalDate(r.ReceivedAt))
            .Distinct()
            .Order()
            .ToList();

        int inferredCadenceDays = ComputeMedianCadenceDays(receiptDates, defaultDays: 30, minDays: 7, maxDays: 60);

        var supplierLeadSamples = supplierPositiveRows
            .DistinctBy(r => r.PurchaseId)
            .Select(r => (decimal)(r.ReceivedAt - r.OrderedAt).TotalDays)
            .Where(d => d > 0m && d <= 365m)
            .Order()
            .ToArray();
        var supplierLeadDays = supplierLeadSamples.Length > 0
            ? (int)Math.Ceiling(supplierLeadSamples[supplierLeadSamples.Length / 2])
            : 3;

        // Recent trading fraction across selected selling locations
        var historyStart = today.AddDays(-30);
        var activeLocIds = catalogReport.Locations
            .Where(l => locationId == null || l.Id == locationId.Value)
            .Select(l => l.Id)
            .ToArray();
        var closures = (await db.NonTradingDays.AsNoTracking()
            .Where(d => d.Date >= historyStart && d.Date < today)
            .Select(d => new { d.Date, d.StockLocationId })
            .ToListAsync(ct))
            .Select(d => (d.Date, d.StockLocationId))
            .ToHashSet();
        var recentTradingFraction = Math.Clamp(ComputeRecentTradingFraction(today, closures, activeLocIds), 0.1m, 1m);

        var catalogByProduct = catalogReport.Items.ToDictionary(i => i.ProductId);

        // Index all purchases by ProductId for total volume & alternate vendor price comparisons
        var allPositiveByProduct = purchaseRows
            .Where(r => r.Quantity > 0m)
            .ToLookup(r => r.ProductId);

        var supplierRowsByProduct = purchaseRows
            .Where(r => r.SupplierId == selectedSupplier.SupplierId)
            .GroupBy(r => r.ProductId)
            .ToList();

        var alternateCutoff = now.AddDays(-180);
        var resultRows = new List<SupplierOrderItemRow>(supplierRowsByProduct.Count);
        int totalHistoricalSkus = 0;
        long totalActiveCoverDays = 0;
        int activeCoverCount = 0;

        foreach (var group in supplierRowsByProduct)
        {
            var productId = group.Key;
            var posLines = group.Where(x => x.Quantity > 0m).ToList();
            if (posLines.Count == 0) continue; // Only products positively bought from this supplier

            totalHistoricalSkus++;
            var meta = posLines[0];

            decimal grossPurchased = 0m;
            decimal weightedCostSum = 0m;
            foreach (var l in posLines)
            {
                grossPurchased += l.Quantity;
                weightedCostSum += l.Quantity * l.UnitCost;
            }
            decimal returnedQty = 0m;
            foreach (var l in group)
            {
                if (l.Quantity < 0m) returnedQty += -l.Quantity;
            }

            var returnRate = grossPurchased > 0m
                ? decimal.Round(returnedQty / grossPurchased * 100m, 1, MidpointRounding.AwayFromZero)
                : 0m;

            var receiptCount = posLines.Select(x => x.PurchaseId).Distinct().Count();
            var latestLine = posLines.OrderByDescending(x => x.ReceivedAt).ThenByDescending(x => x.PurchaseId).First();
            var lastDate = LocalDate(latestLine.ReceivedAt);
            var daysSinceLast = Math.Max(0, today.DayNumber - lastDate.DayNumber);

            var prodReceiptDates = posLines
                .Select(x => LocalDate(x.ReceivedAt))
                .Distinct()
                .Order()
                .ToList();

            var prodLeadSamples = posLines
                .DistinctBy(x => x.PurchaseId)
                .Select(x => (decimal)(x.ReceivedAt - x.OrderedAt).TotalDays)
                .Where(d => d > 0m && d <= 365m)
                .Order()
                .ToArray();

            var sortedQtys = posLines.Select(x => x.Quantity).Order().ToList();
            var medianQty = sortedQtys[sortedQtys.Count / 2];

            var lastUnitCost = canSeeCost ? decimal.Round(latestLine.UnitCost, 2, MidpointRounding.AwayFromZero) : 0m;
            var avgUnitCost = canSeeCost && grossPurchased > 0m
                ? decimal.Round(weightedCostSum / grossPurchased, 2, MidpointRounding.AwayFromZero)
                : 0m;

            var totalOrgPurchased = allPositiveByProduct[productId].Sum(x => x.Quantity);
            var sharePct = totalOrgPurchased > 0m
                ? decimal.Round(grossPurchased / totalOrgPurchased * 100m, 0, MidpointRounding.AwayFromZero)
                : 100m;

            // Alternate cheaper supplier check within last 180 days (gated by canSeeCost)
            string? cheaperName = null;
            decimal? cheaperCost = null;
            if (canSeeCost && lastUnitCost > 0m)
            {
                var recentAlternates = allPositiveByProduct[productId]
                    .Where(x => x.SupplierId != selectedSupplier.SupplierId && x.ReceivedAt >= alternateCutoff && x.UnitCost > 0m)
                    .GroupBy(x => new { x.SupplierId, x.SupplierName })
                    .Select(ag => ag.OrderByDescending(x => x.ReceivedAt).ThenByDescending(x => x.PurchaseId).First())
                    .Where(latestAlt => latestAlt.UnitCost <= latestLine.UnitCost * 0.97m)
                    .OrderBy(latestAlt => latestAlt.UnitCost)
                    .FirstOrDefault();

                if (recentAlternates is not null)
                {
                    cheaperName = recentAlternates.SupplierName;
                    cheaperCost = decimal.Round(recentAlternates.UnitCost, 2, MidpointRounding.AwayFromZero);
                }
            }

            var catItem = catalogByProduct.GetValueOrDefault(productId);
            var currentStock = catItem?.CurrentStock ?? 0m;
            var unitsOnOrder = catItem?.UnitsOnOrder ?? 0m;
            var sold30 = catItem?.UnitsSoldLast30Days ?? 0m;
            var sold90 = catItem?.UnitsSoldLast90Days ?? 0m;
            var totalSold = catItem?.TotalUnitsSold ?? 0m;
            var dailyVelocity = catItem?.DailyVelocity ?? 0m;
            var daysOfSupply = dailyVelocity > 0m
                ? decimal.Round(currentStock / dailyVelocity, 1, MidpointRounding.AwayFromZero)
                : (currentStock > 0m ? 999m : 0m);
            var realizedPrice = catItem?.RealizedAvgPrice ?? 0m;
            var realizedMargin = catItem?.RealizedMarginPercent ?? 0m;
            var realizedUnitProfit = catItem?.RealizedUnitProfit ?? 0m;
            var gmroi = catItem?.Gmroi ?? 0m;
            var segment = catItem?.Segment ?? StockIntelligenceSegment.StandardActive;
            var isDeadStock = catItem?.IsDeadStock ?? false;

            var estLeadDays = prodLeadSamples.Length > 0
                ? (int)Math.Ceiling(prodLeadSamples[prodLeadSamples.Length / 2])
                : (catItem is not null && catItem.LeadTimeSamples > 0 ? catItem.LeadTimeDays : supplierLeadDays);

            var predictedCoverDays = PredictOrderCoverageDays(
                inferredCadenceDays,
                prodReceiptDates,
                estLeadDays,
                dailyVelocity,
                sold30,
                sold90,
                segment,
                isDeadStock,
                receiptCount,
                sharePct);

            if (predictedCoverDays > 0)
            {
                totalActiveCoverDays += predictedCoverDays;
                activeCoverCount++;
            }

            var tradingDaysHorizon = predictedCoverDays * recentTradingFraction;
            var safetyStock = predictedCoverDays > 0
                ? (catItem?.ForecastWeeklyError ?? 0m) * Math.Clamp(predictedCoverDays / 7m, 1m, 4m) * 0.5m
                : 0m;
            var targetStock = predictedCoverDays == 0 || isDeadStock || dailyVelocity <= 0m
                ? 0m
                : RoundOrder(dailyVelocity * tradingDaysHorizon + safetyStock, meta.AllowFractionUnit);
            var recommendedQty = RoundOrder(Math.Max(0m, targetStock - currentStock - unitsOnOrder), meta.AllowFractionUnit);

            var priority = isDeadStock ? SupplierOrderPriority.AvoidDeadStock
                : recommendedQty > 0m && (currentStock <= 0m || daysOfSupply <= Math.Max(7m, estLeadDays + 3m)) ? SupplierOrderPriority.MustOrder
                : recommendedQty > 0m ? SupplierOrderPriority.Recommended
                : dailyVelocity > 0m && predictedCoverDays > 0 && daysOfSupply <= predictedCoverDays * 1.25m ? SupplierOrderPriority.Watchlist
                : SupplierOrderPriority.Healthy;

            if (!includeAllPurchased && priority is not (SupplierOrderPriority.MustOrder or SupplierOrderPriority.Recommended or SupplierOrderPriority.Watchlist))
            {
                continue;
            }

            var effectiveCost = lastUnitCost > 0m ? lastUnitCost : (canSeeCost ? meta.CostPrice : 0m);
            var estLineCost = canSeeCost ? decimal.Round(recommendedQty * effectiveCost, 2, MidpointRounding.AwayFromZero) : 0m;
            var expProfitReturn = canSeeCost && recommendedQty > 0m && realizedPrice > effectiveCost
                ? decimal.Round(recommendedQty * (realizedPrice - effectiveCost), 2, MidpointRounding.AwayFromZero)
                : 0m;

            var reason = priority switch
            {
                SupplierOrderPriority.MustOrder when currentStock <= 0m
                    => $"Out of stock · sells {dailyVelocity:0.##}/day · {predictedCoverDays}d model cover",
                SupplierOrderPriority.MustOrder
                    => $"Low cover ({daysOfSupply:0.#}d left) · {predictedCoverDays}d model cover",
                SupplierOrderPriority.Recommended
                    => $"Order for {predictedCoverDays}d model cover (target {targetStock:0.###})",
                SupplierOrderPriority.Watchlist
                    => $"Approaching reorder ({daysOfSupply:0.#}d vs {predictedCoverDays}d cover)",
                SupplierOrderPriority.AvoidDeadStock
                    => "Slow / dead stock — hold reorder",
                _ when dailyVelocity <= 0m
                    => "No recent sales at selected location",
                _ => $"Stocked for {daysOfSupply:0.#}d ({predictedCoverDays}d cover)"
            };

            resultRows.Add(new SupplierOrderItemRow(
                productId,
                meta.ProductName,
                meta.Barcode,
                catItem?.CategoryName ?? meta.CategoryName,
                meta.Unit,
                meta.AllowFractionUnit,
                receiptCount,
                decimal.Round(grossPurchased, 3, MidpointRounding.AwayFromZero),
                decimal.Round(returnedQty, 3, MidpointRounding.AwayFromZero),
                returnRate,
                lastDate,
                daysSinceLast,
                decimal.Round(medianQty, 3, MidpointRounding.AwayFromZero),
                lastUnitCost,
                avgUnitCost,
                sharePct,
                cheaperName,
                cheaperCost,
                sold30,
                sold90,
                totalSold,
                dailyVelocity,
                realizedPrice,
                realizedMargin,
                realizedUnitProfit,
                gmroi,
                segment,
                isDeadStock,
                currentStock,
                unitsOnOrder,
                daysOfSupply,
                targetStock,
                recommendedQty,
                estLineCost,
                expProfitReturn,
                priority,
                reason,
                predictedCoverDays));
        }

        var orderedRows = resultRows
            .OrderBy(r => (int)r.Priority)
            .ThenByDescending(r => r.EstimatedLineCost)
            .ThenByDescending(r => r.UnitsSoldLast90Days)
            .ThenByDescending(r => r.TotalUnitsPurchasedFromSupplier)
            .ToList();

        var recCount = orderedRows.Count(r => r.RecommendedOrderQty > 0m);
        var urgentCount = orderedRows.Count(r => r.Priority == SupplierOrderPriority.MustOrder);
        var estTotal = canSeeCost ? orderedRows.Sum(r => r.EstimatedLineCost) : 0m;
        var expProfit = canSeeCost ? orderedRows.Sum(r => r.ExpectedProfitReturn) : 0m;
        var avgPredictedCoverDays = activeCoverCount > 0
            ? (int)decimal.Round((decimal)totalActiveCoverDays / activeCoverCount, 0, MidpointRounding.AwayFromZero)
            : inferredCadenceDays;

        return new SupplierOrderIntelligenceData(
            selectedSupplier.SupplierId,
            selectedSupplier.SupplierName,
            selectedSupplier.CurrentPayable,
            avgPredictedCoverDays,
            inferredCadenceDays,
            selectedSupplier.ReceiptCount,
            selectedSupplier.LastReceivedDate,
            totalHistoricalSkus,
            recCount,
            urgentCount,
            estTotal,
            expProfit,
            canSeeCost,
            orderedRows,
            availableSuppliers,
            catalogReport.Locations);
    }

    internal static int ComputeMedianCadenceDays(
        IReadOnlyList<DateOnly> ascendingDates,
        int defaultDays,
        int minDays,
        int maxDays)
    {
        if (ascendingDates.Count < 2)
        {
            return defaultDays;
        }

        var gaps = new List<int>(ascendingDates.Count - 1);
        for (var i = 1; i < ascendingDates.Count; i++)
        {
            var diff = ascendingDates[i].DayNumber - ascendingDates[i - 1].DayNumber;
            if (diff > 0) gaps.Add(diff);
        }

        if (gaps.Count == 0)
        {
            return defaultDays;
        }

        gaps.Sort();
        var mid = gaps.Count / 2;
        var median = (gaps.Count & 1) == 1
            ? gaps[mid]
            : (gaps[mid - 1] + gaps[mid]) / 2.0;

        return Math.Clamp((int)Math.Round(median, MidpointRounding.AwayFromZero), minDays, maxDays);
    }

    internal static int PredictOrderCoverageDays(
        int supplierCadenceDays,
        IReadOnlyList<DateOnly> productReceiptDates,
        int estimatedLeadDays,
        decimal dailyVelocity,
        decimal sold30,
        decimal sold90,
        StockIntelligenceSegment segment,
        bool isDeadStock,
        int receiptCount,
        decimal supplierSharePercent)
    {
        if (isDeadStock || dailyVelocity <= 0m)
        {
            return 0;
        }

        // 1. Per-product order cycle blended smoothly toward supplier overall cadence
        decimal baseCycleDays = Math.Clamp(supplierCadenceDays, 7, 60);
        if (productReceiptDates.Count >= 2)
        {
            var prodMedianGap = ComputeMedianCadenceDays(productReceiptDates, supplierCadenceDays, minDays: 7, maxDays: 90);
            var gapCount = productReceiptDates.Count - 1;
            var productWeight = gapCount / (gapCount + 2.0m);
            baseCycleDays = prodMedianGap * productWeight + baseCycleDays * (1m - productWeight);
        }

        // 2. Sales quality & capital segment factor (faster staples get fuller stockout protection; slow rare gems stay lean)
        var (segmentFactor, leadBufferDays) = segment switch
        {
            StockIntelligenceSegment.CashFlowAnchor => (1.15m, 5m),
            StockIntelligenceSegment.CapitalCompounder => (1.05m, 4m),
            StockIntelligenceSegment.RareGem => (0.70m, 2m),
            _ => (0.95m, 3m)
        };

        // 3. Demand momentum factor (30d run-rate vs prior 60d run-rate)
        var prior60 = Math.Max(0m, sold90 - sold30);
        var rate30 = sold30 / 30m;
        var ratePrior60 = prior60 / 60m;
        decimal momentumFactor;
        if (ratePrior60 > 0.001m)
        {
            var ratio = rate30 / ratePrior60;
            momentumFactor = ratio >= 1.15m
                ? Math.Clamp(0.92m + 0.08m * ratio, 1.00m, 1.15m)
                : ratio <= 0.80m
                    ? Math.Clamp(0.65m + 0.4375m * ratio, 0.75m, 1.00m)
                    : 1.00m;
        }
        else
        {
            momentumFactor = sold30 > 0m ? 1.05m : 0.80m;
        }

        // 4. Purchase history confidence (repeat orders or primary vendor vs occasional one-off purchase)
        decimal confidenceFactor = receiptCount >= 3 || supplierSharePercent >= 75m
            ? 1.00m
            : receiptCount <= 1 && supplierSharePercent < 50m
                ? 0.85m
                : 0.95m;

        var clampedLead = Math.Clamp(estimatedLeadDays, 0, 14);
        var rawHorizon = baseCycleDays * segmentFactor * momentumFactor * confidenceFactor + clampedLead + leadBufferDays;
        if (segment == StockIntelligenceSegment.RareGem)
        {
            rawHorizon = Math.Min(rawHorizon, 30m);
        }

        return Math.Clamp((int)decimal.Round(rawHorizon, 0, MidpointRounding.AwayFromZero), 7, 90);
    }

    private sealed record ProductCatalogProjection(
        int Id,
        string Name,
        string? Barcode,
        string CategoryName,
        string SupplierName,
        decimal CostPrice,
        bool AllowFractionUnit,
        DateTimeOffset CreatedAt);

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

        var products = await db.Products.AsNoTracking()
            .Where(p => !p.IsDeleted && !p.IsNonStocked)
            .Select(p => new ProductCatalogProjection(
                p.Id,
                p.Name,
                p.Barcode,
                p.Category != null ? p.Category.Name : "Uncategorized",
                p.Supplier != null ? p.Supplier.Name : "Default",
                p.CostPrice,
                p.AllowFractionUnit,
                p.CreatedAt))
            .ToListAsync(ct);

        var balancesRaw = await db.InventoryBalances.AsNoTracking()
            .Where(b => locationIds.Contains(b.StockLocationId) && !b.Product!.IsDeleted && !b.Product.IsNonStocked)
            .Select(b => new { b.ProductId, b.StockLocationId, b.QuantityOnHand, b.CreatedAt })
            .ToListAsync(ct);
        var balancesByProduct = balancesRaw
            .Select(b => (b.ProductId, b.StockLocationId, b.QuantityOnHand, CreatedDate: LocalDate(b.CreatedAt)))
            .ToLookup(b => b.ProductId);

        var movesRaw = await db.InventoryMovements.AsNoTracking()
            .Where(m => m.OccurredAt >= from && locationIds.Contains(m.StockLocationId)
                && !m.Product!.IsDeleted && !m.Product.IsNonStocked)
            .Select(m => new { m.ProductId, m.StockLocationId, m.OccurredAt, m.Quantity }).ToListAsync(ct);
        var movesByProduct = movesRaw
            .Select(m => (m.ProductId, m.StockLocationId, m.OccurredAt, LocalDay: LocalDate(m.OccurredAt), m.Quantity))
            .ToLookup(m => m.ProductId);

        var closures = (await db.NonTradingDays.AsNoTracking()
            .Where(d => d.Date >= historyStart && d.Date < today)
            .Select(d => new { d.Date, d.StockLocationId }).ToListAsync(ct))
            .Select(d => (d.Date, d.StockLocationId)).ToHashSet();

        var salesQuery = db.SaleItems.AsNoTracking().Where(i => !i.Sale!.IsDeleted
            && i.Sale.Status == SaleStatus.Completed && i.Sale.SoldAt <= now
            && locationIds.Contains(i.Sale.StockLocationId) && !i.Product!.IsDeleted && !i.Product.IsNonStocked);
        var recentSalesRaw = await salesQuery.Where(i => i.Quantity > 0 && i.Sale!.SoldAt >= from && i.Sale.SoldAt < through)
            .Select(i => new { i.ProductId, i.Sale!.StockLocationId, i.Sale.SoldAt, i.Quantity }).ToListAsync(ct);
        var salesByProduct = recentSalesRaw
            .Select(s => (s.ProductId, s.StockLocationId, LocalDay: LocalDate(s.SoldAt), s.Quantity))
            .ToLookup(s => s.ProductId);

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

        var userFeedbacks = await db.ProductAiFeedbacks.AsNoTracking()
            .ToDictionaryAsync(f => f.ProductId, f => f.IsDeadStockOverride, ct);

        var productProfiles = new List<ProductDeadStockProfile>(products.Count);
        var intermediateData = new List<IntermediateItem>(products.Count);

        await snapshot.CommitAsync(ct);

        foreach (var p in products)
        {
            ct.ThrowIfCancellationRequested();
            var productId = p.Id;
            var stockRows = balancesByProduct[productId].ToArray();
            var movementRows = movesByProduct[productId].ToArray();
            var saleRows = salesByProduct[productId].ToArray();
            var purchaseRows = purchasesByProduct[productId].ToArray();

            var siteIds = new HashSet<int>();
            foreach (var r in stockRows) siteIds.Add(r.StockLocationId);
            foreach (var r in movementRows) siteIds.Add(r.StockLocationId);
            foreach (var r in saleRows) siteIds.Add(r.StockLocationId);

            if (locationId.HasValue && siteIds.Count == 0 && purchaseRows.Length == 0
                && !salesAggregates.ContainsKey(productId))
            {
                continue;
            }

            var history = new StockHistoryLocation[siteIds.Count];
            var siteIdx = 0;
            foreach (var site in siteIds)
            {
                bool hasBalance = false;
                decimal balanceQty = 0m;
                DateOnly balanceCreated = default;
                foreach (var sr in stockRows)
                {
                    if (sr.StockLocationId == site)
                    {
                        hasBalance = true;
                        balanceQty = sr.QuantityOnHand;
                        balanceCreated = sr.CreatedDate;
                        break;
                    }
                }
                var siteMoves = new Dictionary<DateOnly, decimal>();
                decimal futureMoves = 0m;
                DateOnly? earliestMove = null;
                foreach (var m in movementRows)
                {
                    if (m.StockLocationId != site) continue;
                    if (m.OccurredAt > now)
                    {
                        futureMoves += m.Quantity;
                        continue;
                    }
                    siteMoves[m.LocalDay] = siteMoves.GetValueOrDefault(m.LocalDay) + m.Quantity;
                    if (!earliestMove.HasValue || m.LocalDay < earliestMove.Value) earliestMove = m.LocalDay;
                }
                DateOnly? tracked = earliestMove;
                if (hasBalance && (!tracked.HasValue || balanceCreated < tracked.Value))
                {
                    tracked = balanceCreated;
                }
                var siteSales = new Dictionary<DateOnly, decimal>();
                foreach (var s in saleRows)
                {
                    if (s.StockLocationId != site) continue;
                    siteSales[s.LocalDay] = siteSales.GetValueOrDefault(s.LocalDay) + s.Quantity;
                }
                var current = (hasBalance ? balanceQty : 0m) - futureMoves;
                history[siteIdx++] = new StockHistoryLocation(site, current, tracked, siteMoves, siteSales);
            }

            var demand = StockDemand.Analyze(today, history, closures);
            decimal currentStock = 0m;
            foreach (var h in history) currentStock += Math.Max(0m, h.CurrentStock);

            var costPrice = canSeeCost ? p.CostPrice : 0m;
            var sales = salesAggregates.GetValueOrDefault(productId);
            var receipts = purchaseRows.Where(x => x.Status == PurchaseStatus.Received && x.Quantity > 0).ToArray();
            var leadSamples = receipts.DistinctBy(x => x.PurchaseId)
                .Select(x => (x.ReceivedAt!.Value - x.OrderedAt).TotalDays)
                .Where(days => days > 0 && days <= 365).Order().ToArray();
            var leadTimeDays = leadSamples.Length == 0 ? 3
                : (int)Math.Ceiling((leadSamples[(leadSamples.Length - 1) / 2] + leadSamples[leadSamples.Length / 2]) / 2);

            decimal unitsOnOrder = 0m;
            decimal unitsReceived = 0m;
            decimal unitsReturned = 0m;
            DateTimeOffset? lastReceivedAt = null;
            foreach (var r in purchaseRows)
            {
                if (r.Status == PurchaseStatus.Ordered && r.Quantity > 0) unitsOnOrder += r.Quantity;
                else if (r.Status == PurchaseStatus.Received)
                {
                    if (r.Quantity > 0)
                    {
                        unitsReceived += r.Quantity;
                        if (r.ReceivedAt.HasValue && (!lastReceivedAt.HasValue || r.ReceivedAt.Value > lastReceivedAt.Value))
                            lastReceivedAt = r.ReceivedAt.Value;
                    }
                    else if (r.Quantity < 0)
                    {
                        unitsReturned += -r.Quantity;
                    }
                }
            }

            var userOverride = userFeedbacks.GetValueOrDefault(productId);

            var totalQtySold = sales?.TotalQuantity ?? 0m;
            var totalRev = sales?.TotalRevenue ?? 0m;
            var totalCost = canSeeCost ? (sales?.TotalCost ?? 0m) : 0m;
            var totalProfit = canSeeCost ? totalRev - totalCost : 0m;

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
                demand,
                unitsReceived,
                unitsReturned,
                unitsOnOrder,
                restockCount,
                leadSamples.Length,
                lastReceivedAt));
        }

        var mlClassifications = _mlService.ClassifyCatalog(productProfiles);

        var activeItems = intermediateData.Where(x => x.TotalUnitsSold > 0).ToList();
        var activeProfits = activeItems.Select(x => x.TotalProfit).OrderBy(x => x).ToList();
        var activeGmrois = activeItems.Select(x => x.TiedUpCapital > 0 ? x.TotalProfit / x.TiedUpCapital : 0m).OrderBy(x => x).ToList();
        var activeVelocities = activeItems.Select(x => x.DailyVelocity).OrderBy(x => x).ToList();

        var topProfitCutoff = activeProfits.Count > 0 ? Math.Max(500m, GetPercentile(activeProfits, 0.70m)) : 500m;
        var topGmroiCutoff = activeGmrois.Count > 0 ? Math.Max(1.0m, GetPercentile(activeGmrois, 0.70m)) : 1.0m;
        var highVelocityCutoff = activeVelocities.Count > 0 ? Math.Max(0.10m, GetPercentile(activeVelocities, 0.65m)) : 0.10m;

        var recentTradingFraction = ComputeRecentTradingFraction(today, closures, locationIds);
        var rows = new List<StockIntelligenceRow>(intermediateData.Count);

        decimal totalTiedCapital = 0m, urgentReorderValue = 0m, deadCapitalValue = 0m;
        int urgentSkuCount = 0, deadSkuCount = 0, cashFlowCount = 0, compounderCount = 0, rareGemCount = 0;

        foreach (var item in intermediateData)
        {
            var p = item.Product;
            var mlResult = mlClassifications.GetValueOrDefault(p.Id);
            var isDeadStock = item.CurrentStock > 0 && (item.UserOverride
                ?? (item.Demand.ObservedDays - item.Demand.StockoutDays >= 30
                    && (item.LastReceivedAt is null || item.LastReceivedAt < now.AddDays(-30))
                    && (mlResult?.IsDeadStock ?? false)));
            var deadProb = mlResult?.Probability ?? 0f;

            var gmroi = item.TotalUnitsSold > 0 && item.TiedUpCapital > 0
                ? decimal.Round(item.TotalProfit / item.TiedUpCapital, 2, MidpointRounding.AwayFromZero)
                : 0m;
            var profitPerTk = item.TotalUnitsSold > 0 && item.TotalCost > 0
                ? decimal.Round(item.TotalProfit / item.TotalCost, 2, MidpointRounding.AwayFromZero)
                : 0m;

            var daysOfSupply = item.DailyVelocity > 0m
                ? decimal.Round(item.CurrentStock / item.DailyVelocity, 1, MidpointRounding.AwayFromZero)
                : (item.CurrentStock > 0 ? 999m : 0m);

            StockIntelligenceSegment segment;
            if (isDeadStock)
            {
                segment = StockIntelligenceSegment.DeadStockTrap;
            }
            else if (item.TotalUnitsSold > 0 && (item.DailyVelocity >= highVelocityCutoff || (item.OrderCount >= 8 && item.DailyVelocity >= 0.05m)))
            {
                segment = StockIntelligenceSegment.CashFlowAnchor;
            }
            else if (item.TotalUnitsSold > 0 && item.TotalProfit > 0 && gmroi > 0 &&
                     (gmroi >= topGmroiCutoff || profitPerTk >= 0.35m || item.TotalProfit >= topProfitCutoff))
            {
                segment = StockIntelligenceSegment.CapitalCompounder;
            }
            else if (item.TotalUnitsSold > 0 && (item.RealizedUnitProfit >= 300m || item.RealizedMarginPercent >= 40m))
            {
                segment = StockIntelligenceSegment.RareGem;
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

            totalTiedCapital += item.TiedUpCapital;
            if (urgency is StockReorderUrgency.Critical or StockReorderUrgency.OrderSoon)
            {
                urgentReorderValue += estOrderCost;
                urgentSkuCount++;
            }
            if (isDeadStock)
            {
                deadCapitalValue += item.TiedUpCapital;
                deadSkuCount++;
            }
            switch (segment)
            {
                case StockIntelligenceSegment.CashFlowAnchor: cashFlowCount++; break;
                case StockIntelligenceSegment.CapitalCompounder: compounderCount++; break;
                case StockIntelligenceSegment.RareGem: rareGemCount++; break;
            }

            rows.Add(new StockIntelligenceRow(
                p.Id,
                p.Name,
                p.Barcode,
                p.CategoryName,
                p.SupplierName,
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

        var sortedRows = rows
            .OrderBy(r => r.ReorderUrgency == StockReorderUrgency.Critical ? 0 :
                          r.ReorderUrgency == StockReorderUrgency.OrderSoon ? 1 :
                          r.ReorderUrgency == StockReorderUrgency.AwaitingStock ? 2 :
                          r.Segment == StockIntelligenceSegment.CapitalCompounder ? 2 :
                          r.Segment == StockIntelligenceSegment.CashFlowAnchor ? 3 :
                          r.ReorderUrgency == StockReorderUrgency.Liquidate ? 4 : 5)
            .ThenByDescending(r => r.EstimatedOrderCost)
            .ToList();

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

    private static decimal ComputeRecentTradingFraction(DateOnly today, HashSet<(DateOnly Date, int? LocationId)> closures, int[] locationIds)
    {
        if (locationIds.Length == 0) return 0.86m;
        var openCount = 0;
        for (var offset = 1; offset <= 30; offset++)
        {
            var day = today.AddDays(-offset);
            if (closures.Contains((day, null))) continue;
            var anyOpen = false;
            foreach (var id in locationIds)
            {
                if (!closures.Contains((day, id)))
                {
                    anyOpen = true;
                    break;
                }
            }
            if (anyOpen) openCount++;
        }
        return openCount / 30m;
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
                db.ProductAiFeedbacks.Remove(existing);
            }
        }

        await db.SaveChangesAsync(ct);
        await InvalidateCacheAsync(ct);
    }

    public async Task InvalidateCacheAsync(CancellationToken ct = default)
    {
        await _cache.RemoveByTagAsync("stock-intelligence", ct);
        await _cache.RemoveByTagAsync("supplier-order-intel", ct);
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
        ProductCatalogProjection Product,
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
