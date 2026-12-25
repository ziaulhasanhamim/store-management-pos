using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using POSApp.Persistence;
using POSApp.Persistence.Entities;

namespace POSApp.Services;

public sealed partial class ReceivingReportService
{
    public async Task<PurchaseItemsReport> ItemsAsync(
        ClaimsPrincipal actor,
        string? period,
        DateOnly? start,
        DateOnly? end,
        int? locationId = null,
        int page = 1,
        CancellationToken ct = default,
        string? search = null,
        string? sort = null,
        int pageSize = 30,
        int? supplierId = null,
        int? categoryId = null)
    {
        return await StoreOperation.RunAsync<PurchaseItemsReport>(async () =>
        {
            var limit = Math.Clamp(pageSize, 1, 10000);
            var range = ReportService.ResolveRange(period, start, end, AccountingCalendar.Zone(configuration), DateTimeOffset.UtcNow);
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await StoreAccess.RequireAsync(db, actor, AppRoles.InventoryManager, ct);

            var locations = await db.StockLocations.AsNoTracking()
                .TagWith("PurchaseItemsReport.Locations")
                .OrderBy(location => location.Name)
                .Select(location => new Lookup(location.Id, location.Name))
                .ToArrayAsync(ct);
            if (locationId is not null && !locations.Any(location => location.Id == locationId))
            {
                throw new ValidationException("Choose an existing stock location.");
            }

            var suppliers = await db.Suppliers.AsNoTracking()
                .TagWith("PurchaseItemsReport.Suppliers")
                .Where(s => !s.IsDeleted || s.Id == supplierId)
                .OrderBy(s => s.Name)
                .Select(s => new Lookup(s.Id, s.Name))
                .ToArrayAsync(ct);

            var categories = await db.Categories.AsNoTracking()
                .TagWith("PurchaseItemsReport.Categories")
                .Where(c => !c.IsDeleted || c.Id == categoryId)
                .OrderBy(c => c.Name)
                .Select(c => new Lookup(c.Id, c.Name))
                .ToArrayAsync(ct);

            var lines = await db.PurchaseItems.AsNoTracking()
                .TagWith("PurchaseItemsReport.Lines")
                .Where(i => !i.Purchase!.IsDeleted && i.Purchase.Status == PurchaseStatus.Received
                    && i.Purchase.ReceivedAt >= range.FromUtc && i.Purchase.ReceivedAt < range.ToUtc
                    && (locationId == null || i.Purchase.StockLocationId == locationId)
                    && (supplierId == null || i.Purchase.SupplierId == supplierId)
                    && (categoryId == null || (i.Product != null && i.Product.CategoryId == categoryId)))
                .Select(i => new
                {
                    i.PurchaseId,
                    ReceivedAt = i.Purchase!.ReceivedAt!.Value,
                    SupplierId = i.Purchase.SupplierId,
                    SupplierName = i.Purchase.Supplier != null ? i.Purchase.Supplier.Name : "",
                    i.ProductId,
                    i.ProductName,
                    Barcode = i.Product != null && !string.IsNullOrWhiteSpace(i.Product.Barcode) ? i.Product.Barcode : i.ProductSku,
                    i.Unit,
                    i.Quantity,
                    i.UnitCost,
                    i.TotalAmount,
                    CategoryName = i.Product != null && i.Product.Category != null ? i.Product.Category.Name : ""
                })
                .ToListAsync(ct);

            var tokens = ReportSearch.Parse(search);
            var matched = lines
                .GroupBy(x => new { x.ProductId, x.Unit })
                .Select(group =>
                {
                    var groupLines = group.OrderBy(x => x.ReceivedAt).ToArray();
                    var last = groupLines[^1];
                    var purchasedQty = groupLines.Where(x => x.Quantity > 0).Sum(x => x.Quantity);
                    var returnedQty = groupLines.Where(x => x.Quantity < 0).Sum(x => -x.Quantity);
                    var netQty = groupLines.Sum(x => x.Quantity);
                    var purchasedVal = groupLines.Where(x => x.Quantity > 0).Sum(x => x.TotalAmount);
                    var returnedVal = groupLines.Where(x => x.Quantity < 0).Sum(x => -x.TotalAmount);
                    var netVal = groupLines.Sum(x => x.TotalAmount);
                    var costLines = groupLines.Where(x => x.Quantity > 0).ToArray();
                    var costSource = costLines.Length > 0 ? costLines : groupLines;
                    var itemSuppliers = groupLines
                        .Select(x => x.SupplierName)
                        .Where(s => !string.IsNullOrWhiteSpace(s))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                    var purchaseIds = groupLines.Select(x => x.PurchaseId).Distinct().ToArray();
                    var supplierIds = groupLines.Select(x => x.SupplierId).Distinct().ToArray();

                    var row = new PurchaseItemRow(
                        group.Key.ProductId,
                        last.ProductName,
                        last.Barcode,
                        group.Key.Unit,
                        purchaseIds.Length,
                        purchasedQty,
                        returnedQty,
                        netQty,
                        purchasedVal,
                        returnedVal,
                        netVal,
                        costSource.Min(x => x.UnitCost),
                        costSource.Max(x => x.UnitCost),
                        last.ReceivedAt)
                    {
                        Category = last.CategoryName,
                        Suppliers = itemSuppliers
                    };

                    return new { Row = row, PurchaseIds = purchaseIds, SupplierIds = supplierIds };
                })
                .Where(item => MatchesPurchaseItemTokens(item.Row, tokens))
                .ToArray();

            var totalReceipts = matched.SelectMany(x => x.PurchaseIds).Distinct().Count();
            var distinctSuppliers = matched.SelectMany(x => x.SupplierIds).Distinct().Count();
            var totalPurchasedQty = matched.Sum(x => x.Row.PurchasedQuantity);
            var totalReturnedQty = matched.Sum(x => x.Row.ReturnedQuantity);
            var totalNetQty = matched.Sum(x => x.Row.NetQuantity);
            var totalPurchasedVal = matched.Sum(x => x.Row.PurchasedValue);
            var totalReturnedVal = matched.Sum(x => x.Row.ReturnedValue);
            var totalNetVal = matched.Sum(x => x.Row.NetValue);

            var sortKey = string.IsNullOrWhiteSpace(sort) ? "value-desc" : sort.ToLowerInvariant();
            var ordered = sortKey switch
            {
                "id" => matched.Select(x => x.Row).OrderBy(r => r.ProductId),
                "id-desc" => matched.Select(x => x.Row).OrderByDescending(r => r.ProductId),
                "name" => matched.Select(x => x.Row).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase),
                "name-desc" => matched.Select(x => x.Row).OrderByDescending(r => r.Name, StringComparer.OrdinalIgnoreCase),
                "category" => matched.Select(x => x.Row).OrderBy(r => r.Category ?? "", StringComparer.OrdinalIgnoreCase),
                "category-desc" => matched.Select(x => x.Row).OrderByDescending(r => r.Category ?? "", StringComparer.OrdinalIgnoreCase),
                "receipts" => matched.Select(x => x.Row).OrderBy(r => r.ReceiptCount),
                "receipts-desc" => matched.Select(x => x.Row).OrderByDescending(r => r.ReceiptCount),
                "purchased" => matched.Select(x => x.Row).OrderBy(r => r.PurchasedQuantity),
                "purchased-desc" => matched.Select(x => x.Row).OrderByDescending(r => r.PurchasedQuantity),
                "returned" => matched.Select(x => x.Row).OrderBy(r => r.ReturnedQuantity),
                "returned-desc" => matched.Select(x => x.Row).OrderByDescending(r => r.ReturnedQuantity),
                "quantity" => matched.Select(x => x.Row).OrderBy(r => r.NetQuantity),
                "quantity-desc" => matched.Select(x => x.Row).OrderByDescending(r => r.NetQuantity),
                "average-cost" => matched.Select(x => x.Row).OrderBy(r => r.AverageUnitCost ?? decimal.MaxValue),
                "average-cost-desc" => matched.Select(x => x.Row).OrderByDescending(r => r.AverageUnitCost ?? decimal.MinValue),
                "value" => matched.Select(x => x.Row).OrderBy(r => r.NetValue),
                "value-desc" => matched.Select(x => x.Row).OrderByDescending(r => r.NetValue),
                "last-purchased" => matched.Select(x => x.Row).OrderBy(r => r.LastPurchasedAt),
                "last-purchased-desc" => matched.Select(x => x.Row).OrderByDescending(r => r.LastPurchasedAt),
                _ => matched.Select(x => x.Row).OrderByDescending(r => r.NetValue)
            };

            var current = Math.Clamp(page, 1, Math.Max(1, (matched.Length + limit - 1) / limit));
            var rows = ordered
                .ThenBy(r => r.ProductId)
                .Skip((current - 1) * limit)
                .Take(limit)
                .ToArray();

            return new PurchaseItemsReport(
                rows,
                range,
                matched.Length,
                current,
                totalReceipts,
                distinctSuppliers,
                totalPurchasedQty,
                totalReturnedQty,
                totalNetQty,
                totalPurchasedVal,
                totalReturnedVal,
                totalNetVal)
            {
                Locations = locations,
                Suppliers = suppliers,
                Categories = categories
            };
        }, ct);
    }

    private static bool MatchesPurchaseItemTokens(PurchaseItemRow row, IReadOnlyList<ReportSearchToken> tokens)
    {
        foreach (var token in tokens)
        {
            var id = ReportSearch.TryParseId(token.Value);
            var matched = token.Field switch
            {
                "id" => row.ProductId == id,
                "supplier" => row.Suppliers.Any(s => ReportSearch.Contains(s, token.Value)),
                "category" => ReportSearch.Contains(row.Category, token.Value),
                "barcode" => ReportSearch.Contains(row.Barcode, token.Value),
                "product" => ReportSearch.Contains(row.Name, token.Value),
                _ => row.ProductId == id
                    || ReportSearch.Contains(row.Name, token.Value)
                    || ReportSearch.Contains(row.Barcode, token.Value)
                    || ReportSearch.Contains(row.Category, token.Value)
                    || ReportSearch.Contains(row.Unit, token.Value)
                    || row.Suppliers.Any(s => ReportSearch.Contains(s, token.Value))
            };
            if (!matched)
            {
                return false;
            }
        }
        return true;
    }
}
