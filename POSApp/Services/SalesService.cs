using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Hybrid;
using POSApp.Persistence;
using POSApp.Persistence.Entities;

namespace POSApp.Services;

public sealed class SalesService(IServiceScopeFactory scopes, IConfiguration? configuration = null, HybridCache? cache = null)
{
    public async Task<SalesOptions> OptionsAsync(ClaimsPrincipal actor, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var actorId = await StoreAccess.RequireAsync(db, actor, AppRoles.SalesAssociate, ct);
        var locations = await db.StockLocations.AsNoTracking().Where(location => !location.IsDeleted && location.CanSell)
            .OrderBy(location => location.Name).Select(location => new Lookup(location.Id, location.Name)).ToArrayAsync(ct);
        var drafts = await db.Sales.AsNoTracking().Where(sale => !sale.IsDeleted && sale.CashierId == actorId && sale.Status == SaleStatus.Draft)
            .OrderByDescending(sale => sale.Id).Take(30)
            .Select(sale => new { sale.ReceiptNumber, Customer = sale.Customer == null ? null : sale.Customer.Name, sale.TotalAmount })
            .ToListAsync(ct);
        var workingDate = await AccountingCalendar.SelectedAsync(db, actorId, configuration, ct);
        var userLocationId = await db.Users.Where(u => u.Id == actorId).Select(u => u.CashLocationId).SingleOrDefaultAsync(ct);
        var openLocationIds = await db.CashDrawers.AsNoTracking()
            .Where(d => d.StockLocationId != null && d.CurrentSessionId != null && d.CurrentSession!.ClosedAt == null)
            .Select(d => d.StockLocationId!.Value)
            .ToArrayAsync(ct);

        var isAdmin = await CashDrawerService.IsAdminAsync(db, actorId, ct);
        var appSettings = await AppSettingsService.ReadAsync(db, configuration, ct);
        return new(locations, [], drafts.Select(draft => new SalesDraftRow(
            Guid.ParseExact(draft.ReceiptNumber[4..], "N"), draft.ReceiptNumber, draft.Customer, draft.TotalAmount)).ToArray())
        {
            WorkingDate = workingDate,
            CanSetOpeningBalance = await db.UserRoles.AnyAsync(membership => membership.UserId == actorId
                && db.Roles.Any(role => role.Id == membership.RoleId && (role.Name == AppRoles.Admin || role.Name == AppRoles.InventoryManager)), ct),
            CanBackdate = isAdmin,
            DefaultLocationId = userLocationId,
            OpenLocationIds = openLocationIds,
            OnlineDeliveryEnabled = appSettings.OnlineDeliveryEnabled,
            DefaultDeliveryCharge = appSettings.OnlineDeliveryEnabled ? appSettings.DefaultDeliveryCharge : 0m
        };
    }

    public async Task<IReadOnlyList<SalesProduct>> SearchAsync(ClaimsPrincipal actor, int locationId, string? search, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await StoreAccess.RequireAsync(db, actor, AppRoles.SalesAssociate, ct);
        var term = search?.Trim() ?? "";
        var normalizedTerm = NameNormalization.Normalize(term);
        var query = db.Products.AsNoTracking().Where(product => !product.IsDeleted);
        if (term.Length > 0)
        {
            var termLower = term.ToLower();
            int.TryParse(term, out var productId);
            query = query.Where(product => product.Barcode == term
                || product.NormalizedName.Contains(normalizedTerm)
                || (product.Barcode != null && product.Barcode.ToLower().Contains(termLower))
                || product.Id == productId);
            var products = await query.OrderByDescending(product => product.Barcode == term || (product.Barcode != null && product.Barcode.ToLower() == termLower))
                .ThenBy(product => product.Name).Take(30)
                .Select(product => new SalesProduct(product.Id, product.Name, product.Barcode, product.Unit, product.SellingPrice,
                    product.InventoryBalances.Where(balance => balance.StockLocationId == locationId)
                        .Select(balance => (decimal?)balance.QuantityOnHand).Sum() ?? 0, product.AllowFractionUnit, product.IsNonStocked)).ToListAsync(ct);
            return await EnrichSearchAttributesAsync(db, products, ct);
        }
        var defaultProducts = await query.OrderBy(product => product.Name).Take(30)
            .Select(product => new SalesProduct(product.Id, product.Name, product.Barcode, product.Unit, product.SellingPrice,
                product.InventoryBalances.Where(balance => balance.StockLocationId == locationId)
                    .Select(balance => (decimal?)balance.QuantityOnHand).Sum() ?? 0, product.AllowFractionUnit, product.IsNonStocked)).ToListAsync(ct);
        return await EnrichSearchAttributesAsync(db, defaultProducts, ct);
    }

    private static async Task<IReadOnlyList<SalesProduct>> EnrichSearchAttributesAsync(AppDbContext db, List<SalesProduct> products, CancellationToken ct)
    {
        var productIds = products.Select(product => product.Id).ToArray();
        var attributes = await db.ProductAttributeValues.AsNoTracking()
            .Where(value => productIds.Contains(value.ProductId) && !value.Definition!.IsDeleted && value.Definition.ShowInSales)
            .Select(value => new
            {
                value.ProductId,
                Attribute = new ItemAttributeDisplay(value.Definition!.Key, value.Definition.DisplayName,
                    value.Definition.Kind == ProductAttributeKind.Checkbox
                        ? value.Value == "true" ? "Yes" : "No"
                        : value.DisplayValue ?? (value.Definition.Kind == ProductAttributeKind.Select
                            ? value.Definition.Options.Where(option => option.Value == value.Value)
                                .Select(option => option.DisplayName).FirstOrDefault() ?? value.Value
                            : value.Value),
                    value.Definition.ShowInItems, value.Definition.ShowInSales, value.Definition.ShowInReceiving,
                    value.Definition.ShowInStockAdjustment, value.Value)
            }).ToListAsync(ct);
        var byProduct = attributes.GroupBy(value => value.ProductId)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<ItemAttributeDisplay>)group.Select(value => value.Attribute).ToArray());
        return products.Select(product => product with { Attributes = byProduct.GetValueOrDefault(product.Id, []) }).ToArray();
    }

    public async Task<int> AddCustomerAsync(ClaimsPrincipal actor, CustomerInput input, CancellationToken ct = default)
    {
        return await StoreOperation.RunAsync<int>(async () =>
        {
            if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 200 || input.Phone?.Trim().Length > 64 || input.Address?.Trim().Length > 500)
            {
                throw new ValidationException("Enter a customer name (up to 200 characters), a valid phone number, and an address up to 500 characters.");
            }
            StoreAccess.Money(input.OpeningBalance, "Opening balance", negative: true);
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var actorId = await StoreAccess.RequireAsync(db, actor, AppRoles.SalesAssociate, ct);
            // Only inventory managers/admins can create opening dues; sales associates can add customers with zero opening balance.
            if (input.OpeningBalance != 0)
            {
                await StoreAccess.RequireAsync(db, actor, AppRoles.InventoryManager, ct);
            }
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var date = await AccountingCalendar.SelectedAsync(db, actorId, configuration, ct);
            var at = AccountingCalendar.At(date, configuration);
            var balance = new CustomerBalance
            {
                CustomerId = 0,
                Customer = new Customer
                {
                    Name = input.Name.Trim(),
                    NormalizedName = NameNormalization.Normalize(input.Name),
                    Phone = string.IsNullOrWhiteSpace(input.Phone) ? null : input.Phone.Trim(),
                    Address = string.IsNullOrWhiteSpace(input.Address) ? null : input.Address.Trim(),
                    CreatedByUserId = actorId
                },
                OpeningBalance = input.OpeningBalance,
                CurrentBalance = input.OpeningBalance,
                OpenedAt = at
            };
            balance.Entries.Add(new CustomerBalanceEntry
            {
                CustomerBalanceId = 0,
                CustomerBalance = balance,
                Type = BalanceEntryType.OpeningBalance,
                Amount = input.OpeningBalance,
                BalanceAfter = input.OpeningBalance,
                OccurredAt = at
            });
            db.CustomerBalances.Add(balance);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return balance.CustomerId;
        }, ct);
    }

    public async Task<SalesResult> SaveAsync(ClaimsPrincipal actor, SalesCommand command, bool complete, CancellationToken ct = default)
    {
        return await StoreOperation.RunAsync<SalesResult>(async () =>
        {
            if (command.RequestId == Guid.Empty || command.Lines.Length is < 1 or > 100
                || command.Lines.Select(line => (line.ProductId, Return: line.Quantity < 0)).Distinct().Count() != command.Lines.Length
                || !Enum.IsDefined(command.Method) || command.Notes?.Length > 2000)
            {
                throw new ValidationException("Add between 1 and 100 distinct items and choose a payment method.");
            }
            foreach (var line in command.Lines)
            {
                if (line.Quantity == 0 || Math.Abs(line.Quantity) > 999999999999999.999m || decimal.Round(line.Quantity, 3) != line.Quantity)
                {
                    throw new ValidationException("Sales quantities must be nonzero with up to three decimal places.");
                }
                StoreAccess.Money(line.UnitPrice, "Selling price");
                if (line.UnitPrice != 0 && Math.Abs(line.Quantity) > 9999999999999999.99m / line.UnitPrice)
                {
                    throw new ValidationException("The line total exceeds the supported amount.");
                }
            }
            var deliveryCourier = string.IsNullOrWhiteSpace(command.DeliveryCourier) ? null : command.DeliveryCourier.Trim();
            var trackingNumber = string.IsNullOrWhiteSpace(command.TrackingNumber) ? null : command.TrackingNumber.Trim();
            var hasCodInput = command.Method == PaymentMethod.CashOnDelivery
                || (command.Payments?.Any(p => p.Method == PaymentMethod.CashOnDelivery) ?? false);
            if (!command.RequiresDelivery)
            {
                if (command.DeliveryCharge != 0 || deliveryCourier is not null || trackingNumber is not null || hasCodInput)
                {
                    throw new ValidationException("Mark the sale as requiring delivery before setting delivery charge, courier, tracking, or Cash on Delivery.");
                }
            }
            else
            {
                StoreAccess.Money(command.DeliveryCharge, "Delivery charge");
                if (deliveryCourier?.Length > 100 || trackingNumber?.Length > 100)
                {
                    throw new ValidationException("Courier name and tracking number must each be up to 100 characters.");
                }
                if ((command.OriginalSaleId.HasValue || command.Lines.Any(line => line.Quantity < 0))
                    && (command.RequiresDelivery || command.DeliveryCharge > 0 || hasCodInput))
                {
                    throw new ValidationException("Return sales cannot require delivery, include a delivery charge, or use Cash on Delivery.");
                }
            }
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var actorId = await StoreAccess.RequireAsync(db, actor, AppRoles.SalesAssociate, ct);

            var appSettings = await AppSettingsService.ReadAsync(db, configuration, ct);
            if (!appSettings.OnlineDeliveryEnabled
                && (command.RequiresDelivery || command.DeliveryCharge != 0 || deliveryCourier is not null || trackingNumber is not null || hasCodInput))
            {
                throw new ValidationException("Online delivery and COD is currently disabled in app settings.");
            }

            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var businessDate = await AccountingCalendar.SelectedAsync(db, actorId, configuration, ct);
            var legacyHash = StoreOperation.Fingerprint(new
            {
                command.RequestId, command.LocationId, command.CustomerId, command.Lines,
                command.Discount, command.Payment, command.Method, command.Notes, command.Payments,
                Complete = complete
            });
            var hasDeliveryDetails = command.RequiresDelivery || command.DeliveryCharge != 0 || deliveryCourier is not null || trackingNumber is not null;
            var hash = StoreOperation.Fingerprint(new
            {
                Payload = legacyHash,
                command.TransactionTime,
                command.OriginalSaleId,
                command.RequiresDelivery,
                command.DeliveryCharge,
                DeliveryCourier = deliveryCourier,
                TrackingNumber = trackingNumber
            });
            var number = $"SAL-{command.RequestId:N}";
            var sale = await db.Sales.AsSplitQuery().Include(item => item.Items).Include(item => item.Payments).Include(item => item.DraftPayments)
                .SingleOrDefaultAsync(item => item.ReceiptNumber == number, ct);
            if (sale?.IsDeleted == true)
            {
                throw new ValidationException("This sale was deleted by an administrator. Start a new sale.");
            }
            if (sale is not null && sale.CashierId != actorId)
            {
                throw new UnauthorizedAccessException("This draft belongs to another user.");
            }
            var matchesLegacy = !hasDeliveryDetails
                && sale?.RequestHash == legacyHash
                && (!command.TransactionTime.HasValue || sale.SoldAt == command.TransactionTime.Value.ToUniversalTime())
                && sale.OriginalSaleId == command.OriginalSaleId;
            if (sale is not null && (sale.RequestHash == hash || matchesLegacy))
            {
                var previousPaid = sale.Payments.Where(payment => !payment.IsVoided).Sum(payment => payment.Amount);
                var invoice = await db.CustomerBalanceEntries.AsNoTracking()
                    .Where(entry => entry.SaleId == sale.Id && entry.Type == BalanceEntryType.Invoice)
                    .OrderBy(entry => entry.Id)
                    .Select(entry => (decimal?)(entry.BalanceAfter - entry.Amount)).FirstOrDefaultAsync(ct) ?? 0m;
                var pendingCod = sale.Status == SaleStatus.PendingDelivery ? sale.PendingCodAmount : 0m;
                var replayDue = sale.TotalAmount < 0 ? sale.TotalAmount - previousPaid
                    : Math.Max(0m, sale.TotalAmount + Math.Max(0m, invoice) - previousPaid - pendingCod);
                return new(sale.Id, sale.ReceiptNumber, sale.Status is SaleStatus.Completed or SaleStatus.PendingDelivery,
                    sale.TotalAmount, previousPaid, replayDue)
                {
                    Revision = sale.Revision,
                    PendingDelivery = sale.Status == SaleStatus.PendingDelivery
                };
            }
            if (sale?.Status is SaleStatus.Completed or SaleStatus.PendingDelivery or SaleStatus.DeliveryReturned)
            {
                if (sale.RequestHash is not null)
                {
                    throw new ValidationException("This sale was already completed with different values. Start a new sale.");
                }
                var paid = sale.Payments.Where(payment => !payment.IsVoided).Sum(payment => payment.Amount);
                var pendingCod = sale.Status == SaleStatus.PendingDelivery ? sale.PendingCodAmount : 0m;
                return new(sale.Id, sale.ReceiptNumber, true, sale.TotalAmount, paid, Math.Max(0m, sale.TotalAmount - paid - pendingCod))
                {
                    PendingDelivery = sale.Status == SaleStatus.PendingDelivery
                };
            }
            if (sale is not null && sale.Revision != command.Revision)
            {
                throw new ValidationException("This sale draft changed in another tab. Your entries are kept; resume the latest draft before saving.");
            }
            decimal customerDue = 0m;
            if (command.CustomerId is not null)
            {
                var customerId = command.CustomerId.Value;
                customerDue = await db.CustomerBalances.AsNoTracking()
                    .Where(b => b.CustomerId == customerId)
                    .Select(b => b.CurrentBalance)
                    .FirstOrDefaultAsync(ct);
            }

            var deliveryCharge = command.RequiresDelivery ? command.DeliveryCharge : 0m;
            var pricing = POSApp.Services.Calculations.SalePricingCalculator.Calculate(
                command.Lines, command.Discount, command.Payments, command.Payment, command.Method,
                allowChange: true, allowRefund: true, customerDue: customerDue, deliveryCharge: deliveryCharge);
            var subtotal = pricing.Subtotal;
            var unitDiscounts = pricing.UnitDiscounts;
            var discount = pricing.DiscountAmount;
            if (discount > 0)
            {
                await StoreAccess.RequireAsync(db, actor, AppPolicies.ApplyDiscount, ct);
            }
            var total = pricing.TotalAmount;
            var paymentPlan = pricing.PaymentPlan;
            var paidAmount = pricing.PaidAmount;
            var codAmount = paymentPlan.Where(p => p.Method == PaymentMethod.CashOnDelivery).Sum(p => p.Amount);
            if (codAmount > 0 || paymentPlan.Any(p => p.Method == PaymentMethod.CashOnDelivery))
            {
                if (!command.RequiresDelivery)
                {
                    throw new ValidationException("Cash on Delivery requires delivery to be enabled on the sale.");
                }
                if (total < 0)
                {
                    throw new ValidationException("Return sales cannot use Cash on Delivery.");
                }
                var payableTotal = Math.Max(0m, total + Math.Max(0m, customerDue));
                if (codAmount > payableTotal)
                {
                    throw new ValidationException("Cash on Delivery amount cannot exceed the payable grand total.");
                }
            }
            if (complete && command.CustomerId is null && paidAmount != total)
            {
                throw new ValidationException("Select a customer for due or partial payment.");
            }
            if (complete && codAmount > 0 && command.CustomerId is null)
            {
                throw new ValidationException("Select a customer with name, phone, and address for Cash on Delivery.");
            }
            AccountingCalendar.ValidateExpected(businessDate, command.WorkingDate);
            var effectiveAt = (command.TransactionTime?.ToUniversalTime()) ?? AccountingCalendar.At(businessDate, configuration);
            if (command.TransactionTime.HasValue)
            {
                var isAdmin = await CashDrawerService.IsAdminAsync(db, actorId, ct);
                if (!isAdmin)
                {
                    throw new UnauthorizedAccessException("Only administrators can record backdated sales.");
                }
                businessDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(effectiveAt, AccountingCalendar.Zone(configuration)).DateTime);
            }
            await AccountingCalendar.EnsureOpenAsync(db, businessDate, ct, locationId: command.LocationId);
            if (!await db.StockLocations.AnyAsync(location => location.Id == command.LocationId && !location.IsDeleted && location.CanSell, ct))
            {
                throw new ValidationException("Choose an active stock location and customer.");
            }
            if (command.CustomerId is not null)
            {
                var customerInfo = await db.Customers.AsNoTracking()
                    .Where(customer => customer.Id == command.CustomerId.Value && !customer.IsDeleted)
                    .Select(customer => new { customer.Name, customer.Phone, customer.Address })
                    .SingleOrDefaultAsync(ct);
                if (customerInfo is null)
                {
                    throw new ValidationException("Choose an active stock location and customer.");
                }
                if (complete && codAmount > 0 && (string.IsNullOrWhiteSpace(customerInfo.Name)
                    || string.IsNullOrWhiteSpace(customerInfo.Phone)
                    || string.IsNullOrWhiteSpace(customerInfo.Address)))
                {
                    throw new ValidationException("Cash on Delivery requires a customer with a name, phone number, and address.");
                }
            }
            var ids = command.Lines.Select(line => line.ProductId).Distinct().ToArray();
            var products = await db.Products.AsNoTracking().Where(product => ids.Contains(product.Id) && !product.IsDeleted).ToDictionaryAsync(product => product.Id, ct);
            if (products.Count != ids.Length)
            {
                throw new ValidationException("An item is no longer available.");
            }
            var stock = await db.InventoryBalances.Where(balance => balance.StockLocationId == command.LocationId && ids.Contains(balance.ProductId))
                .ToDictionaryAsync(balance => balance.ProductId, ct);
            var now = DateTimeOffset.UtcNow;
            if (sale is null)
            {
                sale = new Sale { ReceiptNumber = number, CashierId = actorId, StockLocationId = command.LocationId, CreatedByUserId = actorId };
                db.Sales.Add(sale);
            }
            else
            {
                db.SaleItems.RemoveRange(sale.Items);
                sale.Items.Clear();
            }
            sale.Revision++;
            sale.RequestHash = hash;
            sale.StockLocationId = command.LocationId;
            sale.CustomerId = command.CustomerId;
            sale.OriginalSaleId = command.OriginalSaleId;
            sale.Subtotal = subtotal;
            var isPendingDelivery = complete && command.RequiresDelivery;
            sale.RequiresDelivery = command.RequiresDelivery;
            sale.DeliveryCharge = deliveryCharge;
            sale.DeliveryCourier = command.RequiresDelivery ? deliveryCourier : null;
            sale.TrackingNumber = command.RequiresDelivery ? trackingNumber : null;
            sale.PendingCodAmount = isPendingDelivery ? codAmount : 0m;
            sale.TotalAmount = total;
            sale.Notes = command.Notes?.Trim();
            sale.TenderedAmount = complete ? paymentPlan.Sum(payment => payment.Tendered) : 0;
            sale.DraftPaymentAmount = 0;
            db.RemoveRange(sale.DraftPayments);
            sale.DraftPayments.Clear();
            if (!complete)
            {
                foreach (var payment in paymentPlan)
                {
                    sale.DraftPayments.Add(new SaleDraftPayment
                    {
                        SaleId = sale.Id,
                        Sale = sale,
                        Method = payment.Method,
                        Amount = payment.Tendered
                    });
                }
            }
            sale.DraftPaymentMethod = command.Method;
            sale.UpdatedAt = now;
            sale.UpdatedByUserId = actorId;
            sale.SoldAt = effectiveAt;
            sale.Status = !complete
                ? SaleStatus.Draft
                : (command.RequiresDelivery ? SaleStatus.PendingDelivery : SaleStatus.Completed);
            foreach (var lineIndex in Enumerable.Range(0, command.Lines.Length).OrderBy(index => command.Lines[index].Quantity > 0))
            {
                var line = command.Lines[lineIndex];
                var product = products[line.ProductId];
                if (!product.AllowFractionUnit && decimal.Truncate(line.Quantity) != line.Quantity)
                {
                    throw new ValidationException($"{product.Name} only allows whole quantities.");
                }
                if (complete && !product.IsNonStocked && !stock.ContainsKey(product.Id))
                {
                    var returnedStock = new InventoryBalance
                    {
                        ProductId = product.Id,
                        StockLocationId = command.LocationId,
                        QuantityOnHand = 0,
                        CreatedByUserId = actorId
                    };
                    db.InventoryBalances.Add(returnedStock);
                    stock.Add(product.Id, returnedStock);
                }
                var item = new SaleItem
                {
                    SaleId = sale.Id,
                    Sale = sale,
                    ProductId = product.Id,
                    ProductName = product.Name,
                    ProductSku = product.Barcode ?? product.Id.ToString(),
                    Unit = product.Unit,
                    Quantity = line.Quantity,
                    UnitPrice = line.UnitPrice,
                    UnitCost = product.CostPrice,
                    UnitDiscount = unitDiscounts[lineIndex]
                };
                sale.Items.Add(item);
                if (complete && !product.IsNonStocked)
                {
                    var resultingQuantity = stock[product.Id].QuantityOnHand - line.Quantity;
                    if (resultingQuantity is < -999999999999999.999m or > 999999999999999.999m)
                    {
                        throw new ValidationException($"Stock quantity for {product.Name} exceeds the supported range.");
                    }
                    stock[product.Id].QuantityOnHand = resultingQuantity;
                    stock[product.Id].UpdatedAt = now;
                    stock[product.Id].UpdatedByUserId = actorId;
                    db.InventoryMovements.Add(new InventoryMovement
                    {
                        ProductId = product.Id,
                        StockLocationId = command.LocationId,
                        SaleItem = item,
                        Type = line.Quantity < 0 ? InventoryMovementType.SaleReturn : InventoryMovementType.Sale,
                        Quantity = -line.Quantity,
                        UnitCost = product.CostPrice,
                        OccurredAt = effectiveAt,
                        CreatedByUserId = actorId
                    });
                }
            }
            sale.DiscountAmount = decimal.Round(sale.Items.Sum(item => item.UnitDiscount * item.Quantity),
                2, MidpointRounding.AwayFromZero);
            if (complete)
            {
                CustomerBalance? balance = null;
                if (!isPendingDelivery && command.CustomerId is not null)
                {
                    var customerId = command.CustomerId.Value;
                    balance = await db.CustomerBalances.SingleOrDefaultAsync(item => item.CustomerId == customerId, ct);
                    if (balance is null)
                    {
                        balance = new CustomerBalance { CustomerId = customerId, OpenedAt = effectiveAt };
                        db.CustomerBalances.Add(balance);
                        balance.Entries.Add(new CustomerBalanceEntry
                        {
                            CustomerBalanceId = 0,
                            CustomerBalance = balance,
                            Type = BalanceEntryType.OpeningBalance,
                            OccurredAt = effectiveAt
                        });
                    }
                    balance.CurrentBalance += total;
                    StoreAccess.Money(balance.CurrentBalance, "Customer balance", negative: true);
                    balance.Entries.Add(new CustomerBalanceEntry
                    {
                        CustomerBalanceId = balance.Id,
                        CustomerBalance = balance,
                        Type = BalanceEntryType.Invoice,
                        Amount = total,
                        BalanceAfter = balance.CurrentBalance,
                        Sale = sale,
                        OccurredAt = effectiveAt,
                        CreatedByUserId = actorId
                    });
                    balance.UpdatedAt = now;
                    balance.UpdatedByUserId = actorId;
                }
                for (var paymentIndex = 0; paymentIndex < paymentPlan.Length; paymentIndex++)
                {
                    var allocation = paymentPlan[paymentIndex];
                    // Pending delivery keeps CashOnDelivery in PendingCodAmount until courier delivery succeeds.
                    if (isPendingDelivery && allocation.Method == PaymentMethod.CashOnDelivery)
                    {
                        continue;
                    }
                    var payment = new Payment
                    {
                        Sale = sale,
                        CustomerBalance = balance,
                        Amount = allocation.Amount,
                        TenderedAmount = allocation.Tendered,
                        Method = allocation.Method,
                        Reference = $"SALE-PAY-{command.RequestId:N}-{paymentIndex}",
                        PaidAt = effectiveAt,
                        CreatedByUserId = actorId
                    };
                    sale.Payments.Add(payment);
                    db.Payments.Add(payment);
                    await FinancialPosting.PostAsync(db, actorId, allocation.Method, allocation.Amount,
                        CashMovementKind.Sale, $"Sale · {number}", businessDate, ct, payment: payment, cashLocationId: command.LocationId, occurredAt: effectiveAt);
                    if (balance is not null)
                    {
                        balance.CurrentBalance -= allocation.Amount;
                        balance.Entries.Add(new CustomerBalanceEntry
                        {
                            CustomerBalanceId = balance.Id,
                            CustomerBalance = balance,
                            Type = BalanceEntryType.Payment,
                            Amount = -allocation.Amount,
                            BalanceAfter = balance.CurrentBalance,
                            Payment = payment,
                            OccurredAt = effectiveAt,
                            CreatedByUserId = actorId
                        });
                    }
                }
            }
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            if (complete && cache is not null)
            {
                await cache.RemoveByTagAsync("monthly-forecast", ct);
                await cache.RemoveByTagAsync("stock-intelligence", ct);
                await cache.RemoveByTagAsync("supplier-order-intel", ct);
            }
            var collectedPaid = complete ? (isPendingDelivery ? paidAmount - codAmount : paidAmount) : 0m;
            var due = complete ? (total < 0 ? total - paidAmount : Math.Max(0m, (total + Math.Max(0m, customerDue)) - paidAmount)) : (total + Math.Max(0m, customerDue));
            return new(sale.Id, number, complete, total, collectedPaid, due)
            {
                Revision = sale.Revision,
                PendingDelivery = isPendingDelivery
            };
        }, ct);
    }

    public async Task<SalesDraft?> DraftAsync(ClaimsPrincipal actor, Guid requestId, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var actorId = await StoreAccess.RequireAsync(db, actor, AppRoles.SalesAssociate, ct);
        var number = $"SAL-{requestId:N}";
        var sale = await db.Sales.AsNoTracking().AsSplitQuery().Include(item => item.DraftPayments).Include(item => item.Items).ThenInclude(item => item.Product)
            .SingleOrDefaultAsync(item => !item.IsDeleted && item.ReceiptNumber == number && item.CashierId == actorId && item.Status == SaleStatus.Draft, ct);
        if (sale is null)
        {
            return null;
        }
        var ids = sale.Items.Select(item => item.ProductId).ToArray();
        var stock = await db.InventoryBalances.Where(balance => balance.StockLocationId == sale.StockLocationId && ids.Contains(balance.ProductId))
            .ToDictionaryAsync(balance => balance.ProductId, balance => balance.QuantityOnHand, ct);
        CustomerOption? draftCustomer = null;
        if (sale.CustomerId is int draftCustomerId)
        {
            draftCustomer = await db.Customers.AsNoTracking()
                .Where(c => c.Id == draftCustomerId)
                .Select(c => new CustomerOption(c.Id, c.Name, c.Balance == null ? 0m : c.Balance.CurrentBalance)
                {
                    Phone = c.Phone,
                    Address = c.Address
                })
                .SingleOrDefaultAsync(ct);
        }
        return new(requestId, sale.StockLocationId, sale.CustomerId,
            sale.Items.Select(item => new DraftLine(new SalesProduct(item.ProductId, item.ProductName, item.ProductSku, item.Unit,
                item.UnitPrice, stock.GetValueOrDefault(item.ProductId), item.Product!.AllowFractionUnit, item.Product.IsNonStocked), item.Quantity, item.UnitPrice)).ToArray(),
            sale.DiscountAmount, sale.DraftPayments.Count > 0 ? sale.DraftPayments.Sum(payment => payment.Amount) : sale.DraftPaymentAmount, sale.DraftPaymentMethod, sale.Notes)
        {
            Revision = sale.Revision,
            OriginalSaleId = sale.OriginalSaleId,
            RequiresDelivery = sale.RequiresDelivery,
            DeliveryCharge = sale.DeliveryCharge,
            DeliveryCourier = sale.DeliveryCourier,
            TrackingNumber = sale.TrackingNumber,
            Customer = draftCustomer,
            Payments = sale.DraftPayments.Count > 0
                ? sale.DraftPayments.OrderBy(payment => payment.Id).Select(payment => new PaymentInput(payment.Method, payment.Amount)).ToArray()
                : sale.DraftPaymentAmount > 0 ? [new(sale.DraftPaymentMethod, sale.DraftPaymentAmount)] : []
        };
    }

    public async Task<SaleBill?> FindReceiptAsync(ClaimsPrincipal actor, string receiptNumber, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(receiptNumber))
        {
            return null;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var trimmed = receiptNumber.Trim();
        var id = await db.Sales.AsNoTracking()
            .Where(sale => sale.ReceiptNumber == trimmed && !sale.IsDeleted && sale.Status == SaleStatus.Completed)
            .Select(sale => (int?)sale.Id)
            .FirstOrDefaultAsync(ct);

        return id.HasValue ? await BillAsync(actor, id.Value, ct) : null;
    }

    public async Task DiscardDraftAsync(ClaimsPrincipal actor, Guid requestId, CancellationToken ct = default)
    {
        await StoreOperation.RunAsync(async () =>
        {
            if (requestId == Guid.Empty)
            {
                throw new ValidationException("Choose a valid draft.");
            }
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var actorId = await StoreAccess.RequireAsync(db, actor, AppRoles.SalesAssociate, ct);
            var isAdmin = await CashDrawerService.IsAdminAsync(db, actorId, ct);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var number = $"SAL-{requestId:N}";
            var sale = await db.Sales
                .AsSplitQuery()
                .Include(item => item.DraftPayments)
                .Include(item => item.Items)
                .SingleOrDefaultAsync(item => item.ReceiptNumber == number, ct);
            if (sale is null)
            {
                return;
            }
            if (sale.Status != SaleStatus.Draft)
            {
                throw new ValidationException("Only uncompleted held sale drafts can be discarded. Completed sales must be voided.");
            }
            if (!isAdmin && sale.CashierId != actorId)
            {
                throw new UnauthorizedAccessException("Only the cashier who created this draft or an admin can discard it.");
            }
            db.SaleDraftPayments.RemoveRange(sale.DraftPayments);
            db.SaleItems.RemoveRange(sale.Items);
            db.Sales.Remove(sale);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }, ct);
    }

    public async Task<SaleBill?> BillAsync(ClaimsPrincipal actor, int id, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var actorId = await StoreAccess.RequireAsync(db, actor, AppRoles.SalesAssociate, ct);
        var canViewOthers = await db.UserRoles.AnyAsync(membership => membership.UserId == actorId && db.Roles.Any(role =>
            role.Id == membership.RoleId && (role.Name == AppRoles.Admin || role.Name == AppRoles.InventoryManager)), ct);
        var sale = await db.Sales.AsNoTracking()
            .AsSplitQuery()
            .Include(item => item.Items)
            .Include(item => item.Payments)
            .Include(item => item.Customer).ThenInclude(customer => customer!.Balance)
            .Include(item => item.StockLocation)
            .Include(item => item.Cashier)
            .SingleOrDefaultAsync(item => item.Id == id && (item.Status == SaleStatus.Completed || item.Status == SaleStatus.PendingDelivery || item.Status == SaleStatus.DeliveryReturned || item.Status == SaleStatus.Voided || item.IsDeleted) && (canViewOthers || item.CashierId == actorId), ct);

        if (sale is null)
        {
            return null;
        }

        var productIds = sale.Items.Select(item => item.ProductId).Distinct().ToArray();
        var warranties = productIds.Length == 0
            ? new Dictionary<int, string>()
            : await db.ProductAttributeValues.AsNoTracking()
                .Where(value => productIds.Contains(value.ProductId) && !value.Definition!.IsDeleted
                    && (value.Definition.Key == "warranty" || value.Definition.Key == "Warranty"))
                .Select(value => new { value.ProductId, Warranty = value.DisplayValue ?? value.Value })
                .ToDictionaryAsync(x => x.ProductId, x => x.Warranty, ct);

        var invoiceEntry = sale.CustomerId is null
            ? null
            : await db.CustomerBalanceEntries.AsNoTracking()
                .Where(entry => entry.SaleId == sale.Id && entry.Type == BalanceEntryType.Invoice)
                .OrderBy(entry => entry.Id)
                .Select(entry => new { entry.BalanceAfter, entry.Amount })
                .FirstOrDefaultAsync(ct);

        var paidTotal = sale.Payments.Where(payment => !payment.IsVoided).Sum(payment => payment.Amount);
        var currentCustomerBalance = sale.Customer?.Balance?.CurrentBalance ?? 0m;
        var unpaidThisSale = (sale.Status is SaleStatus.PendingDelivery or SaleStatus.DeliveryReturned or SaleStatus.Voided)
            ? 0m
            : Math.Max(0m, sale.TotalAmount - paidTotal);
        var previousDue = invoiceEntry is not null
            ? Math.Max(0m, invoiceEntry.BalanceAfter - invoiceEntry.Amount)
            : Math.Max(0m, currentCustomerBalance - unpaidThisSale);

        var isAdmin = await CashDrawerService.IsAdminAsync(db, actorId, ct);
        var activeDate = await AccountingCalendar.SelectedAsync(db, actorId, configuration, ct);
        var saleDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(sale.SoldAt, AccountingCalendar.Zone(configuration)).DateTime);
        var canVoid = !sale.IsDeleted && sale.Status != SaleStatus.Voided && sale.Status != SaleStatus.DeliveryReturned && isAdmin;

        return new(sale.Id, sale.ReceiptNumber, sale.SoldAt, sale.Customer?.Name,
            sale.StockLocation!.Name, sale.Cashier!.UserName!,
            sale.Items.Select(item => new BillLine(item.ProductName, item.ProductSku,
                item.Unit, item.Quantity, item.UnitPrice,
                decimal.Round(item.UnitPrice * item.Quantity, 2, MidpointRounding.AwayFromZero))
            {
                ProductId = item.ProductId,
                Warranty = warranties.GetValueOrDefault(item.ProductId),
                UnitDiscount = decimal.Round(item.UnitDiscount * item.Quantity, 2, MidpointRounding.AwayFromZero)
            }).ToArray(),
            sale.Subtotal, sale.DiscountAmount,
            sale.TotalAmount, paidTotal, sale.TenderedAmount, sale.Notes)
        {
            Payments = sale.Payments.Where(payment => !payment.IsVoided).OrderBy(payment => payment.Id).Select(payment =>
                new PaymentDetail(payment.Method, payment.Amount, payment.TenderedAmount == 0 ? payment.Amount : payment.TenderedAmount)).ToArray(),
            IsVoided = sale.Status == SaleStatus.Voided || sale.IsDeleted,
            VoidedAt = sale.DeletedAt,
            CustomerPhone = sale.Customer?.Phone,
            CustomerAddress = sale.Customer?.Address,
            CustomerId = sale.CustomerId,
            PreviousDue = previousDue,
            CanVoid = canVoid,
            CashierId = sale.CashierId,
            Revision = (sale.UpdatedAt ?? sale.CreatedAt).ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            RequiresDelivery = sale.RequiresDelivery,
            DeliveryCharge = sale.DeliveryCharge,
            DeliveryCourier = sale.DeliveryCourier,
            TrackingNumber = sale.TrackingNumber,
            IsPendingDelivery = sale.Status == SaleStatus.PendingDelivery,
            IsDeliveryReturned = sale.Status == SaleStatus.DeliveryReturned,
            PendingCodAmount = sale.PendingCodAmount,
            DeliveryReturnFine = sale.DeliveryReturnFine,
            DeliveryReturnCourierCost = sale.DeliveryReturnCourierCost,
            DeliveryReturnRefund = sale.DeliveryReturnRefund,
            DeliveredAt = sale.DeliveredAt,
            DeliveryReturnedAt = sale.DeliveryReturnedAt,
            DeliveryReturnNotes = sale.DeliveryReturnNotes
        };
    }
}
