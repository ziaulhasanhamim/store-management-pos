using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using POSApp.Persistence;

namespace POSApp.Services;

public sealed partial class StockTakeService
{
    public async Task<StockTakeList> BrowseAsync(ClaimsPrincipal actor, int id, string? search = null,
        string? status = null, int? categoryId = null, string? sort = null, int page = 1, int pageSize = 30,
        CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppRoles.InventoryManager, ct);
        var take = await db.StockTakes.AsNoTracking().Where(take => take.Id == id)
            .Select(take => new { take.Id, take.StockLocationId, Location = take.StockLocation!.Name, take.BusinessDate, take.CompletedAt, take.Name, take.Note })
            .SingleOrDefaultAsync(ct)
            ?? throw new ValidationException("Stock take not found.");
        var isOpen = take.CompletedAt is null;
        var saved = db.StockTakeItems.AsNoTracking()
            .Where(item => item.StockTakeId == id && (item.IsIncluded || item.CountedQuantity != null));
        var products = db.Products.AsNoTracking().Where(product => !product.IsNonStocked
            && (!product.IsDeleted
                || product.InventoryBalances.Any(balance => balance.StockLocationId == take.StockLocationId && balance.QuantityOnHand != 0)
                || saved.Any(item => item.ProductId == product.Id)));
        var categories = await products
            .Select(product => new { Id = product.CategoryId, Name = product.Category!.Name })
            .Distinct()
            .OrderBy(category => category.Name)
            .Select(category => new Lookup(category.Id, category.Name)).ToArrayAsync(ct);
        var query = from product in products
                    join item in saved on product.Id equals item.ProductId into counts
                    from item in counts.DefaultIfEmpty()
                    select new BrowseLine
                    {
                        Id = product.Id,
                        Name = item == null ? product.Name : item.ProductName,
                        NormalizedName = item == null ? product.NormalizedName : item.ProductName.ToUpper(),
                        Barcode = item == null ? product.Barcode : item.Barcode,
                        Unit = item == null ? product.Unit : item.Unit,
                        AllowFraction = item == null ? product.AllowFractionUnit : item.AllowFractionUnit,
                        CategoryId = product.CategoryId,
                        Category = product.Category == null ? null : product.Category.Name,
                        Added = item != null,
                        Expected = (item == null || (isOpen && item.CountedQuantity == null))
                            ? (product.InventoryBalances.Where(balance => balance.StockLocationId == take.StockLocationId)
                                .Select(balance => (decimal?)balance.QuantityOnHand).Sum() ?? 0)
                            : item.ExpectedQuantity,
                        Counted = item == null ? null : item.CountedQuantity,
                        Cost = (item == null || (isOpen && item.CountedQuantity == null)) ? product.CostPrice : item.UnitCost,
                        MovementId = (item == null || (isOpen && item.CountedQuantity == null))
                            ? (db.InventoryMovements.Where(move => move.StockLocationId == take.StockLocationId && move.ProductId == product.Id)
                                .Select(move => (int?)move.Id).Max() ?? 0)
                            : item.LastMovementId,
                        BaselineExpected = item == null ? null : item.BaselineExpectedQuantity,
                        BaselineCounted = item == null ? null : item.BaselineCountedQuantity,
                        PostCountDelta = item == null ? 0m : item.PostCountMovementDelta,
                        CountedAt = item == null ? null : item.CountedAt,
                        CountedByUserId = item == null ? null : item.CountedByUserId,
                        NeedsRecount = item != null && item.NeedsRecount,
                        RecountReason = item == null ? null : item.RecountReason
                    };
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            if (term.Length > 200)
            {
                throw new ValidationException("Keep product searches within 200 characters.");
            }
            int.TryParse(term.TrimStart('#'), out var productId);
            var normalized = NameNormalization.Normalize(term);
            query = query.Where(row => row.Id == productId || row.NormalizedName.Contains(normalized)
                || row.Barcode != null && row.Barcode.ToUpper().Contains(normalized));
        }
        if (categoryId is not null)
        {
            query = query.Where(row => row.CategoryId == categoryId);
        }
        var hasScoped = await saved.AnyAsync(ct);
        var summary = await query.GroupBy(row => 1).Select(group => new
        {
            TotalCatalog = group.Count(),
            TotalScoped = group.Count(row => row.Added),
            Counted = group.Count(row => row.Counted != null),
            Uncounted = group.Count(row => row.Added && row.Counted == null),
            Shortages = group.Count(row => row.Counted != null && row.Counted < row.Expected),
            Extras = group.Count(row => row.Counted != null && row.Counted > row.Expected),
            Matched = group.Count(row => row.Counted != null && row.Counted == row.Expected),
            NeedsRecount = group.Count(row => row.NeedsRecount)
        }).SingleOrDefaultAsync(ct);
        var normalizedStatus = (status ?? "").Trim().ToLowerInvariant();
        query = normalizedStatus switch
        {
            "added" => query.Where(row => row.Added),
            "not-added" => query.Where(row => !row.Added),
            "differences" => query.Where(row => row.Counted != null && row.Counted != row.Expected),
            "counted" => query.Where(row => row.Counted != null),
            "uncounted" => hasScoped
                ? query.Where(row => row.Added && row.Counted == null)
                : query.Where(row => !row.Added && row.Counted == null),
            "recount" => query.Where(row => row.NeedsRecount),
            "shortage" => query.Where(row => row.Counted != null && row.Counted < row.Expected),
            "extra" => query.Where(row => row.Counted != null && row.Counted > row.Expected),
            "matched" => query.Where(row => row.Counted != null && row.Counted == row.Expected),
            "catalog" => query,
            "all" or "" => hasScoped ? query.Where(row => row.Added) : query,
            _ => hasScoped ? query.Where(row => row.Added) : query
        };
        var total = normalizedStatus switch
        {
            "all" or "" => hasScoped ? (summary?.TotalScoped ?? 0) : (summary?.TotalCatalog ?? 0),
            "catalog" => summary?.TotalCatalog ?? 0,
            _ => await query.CountAsync(ct)
        };
        var size = pageSize is 30 or 50 or 100 ? pageSize : 30;
        var current = Math.Clamp(page, 1, Math.Max(1, (total + size - 1) / size));
        var ordered = sort switch
        {
            "id" => query.OrderBy(row => row.Id),
            "id-desc" => query.OrderByDescending(row => row.Id),
            "name-desc" => query.OrderByDescending(row => row.Name),
            "barcode" => query.OrderBy(row => row.Barcode),
            "barcode-desc" => query.OrderByDescending(row => row.Barcode),
            "category" => query.OrderBy(row => row.Category),
            "category-desc" => query.OrderByDescending(row => row.Category),
            "expected" => query.OrderBy(row => row.Expected),
            "expected-desc" => query.OrderByDescending(row => row.Expected),
            "counted" => query.OrderBy(row => row.Counted ?? -1),
            "counted-desc" => query.OrderByDescending(row => row.Counted ?? -1),
            "difference" => query.OrderBy(row => row.Counted - row.Expected),
            "difference-desc" => query.OrderByDescending(row => row.Counted - row.Expected),
            "cost" => query.OrderBy(row => row.Cost),
            "cost-desc" => query.OrderByDescending(row => row.Cost),
            "value" => query.OrderBy(row => (row.Counted - row.Expected) * row.Cost),
            "value-desc" => query.OrderByDescending(row => (row.Counted - row.Expected) * row.Cost),
            _ => query.OrderBy(row => row.Name)
        };
        var rows = await ordered.ThenBy(row => row.Id).Skip((current - 1) * size).Take(size).ToArrayAsync(ct);

        var userIds = rows
            .Where(r => r.CountedByUserId.HasValue)
            .Select(r => r.CountedByUserId!.Value)
            .Distinct()
            .ToArray();
        var userMap = userIds.Length == 0
            ? new Dictionary<int, string?>()
            : await db.Users.AsNoTracking()
                .Where(u => userIds.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.UserName, ct);

        return new(take.Id, take.Location, take.BusinessDate, take.CompletedAt,
            rows.Select(row => new StockTakeListRow(new(row.Id, row.Name, row.Barcode, row.Unit,
                row.AllowFraction, row.Expected, row.Counted, row.Cost)
                {
                    LastMovementId = row.MovementId,
                    CategoryId = row.CategoryId,
                    Category = row.Category,
                    BaselineExpected = row.BaselineExpected,
                    BaselineCounted = row.BaselineCounted,
                    PostCountDelta = row.PostCountDelta,
                    CountedAt = row.CountedAt,
                    CountedBy = row.CountedByUserId is { } uid && userMap.TryGetValue(uid, out var uname) ? uname : null,
                    NeedsRecount = row.NeedsRecount,
                    RecountReason = row.RecountReason
                }, row.Category, row.Added)).ToArray(),
            categories, total, summary?.Counted ?? 0, summary?.Shortages ?? 0, summary?.Extras ?? 0, current, size)
        {
            Name = take.Name,
            Note = take.Note,
            TotalScoped = summary?.TotalScoped ?? 0,
            Uncounted = summary?.Uncounted ?? 0,
            Matched = summary?.Matched ?? 0,
            TotalCatalog = summary?.TotalCatalog ?? 0,
            NeedsRecount = summary?.NeedsRecount ?? 0
        };
    }

    private sealed class BrowseLine
    {
        public int Id { get; init; }
        public string Name { get; init; } = "";
        public string NormalizedName { get; init; } = "";
        public string? Barcode { get; init; }
        public string Unit { get; init; } = "";
        public bool AllowFraction { get; init; }
        public int? CategoryId { get; init; }
        public string? Category { get; init; }
        public bool Added { get; init; }
        public decimal Expected { get; init; }
        public decimal? Counted { get; init; }
        public decimal Cost { get; init; }
        public int MovementId { get; init; }
        public decimal? BaselineExpected { get; init; }
        public decimal? BaselineCounted { get; init; }
        public decimal PostCountDelta { get; init; }
        public DateTimeOffset? CountedAt { get; init; }
        public int? CountedByUserId { get; init; }
        public bool NeedsRecount { get; init; }
        public string? RecountReason { get; init; }
    }
}
