using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using POSApp.Client.DTOs;
using POSApp.Client.Enums;
using POSApp.Client.Security;
using POSApp.Persistence;
using POSApp.Security;
using POSApp.Services.ML;

namespace POSApp.Services;

public sealed class AnalyticsService(IServiceScopeFactory scopes, IConfiguration configuration, PortfolioMLService? portfolioMl = null)
{
    private DateTimeOffset Utc(DateOnly date)
    {
        var zone = AccountingCalendar.Zone(configuration);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), zone), TimeSpan.Zero);
    }

    public async Task<CategoryPerformanceReportData> GetCategoryPerformanceAsync(
        ClaimsPrincipal actor,
        DateOnly startDate,
        DateOnly endDate,
        int? locationId = null,
        CancellationToken ct = default,
        int? supplierId = null,
        string? search = null,
        string? sort = null)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var actorId = await StoreAccess.RequireAsync(db, actor, AppRoles.SalesAssociate, ct);
        var canSeeCost = await RolePermissionService.HasPolicyAsync(db, actorId, AppPolicies.ViewCostPrice, ct);

        var fromUtc = Utc(startDate);
        var throughUtc = Utc(endDate.AddDays(1));

        var locations = await db.StockLocations.AsNoTracking()
            .Where(l => !l.IsDeleted)
            .OrderBy(l => l.Name)
            .Select(l => new StockLocationOption(l.Id, l.Name))
            .ToListAsync(ct);

        var suppliers = await db.Suppliers.AsNoTracking()
            .Where(s => !s.IsDeleted || s.Id == supplierId)
            .OrderBy(s => s.Name)
            .Select(s => new Lookup(s.Id, s.Name))
            .ToListAsync(ct);

        var saleItems = await db.SaleItems.AsNoTracking()
            .Where(i => !i.Sale!.IsDeleted && i.Sale.Status == SaleStatus.Completed
                && i.Sale.SoldAt >= fromUtc && i.Sale.SoldAt < throughUtc
                && (locationId == null || i.Sale.StockLocationId == locationId.Value)
                && (supplierId == null || (i.Product != null && i.Product.SupplierId == supplierId.Value)))
            .Select(i => new
            {
                i.ProductId,
                i.ProductName,
                Barcode = i.Product != null ? i.Product.Barcode : i.ProductSku,
                SupplierName = i.Product != null && i.Product.Supplier != null ? i.Product.Supplier.Name : "",
                i.Quantity,
                i.UnitCost,
                i.TotalAmount,
                CategoryId = i.Product != null ? i.Product.CategoryId : 0,
                CategoryName = i.Product != null && i.Product.Category != null ? i.Product.Category.Name : "Uncategorized"
            })
            .ToListAsync(ct);

        var purchaseItems = await db.PurchaseItems.AsNoTracking()
            .Where(i => !i.Purchase!.IsDeleted && i.Purchase.Status == PurchaseStatus.Received
                && i.Purchase.ReceivedAt >= fromUtc && i.Purchase.ReceivedAt < throughUtc
                && (locationId == null || i.Purchase.StockLocationId == locationId.Value)
                && (supplierId == null || i.Purchase.SupplierId == supplierId.Value))
            .Select(i => new
            {
                i.ProductId,
                i.ProductName,
                Barcode = i.Product != null && !string.IsNullOrWhiteSpace(i.Product.Barcode) ? i.Product.Barcode : i.ProductSku,
                SupplierName = i.Purchase!.Supplier != null ? i.Purchase.Supplier.Name : "",
                i.Quantity,
                i.TotalAmount,
                CategoryId = i.Product != null ? i.Product.CategoryId : 0,
                CategoryName = i.Product != null && i.Product.Category != null ? i.Product.Category.Name : "Uncategorized"
            })
            .ToListAsync(ct);

        var salesByCategory = saleItems.ToLookup(i => (i.CategoryId, i.CategoryName));
        var purchasesByCategory = purchaseItems.ToLookup(i => (i.CategoryId, i.CategoryName));
        var allCategoryKeys = salesByCategory.Select(g => g.Key)
            .Union(purchasesByCategory.Select(g => g.Key))
            .ToList();

        var tokens = ReportSearch.Parse(search);
        var matchedCategories = allCategoryKeys
            .Select(key => new
            {
                key.CategoryId,
                key.CategoryName,
                Sales = salesByCategory[key].ToList(),
                Purchases = purchasesByCategory[key].ToList()
            })
            .Where(c =>
            {
                foreach (var token in tokens)
                {
                    var id = ReportSearch.TryParseId(token.Value);
                    var matched = token.Field switch
                    {
                        "id" => c.CategoryId == id,
                        "category" => ReportSearch.Contains(c.CategoryName, token.Value),
                        "supplier" => c.Sales.Any(x => ReportSearch.Contains(x.SupplierName, token.Value))
                            || c.Purchases.Any(x => ReportSearch.Contains(x.SupplierName, token.Value)),
                        "product" => c.Sales.Any(x => ReportSearch.Contains(x.ProductName, token.Value))
                            || c.Purchases.Any(x => ReportSearch.Contains(x.ProductName, token.Value)),
                        "barcode" => c.Sales.Any(x => ReportSearch.Contains(x.Barcode, token.Value))
                            || c.Purchases.Any(x => ReportSearch.Contains(x.Barcode, token.Value)),
                        _ => c.CategoryId == id
                            || ReportSearch.Contains(c.CategoryName, token.Value)
                            || c.Sales.Any(x => ReportSearch.Contains(x.ProductName, token.Value)
                                || ReportSearch.Contains(x.Barcode, token.Value)
                                || ReportSearch.Contains(x.SupplierName, token.Value))
                            || c.Purchases.Any(x => ReportSearch.Contains(x.ProductName, token.Value)
                                || ReportSearch.Contains(x.Barcode, token.Value)
                                || ReportSearch.Contains(x.SupplierName, token.Value))
                    };
                    if (!matched) return false;
                }
                return true;
            })
            .ToList();

        var overallRevenue = matchedCategories.Sum(c => c.Sales.Sum(x => x.TotalAmount));
        var overallCost = canSeeCost ? matchedCategories.Sum(c => c.Sales.Sum(x => decimal.Round(x.UnitCost * x.Quantity, 2, MidpointRounding.AwayFromZero))) : 0m;
        var overallProfit = canSeeCost ? overallRevenue - overallCost : 0m;
        var overallMargin = canSeeCost && overallRevenue > 0 ? (overallProfit / overallRevenue * 100) : 0m;
        var overallPurchasedUnits = matchedCategories.Sum(c => c.Purchases.Where(x => x.Quantity > 0).Sum(x => x.Quantity));
        var overallReturnedUnits = matchedCategories.Sum(c => c.Purchases.Where(x => x.Quantity < 0).Sum(x => -x.Quantity));
        var overallNetPurchasedUnits = matchedCategories.Sum(c => c.Purchases.Sum(x => x.Quantity));
        var overallPurchasedValue = canSeeCost ? matchedCategories.Sum(c => c.Purchases.Sum(x => x.TotalAmount)) : 0m;

        var rows = matchedCategories
            .Select(c =>
            {
                var revenue = c.Sales.Sum(x => x.TotalAmount);
                var cost = canSeeCost ? c.Sales.Sum(x => decimal.Round(x.UnitCost * x.Quantity, 2, MidpointRounding.AwayFromZero)) : 0m;
                var profit = canSeeCost ? revenue - cost : 0m;
                var margin = canSeeCost && revenue > 0 ? (profit / revenue * 100) : 0m;
                var share = overallRevenue > 0 ? (revenue / overallRevenue * 100) : 0m;
                var purchasedUnits = c.Purchases.Where(x => x.Quantity > 0).Sum(x => x.Quantity);
                var returnedUnits = c.Purchases.Where(x => x.Quantity < 0).Sum(x => -x.Quantity);
                var netPurchasedUnits = c.Purchases.Sum(x => x.Quantity);
                var purchasedValue = canSeeCost ? c.Purchases.Sum(x => x.TotalAmount) : 0m;

                var topProduct = c.Sales.Count > 0
                    ? c.Sales.GroupBy(x => x.ProductName)
                        .OrderByDescending(px => px.Sum(p => p.TotalAmount))
                        .Select(px => px.Key)
                        .FirstOrDefault() ?? "—"
                    : c.Purchases.GroupBy(x => x.ProductName)
                        .OrderByDescending(px => px.Sum(p => p.TotalAmount))
                        .Select(px => px.Key)
                        .FirstOrDefault() ?? "—";

                return new CategoryPerformanceRow(
                    c.CategoryId,
                    c.CategoryName,
                    c.Sales.Select(x => x.ProductId).Distinct().Count(),
                    c.Sales.Sum(x => x.Quantity),
                    revenue,
                    cost,
                    profit,
                    decimal.Round(margin, 1),
                    decimal.Round(share, 1),
                    topProduct
                )
                {
                    PurchasedProductCount = c.Purchases.Select(x => x.ProductId).Distinct().Count(),
                    PurchasedUnits = purchasedUnits,
                    ReturnedToSupplierUnits = returnedUnits,
                    NetPurchasedUnits = netPurchasedUnits,
                    PurchasedValue = purchasedValue
                };
            });

        var sortKey = string.IsNullOrWhiteSpace(sort) ? "revenue-desc" : sort.ToLowerInvariant();
        var categories = (sortKey switch
        {
            "category" => rows.OrderBy(c => c.CategoryName, StringComparer.OrdinalIgnoreCase),
            "category-desc" => rows.OrderByDescending(c => c.CategoryName, StringComparer.OrdinalIgnoreCase),
            "purchased-qty" => rows.OrderBy(c => c.NetPurchasedUnits),
            "purchased-qty-desc" => rows.OrderByDescending(c => c.NetPurchasedUnits),
            "purchased-value" => rows.OrderBy(c => c.PurchasedValue),
            "purchased-value-desc" => rows.OrderByDescending(c => c.PurchasedValue),
            "sold-qty" => rows.OrderBy(c => c.UnitsSold),
            "sold-qty-desc" => rows.OrderByDescending(c => c.UnitsSold),
            "revenue" => rows.OrderBy(c => c.TotalRevenue),
            "revenue-desc" => rows.OrderByDescending(c => c.TotalRevenue),
            "net-qty" => rows.OrderBy(c => c.NetUnitsFlow),
            "net-qty-desc" => rows.OrderByDescending(c => c.NetUnitsFlow),
            "net-value" => rows.OrderBy(c => c.NetValueFlow),
            "net-value-desc" => rows.OrderByDescending(c => c.NetValueFlow),
            "sell-through" => rows.OrderBy(c => c.SellThroughPercent ?? decimal.MaxValue),
            "sell-through-desc" => rows.OrderByDescending(c => c.SellThroughPercent ?? -1m),
            "cost" => rows.OrderBy(c => c.TotalCost),
            "cost-desc" => rows.OrderByDescending(c => c.TotalCost),
            "profit" => rows.OrderBy(c => c.GrossProfit),
            "profit-desc" => rows.OrderByDescending(c => c.GrossProfit),
            "margin" => rows.OrderBy(c => c.MarginPercent),
            "margin-desc" => rows.OrderByDescending(c => c.MarginPercent),
            "share" => rows.OrderBy(c => c.RevenueSharePercent),
            "share-desc" => rows.OrderByDescending(c => c.RevenueSharePercent),
            _ => rows.OrderByDescending(c => c.TotalRevenue)
        }).ThenByDescending(c => c.PurchasedValue).ThenBy(c => c.CategoryName, StringComparer.OrdinalIgnoreCase).ToList();

        return new CategoryPerformanceReportData(
            startDate,
            endDate,
            locationId,
            overallRevenue,
            overallCost,
            overallProfit,
            decimal.Round(overallMargin, 1),
            locations,
            categories
        )
        {
            Suppliers = suppliers,
            SupplierId = supplierId,
            Search = search,
            CanViewCosts = canSeeCost,
            TotalPurchasedUnits = overallPurchasedUnits,
            TotalReturnedToSupplierUnits = overallReturnedUnits,
            TotalNetPurchasedUnits = overallNetPurchasedUnits,
            TotalPurchasedValue = overallPurchasedValue
        };
    }

    public async Task<SupplierSalesPerformanceReportData> GetSupplierSalesPerformanceAsync(
        ClaimsPrincipal actor,
        DateOnly startDate,
        DateOnly endDate,
        int? locationId = null,
        CancellationToken ct = default,
        int? categoryId = null,
        string? search = null)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var actorId = await StoreAccess.RequireAsync(db, actor, AppRoles.SalesAssociate, ct);
        var canSeeCost = await RolePermissionService.HasPolicyAsync(db, actorId, AppPolicies.ViewCostPrice, ct);

        var fromUtc = Utc(startDate);
        var throughUtc = Utc(endDate.AddDays(1));

        var locations = await db.StockLocations.AsNoTracking()
            .Where(l => !l.IsDeleted && l.CanSell)
            .OrderBy(l => l.Name)
            .Select(l => new StockLocationOption(l.Id, l.Name))
            .ToListAsync(ct);

        var categories = await db.Categories.AsNoTracking()
            .Where(c => !c.IsDeleted || c.Id == categoryId)
            .OrderBy(c => c.Name)
            .Select(c => new CategoryOption(c.Id, c.Name))
            .ToListAsync(ct);

        var saleItems = await db.SaleItems.AsNoTracking()
            .Where(i => !i.Sale!.IsDeleted && i.Sale.Status == SaleStatus.Completed
                && i.Sale.SoldAt >= fromUtc && i.Sale.SoldAt < throughUtc
                && (locationId == null || i.Sale.StockLocationId == locationId.Value)
                && (categoryId == null || (i.Product != null && i.Product.CategoryId == categoryId.Value)))
            .Select(i => new
            {
                i.ProductId,
                i.ProductName,
                Barcode = i.Product != null ? i.Product.Barcode : i.ProductSku,
                CategoryName = i.Product != null && i.Product.Category != null ? i.Product.Category.Name : "",
                i.Quantity,
                i.UnitCost,
                i.TotalAmount,
                SupplierId = i.Product != null ? i.Product.SupplierId : 0,
                SupplierName = i.Product != null && i.Product.Supplier != null ? i.Product.Supplier.Name : "Default Supplier"
            })
            .ToListAsync(ct);

        var stockBySupplier = await db.InventoryBalances.AsNoTracking()
            .Where(b => b.Product != null && !b.Product.IsDeleted
                && (locationId == null || b.StockLocationId == locationId.Value)
                && (categoryId == null || b.Product.CategoryId == categoryId.Value))
            .GroupBy(b => b.Product!.SupplierId)
            .Select(g => new
            {
                SupplierId = g.Key,
                Units = g.Sum(b => b.QuantityOnHand),
                Value = g.Sum(b => b.QuantityOnHand * b.Product!.CostPrice)
            })
            .ToDictionaryAsync(x => x.SupplierId, ct);

        var allSupplierIds = saleItems.Select(x => x.SupplierId)
            .Concat(stockBySupplier.Keys)
            .Where(id => id > 0)
            .Distinct()
            .ToList();

        var supplierNames = await db.Suppliers.AsNoTracking()
            .Where(s => allSupplierIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.Name, ct);

        var itemsBySupplier = saleItems.ToLookup(x => x.SupplierId);
        var tokens = ReportSearch.Parse(search);
        var suppliers = allSupplierIds
            .Select(supId =>
            {
                var name = supplierNames.GetValueOrDefault(supId, "Supplier #" + supId);
                var items = itemsBySupplier[supId].ToList();
                var rev = items.Sum(x => x.TotalAmount);
                var cost = canSeeCost ? items.Sum(x => decimal.Round(x.UnitCost * x.Quantity, 2, MidpointRounding.AwayFromZero)) : 0m;
                var profit = canSeeCost ? rev - cost : 0m;
                var margin = canSeeCost && rev > 0 ? (profit / rev * 100) : 0m;
                var stock = stockBySupplier.GetValueOrDefault(supId);

                return new
                {
                    Row = new SupplierSalesRow(
                        supId,
                        name,
                        items.Select(x => x.ProductId).Distinct().Count(),
                        items.Sum(x => x.Quantity),
                        rev,
                        cost,
                        profit,
                        decimal.Round(margin, 1),
                        stock?.Units ?? 0m,
                        canSeeCost ? (stock?.Value ?? 0m) : 0m
                    ),
                    Items = items
                };
            })
            .Where(x => x.Row.TotalRevenue > 0 || x.Row.CurrentStockUnits > 0)
            .Where(x =>
            {
                foreach (var token in tokens)
                {
                    var id = ReportSearch.TryParseId(token.Value);
                    var matched = token.Field switch
                    {
                        "id" => x.Row.SupplierId == id,
                        "supplier" => ReportSearch.Contains(x.Row.SupplierName, token.Value),
                        "category" => x.Items.Any(i => ReportSearch.Contains(i.CategoryName, token.Value)),
                        "product" => x.Items.Any(i => ReportSearch.Contains(i.ProductName, token.Value)),
                        "barcode" => x.Items.Any(i => ReportSearch.Contains(i.Barcode, token.Value)),
                        _ => x.Row.SupplierId == id
                            || ReportSearch.Contains(x.Row.SupplierName, token.Value)
                            || x.Items.Any(i => ReportSearch.Contains(i.CategoryName, token.Value)
                                || ReportSearch.Contains(i.ProductName, token.Value)
                                || ReportSearch.Contains(i.Barcode, token.Value))
                    };
                    if (!matched) return false;
                }
                return true;
            })
            .Select(x => x.Row)
            .OrderByDescending(s => s.TotalRevenue)
            .ThenByDescending(s => s.CurrentStockValue)
            .ToList();

        var overallRevenue = suppliers.Sum(s => s.TotalRevenue);
        var overallProfit = suppliers.Sum(s => s.GrossProfit);
        var overallStockVal = canSeeCost ? suppliers.Sum(s => s.CurrentStockValue) : 0m;

        return new SupplierSalesPerformanceReportData(
            startDate,
            endDate,
            locationId,
            overallRevenue,
            overallProfit,
            overallStockVal,
            locations,
            suppliers
        )
        {
            Categories = categories,
            CategoryId = categoryId,
            Search = search
        };
    }

    public async Task<InventoryVelocityReportData> GetInventoryVelocityAsync(
        ClaimsPrincipal actor,
        int daysThreshold = 60,
        int? locationId = null,
        int? categoryId = null,
        CancellationToken ct = default,
        int? supplierId = null,
        string? search = null)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppRoles.InventoryManager, ct);

        var threshold = Math.Clamp(daysThreshold, 14, 365);
        var now = DateTimeOffset.UtcNow;
        var cutoff = now.AddDays(-threshold);
        var zone = AccountingCalendar.Zone(configuration);

        var locations = await db.StockLocations.AsNoTracking()
            .Where(l => !l.IsDeleted && l.CanSell)
            .OrderBy(l => l.Name)
            .Select(l => new StockLocationOption(l.Id, l.Name))
            .ToListAsync(ct);

        var categories = await db.Categories.AsNoTracking()
            .Where(c => !c.IsDeleted || c.Id == categoryId)
            .OrderBy(c => c.Name)
            .Select(c => new CategoryOption(c.Id, c.Name))
            .ToListAsync(ct);

        var suppliers = await db.Suppliers.AsNoTracking()
            .Where(s => !s.IsDeleted || s.Id == supplierId)
            .OrderBy(s => s.Name)
            .Select(s => new Lookup(s.Id, s.Name))
            .ToListAsync(ct);

        // Active products with stock
        var balances = await db.InventoryBalances.AsNoTracking()
            .Where(b => b.Product != null && !b.Product.IsDeleted
                && b.QuantityOnHand > 0
                && (locationId == null || b.StockLocationId == locationId.Value)
                && (categoryId == null || b.Product.CategoryId == categoryId.Value)
                && (supplierId == null || b.Product.SupplierId == supplierId.Value))
            .Select(b => new
            {
                b.ProductId,
                b.QuantityOnHand,
                Name = b.Product!.Name,
                Barcode = b.Product.Barcode,
                CategoryName = b.Product.Category != null ? b.Product.Category.Name : "Uncategorized",
                SupplierName = b.Product.Supplier != null ? b.Product.Supplier.Name : "Default",
                CostPrice = b.Product.CostPrice,
                SellingPrice = b.Product.SellingPrice,
                CreatedAt = b.Product.CreatedAt
            })
            .ToListAsync(ct);

        var productIds = balances.Select(b => b.ProductId).Distinct().ToList();

        // Get last sale date and recent sales for these products
        var salesHistory = productIds.Count == 0
            ? []
            : await db.SaleItems.AsNoTracking()
                .Where(i => productIds.Contains(i.ProductId)
                    && !i.Sale!.IsDeleted && i.Sale.Status == SaleStatus.Completed)
                .GroupBy(i => i.ProductId)
                .Select(g => new
                {
                    ProductId = g.Key,
                    LastSoldAt = g.Max(i => (DateTimeOffset?)i.Sale!.SoldAt),
                    RecentQuantity = g.Where(i => i.Sale!.SoldAt >= cutoff).Sum(i => (decimal?)i.Quantity) ?? 0m
                })
                .ToDictionaryAsync(x => x.ProductId, ct);

        // Group by product
        var items = balances
            .GroupBy(b => b.ProductId)
            .Select(g =>
            {
                var p = g.First();
                var totalQty = g.Sum(x => x.QuantityOnHand);
                var tiedUp = totalQty * p.CostPrice;
                var history = salesHistory.GetValueOrDefault(p.ProductId);

                int daysSinceSale;
                DateOnly? lastSoldDate = null;

                if (history?.LastSoldAt is not null)
                {
                    var lastSold = history.LastSoldAt.Value;
                    var localLast = TimeZoneInfo.ConvertTime(lastSold, zone);
                    lastSoldDate = DateOnly.FromDateTime(localLast.DateTime);
                    daysSinceSale = Math.Max(0, (int)(now - lastSold).TotalDays);
                }
                else
                {
                    // Never sold, days since creation
                    daysSinceSale = Math.Max(threshold, (int)(now - p.CreatedAt).TotalDays);
                }

                var recentSold = history?.RecentQuantity ?? 0m;

                StockVelocityTier tier;
                if (daysSinceSale >= threshold)
                {
                    tier = StockVelocityTier.Dead;
                }
                else if (daysSinceSale >= 45)
                {
                    tier = StockVelocityTier.Slow;
                }
                else if (recentSold >= 5 || daysSinceSale <= 7)
                {
                    tier = StockVelocityTier.Fast;
                }
                else
                {
                    tier = StockVelocityTier.Normal;
                }

                return new InventoryVelocityRow(
                    p.ProductId,
                    p.Name,
                    p.Barcode,
                    p.CategoryName,
                    p.SupplierName,
                    totalQty,
                    p.CostPrice,
                    p.SellingPrice,
                    tiedUp,
                    lastSoldDate,
                    daysSinceSale,
                    recentSold,
                    tier
                );
            })
            .OrderByDescending(i => i.Tier == StockVelocityTier.Dead)
            .ThenByDescending(i => i.TiedUpCapital)
            .ToList();

        var tokens = ReportSearch.Parse(search);
        items = items
            .Where(i =>
            {
                foreach (var token in tokens)
                {
                    var id = ReportSearch.TryParseId(token.Value);
                    var matched = token.Field switch
                    {
                        "id" => i.ProductId == id,
                        "supplier" => ReportSearch.Contains(i.SupplierName, token.Value),
                        "category" => ReportSearch.Contains(i.CategoryName, token.Value),
                        "barcode" => ReportSearch.Contains(i.Barcode, token.Value),
                        "product" => ReportSearch.Contains(i.ProductName, token.Value),
                        "tier" => ReportSearch.Contains(i.Tier.ToString(), token.Value),
                        _ => i.ProductId == id
                            || ReportSearch.Contains(i.ProductName, token.Value)
                            || ReportSearch.Contains(i.Barcode, token.Value)
                            || ReportSearch.Contains(i.CategoryName, token.Value)
                            || ReportSearch.Contains(i.SupplierName, token.Value)
                            || ReportSearch.Contains(i.Tier.ToString(), token.Value)
                    };
                    if (!matched) return false;
                }
                return true;
            })
            .ToList();

        var totalDeadCapital = items.Where(i => i.Tier == StockVelocityTier.Dead).Sum(i => i.TiedUpCapital);
        var deadCount = items.Count(i => i.Tier == StockVelocityTier.Dead);
        var fastCount = items.Count(i => i.Tier == StockVelocityTier.Fast);

        return new InventoryVelocityReportData(
            threshold,
            locationId,
            categoryId,
            totalDeadCapital,
            deadCount,
            fastCount,
            locations,
            categories,
            items
        )
        {
            Suppliers = suppliers,
            SupplierId = supplierId,
            Search = search
        };
    }

    public async Task<MarginMatrixReportData> GetMarginMatrixAsync(
        ClaimsPrincipal actor,
        DateOnly startDate,
        DateOnly endDate,
        int? locationId = null,
        string mode = "ai",
        CancellationToken ct = default,
        int? categoryId = null,
        int? supplierId = null,
        string? search = null)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var actorId = await StoreAccess.RequireAsync(db, actor, AppRoles.SalesAssociate, ct);
        var canSeeCost = await RolePermissionService.HasPolicyAsync(db, actorId, AppPolicies.ViewCostPrice, ct);

        var fromUtc = Utc(startDate);
        var throughUtc = Utc(endDate.AddDays(1));
        var midUtc = fromUtc + (throughUtc - fromUtc) / 2;

        var locations = await db.StockLocations.AsNoTracking()
            .Where(l => !l.IsDeleted && l.CanSell)
            .OrderBy(l => l.Name)
            .Select(l => new StockLocationOption(l.Id, l.Name))
            .ToListAsync(ct);

        var categories = await db.Categories.AsNoTracking()
            .Where(c => !c.IsDeleted || c.Id == categoryId)
            .OrderBy(c => c.Name)
            .Select(c => new CategoryOption(c.Id, c.Name))
            .ToListAsync(ct);

        var suppliers = await db.Suppliers.AsNoTracking()
            .Where(s => !s.IsDeleted || s.Id == supplierId)
            .OrderBy(s => s.Name)
            .Select(s => new Lookup(s.Id, s.Name))
            .ToListAsync(ct);

        var saleItems = await db.SaleItems.AsNoTracking()
            .Where(i => !i.Sale!.IsDeleted && i.Sale.Status == SaleStatus.Completed
                && i.Sale.SoldAt >= fromUtc && i.Sale.SoldAt < throughUtc
                && (locationId == null || i.Sale.StockLocationId == locationId.Value)
                && (categoryId == null || (i.Product != null && i.Product.CategoryId == categoryId.Value))
                && (supplierId == null || (i.Product != null && i.Product.SupplierId == supplierId.Value)))
            .Select(i => new
            {
                i.ProductId,
                i.ProductName,
                Barcode = i.Product != null ? i.Product.Barcode : i.ProductSku,
                SupplierName = i.Product != null && i.Product.Supplier != null ? i.Product.Supplier.Name : "Default Supplier",
                i.Quantity,
                i.UnitCost,
                i.TotalAmount,
                i.SaleId,
                SoldAt = i.Sale != null ? i.Sale.SoldAt : default,
                CategoryName = i.Product != null && i.Product.Category != null ? i.Product.Category.Name : "Uncategorized"
            })
            .ToListAsync(ct);

        var productStats = saleItems
            .GroupBy(i => i.ProductId)
            .Select(g =>
            {
                var first = g.First();
                var vol = g.Sum(x => x.Quantity);
                var rev = g.Sum(x => x.TotalAmount);
                var cost = canSeeCost ? g.Sum(x => decimal.Round(x.UnitCost * x.Quantity, 2, MidpointRounding.AwayFromZero)) : 0m;
                var profit = canSeeCost ? rev - cost : 0m;
                var margin = canSeeCost && rev > 0 ? (profit / rev * 100) : 0m;

                var sellingPrice = vol > 0 ? decimal.Round(rev / vol, 2, MidpointRounding.AwayFromZero) : 0m;
                var unitCost = vol > 0 ? decimal.Round(cost / vol, 2, MidpointRounding.AwayFromZero) : 0m;
                var orderCount = g.Select(x => x.SaleId).Distinct().Count();

                var recentVol = g.Where(x => x.SoldAt >= midUtc).Sum(x => x.Quantity);
                var previousVol = g.Where(x => x.SoldAt < midUtc).Sum(x => x.Quantity);
                var recentRev = g.Where(x => x.SoldAt >= midUtc).Sum(x => x.TotalAmount);
                var recentCost = canSeeCost ? g.Where(x => x.SoldAt >= midUtc).Sum(x => decimal.Round(x.UnitCost * x.Quantity, 2, MidpointRounding.AwayFromZero)) : 0m;
                var recentMargin = canSeeCost && recentRev > 0 ? ((recentRev - recentCost) / recentRev * 100) : 0m;

                return new ProductRawStat(
                    first.ProductId,
                    first.ProductName,
                    first.CategoryName,
                    vol,
                    rev,
                    cost,
                    profit,
                    decimal.Round(margin, 1),
                    unitCost,
                    sellingPrice,
                    orderCount,
                    RecentVolume: recentVol,
                    PreviousVolume: previousVol,
                    RecentMargin: decimal.Round(recentMargin, 1),
                    PreviousMargin: 0m
                )
                {
                    SupplierName = first.SupplierName,
                    Barcode = first.Barcode
                };
            })
            .ToList();

        var mlService = portfolioMl ?? new PortfolioMLService();
        var analyzed = mlService.AnalyzePortfolio(startDate, endDate, locationId, locations, productStats, mode);
        var matrixTokens = ReportSearch.Parse(search);
        var filteredRows = analyzed.Items
            .Where(item =>
            {
                foreach (var token in matrixTokens)
                {
                    var id = ReportSearch.TryParseId(token.Value);
                    var matched = token.Field switch
                    {
                        "id" => item.ProductId == id,
                        "supplier" => ReportSearch.Contains(item.SupplierName, token.Value),
                        "category" => ReportSearch.Contains(item.CategoryName, token.Value),
                        "barcode" => ReportSearch.Contains(item.Barcode, token.Value),
                        "product" => ReportSearch.Contains(item.ProductName, token.Value),
                        _ => item.ProductId == id
                            || ReportSearch.Contains(item.ProductName, token.Value)
                            || ReportSearch.Contains(item.Barcode, token.Value)
                            || ReportSearch.Contains(item.CategoryName, token.Value)
                            || ReportSearch.Contains(item.SupplierName, token.Value)
                    };
                    if (!matched) return false;
                }
                return true;
            })
            .ToList();

        return analyzed with
        {
            Items = filteredRows,
            StarsCount = filteredRows.Count(x => x.Quadrant == MarginQuadrant.Star),
            CashCowsCount = filteredRows.Count(x => x.Quadrant == MarginQuadrant.CashCow),
            OpportunitiesCount = filteredRows.Count(x => x.Quadrant == MarginQuadrant.Opportunity),
            LaggardsCount = filteredRows.Count(x => x.Quadrant == MarginQuadrant.Laggard),
            Categories = categories,
            Suppliers = suppliers,
            CategoryId = categoryId,
            SupplierId = supplierId,
            Search = search
        };
    }

    public async Task<SalesTimelineReportData> GetSalesTimelineAsync(
        ClaimsPrincipal actor,
        DateOnly startDate,
        DateOnly endDate,
        int? locationId = null,
        CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var actorId = await StoreAccess.RequireAsync(db, actor, AppRoles.SalesAssociate, ct);
        var canSeeCost = await RolePermissionService.HasPolicyAsync(db, actorId, AppPolicies.ViewCostPrice, ct);

        var fromUtc = Utc(startDate);
        var throughUtc = Utc(endDate.AddDays(1));
        var zone = AccountingCalendar.Zone(configuration);

        var sales = await db.Sales.AsNoTracking()
            .Where(s => !s.IsDeleted && s.Status == SaleStatus.Completed
                && s.SoldAt >= fromUtc && s.SoldAt < throughUtc
                && (locationId == null || s.StockLocationId == locationId.Value))
            .Select(s => new
            {
                s.Id,
                s.SoldAt,
                s.TotalAmount,
                s.DeliveryCharge
            })
            .ToListAsync(ct);

        Dictionary<int, decimal> costBySale = [];
        if (canSeeCost && sales.Count > 0)
        {
            var saleIds = sales.Select(s => s.Id).ToList();
            var itemCosts = await db.SaleItems.AsNoTracking()
                .Where(i => saleIds.Contains(i.SaleId))
                .Select(i => new
                {
                    i.SaleId,
                    Cost = decimal.Round(i.UnitCost * i.Quantity, 2, MidpointRounding.AwayFromZero)
                })
                .ToListAsync(ct);

            costBySale = itemCosts
                .GroupBy(i => i.SaleId)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Cost));
        }

        var pointsByDate = sales
            .GroupBy(s => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(s.SoldAt, zone).DateTime))
            .ToDictionary(g => g.Key, g => new
            {
                Revenue = g.Sum(x => Calculations.SaleRevenue.ProductAmount(x.TotalAmount, x.DeliveryCharge)),
                Profit = canSeeCost ? g.Sum(x => Calculations.SaleRevenue.ProductAmount(x.TotalAmount, x.DeliveryCharge) - costBySale.GetValueOrDefault(x.Id)) : 0m,
                Orders = g.Count()
            });

        var closedDates = await db.NonTradingDays.AsNoTracking()
            .Where(d => d.Date >= startDate && d.Date <= endDate
                && (locationId == null || d.StockLocationId == null || d.StockLocationId == locationId.Value))
            .OrderBy(d => d.Date)
            .Select(d => d.Date)
            .ToListAsync(ct);

        var closedDatesSet = closedDates.ToHashSet();

        var totalDays = Math.Max(1, endDate.DayNumber - startDate.DayNumber + 1);
        var points = Enumerable.Range(0, totalDays)
            .Select(offset => startDate.AddDays(offset))
            .Where(d => !closedDatesSet.Contains(d))
            .Select(d =>
            {
                var data = pointsByDate.GetValueOrDefault(d);
                return new SalesTimelinePoint(
                    d,
                    data?.Revenue ?? 0m,
                    data?.Profit ?? 0m,
                    data?.Orders ?? 0
                );
            })
            .ToList();

        return new SalesTimelineReportData(points, closedDates.Count, closedDates);
    }
}
