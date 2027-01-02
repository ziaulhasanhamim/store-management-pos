using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using POSApp.Persistence;
using POSApp.Persistence.Entities;

namespace POSApp.Services;

public sealed partial class ReceivingReportService(IServiceScopeFactory scopes, IConfiguration configuration)
{
    public async Task<ReceivingActivityReport> ReadAsync(ClaimsPrincipal actor, string? period,
        DateOnly? start, DateOnly? end, int? locationId = null, int page = 1, CancellationToken ct = default, string? search = null, string? sort = null, int pageSize = 30,
        int? supplierId = null, int? categoryId = null)
    {
        return await StoreOperation.RunAsync<ReceivingActivityReport>(async () =>
        {
            var limit = Math.Clamp(pageSize, 1, 10000);
            var range = ReportService.ResolveRange(period, start, end, AccountingCalendar.Zone(configuration), DateTimeOffset.UtcNow);
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await StoreAccess.RequireAsync(db, actor, AppRoles.InventoryManager, ct);
            var locations = await db.StockLocations.AsNoTracking().TagWith("ReceivingReport.Locations").OrderBy(location => location.Name)
                .Select(location => new Lookup(location.Id, location.Name)).ToArrayAsync(ct);
            if (locationId is not null && !locations.Any(location => location.Id == locationId))
            {
                throw new ValidationException("Choose an existing stock location.");
            }
            var suppliers = await db.Suppliers.AsNoTracking().TagWith("ReceivingReport.Suppliers")
                .Where(s => !s.IsDeleted || s.Id == supplierId)
                .OrderBy(s => s.Name)
                .Select(s => new Lookup(s.Id, s.Name))
                .ToArrayAsync(ct);
            var categories = await db.Categories.AsNoTracking().TagWith("ReceivingReport.Categories")
                .Where(c => !c.IsDeleted || c.Id == categoryId)
                .OrderBy(c => c.Name)
                .Select(c => new Lookup(c.Id, c.Name))
                .ToArrayAsync(ct);

            var tokens = ReportSearch.Parse(search);

            var purchasesQuery = db.Purchases.AsNoTracking()
                .Where(p => !p.IsDeleted && p.Status == PurchaseStatus.Received
                    && p.ReceivedAt >= range.FromUtc && p.ReceivedAt < range.ToUtc
                    && (locationId == null || p.StockLocationId == locationId)
                    && (supplierId == null || p.SupplierId == supplierId)
                    && (categoryId == null || p.Items.Any(i => i.Product != null && i.Product.CategoryId == categoryId)));

            foreach (var token in tokens)
            {
                var termLower = token.Value.ToLowerInvariant();
                var termUpper = NameNormalization.Normalize(token.Value);
                var numericId = ReportSearch.TryParseId(token.Value);
                purchasesQuery = token.Field switch
                {
                    "id" => purchasesQuery.Where(p => p.Id == numericId || p.Items.Any(i => i.ProductId == numericId)),
                    "supplier" => purchasesQuery.Where(p => p.Supplier!.NormalizedName.Contains(termUpper)
                        || p.Items.Any(i => i.Product != null && i.Product.Supplier != null && i.Product.Supplier.NormalizedName.Contains(termUpper))),
                    "category" => purchasesQuery.Where(p => p.Items.Any(i => i.Product != null && i.Product.Category != null
                        && i.Product.Category.NormalizedName.Contains(termUpper))),
                    "location" => purchasesQuery.Where(p => p.StockLocation!.NormalizedName.Contains(termUpper)),
                    "reference" => purchasesQuery.Where(p => (p.PurchaseNumber != null && p.PurchaseNumber.ToLower().Contains(termLower))
                        || (p.SupplierInvoiceNumber != null && p.SupplierInvoiceNumber.ToLower().Contains(termLower))),
                    "barcode" => purchasesQuery.Where(p => p.Items.Any(i => i.ProductSku.ToLower().Contains(termLower)
                        || (i.Product != null && i.Product.Barcode != null && i.Product.Barcode.ToLower().Contains(termLower)))),
                    "product" => purchasesQuery.Where(p => p.Items.Any(i => i.ProductName.ToLower().Contains(termLower)
                        || (i.Product != null && i.Product.NormalizedName.Contains(termUpper)))),
                    "notes" => purchasesQuery.Where(p => p.Notes != null && p.Notes.ToLower().Contains(termLower)),
                    _ => purchasesQuery.Where(p => p.Id == numericId
                        || p.Supplier!.NormalizedName.Contains(termUpper)
                        || p.StockLocation!.NormalizedName.Contains(termUpper)
                        || (p.PurchaseNumber != null && p.PurchaseNumber.ToLower().Contains(termLower))
                        || (p.SupplierInvoiceNumber != null && p.SupplierInvoiceNumber.ToLower().Contains(termLower))
                        || (p.Notes != null && p.Notes.ToLower().Contains(termLower))
                        || p.Items.Any(i => i.ProductId == numericId
                            || i.ProductName.ToLower().Contains(termLower)
                            || i.ProductSku.ToLower().Contains(termLower)
                            || (i.Product != null && (i.Product.NormalizedName.Contains(termUpper)
                                || (i.Product.Barcode != null && i.Product.Barcode.ToLower().Contains(termLower))
                                || (i.Product.Category != null && i.Product.Category.NormalizedName.Contains(termUpper))
                                || (i.Product.Supplier != null && i.Product.Supplier.NormalizedName.Contains(termUpper))))))
                };
            }

            var purchaseTransactions = purchasesQuery.Select(p => new TransactionActivity
            {
                Id = p.Id,
                IsTransfer = false,
                IsInbound = true,
                At = p.ReceivedAt!.Value,
                Source = p.Supplier!.Name,
                Destination = p.StockLocation!.Name,
                SourceNormalized = p.Supplier.NormalizedName,
                DestinationNormalized = p.StockLocation.NormalizedName,
                Product = p.Items.OrderBy(i => i.Id).Select(i => i.ProductName).FirstOrDefault() ?? "",
                UnitCost = p.Items.OrderBy(i => i.Id).Select(i => (decimal?)i.UnitCost).FirstOrDefault() ?? 0m,
                Quantity = p.Items.Select(i => (decimal?)i.Quantity).Sum() ?? 0,
                Value = p.TotalAmount,
                Number = p.PurchaseNumber,
                Paid = p.Payments.Where(pm => !pm.IsVoided).Select(pm => (decimal?)pm.Amount).Sum() ?? 0,
                Unpaid = p.TotalAmount - (p.Payments.Where(pm => !pm.IsVoided).Select(pm => (decimal?)pm.Amount).Sum() ?? 0)
            });

            var transfersQuery = db.StockTransfers.AsNoTracking()
                .Where(t => !t.IsVoided && t.OccurredAt >= range.FromUtc && t.OccurredAt < range.ToUtc
                    && (supplierId == null || t.Items.Any(i => i.Product != null && i.Product.SupplierId == supplierId))
                    && (categoryId == null || t.Items.Any(i => i.Product != null && i.Product.CategoryId == categoryId)));

            foreach (var token in tokens)
            {
                var termLower = token.Value.ToLowerInvariant();
                var termUpper = NameNormalization.Normalize(token.Value);
                var numericId = ReportSearch.TryParseId(token.Value);
                transfersQuery = token.Field switch
                {
                    "id" => transfersQuery.Where(t => t.Id == numericId || t.Items.Any(i => i.ProductId == numericId)),
                    "supplier" => transfersQuery.Where(t => t.Items.Any(i => i.Product != null && i.Product.Supplier != null
                        && i.Product.Supplier.NormalizedName.Contains(termUpper))),
                    "category" => transfersQuery.Where(t => t.Items.Any(i => i.Product != null && i.Product.Category != null
                        && i.Product.Category.NormalizedName.Contains(termUpper))),
                    "location" => transfersQuery.Where(t => t.SourceLocation!.NormalizedName.Contains(termUpper)
                        || t.DestinationLocation!.NormalizedName.Contains(termUpper)),
                    "barcode" => transfersQuery.Where(t => t.Items.Any(i => i.Product != null && i.Product.Barcode != null
                        && i.Product.Barcode.ToLower().Contains(termLower))),
                    "product" => transfersQuery.Where(t => t.Items.Any(i => i.Product != null && i.Product.NormalizedName.Contains(termUpper))),
                    "notes" => transfersQuery.Where(t => t.Notes.ToLower().Contains(termLower)),
                    _ => transfersQuery.Where(t => t.Id == numericId
                        || t.SourceLocation!.NormalizedName.Contains(termUpper)
                        || t.DestinationLocation!.NormalizedName.Contains(termUpper)
                        || t.Notes.ToLower().Contains(termLower)
                        || t.Items.Any(i => i.ProductId == numericId
                            || (i.Product != null && (i.Product.NormalizedName.Contains(termUpper)
                                || (i.Product.Barcode != null && i.Product.Barcode.ToLower().Contains(termLower))
                                || (i.Product.Category != null && i.Product.Category.NormalizedName.Contains(termUpper))
                                || (i.Product.Supplier != null && i.Product.Supplier.NormalizedName.Contains(termUpper))))))
                };
            }

            IQueryable<TransactionActivity> transferTransactions;
            if (locationId == null)
            {
                // All locations: show both inbound and outbound sides
                var inboundTransfers = transfersQuery.Select(t => new TransactionActivity
                {
                    Id = t.Id,
                    IsTransfer = true,
                    IsInbound = true,
                    At = t.OccurredAt,
                    Source = t.SourceLocation!.Name,
                    Destination = t.DestinationLocation!.Name,
                    SourceNormalized = t.SourceLocation.NormalizedName,
                    DestinationNormalized = t.DestinationLocation.NormalizedName,
                    Product = t.Items.OrderBy(i => i.Id).Select(i => i.Product!.Name).FirstOrDefault() ?? "",
                    UnitCost = t.Items.OrderBy(i => i.Id).Select(i => (decimal?)i.UnitCost).FirstOrDefault() ?? 0m,
                    Quantity = t.Items.Select(i => (decimal?)i.Quantity).Sum() ?? 0,
                    Value = t.Items.Select(i => (decimal?)(i.Quantity * i.UnitCost)).Sum() ?? 0,
                    Number = null,
                    Paid = 0,
                    Unpaid = 0
                });

                var outboundTransfers = transfersQuery.Select(t => new TransactionActivity
                {
                    Id = t.Id,
                    IsTransfer = true,
                    IsInbound = false,
                    At = t.OccurredAt,
                    Source = t.SourceLocation!.Name,
                    Destination = t.DestinationLocation!.Name,
                    SourceNormalized = t.SourceLocation.NormalizedName,
                    DestinationNormalized = t.DestinationLocation.NormalizedName,
                    Product = t.Items.OrderBy(i => i.Id).Select(i => i.Product!.Name).FirstOrDefault() ?? "",
                    UnitCost = t.Items.OrderBy(i => i.Id).Select(i => (decimal?)i.UnitCost).FirstOrDefault() ?? 0m,
                    Quantity = -(t.Items.Select(i => (decimal?)i.Quantity).Sum() ?? 0),
                    Value = -(t.Items.Select(i => (decimal?)(i.Quantity * i.UnitCost)).Sum() ?? 0),
                    Number = null,
                    Paid = 0,
                    Unpaid = 0
                });

                transferTransactions = inboundTransfers.Concat(outboundTransfers);
            }
            else
            {
                // Single location: show inbound if destination matches, outbound if source matches
                var inboundTransfers = transfersQuery.Where(t => t.DestinationLocationId == locationId)
                    .Select(t => new TransactionActivity
                    {
                        Id = t.Id,
                        IsTransfer = true,
                        IsInbound = true,
                        At = t.OccurredAt,
                        Source = t.SourceLocation!.Name,
                        Destination = t.DestinationLocation!.Name,
                        SourceNormalized = t.SourceLocation.NormalizedName,
                        DestinationNormalized = t.DestinationLocation.NormalizedName,
                        Product = t.Items.OrderBy(i => i.Id).Select(i => i.Product!.Name).FirstOrDefault() ?? "",
                        UnitCost = t.Items.OrderBy(i => i.Id).Select(i => (decimal?)i.UnitCost).FirstOrDefault() ?? 0m,
                        Quantity = t.Items.Select(i => (decimal?)i.Quantity).Sum() ?? 0,
                        Value = t.Items.Select(i => (decimal?)(i.Quantity * i.UnitCost)).Sum() ?? 0,
                        Number = null,
                        Paid = 0,
                        Unpaid = 0
                    });

                var outboundTransfers = transfersQuery.Where(t => t.SourceLocationId == locationId)
                    .Select(t => new TransactionActivity
                    {
                        Id = t.Id,
                        IsTransfer = true,
                        IsInbound = false,
                        At = t.OccurredAt,
                        Source = t.SourceLocation!.Name,
                        Destination = t.DestinationLocation!.Name,
                        SourceNormalized = t.SourceLocation.NormalizedName,
                        DestinationNormalized = t.DestinationLocation.NormalizedName,
                        Product = t.Items.OrderBy(i => i.Id).Select(i => i.Product!.Name).FirstOrDefault() ?? "",
                        UnitCost = t.Items.OrderBy(i => i.Id).Select(i => (decimal?)i.UnitCost).FirstOrDefault() ?? 0m,
                        Quantity = -(t.Items.Select(i => (decimal?)i.Quantity).Sum() ?? 0),
                        Value = -(t.Items.Select(i => (decimal?)(i.Quantity * i.UnitCost)).Sum() ?? 0),
                        Number = null,
                        Paid = 0,
                        Unpaid = 0
                    });

                transferTransactions = inboundTransfers.Concat(outboundTransfers);
            }

            var allTransactions = purchaseTransactions.Concat(transferTransactions);
            var count = await allTransactions.CountAsync(ct);

            // Metrics across entire filtered date range
            var purchaseValue = await purchaseTransactions.Select(t => (decimal?)t.Value).SumAsync(ct) ?? 0;
            var transferIn = await transferTransactions.Where(t => t.IsInbound).Select(t => (decimal?)t.Value).SumAsync(ct) ?? 0;
            var transferOut = -(await transferTransactions.Where(t => !t.IsInbound).Select(t => (decimal?)t.Value).SumAsync(ct) ?? 0);
            var supplierPaid = await purchaseTransactions.Select(t => (decimal?)t.Paid).SumAsync(ct) ?? 0;
            var supplierUnpaid = purchaseValue - supplierPaid;

            var current = Math.Clamp(page, 1, Math.Max(1, (count + limit - 1) / limit));

            var ordered = (string.IsNullOrWhiteSpace(sort) ? "id" : sort) switch
            {
                "id" => allTransactions.OrderBy(t => t.Id),
                "id-desc" => allTransactions.OrderByDescending(t => t.Id),
                "date" => allTransactions.OrderBy(t => t.At),
                "date-desc" => allTransactions.OrderByDescending(t => t.At),
                "source" => allTransactions.OrderBy(t => t.Source).ThenBy(t => t.Destination),
                "source-desc" => allTransactions.OrderByDescending(t => t.Source).ThenByDescending(t => t.Destination),
                "product" => allTransactions.OrderBy(t => t.Product),
                "product-desc" => allTransactions.OrderByDescending(t => t.Product),
                "cost" => allTransactions.OrderBy(t => t.UnitCost),
                "cost-desc" => allTransactions.OrderByDescending(t => t.UnitCost),
                "quantity" => allTransactions.OrderBy(t => t.Quantity),
                "quantity-desc" => allTransactions.OrderByDescending(t => t.Quantity),
                "value" => allTransactions.OrderBy(t => t.Value),
                "value-desc" => allTransactions.OrderByDescending(t => t.Value),
                _ => allTransactions.OrderBy(t => t.Id)
            };

            var pagedRows = await ordered
                .ThenBy(t => t.IsTransfer)
                .ThenByDescending(t => t.Id)
                .ThenBy(t => t.IsInbound ? 0 : 1)
                .Skip((current - 1) * limit)
                .Take(limit)
                .ToListAsync(ct);

            // Query lines ONLY for the paged transactions
            var pagePurchaseIds = pagedRows.Where(r => !r.IsTransfer).Select(r => r.Id).Distinct().ToArray();
            var pageTransferIds = pagedRows.Where(r => r.IsTransfer).Select(r => r.Id).Distinct().ToArray();

            var purchaseItemsLookup = new Dictionary<int, List<ReceivingActivityLine>>();
            if (pagePurchaseIds.Length > 0)
            {
                var pItems = await db.PurchaseItems.AsNoTracking()
                    .Where(i => pagePurchaseIds.Contains(i.PurchaseId))
                    .Select(i => new
                    {
                        i.PurchaseId,
                        i.ProductId,
                        Product = i.ProductName,
                        Barcode = i.Product != null ? i.Product.Barcode : null,
                        i.Unit,
                        i.Quantity,
                        i.UnitCost,
                        Value = i.Quantity * i.UnitCost
                    })
                    .ToListAsync(ct);

                foreach (var item in pItems)
                {
                    if (!purchaseItemsLookup.TryGetValue(item.PurchaseId, out var list))
                    {
                        list = [];
                        purchaseItemsLookup[item.PurchaseId] = list;
                    }
                    list.Add(new ReceivingActivityLine(item.ProductId, item.Product, item.Barcode, item.Unit, item.Quantity, item.UnitCost, item.Value));
                }
            }

            var transferItemsLookup = new Dictionary<int, List<ReceivingActivityLine>>();
            if (pageTransferIds.Length > 0)
            {
                var tItems = await db.StockTransferItems.AsNoTracking()
                    .Where(i => pageTransferIds.Contains(i.StockTransferId))
                    .Select(i => new
                    {
                        i.StockTransferId,
                        i.ProductId,
                        Product = i.Product!.Name,
                        Barcode = i.Product.Barcode,
                        i.Product.Unit,
                        i.Quantity,
                        i.UnitCost,
                        Value = i.Quantity * i.UnitCost
                    })
                    .ToListAsync(ct);

                foreach (var item in tItems)
                {
                    if (!transferItemsLookup.TryGetValue(item.StockTransferId, out var list))
                    {
                        list = [];
                        transferItemsLookup[item.StockTransferId] = list;
                    }
                    list.Add(new ReceivingActivityLine(item.ProductId, item.Product, item.Barcode, item.Unit, item.Quantity, item.UnitCost, item.Value));
                }
            }

            var rows = pagedRows.Select(t =>
            {
                IReadOnlyList<ReceivingActivityLine> items;
                if (!t.IsTransfer)
                {
                    items = purchaseItemsLookup.GetValueOrDefault(t.Id, []);
                }
                else
                {
                    var rawItems = transferItemsLookup.GetValueOrDefault(t.Id, []);
                    if (!t.IsInbound)
                    {
                        // Invert signs for outbound transfer lines
                        items = rawItems.Select(i => i with { Quantity = -i.Quantity, Value = -i.Value }).ToArray();
                    }
                    else
                    {
                        items = rawItems;
                    }
                }

                return new ReceivingActivityRow(
                    t.Id,
                    t.IsTransfer,
                    t.At,
                    t.Source,
                    t.Destination,
                    t.Quantity,
                    t.Value,
                    items,
                    t.Number,
                    t.Paid,
                    t.Unpaid);
            }).ToArray();

            return new ReceivingActivityReport(
                rows,
                range,
                locations,
                count,
                current,
                purchaseValue,
                transferIn,
                transferOut,
                supplierPaid,
                supplierUnpaid)
            {
                Suppliers = suppliers,
                Categories = categories
            };
        }, ct);
    }

    private sealed class TransactionActivity
    {
        public int Id { get; set; }
        public bool IsTransfer { get; set; }
        public bool IsInbound { get; set; }
        public DateTimeOffset At { get; set; }
        public string Source { get; set; } = "";
        public string Destination { get; set; } = "";
        public string SourceNormalized { get; set; } = "";
        public string DestinationNormalized { get; set; } = "";
        public string Product { get; set; } = "";
        public decimal UnitCost { get; set; }
        public decimal Quantity { get; set; }
        public decimal Value { get; set; }
        public string? Number { get; set; }
        public decimal Paid { get; set; }
        public decimal Unpaid { get; set; }
    }
}
