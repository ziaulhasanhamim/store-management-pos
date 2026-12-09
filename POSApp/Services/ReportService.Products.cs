using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using POSApp.Persistence;

namespace POSApp.Services;

public sealed partial class ReportService
{
    public async Task<ProductSalesReport> ProductsAsync(ClaimsPrincipal actor, string? period, DateOnly? start, DateOnly? end,
        int page = 1, CancellationToken ct = default, string? search = null, string? sort = null, int? locationId = null, int pageSize = 30,
        int? supplierId = null, int? categoryId = null)
    {
        return await StoreOperation.RunAsync<ProductSalesReport>(async () =>
        {
            var limit = Math.Clamp(pageSize, 1, 10000);
            var range = ResolveRange(period, start, end, AccountingCalendar.Zone(configuration), DateTimeOffset.UtcNow);
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await StoreAccess.RequireAsync(db, actor, AppRoles.InventoryManager, ct);
            var locations = await LocationsAsync(db, locationId, ct);
            var suppliers = await SuppliersAsync(db, supplierId, ct);
            var categories = await CategoriesAsync(db, categoryId, ct);
            var sales = db.Sales.AsNoTracking().Where(sale => !sale.IsDeleted && sale.Status == SaleStatus.Completed
                && sale.SoldAt >= range.FromUtc && sale.SoldAt < range.ToUtc
                && (locationId == null || sale.StockLocationId == locationId));
            var snapshots = await ReadLinesAsync(sales, ct);
            var filteredSnapshots = snapshots
                .Where(row => (supplierId == null || row.SupplierId == supplierId)
                    && (categoryId == null || row.CategoryId == categoryId));
            var tokens = ReportSearch.Parse(search);
            var products = filteredSnapshots.GroupBy(row => new { row.ProductId, row.Unit })
                .Select(group =>
                {
                    var last = group.Last();
                    return new ProductSalesRow(group.Key.ProductId, last.Name, last.Barcode, group.Key.Unit,
                        group.Sum(row => row.Quantity), group.Sum(row => row.Cost ?? 0), group.Sum(row => row.Subtotal),
                        group.Sum(row => row.Subtotal - row.Total), group.Sum(row => row.Total))
                    {
                        Category = last.CategoryName,
                        Supplier = last.SupplierName
                    };
                })
                .Where(row => MatchesProductTokens(row, tokens))
                .ToArray();
            var ordered = sort switch
            {
                "id" => products.OrderBy(row => row.ProductId),
                "id-desc" => products.OrderByDescending(row => row.ProductId),
                "name-desc" => products.OrderByDescending(row => row.Name),
                "supplier" => products.OrderBy(row => row.Supplier ?? ""),
                "supplier-desc" => products.OrderByDescending(row => row.Supplier ?? ""),
                "category" => products.OrderBy(row => row.Category ?? ""),
                "category-desc" => products.OrderByDescending(row => row.Category ?? ""),
                "average-cost" => products.OrderBy(row => row.AverageCost),
                "average-cost-desc" => products.OrderByDescending(row => row.AverageCost),
                "average-price" => products.OrderBy(row => row.AveragePrice),
                "average-price-desc" => products.OrderByDescending(row => row.AveragePrice),
                "subtotal" => products.OrderBy(row => row.Subtotal),
                "subtotal-desc" => products.OrderByDescending(row => row.Subtotal),
                "discount" => products.OrderBy(row => row.Discount),
                "discount-desc" => products.OrderByDescending(row => row.Discount),
                "quantity" => products.OrderBy(row => row.Quantity),
                "quantity-desc" => products.OrderByDescending(row => row.Quantity),
                "cost" => products.OrderBy(row => row.Cost),
                "cost-desc" => products.OrderByDescending(row => row.Cost),
                "total" => products.OrderBy(row => row.Total),
                "total-desc" => products.OrderByDescending(row => row.Total),
                "profit" => products.OrderBy(row => row.Profit),
                "profit-desc" => products.OrderByDescending(row => row.Profit),
                _ => products.OrderBy(row => row.ProductId)
            };
            var current = Math.Clamp(page, 1, Math.Max(1, (products.Length + limit - 1) / limit));
            return new(ordered.ThenBy(row => row.ProductId).Skip((current - 1) * limit).Take(limit).ToArray(), range,
                products.Length, current, products.Sum(row => row.Cost), products.Sum(row => row.Subtotal),
                products.Sum(row => row.Discount), products.Sum(row => row.Total))
            {
                Locations = locations,
                Suppliers = suppliers,
                Categories = categories
            };
        }, ct);
    }

    private static bool MatchesProductTokens(ProductSalesRow row, IReadOnlyList<ReportSearchToken> tokens)
    {
        foreach (var token in tokens)
        {
            var id = ReportSearch.TryParseId(token.Value);
            var matched = token.Field switch
            {
                "id" => row.ProductId == id,
                "supplier" => ReportSearch.Contains(row.Supplier, token.Value),
                "category" => ReportSearch.Contains(row.Category, token.Value),
                "barcode" => ReportSearch.Contains(row.Barcode, token.Value),
                "product" => ReportSearch.Contains(row.Name, token.Value),
                _ => row.ProductId == id
                    || ReportSearch.Contains(row.Name, token.Value)
                    || ReportSearch.Contains(row.Barcode, token.Value)
                    || ReportSearch.Contains(row.Category, token.Value)
                    || ReportSearch.Contains(row.Supplier, token.Value)
                    || ReportSearch.Contains(row.Unit, token.Value)
            };
            if (!matched)
            {
                return false;
            }
        }
        return true;
    }

    private static Task<bool> CanViewCostsAsync(AppDbContext db, int actorId, CancellationToken ct) =>
        POSApp.Security.RolePermissionService.HasPolicyAsync(db, actorId, POSApp.Security.AppPolicies.ViewCostPrice, ct);

    private static async Task<SaleLineSnapshot[]> ReadLinesAsync(IQueryable<Sale> sales, CancellationToken ct)
    {
        var lines = await sales.SelectMany(sale => sale.Items).Select(item => new
        {
            item.SaleId,
            SaleTotal = item.Sale!.TotalAmount - item.Sale.DeliveryCharge,
            item.Id,
            item.ProductId,
            item.ProductName,
            item.ProductSku,
            item.Unit,
            item.Quantity,
            item.UnitPrice,
            item.UnitDiscount,
            item.UnitCost,
            CategoryId = item.Product != null ? item.Product.CategoryId : 0,
            CategoryName = item.Product != null && item.Product.Category != null ? item.Product.Category.Name : "",
            SupplierId = item.Product != null ? item.Product.SupplierId : 0,
            SupplierName = item.Product != null && item.Product.Supplier != null ? item.Product.Supplier.Name : ""
        }).OrderBy(row => row.SaleId).ThenBy(row => row.Id).ToArrayAsync(ct);
        var result = new List<SaleLineSnapshot>(lines.Length);
        foreach (var group in lines.GroupBy(row => row.SaleId))
        {
            var items = group.ToArray();
            decimal allocated = 0;
            for (var index = 0; index < items.Length; index++)
            {
                var item = items[index];
                var total = index == items.Length - 1 ? item.SaleTotal - allocated
                    : Round((item.UnitPrice - item.UnitDiscount) * item.Quantity);
                allocated += total;
                result.Add(new(item.SaleId, item.ProductId, item.ProductName, item.ProductSku, item.Unit,
                    item.Quantity, item.UnitPrice, item.UnitDiscount, Round(item.UnitPrice * item.Quantity),
                    total, item.UnitCost, Round(item.UnitCost * item.Quantity),
                    item.CategoryId, item.CategoryName, item.SupplierId, item.SupplierName));
            }
        }
        return result.ToArray();
    }

    private static decimal Round(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private sealed record SaleLineSnapshot(int SaleId, int ProductId, string Name, string Barcode, string Unit,
        decimal Quantity, decimal UnitPrice, decimal UnitDiscount, decimal Subtotal, decimal Total,
        decimal UnitCost, decimal? Cost,
        int CategoryId = 0, string CategoryName = "", int SupplierId = 0, string SupplierName = "")
    {
        public SalesReportLine Line(bool costs) => new(ProductId, Name, Barcode, Unit, Quantity, UnitPrice,
            UnitDiscount, Subtotal, Total, costs ? UnitCost : null, costs ? Cost : null);
    }
}
