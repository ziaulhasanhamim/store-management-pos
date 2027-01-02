using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using POSApp.Persistence;
using POSApp.Persistence.Entities;

namespace POSApp.Services;

public sealed partial class ReportService(IServiceScopeFactory scopes, IConfiguration configuration)
{
    public static ReportRange ResolveRange(string? period, DateOnly? start, DateOnly? end, TimeZoneInfo zone, DateTimeOffset now)
    {
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var first = new DateOnly(today.Year, today.Month, 1);
        (var from, var through) = period switch
        {
            "yesterday" => (today.AddDays(-1), today.AddDays(-1)),
            "week" => (today.AddDays(-6), today),
            "month" => (first, today),
            "lastmonth" => (first.AddMonths(-1), first.AddDays(-1)),
            "year" => (new DateOnly(today.Year, 1, 1), today),
            "custom" => (start ?? today, end ?? today),
            _ => (today, today)
        };
        if (through < from || through == DateOnly.MaxValue)
        {
            throw new ValidationException("Choose an end date on or after the start date.");
        }
        DateTimeOffset Utc(DateOnly date)
        {
            var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
        }
        return new(from, through, Utc(from), Utc(through.AddDays(1)));
    }

    public async Task<ReportPage> ReadAsync(ClaimsPrincipal actor, bool sales, string? period, DateOnly? start, DateOnly? end,
        int page = 1, CancellationToken ct = default, string? search = null, string? sort = null, int? locationId = null, int pageSize = 30,
        int? supplierId = null, int? categoryId = null,
        string? cashier = null, string? paymentMethod = null, string? status = null)
    {
        return await StoreOperation.RunAsync<ReportPage>(async () =>
        {
            var limit = Math.Clamp(pageSize, 1, 10000);
            var range = ResolveRange(period, start, end, AccountingCalendar.Zone(configuration), DateTimeOffset.UtcNow);
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var actorId = await StoreAccess.RequireAsync(db, actor, sales ? AppRoles.SalesAssociate : AppRoles.InventoryManager, ct);
            var canViewCosts = await CanViewCostsAsync(db, actorId, ct);
            var locations = await LocationsAsync(db, locationId, ct);
            var suppliers = await SuppliersAsync(db, supplierId, ct);
            var categories = await CategoriesAsync(db, categoryId, ct);
            var tokens = ReportSearch.Parse(search);
            IQueryable<ReportQueryRow> rows;
            IQueryable<Sale>? saleQuery = null;
            IQueryable<Purchase>? purchaseQuery = null;
            if (sales)
            {
                saleQuery = db.Sales.AsNoTracking().Where(sale => !sale.IsDeleted && sale.Status == SaleStatus.Completed
                    && sale.SoldAt >= range.FromUtc && sale.SoldAt < range.ToUtc && (canViewCosts || sale.CashierId == actorId)
                    && (locationId == null || sale.StockLocationId == locationId)
                    && (supplierId == null || sale.Items.Any(i => i.Product != null && i.Product.SupplierId == supplierId))
                    && (categoryId == null || sale.Items.Any(i => i.Product != null && i.Product.CategoryId == categoryId)));
                foreach (var token in tokens)
                {
                    var termLower = token.Value.ToLowerInvariant();
                    var termUpper = NameNormalization.Normalize(token.Value);
                    var numericId = ReportSearch.TryParseId(token.Value);
                    var methods = ReportSearch.MatchPaymentMethods(token.Value);
                    saleQuery = token.Field switch
                    {
                        "id" => saleQuery.Where(sale => sale.Id == numericId || sale.Items.Any(i => i.ProductId == numericId)),
                        "reference" => saleQuery.Where(sale => sale.ReceiptNumber.ToLower().Contains(termLower)
                            || sale.Payments.Any(p => !p.IsVoided && p.Reference != null && p.Reference.ToLower().Contains(termLower))),
                        "customer" => saleQuery.Where(sale => sale.Customer == null
                            ? "walk-in".Contains(termLower)
                            : (sale.Customer.NormalizedName.Contains(termUpper)
                                || (sale.Customer.Phone != null && sale.Customer.Phone.ToLower().Contains(termLower)))),
                        "supplier" => saleQuery.Where(sale => sale.Items.Any(i => i.Product != null && i.Product.Supplier != null
                            && i.Product.Supplier.NormalizedName.Contains(termUpper))),
                        "category" => saleQuery.Where(sale => sale.Items.Any(i => i.Product != null && i.Product.Category != null
                            && i.Product.Category.NormalizedName.Contains(termUpper))),
                        "product" => saleQuery.Where(sale => sale.Items.Any(i => i.ProductName.ToLower().Contains(termLower)
                            || (i.Product != null && i.Product.NormalizedName.Contains(termUpper)))),
                        "barcode" => saleQuery.Where(sale => sale.Items.Any(i => i.ProductSku.ToLower().Contains(termLower)
                            || (i.Product != null && i.Product.Barcode != null && i.Product.Barcode.ToLower().Contains(termLower)))),
                        "location" => saleQuery.Where(sale => sale.StockLocation != null && sale.StockLocation.NormalizedName.Contains(termUpper)),
                        "cashier" => saleQuery.Where(sale => sale.Cashier != null && sale.Cashier.UserName != null
                            && sale.Cashier.UserName.ToLower().Contains(termLower)),
                        "notes" => saleQuery.Where(sale => sale.Notes != null && sale.Notes.ToLower().Contains(termLower)),
                        "method" => saleQuery.Where(sale => sale.Payments.Any(p => !p.IsVoided && methods.Contains(p.Method))),
                        _ => saleQuery.Where(sale => sale.Id == numericId
                            || sale.ReceiptNumber.ToLower().Contains(termLower)
                            || (sale.Customer == null
                                ? "walk-in".Contains(termLower)
                                : (sale.Customer.NormalizedName.Contains(termUpper)
                                    || (sale.Customer.Phone != null && sale.Customer.Phone.ToLower().Contains(termLower))))
                            || (sale.Cashier != null && sale.Cashier.UserName != null && sale.Cashier.UserName.ToLower().Contains(termLower))
                            || (sale.StockLocation != null && sale.StockLocation.NormalizedName.Contains(termUpper))
                            || (sale.Notes != null && sale.Notes.ToLower().Contains(termLower))
                            || (sale.DeliveryCourier != null && sale.DeliveryCourier.ToLower().Contains(termLower))
                            || (sale.TrackingNumber != null && sale.TrackingNumber.ToLower().Contains(termLower))
                            || sale.Payments.Any(p => !p.IsVoided && (methods.Contains(p.Method)
                                || (p.Reference != null && p.Reference.ToLower().Contains(termLower))))
                            || sale.Items.Any(i => i.ProductId == numericId
                                || i.ProductName.ToLower().Contains(termLower)
                                || i.ProductSku.ToLower().Contains(termLower)
                                || (i.Product != null && (i.Product.NormalizedName.Contains(termUpper)
                                    || (i.Product.Barcode != null && i.Product.Barcode.ToLower().Contains(termLower))
                                    || (i.Product.Supplier != null && i.Product.Supplier.NormalizedName.Contains(termUpper))
                                    || (i.Product.Category != null && i.Product.Category.NormalizedName.Contains(termUpper))))))
                    };
                }
                if (!string.IsNullOrWhiteSpace(cashier))
                {
                    var cashierTerm = cashier.Trim().ToLowerInvariant();
                    saleQuery = saleQuery.Where(sale => sale.Cashier != null && sale.Cashier.UserName != null
                        && sale.Cashier.UserName.ToLower().Contains(cashierTerm));
                }
                if (!string.IsNullOrWhiteSpace(paymentMethod))
                {
                    var methods = ReportSearch.MatchPaymentMethods(paymentMethod);
                    saleQuery = methods.Length == 0
                        ? saleQuery.Where(_ => false)
                        : saleQuery.Where(sale => sale.Payments.Any(p => !p.IsVoided && methods.Contains(p.Method)));
                }
                if (!string.IsNullOrWhiteSpace(status))
                {
                    var normalizedStatus = status.Trim().ToLowerInvariant();
                    saleQuery = normalizedStatus switch
                    {
                        "paid" => saleQuery.Where(sale => (sale.Payments.Where(p => !p.IsVoided).Select(p => (decimal?)p.Amount).Sum() ?? 0m) >= sale.TotalAmount),
                        "unpaid" => saleQuery.Where(sale => sale.TotalAmount > 0m && (sale.Payments.Where(p => !p.IsVoided).Select(p => (decimal?)p.Amount).Sum() ?? 0m) <= 0m),
                        "partial" => saleQuery.Where(sale => (sale.Payments.Where(p => !p.IsVoided).Select(p => (decimal?)p.Amount).Sum() ?? 0m) > 0m
                            && (sale.Payments.Where(p => !p.IsVoided).Select(p => (decimal?)p.Amount).Sum() ?? 0m) < sale.TotalAmount),
                        "due" => saleQuery.Where(sale => (sale.Payments.Where(p => !p.IsVoided).Select(p => (decimal?)p.Amount).Sum() ?? 0m) < sale.TotalAmount),
                        _ => saleQuery
                    };
                }
                rows = saleQuery.Select(sale => new ReportQueryRow
                {
                    Id = sale.Id,
                    Number = sale.ReceiptNumber,
                    Party = sale.Customer == null ? "Walk-in" : sale.Customer.Name,
                    At = sale.SoldAt,
                    Total = sale.TotalAmount - sale.DeliveryCharge,
                    DeliveryCharge = sale.DeliveryCharge,
                    Paid = sale.Payments.Select(payment => (decimal?)payment.Amount).Sum() ?? 0,
                    Cost = canViewCosts ? sale.Items.Select(item => (decimal?)Math.Round(item.UnitCost * item.Quantity, 2)).Sum() ?? 0 : 0
                });
            }
            else
            {
                var purchases = db.Purchases.AsNoTracking().Where(purchase => !purchase.IsDeleted && purchase.Status == PurchaseStatus.Received
                    && purchase.ReceivedAt >= range.FromUtc && purchase.ReceivedAt < range.ToUtc
                    && (locationId == null || purchase.StockLocationId == locationId)
                    && (supplierId == null || purchase.SupplierId == supplierId)
                    && (categoryId == null || purchase.Items.Any(i => i.Product != null && i.Product.CategoryId == categoryId)));
                foreach (var token in tokens)
                {
                    var termLower = token.Value.ToLowerInvariant();
                    var termUpper = NameNormalization.Normalize(token.Value);
                    var numericId = ReportSearch.TryParseId(token.Value);
                    purchases = token.Field switch
                    {
                        "id" => purchases.Where(purchase => purchase.Id == numericId),
                        "supplier" => purchases.Where(purchase => purchase.Supplier!.NormalizedName.Contains(termUpper)),
                        "category" => purchases.Where(purchase => purchase.Items.Any(i => i.Product != null && i.Product.Category != null
                            && i.Product.Category.NormalizedName.Contains(termUpper))),
                        "product" or "barcode" => purchases.Where(purchase => purchase.Items.Any(i => i.ProductName.ToLower().Contains(termLower)
                            || i.ProductSku.ToLower().Contains(termLower)
                            || (i.Product != null && (i.Product.NormalizedName.Contains(termUpper)
                                || (i.Product.Barcode != null && i.Product.Barcode.ToLower().Contains(termLower)))))),
                        "reference" => purchases.Where(purchase => purchase.PurchaseNumber.ToLower().Contains(termLower)
                            || (purchase.SupplierInvoiceNumber != null && purchase.SupplierInvoiceNumber.ToLower().Contains(termLower))),
                        "notes" => purchases.Where(purchase => purchase.Notes != null && purchase.Notes.ToLower().Contains(termLower)),
                        _ => purchases.Where(purchase => purchase.Id == numericId || purchase.PurchaseNumber.ToLower().Contains(termLower)
                            || purchase.Supplier!.NormalizedName.Contains(termUpper)
                            || (purchase.SupplierInvoiceNumber != null && purchase.SupplierInvoiceNumber.ToLower().Contains(termLower))
                            || (purchase.Notes != null && purchase.Notes.ToLower().Contains(termLower))
                            || purchase.Items.Any(i => i.ProductName.ToLower().Contains(termLower)
                                || i.ProductSku.ToLower().Contains(termLower)
                                || (i.Product != null && i.Product.Category != null && i.Product.Category.NormalizedName.Contains(termUpper))))
                    };
                }
                if (!string.IsNullOrWhiteSpace(status))
                {
                    var normalizedStatus = status.Trim().ToLowerInvariant();
                    purchases = normalizedStatus switch
                    {
                        "paid" => purchases.Where(purchase => (purchase.Payments.Where(p => !p.IsVoided).Select(p => (decimal?)p.Amount).Sum() ?? 0m) >= purchase.TotalAmount),
                        "unpaid" => purchases.Where(purchase => purchase.TotalAmount > 0m && (purchase.Payments.Where(p => !p.IsVoided).Select(p => (decimal?)p.Amount).Sum() ?? 0m) <= 0m),
                        "partial" => purchases.Where(purchase => (purchase.Payments.Where(p => !p.IsVoided).Select(p => (decimal?)p.Amount).Sum() ?? 0m) > 0m
                            && (purchase.Payments.Where(p => !p.IsVoided).Select(p => (decimal?)p.Amount).Sum() ?? 0m) < purchase.TotalAmount),
                        "due" => purchases.Where(purchase => (purchase.Payments.Where(p => !p.IsVoided).Select(p => (decimal?)p.Amount).Sum() ?? 0m) < purchase.TotalAmount),
                        _ => purchases
                    };
                }
                purchaseQuery = purchases;
                rows = purchases.Select(purchase => new ReportQueryRow
                {
                    Id = purchase.Id,
                    Number = purchase.PurchaseNumber,
                    Party = purchase.Supplier!.Name,
                    At = purchase.ReceivedAt!.Value,
                    Total = purchase.TotalAmount,
                    DeliveryCharge = 0m,
                    Paid = purchase.Payments.Select(payment => (decimal?)payment.Amount).Sum() ?? 0,
                    Cost = 0m
                });
            }
            var order = string.IsNullOrWhiteSpace(sort) ? "id" : sort;
            if (!canViewCosts && order is "cost" or "cost-desc" or "profit" or "profit-desc")
            {
                throw new UnauthorizedAccessException("Cost and profit reports require inventory access.");
            }
            int count;
            decimal total;
            decimal deliveryTotal;
            decimal paid;
            if (sales)
            {
                var baseSummary = await saleQuery!.GroupBy(_ => 1)
                    .Select(g => new
                    {
                        Count = g.Count(),
                        Total = g.Sum(s => (decimal?)(s.TotalAmount - s.DeliveryCharge)) ?? 0m,
                        Delivery = g.Sum(s => (decimal?)s.DeliveryCharge) ?? 0m
                    })
                    .FirstOrDefaultAsync(ct);
                count = baseSummary?.Count ?? 0;
                total = baseSummary?.Total ?? 0m;
                deliveryTotal = baseSummary?.Delivery ?? 0m;
                paid = await saleQuery!.SelectMany(s => s.Payments)
                    .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
            }
            else
            {
                var baseSummary = await purchaseQuery!.GroupBy(_ => 1)
                    .Select(g => new
                    {
                        Count = g.Count(),
                        Total = g.Sum(p => (decimal?)p.TotalAmount) ?? 0m
                    })
                    .FirstOrDefaultAsync(ct);
                count = baseSummary?.Count ?? 0;
                total = baseSummary?.Total ?? 0m;
                deliveryTotal = 0m;
                paid = await purchaseQuery!.SelectMany(p => p.Payments)
                    .SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
            }
            var current = Math.Clamp(page, 1, Math.Max(1, (count + limit - 1) / limit));
            var ordered = order switch
            {
                "id" => rows.OrderBy(row => row.Id),
                "id-desc" => rows.OrderByDescending(row => row.Id),
                "date" => rows.OrderBy(row => row.At),
                "date-desc" => rows.OrderByDescending(row => row.At),
                "party" => rows.OrderBy(row => row.Party),
                "party-desc" => rows.OrderByDescending(row => row.Party),
                "total" => rows.OrderBy(row => row.Total),
                "total-desc" => rows.OrderByDescending(row => row.Total),
                "due" => rows.OrderBy(row => row.Total + row.DeliveryCharge - row.Paid),
                "due-desc" => rows.OrderByDescending(row => row.Total + row.DeliveryCharge - row.Paid),
                "paid" => rows.OrderBy(row => row.Paid),
                "paid-desc" => rows.OrderByDescending(row => row.Paid),
                "cost" => rows.OrderBy(row => row.Cost),
                "cost-desc" => rows.OrderByDescending(row => row.Cost),
                "profit" => rows.OrderBy(row => row.Total - row.Cost),
                "profit-desc" => rows.OrderByDescending(row => row.Total - row.Cost),
                _ => rows.OrderBy(row => row.Id)
            };
            var result = await ordered.ThenByDescending(row => row.Id).Skip((current - 1) * limit).Take(limit).ToArrayAsync(ct);
            var details = new Dictionary<int, SalesReportLine[]>();
            decimal? cost = null;
            if (saleQuery is not null)
            {
                if (canViewCosts)
                {
                    cost = await saleQuery.SelectMany(sale => sale.Items)
                        .Select(item => (decimal?)(item.UnitCost * item.Quantity))
                        .SumAsync(ct) ?? 0;
                }
                var ids = result.Select(row => row.Id).ToArray();
                if (ids.Length > 0)
                {
                    var detailQuery = db.Sales.AsNoTracking().Where(sale => ids.Contains(sale.Id));
                    var snapshots = await ReadLinesAsync(detailQuery, ct);
                    details = snapshots.GroupBy(row => row.SaleId)
                        .ToDictionary(group => group.Key, group => group.Select(row => row.Line(canViewCosts)).ToArray());
                }
            }
            return new(result.Select(row => new ReportRow(row.Id, row.Number, row.Party, row.At, row.Total, row.Paid)
            {
                Cost = sales && canViewCosts ? details.GetValueOrDefault(row.Id, []).Sum(item => item.Cost ?? 0) : null,
                DeliveryCharge = row.DeliveryCharge,
                Items = details.GetValueOrDefault(row.Id, [])
            }).ToArray(), count, total, paid, range, current)
            {
                CanViewCosts = canViewCosts,
                Cost = cost,
                DeliveryTotal = deliveryTotal,
                Locations = locations,
                Suppliers = suppliers,
                Categories = categories
            };
        }, ct);
    }

    public async Task<PurchaseDetail?> PurchaseAsync(ClaimsPrincipal actor, int id, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppRoles.InventoryManager, ct);
        var purchase = await db.Purchases.AsNoTracking().AsSplitQuery().Include(item => item.Items).Include(item => item.Payments)
            .Include(item => item.Supplier).Include(item => item.StockLocation)
            .SingleOrDefaultAsync(item => !item.IsDeleted && item.Id == id && item.Status == PurchaseStatus.Received, ct);
        return purchase is null ? null : new(new ReportRow(purchase.Id, purchase.PurchaseNumber, purchase.Supplier!.Name,
            purchase.ReceivedAt!.Value, purchase.TotalAmount, purchase.Payments.Sum(payment => payment.Amount)),
            purchase.StockLocation!.Name, purchase.SupplierInvoiceNumber, purchase.Notes,
            purchase.Items.Select(item => new PurchaseDetailLine(item.ProductName, item.ProductSku, item.Unit, item.Quantity, item.UnitCost, item.TotalAmount)).ToArray());
    }

    public async Task<StockLossReportPage> StockLossReportAsync(
        ClaimsPrincipal actor, string? period, DateOnly? start, DateOnly? end,
        int? locationId = null, string? search = null, int page = 1, int pageSize = 50, CancellationToken ct = default,
        int? supplierId = null, int? categoryId = null, string? reason = null, string? sort = null)
    {
        return await StoreOperation.RunAsync<StockLossReportPage>(async () =>
        {
            var range = ResolveRange(period, start, end, AccountingCalendar.Zone(configuration), DateTimeOffset.UtcNow);
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await StoreAccess.RequireAsync(db, actor, AppPolicies.ManageInventory, ct);
            var locations = await LocationsAsync(db, locationId, ct);
            var suppliers = await SuppliersAsync(db, supplierId, ct);
            var categories = await CategoriesAsync(db, categoryId, ct);

            var movementsQuery = db.InventoryMovements.AsNoTracking()
                .Where(m => m.Quantity < 0
                    && (m.StockTakeItemId != null || m.StockAdjustmentItemId != null || m.Type == InventoryMovementType.Adjustment)
                    && m.OccurredAt >= range.FromUtc && m.OccurredAt < range.ToUtc
                    && (locationId == null || m.StockLocationId == locationId.Value)
                    && (supplierId == null || (m.Product != null && m.Product.SupplierId == supplierId.Value))
                    && (categoryId == null || (m.Product != null && m.Product.CategoryId == categoryId.Value)));

            foreach (var token in ReportSearch.Parse(search))
            {
                var termLower = token.Value.ToLowerInvariant();
                var termUpper = NameNormalization.Normalize(token.Value);
                var productId = ReportSearch.TryParseId(token.Value);
                movementsQuery = token.Field switch
                {
                    "id" => movementsQuery.Where(m => m.ProductId == productId),
                    "supplier" => movementsQuery.Where(m => m.Product != null && m.Product.Supplier != null
                        && m.Product.Supplier.NormalizedName.Contains(termUpper)),
                    "category" => movementsQuery.Where(m => m.Product != null && m.Product.Category != null
                        && m.Product.Category.NormalizedName.Contains(termUpper)),
                    "barcode" => movementsQuery.Where(m => m.Product != null && m.Product.Barcode != null
                        && m.Product.Barcode.ToLower().Contains(termLower)),
                    "product" => movementsQuery.Where(m => m.Product != null
                        && (m.Product.NormalizedName.Contains(termUpper) || m.Product.Name.ToLower().Contains(termLower))),
                    "location" => movementsQuery.Where(m => m.StockLocation != null
                        && m.StockLocation.NormalizedName.Contains(termUpper)),
                    "notes" => movementsQuery.Where(m => m.Notes != null && m.Notes.ToLower().Contains(termLower)),
                    _ => movementsQuery.Where(m =>
                        m.ProductId == productId
                        || (m.Product != null && (m.Product.NormalizedName.Contains(termUpper)
                            || m.Product.Name.ToLower().Contains(termLower)
                            || (m.Product.Barcode != null && m.Product.Barcode.ToLower().Contains(termLower))
                            || (m.Product.Supplier != null && m.Product.Supplier.NormalizedName.Contains(termUpper))
                            || (m.Product.Category != null && m.Product.Category.NormalizedName.Contains(termUpper))))
                        || (m.StockLocation != null && m.StockLocation.NormalizedName.Contains(termUpper))
                        || (m.Notes != null && m.Notes.ToLower().Contains(termLower)))
                };
            }

            // Compute reason breakdown across the unfiltered date/search/location scope
            var reasonSummaryRows = await movementsQuery
                .Select(m => new
                {
                    m.Quantity,
                    m.UnitCost,
                    m.Notes,
                    IsStockTake = m.StockTakeItemId != null
                })
                .ToListAsync(ct);

            var reasons = reasonSummaryRows.GroupBy(r => DetermineReason(r.IsStockTake, r.Notes))
                .Select(g => new StockLossReasonTotal(
                    g.Key,
                    g.Sum(x => -x.Quantity),
                    g.Sum(x => decimal.Round(-x.Quantity * x.UnitCost, 2, MidpointRounding.AwayFromZero))))
                .OrderByDescending(g => g.Amount)
                .ToList();

            // Push reason filter down to SQL before totals, sorting, and Skip/Take
            var filteredQuery = ApplyStockLossReasonFilter(movementsQuery, reason);

            var summary = await filteredQuery
                .GroupBy(_ => 1)
                .Select(g => new
                {
                    Count = g.Count(),
                    TotalQuantity = g.Sum(m => (decimal?)(-m.Quantity)) ?? 0m,
                    TotalLoss = g.Sum(m => (decimal?)(-m.Quantity * m.UnitCost)) ?? 0m
                })
                .FirstOrDefaultAsync(ct);

            var totalCount = summary?.Count ?? 0;
            var totalQuantity = summary?.TotalQuantity ?? 0m;
            var totalFinancialLoss = summary?.TotalLoss ?? 0m;

            var limit = Math.Clamp(pageSize, 1, 500);
            var current = Math.Clamp(page, 1, Math.Max(1, (int)Math.Ceiling(totalCount / (double)limit)));

            var orderedQuery = (sort?.Trim().ToLowerInvariant()) switch
            {
                "id" => filteredQuery.OrderBy(m => m.Id),
                "id-desc" => filteredQuery.OrderByDescending(m => m.Id),
                "date" => filteredQuery.OrderBy(m => m.OccurredAt).ThenBy(m => m.Id),
                "date-desc" => filteredQuery.OrderByDescending(m => m.OccurredAt).ThenByDescending(m => m.Id),
                "quantity" => filteredQuery.OrderBy(m => -m.Quantity).ThenByDescending(m => m.Id),
                "quantity-desc" => filteredQuery.OrderByDescending(m => -m.Quantity).ThenByDescending(m => m.Id),
                "value" => filteredQuery.OrderBy(m => -m.Quantity * m.UnitCost).ThenByDescending(m => m.Id),
                "value-desc" => filteredQuery.OrderByDescending(m => -m.Quantity * m.UnitCost).ThenByDescending(m => m.Id),
                _ => filteredQuery.OrderByDescending(m => m.OccurredAt).ThenByDescending(m => m.Id)
            };

            var pageEntities = await orderedQuery
                .Skip((current - 1) * limit)
                .Take(limit)
                .Select(m => new
                {
                    m.OccurredAt,
                    LocationName = m.StockLocation != null ? m.StockLocation.Name : "—",
                    m.ProductId,
                    ProductName = m.Product != null ? m.Product.Name : "Unknown Item",
                    Barcode = m.Product != null ? m.Product.Barcode : null,
                    Unit = m.Product != null ? m.Product.Unit : "pcs",
                    CategoryName = m.Product != null && m.Product.Category != null ? m.Product.Category.Name : null,
                    SupplierName = m.Product != null && m.Product.Supplier != null ? m.Product.Supplier.Name : null,
                    m.Quantity,
                    m.UnitCost,
                    m.Notes,
                    IsStockTake = m.StockTakeItemId != null
                })
                .ToListAsync(ct);

            var pagedRows = pageEntities
                .Select(r => new StockLossReportRow(
                    r.OccurredAt,
                    r.LocationName,
                    r.ProductId,
                    r.ProductName,
                    r.Barcode,
                    r.Unit,
                    DetermineReason(r.IsStockTake, r.Notes),
                    -r.Quantity,
                    r.UnitCost,
                    decimal.Round(-r.Quantity * r.UnitCost, 2, MidpointRounding.AwayFromZero),
                    r.Notes)
                {
                    Category = r.CategoryName,
                    Supplier = r.SupplierName
                })
                .ToList();

            return new StockLossReportPage(
                pagedRows,
                range,
                totalQuantity,
                totalFinancialLoss,
                reasons,
                current)
            {
                Locations = locations,
                Suppliers = suppliers,
                Categories = categories,
                Pagination = new PageInfo(current, limit, totalCount)
            };
        }, ct);
    }

    private static IQueryable<InventoryMovement> ApplyStockLossReasonFilter(IQueryable<InventoryMovement> query, string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return query;
        }

        return reason.Trim().ToLowerInvariant() switch
        {
            "stock take shortage" => query.Where(m => m.StockTakeItemId != null),
            "damage / waste" => query.Where(m => m.StockTakeItemId == null && (m.Notes == null || m.Notes.Trim() == "")),
            "damaged / broken" => query.Where(m => m.StockTakeItemId == null && m.Notes != null && m.Notes.ToLower().StartsWith("damaged")),
            "expired" => query.Where(m => m.StockTakeItemId == null && m.Notes != null && m.Notes.ToLower().StartsWith("expired")),
            "promotional gift / sample" => query.Where(m => m.StockTakeItemId == null && m.Notes != null
                && (m.Notes.ToLower().StartsWith("promotional gift") || m.Notes.ToLower().StartsWith("gift"))),
            "internal store use" => query.Where(m => m.StockTakeItemId == null && m.Notes != null
                && (m.Notes.ToLower().StartsWith("internal store use") || m.Notes.ToLower().StartsWith("store use"))),
            "loss / shrinkage" => query.Where(m => m.StockTakeItemId == null && m.Notes != null
                && (m.Notes.ToLower().StartsWith("loss") || m.Notes.ToLower().StartsWith("shrinkage"))),
            "manual write-off" => query.Where(m => m.StockTakeItemId == null && m.Notes != null && m.Notes.Trim() != ""
                && !m.Notes.ToLower().StartsWith("damaged")
                && !m.Notes.ToLower().StartsWith("expired")
                && !m.Notes.ToLower().StartsWith("promotional gift")
                && !m.Notes.ToLower().StartsWith("gift")
                && !m.Notes.ToLower().StartsWith("internal store use")
                && !m.Notes.ToLower().StartsWith("store use")
                && !m.Notes.ToLower().StartsWith("loss")
                && !m.Notes.ToLower().StartsWith("shrinkage")),
            _ => query.Where(_ => false)
        };
    }

    internal static string DetermineReason(bool isStockTake, string? notes)
    {
        if (isStockTake) return "Stock Take Shortage";
        if (string.IsNullOrWhiteSpace(notes)) return "Damage / Waste";
        if (notes.StartsWith("Damaged", StringComparison.OrdinalIgnoreCase)) return "Damaged / Broken";
        if (notes.StartsWith("Expired", StringComparison.OrdinalIgnoreCase)) return "Expired";
        if (notes.StartsWith("Promotional Gift", StringComparison.OrdinalIgnoreCase) || notes.StartsWith("Gift", StringComparison.OrdinalIgnoreCase)) return "Promotional Gift / Sample";
        if (notes.StartsWith("Internal Store Use", StringComparison.OrdinalIgnoreCase) || notes.StartsWith("Store Use", StringComparison.OrdinalIgnoreCase)) return "Internal Store Use";
        if (notes.StartsWith("Loss", StringComparison.OrdinalIgnoreCase) || notes.StartsWith("Shrinkage", StringComparison.OrdinalIgnoreCase)) return "Loss / Shrinkage";
        return "Manual Write-Off";
    }
    private static async Task<IReadOnlyList<Lookup>> LocationsAsync(AppDbContext db, int? locationId, CancellationToken ct)
    {
        var locations = await db.StockLocations.AsNoTracking().TagWith("Reports.Locations").OrderBy(location => location.Name)
            .Select(location => new Lookup(location.Id, location.Name + (location.IsDeleted ? " (archived)" : "")))
            .ToArrayAsync(ct);
        if (locationId is not null && !locations.Any(location => location.Id == locationId.Value))
        {
            throw new ValidationException("Choose a valid stock location or all locations.");
        }
        return locations;
    }

    private static async Task<IReadOnlyList<Lookup>> SuppliersAsync(AppDbContext db, int? supplierId, CancellationToken ct) =>
        await db.Suppliers.AsNoTracking().TagWith("Reports.Suppliers")
            .Where(s => !s.IsDeleted || s.Id == supplierId)
            .OrderBy(s => s.Name)
            .Select(s => new Lookup(s.Id, s.Name))
            .ToArrayAsync(ct);

    private static async Task<IReadOnlyList<Lookup>> CategoriesAsync(AppDbContext db, int? categoryId, CancellationToken ct) =>
        await db.Categories.AsNoTracking().TagWith("Reports.Categories")
            .Where(c => !c.IsDeleted || c.Id == categoryId)
            .OrderBy(c => c.Name)
            .Select(c => new Lookup(c.Id, c.Name))
            .ToArrayAsync(ct);

    private sealed class ReportQueryRow
    {
        public int Id { get; set; }
        public string Number { get; set; } = "";
        public string Party { get; set; } = "";
        public DateTimeOffset At { get; set; }
        public decimal Total { get; set; }
        public decimal DeliveryCharge { get; set; }
        public decimal Paid { get; set; }
        public decimal Cost { get; set; }
    }

}
