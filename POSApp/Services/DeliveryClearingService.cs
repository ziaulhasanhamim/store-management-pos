using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using POSApp.Client.DTOs;
using POSApp.Client.Enums;
using POSApp.Client.Security;
using POSApp.Persistence;
using POSApp.Persistence.Entities;

namespace POSApp.Services;

public sealed class DeliveryClearingService(IServiceScopeFactory scopes, IConfiguration configuration)
{
    public const string CourierExpenseCategoryName = "Courier / Delivery Charges";

    public async Task<DeliveryClearingPageData> GetPageDataAsync(
        ClaimsPrincipal actor, int? locationId = null, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await PaymentClearingService.RequireClearingAccessAsync(db, actor, ct);
        await EnsureEnabledAsync(db, configuration, ct);

        var zone = AccountingCalendar.Zone(configuration);
        var today = AccountingCalendar.Today(configuration);

        var locations = await db.StockLocations.AsNoTracking()
            .Where(l => !l.IsDeleted && l.CanSell)
            .OrderBy(l => l.Name)
            .Select(l => new StockLocationOption(l.Id, l.Name))
            .ToListAsync(ct);

        var locationFilter = locationId is > 0 ? locationId.Value : (int?)null;

        var pendingEntities = await db.Sales.AsNoTracking()
            .AsSplitQuery()
            .Include(s => s.Customer)
            .Include(s => s.StockLocation)
            .Include(s => s.Items)
            .Include(s => s.Payments)
            .Where(s => !s.IsDeleted
                && s.Status == SaleStatus.PendingDelivery
                && (locationFilter == null || s.StockLocationId == locationFilter.Value))
            .OrderBy(s => s.SoldAt)
            .ThenBy(s => s.Id)
            .ToListAsync(ct);

        var pendingDeliveries = pendingEntities.Select(s =>
        {
            var businessDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(s.SoldAt, zone).DateTime);
            var advancePaid = s.Payments.Where(p => !p.IsVoided).Sum(p => p.Amount);
            var itemNames = s.Items.Take(3).Select(i => $"{i.ProductName} ×{i.Quantity:G29}").ToList();
            var summaryText = string.Join(", ", itemNames) + (s.Items.Count > 3 ? $" (+{s.Items.Count - 3})" : "");
            return new PendingDeliveryOrderDto(
                s.Id,
                s.ReceiptNumber,
                businessDate,
                s.SoldAt,
                s.StockLocationId,
                s.StockLocation?.Name ?? "Store",
                s.CustomerId,
                s.Customer?.Name,
                s.Customer?.Phone,
                s.Customer?.Address,
                s.DeliveryCourier,
                s.TrackingNumber,
                s.Subtotal,
                s.DiscountAmount,
                s.DeliveryCharge,
                s.TotalAmount,
                advancePaid,
                s.PendingCodAmount,
                Math.Max(0, today.DayNumber - businessDate.DayNumber),
                s.Items.Count,
                summaryText);
        }).ToList();

        var unsettledCodEntries = await db.PaymentClearingEntries.AsNoTracking()
            .Include(e => e.Payment)
                .ThenInclude(p => p!.Sale)
                    .ThenInclude(s => s!.Customer)
            .Include(e => e.StockLocation)
            .Where(e => e.Status == PaymentClearingStatus.Unsettled
                && e.Method == PaymentMethod.CashOnDelivery
                && (locationFilter == null || e.StockLocationId == locationFilter.Value)
                && (e.Payment == null || (!e.Payment.IsVoided && (e.Payment.SaleId == null || (!e.Payment.Sale!.IsDeleted && e.Payment.Sale.Status != SaleStatus.Voided)))))
            .OrderBy(e => e.BusinessDate)
            .ThenBy(e => e.Id)
            .Select(e => new ClearingSaleItemDto(
                e.Id,
                e.PaymentId,
                e.Payment != null ? e.Payment.SaleId : null,
                e.BusinessDate,
                e.Payment != null ? e.Payment.PaidAt : e.CreatedAt,
                e.StockLocationId ?? 0,
                e.StockLocation != null ? e.StockLocation.Name : "Store",
                e.Method,
                e.GrossAmount,
                today.DayNumber - e.BusinessDate.DayNumber)
            {
                SaleNumber = e.Payment != null && e.Payment.Sale != null ? e.Payment.Sale.ReceiptNumber : null,
                CustomerName = e.Payment != null && e.Payment.Sale != null && e.Payment.Sale.Customer != null ? e.Payment.Sale.Customer.Name : null,
                RequiresDelivery = true,
                DeliveryCourier = e.Payment != null && e.Payment.Sale != null ? e.Payment.Sale.DeliveryCourier : null,
                TrackingNumber = e.Payment != null && e.Payment.Sale != null ? e.Payment.Sale.TrackingNumber : null
            })
            .ToListAsync(ct);

        var payoutEntities = await db.PaymentPayouts.AsNoTracking()
            .Include(p => p.StockLocation)
            .Include(p => p.BankAccount)
            .Where(p => p.Method == PaymentMethod.CashOnDelivery
                && (locationFilter == null || p.StockLocationId == locationFilter.Value))
            .OrderByDescending(p => p.BusinessDate)
            .ThenByDescending(p => p.Id)
            .Take(50)
            .ToListAsync(ct);

        var userIds = payoutEntities.Select(p => p.CreatedByUserId).Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();
        var userNames = await db.Users.AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.UserName ?? "User", ct);

        var codPayoutHistory = payoutEntities.Select(p => new PayoutHistoryRowDto(
            p.Id,
            p.BusinessDate,
            p.SettledAt,
            p.StockLocationId,
            p.StockLocation?.Name ?? "Store",
            p.Method,
            p.GrossAmount,
            p.FeeAmount,
            p.GrossAmount > 0 ? Math.Round((p.FeeAmount / p.GrossAmount) * 100m, 2) : 0m,
            p.NetAmount,
            p.BankAccount?.Code ?? "MAIN",
            p.Reference,
            p.Notes,
            p.CreatedByUserId.HasValue && userNames.TryGetValue(p.CreatedByUserId.Value, out var uname) ? uname : "User")).ToList();

        var returnedBaseQuery = db.Sales.AsNoTracking()
            .Where(s => !s.IsDeleted
                && s.Status == SaleStatus.DeliveryReturned
                && (locationFilter == null || s.StockLocationId == locationFilter.Value));

        var returnedCount = await returnedBaseQuery.CountAsync(ct);
        var totalFinesCollected = await returnedBaseQuery.Select(s => (decimal?)s.DeliveryReturnFine).SumAsync(ct) ?? 0m;

        var returnedEntities = await returnedBaseQuery
            .Include(s => s.Customer)
            .Include(s => s.StockLocation)
            .Include(s => s.Payments)
            .OrderByDescending(s => s.DeliveryReturnedAt ?? s.UpdatedAt ?? s.SoldAt)
            .ThenByDescending(s => s.Id)
            .Take(100)
            .ToListAsync(ct);

        var returnedDeliveries = returnedEntities.Select(s => new ReturnedDeliveryRowDto(
            s.Id,
            s.ReceiptNumber,
            s.SoldAt,
            s.DeliveryReturnedAt ?? s.UpdatedAt ?? s.SoldAt,
            s.StockLocationId,
            s.StockLocation?.Name ?? "Store",
            s.Customer?.Name,
            s.Customer?.Phone,
            s.DeliveryCourier,
            s.TrackingNumber,
            s.TotalAmount,
            s.DeliveryCharge,
            s.Payments.Where(p => !p.IsVoided).Sum(p => p.Amount),
            s.DeliveryReturnRefund,
            s.DeliveryReturnCourierCost,
            s.DeliveryReturnFine,
            s.DeliveryReturnNotes)).ToList();

        var ageingSource = await db.PaymentClearingEntries.AsNoTracking()
            .Include(e => e.StockLocation)
            .Include(e => e.Payment).ThenInclude(p => p!.Sale)
            .Where(e => e.Status == PaymentClearingStatus.Unsettled
                && e.Method == PaymentMethod.CashOnDelivery
                && (e.Payment == null || (!e.Payment.IsVoided && (e.Payment.SaleId == null || (!e.Payment.Sale!.IsDeleted && e.Payment.Sale.Status != SaleStatus.Voided)))))
            .ToListAsync(ct);

        var ageingRows = ageingSource
            .GroupBy(e => new { LocationId = e.StockLocationId ?? 0, LocationName = e.StockLocation?.Name ?? "Store" })
            .Select(g =>
            {
                var under3 = g.Where(e => today.DayNumber - e.BusinessDate.DayNumber < 3).Sum(e => e.GrossAmount);
                var from3To7 = g.Where(e => today.DayNumber - e.BusinessDate.DayNumber >= 3 && today.DayNumber - e.BusinessDate.DayNumber <= 7).Sum(e => e.GrossAmount);
                var over7 = g.Where(e => today.DayNumber - e.BusinessDate.DayNumber > 7).Sum(e => e.GrossAmount);
                return new CodAgeingDto(g.Key.LocationId, g.Key.LocationName, under3, from3To7, over7, under3 + from3To7 + over7);
            })
            .OrderBy(a => a.LocationName)
            .ToList();

        var startMonth = new DateOnly(today.Year, today.Month, 1).AddMonths(-5);
        var trendPayouts = await db.PaymentPayouts.AsNoTracking()
            .Where(p => p.Method == PaymentMethod.CashOnDelivery && p.BusinessDate >= startMonth)
            .ToListAsync(ct);

        var feeTrends = trendPayouts
            .GroupBy(p => new DateOnly(p.BusinessDate.Year, p.BusinessDate.Month, 1))
            .Select(g =>
            {
                var gross = g.Sum(p => p.GrossAmount);
                var fee = g.Sum(p => p.FeeAmount);
                var pct = gross > 0 ? Math.Round((fee / gross) * 100m, 2) : 0m;
                return new MonthlyFeeAnalyticsDto(g.Key, PaymentMethod.CashOnDelivery, gross, fee, pct);
            })
            .OrderByDescending(f => f.Month)
            .ToList();

        var allDates = pendingDeliveries.Select(p => p.BusinessDate)
            .Concat(unsettledCodEntries.Select(e => e.BusinessDate))
            .ToList();
        var overduePending = pendingDeliveries.Where(p => p.DaysPending > 7).ToList();
        var overdueUnsettled = unsettledCodEntries.Where(e => e.DaysWaiting > 7).ToList();

        var summary = new DeliveryClearingSummaryDto(
            pendingDeliveries.Count,
            pendingDeliveries.Sum(p => p.OrderTotal),
            pendingDeliveries.Sum(p => p.PendingCodAmount),
            pendingDeliveries.Sum(p => p.AdvancePaid),
            unsettledCodEntries.Sum(e => e.GrossAmount),
            unsettledCodEntries.Count,
            allDates.Count > 0 ? allDates.Min() : null,
            overduePending.Count + overdueUnsettled.Count,
            overduePending.Sum(p => p.PendingCodAmount > 0 ? p.PendingCodAmount : p.OrderTotal) + overdueUnsettled.Sum(e => e.GrossAmount),
            returnedCount,
            totalFinesCollected);

        var canManage = await StoreAccess.HasPolicyAsync(db, actor, AppPolicies.ManagePaymentClearing, ct);

        return new DeliveryClearingPageData(
            summary,
            locations,
            pendingDeliveries,
            unsettledCodEntries,
            codPayoutHistory,
            returnedDeliveries,
            ageingRows,
            feeTrends,
            today,
            canManage);
    }

    public async Task<int> MarkDeliveredAsync(ClaimsPrincipal actor, MarkDeliveredInput input, CancellationToken ct = default)
    {
        return await StoreOperation.RunAsync<int>(async () =>
        {
            if (input.SaleId <= 0 || input.RequestId == Guid.Empty)
            {
                throw new ValidationException("Select a valid delivery order.");
            }

            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var actorId = await StoreAccess.RequireAsync(db, actor, AppPolicies.ManagePaymentClearing, ct);
            await EnsureEnabledAsync(db, configuration, ct);

            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

            var sale = await db.Sales
                .AsSplitQuery()
                .Include(s => s.Items)
                .Include(s => s.Payments)
                .SingleOrDefaultAsync(s => s.Id == input.SaleId, ct)
                ?? throw new ValidationException("Delivery order not found.");

            if (sale.IsDeleted)
            {
                throw new ValidationException("This order was deleted.");
            }
            if (sale.Status == SaleStatus.Completed && sale.DeliveredAt.HasValue)
            {
                return sale.Id;
            }
            if (sale.Status != SaleStatus.PendingDelivery)
            {
                throw new ValidationException("Only pending delivery orders can be marked as delivered.");
            }

            var deliveryDate = input.DeliveryDate ?? await AccountingCalendar.SelectedAsync(db, actorId, configuration, ct);
            await AccountingCalendar.EnsureOpenAsync(db, deliveryDate, ct, locationId: sale.StockLocationId);

            var deliveredAt = AccountingCalendar.At(deliveryDate, configuration);
            var now = DateTimeOffset.UtcNow;

            sale.Status = SaleStatus.Completed;
            sale.SoldAt = deliveredAt;
            sale.DeliveredAt = deliveredAt;
            sale.UpdatedAt = now;
            sale.UpdatedByUserId = actorId;
            sale.Revision++;

            CustomerBalance? balance = null;
            if (sale.CustomerId is not null)
            {
                var customerId = sale.CustomerId.Value;
                balance = await db.CustomerBalances.SingleOrDefaultAsync(b => b.CustomerId == customerId, ct);
                if (balance is null)
                {
                    balance = new CustomerBalance { CustomerId = customerId, OpenedAt = deliveredAt };
                    db.CustomerBalances.Add(balance);
                    balance.Entries.Add(new CustomerBalanceEntry
                    {
                        CustomerBalanceId = 0,
                        CustomerBalance = balance,
                        Type = BalanceEntryType.OpeningBalance,
                        OccurredAt = deliveredAt
                    });
                }

                balance.CurrentBalance += sale.TotalAmount;
                StoreAccess.Money(balance.CurrentBalance, "Customer balance", negative: true);
                balance.Entries.Add(new CustomerBalanceEntry
                {
                    CustomerBalanceId = balance.Id,
                    CustomerBalance = balance,
                    Type = BalanceEntryType.Invoice,
                    Amount = sale.TotalAmount,
                    BalanceAfter = balance.CurrentBalance,
                    Sale = sale,
                    OccurredAt = deliveredAt,
                    CreatedByUserId = actorId
                });

                foreach (var advancePayment in sale.Payments.Where(p => !p.IsVoided).OrderBy(p => p.Id))
                {
                    advancePayment.CustomerBalance = balance;
                    advancePayment.CustomerBalanceId = balance.Id;
                    balance.CurrentBalance -= advancePayment.Amount;
                    balance.Entries.Add(new CustomerBalanceEntry
                    {
                        CustomerBalanceId = balance.Id,
                        CustomerBalance = balance,
                        Type = BalanceEntryType.Payment,
                        Amount = -advancePayment.Amount,
                        BalanceAfter = balance.CurrentBalance,
                        Payment = advancePayment,
                        OccurredAt = deliveredAt,
                        Notes = $"Advance applied on delivery · {sale.ReceiptNumber}",
                        CreatedByUserId = actorId
                    });
                }
                balance.UpdatedAt = now;
                balance.UpdatedByUserId = actorId;
            }

            Payment? codPayment = null;
            if (sale.PendingCodAmount > 0)
            {
                codPayment = new Payment
                {
                    Sale = sale,
                    CustomerBalance = balance,
                    Amount = sale.PendingCodAmount,
                    TenderedAmount = sale.PendingCodAmount,
                    Method = PaymentMethod.CashOnDelivery,
                    Reference = $"SALE-COD-{sale.Id}-{input.RequestId:N}",
                    PaidAt = deliveredAt,
                    Notes = string.IsNullOrWhiteSpace(input.Notes) ? $"COD due on delivery · {sale.ReceiptNumber}" : input.Notes.Trim(),
                    CreatedByUserId = actorId
                };
                sale.Payments.Add(codPayment);
                db.Payments.Add(codPayment);

                await FinancialPosting.PostAsync(db, actorId, PaymentMethod.CashOnDelivery, sale.PendingCodAmount,
                    CashMovementKind.Sale, $"COD · {sale.ReceiptNumber}", deliveryDate, ct,
                    payment: codPayment, cashLocationId: sale.StockLocationId, occurredAt: deliveredAt);

                if (balance is not null)
                {
                    balance.CurrentBalance -= sale.PendingCodAmount;
                    balance.Entries.Add(new CustomerBalanceEntry
                    {
                        CustomerBalanceId = balance.Id,
                        CustomerBalance = balance,
                        Type = BalanceEntryType.Payment,
                        Amount = -sale.PendingCodAmount,
                        BalanceAfter = balance.CurrentBalance,
                        Payment = codPayment,
                        OccurredAt = deliveredAt,
                        CreatedByUserId = actorId
                    });
                }
            }

            await db.SaveChangesAsync(ct);

            if (input.SettleCodNow && codPayment is not null)
            {
                var codEntry = await db.PaymentClearingEntries
                    .SingleAsync(e => e.PaymentId == codPayment.Id && e.Status == PaymentClearingStatus.Unsettled, ct);

                var netAmount = input.CodNetAmount ?? sale.PendingCodAmount;
                StoreAccess.Money(netAmount, "COD net amount");
                if (netAmount > sale.PendingCodAmount)
                {
                    throw new ValidationException($"COD net received ({netAmount:N2}) cannot exceed COD amount ({sale.PendingCodAmount:N2}).");
                }
                var deducted = sale.PendingCodAmount - netAmount;
                var payoutInput = new RecordPayoutInput
                {
                    RequestId = Guid.NewGuid(),
                    StockLocationId = sale.StockLocationId,
                    Method = PaymentMethod.CashOnDelivery,
                    ClearingEntryIds = [codEntry.Id],
                    GrossAmount = sale.PendingCodAmount,
                    NetAmount = netAmount,
                    BankAccountId = input.BankAccountId ?? 0,
                    BusinessDate = deliveryDate,
                    Reference = input.Reference,
                    Notes = string.IsNullOrWhiteSpace(input.Notes) ? $"Delivered & settled COD · {sale.ReceiptNumber}" : input.Notes.Trim(),
                    EntryDeductions = deducted > 0 ? new Dictionary<int, decimal> { [codEntry.Id] = deducted } : null
                };
                await PaymentClearingService.SettleEntriesInTransactionAsync(db, configuration, actorId, payoutInput, isCod: true, ct);
            }

            await transaction.CommitAsync(ct);
            return sale.Id;
        }, ct);
    }

    public async Task<int> ReturnDeliveryAsync(ClaimsPrincipal actor, ReturnDeliveryInput input, CancellationToken ct = default)
    {
        return await StoreOperation.RunAsync<int>(async () =>
        {
            if (input.SaleId <= 0 || input.RequestId == Guid.Empty)
            {
                throw new ValidationException("Select a valid delivery order.");
            }
            StoreAccess.Money(input.RefundAmount, "Refund amount");
            StoreAccess.Money(input.CourierChargeExpense, "Courier delivery charge");
            StoreAccess.Money(input.CustomerFineAmount, "Customer cancellation fine");

            if (input.Notes?.Length > 500)
            {
                throw new ValidationException("Return notes must be up to 500 characters.");
            }

            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var actorId = await StoreAccess.RequireAsync(db, actor, AppPolicies.ManagePaymentClearing, ct);
            await EnsureEnabledAsync(db, configuration, ct);

            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

            var sale = await db.Sales
                .AsSplitQuery()
                .Include(s => s.Items)
                .Include(s => s.Payments)
                .SingleOrDefaultAsync(s => s.Id == input.SaleId, ct)
                ?? throw new ValidationException("Delivery order not found.");

            if (sale.IsDeleted)
            {
                throw new ValidationException("This order was deleted.");
            }
            var advancePaid = sale.Payments.Where(p => !p.IsVoided).Sum(p => p.Amount);
            var forfeitedAdvance = Math.Max(0m, advancePaid - input.RefundAmount);
            var totalFineIncome = input.CustomerFineAmount + forfeitedAdvance;

            if (sale.Status == SaleStatus.DeliveryReturned)
            {
                if (sale.DeliveryReturnRefund == input.RefundAmount
                    && sale.DeliveryReturnCourierCost == input.CourierChargeExpense
                    && sale.DeliveryReturnFine == totalFineIncome)
                {
                    return sale.Id;
                }
                throw new ValidationException("This delivery order has already been returned.");
            }
            if (sale.Status != SaleStatus.PendingDelivery)
            {
                throw new ValidationException("Only pending delivery orders can be marked as returned.");
            }

            if (input.RefundAmount > advancePaid)
            {
                throw new ValidationException($"Refund amount ({input.RefundAmount:N2}) cannot exceed advance collected ({advancePaid:N2}).");
            }

            var returnDate = input.ReturnDate ?? await AccountingCalendar.SelectedAsync(db, actorId, configuration, ct);
            await AccountingCalendar.EnsureOpenAsync(db, returnDate, ct, locationId: sale.StockLocationId);

            var occurredAt = AccountingCalendar.At(returnDate, configuration);
            var now = DateTimeOffset.UtcNow;
            var cleanNotes = string.IsNullOrWhiteSpace(input.Notes) ? "Delivery returned (undelivered)" : input.Notes.Trim();

            var productIds = sale.Items.Select(i => i.ProductId).Distinct().ToArray();
            var nonStockedIds = await db.Products.Where(p => productIds.Contains(p.Id) && p.IsNonStocked)
                .Select(p => p.Id)
                .ToArrayAsync(ct);

            var balances = await db.InventoryBalances
                .Where(b => b.StockLocationId == sale.StockLocationId && productIds.Contains(b.ProductId))
                .ToDictionaryAsync(b => b.ProductId, ct);

            foreach (var item in sale.Items.Where(i => !nonStockedIds.Contains(i.ProductId)))
            {
                if (!balances.TryGetValue(item.ProductId, out var invBalance))
                {
                    invBalance = new InventoryBalance
                    {
                        ProductId = item.ProductId,
                        StockLocationId = sale.StockLocationId,
                        QuantityOnHand = 0m,
                        CreatedByUserId = actorId
                    };
                    db.InventoryBalances.Add(invBalance);
                    balances.Add(item.ProductId, invBalance);
                }

                invBalance.QuantityOnHand += item.Quantity;
                invBalance.UpdatedAt = now;
                invBalance.UpdatedByUserId = actorId;

                db.InventoryMovements.Add(new InventoryMovement
                {
                    ProductId = item.ProductId,
                    StockLocationId = sale.StockLocationId,
                    SaleItem = item,
                    Type = InventoryMovementType.TransactionReversal,
                    Quantity = item.Quantity,
                    UnitCost = item.UnitCost,
                    OccurredAt = occurredAt,
                    Notes = $"Delivery return · {sale.ReceiptNumber}: {cleanNotes}",
                    CreatedByUserId = actorId
                });
            }

            if (input.RefundAmount > 0)
            {
                await FinancialPosting.PostAsync(db, actorId, PaymentMethod.BankTransfer, -input.RefundAmount,
                    CashMovementKind.Sale, $"Delivery return refund · {sale.ReceiptNumber}", returnDate, ct,
                    cashLocationId: sale.StockLocationId, periodValidated: true, occurredAt: occurredAt);
            }

            if (input.CourierChargeExpense > 0)
            {
                var courierCategory = await PaymentClearingService.EnsureExpenseCategoryAsync(db, CourierExpenseCategoryName, ct);
                var expenseNotes = $"Delivery return courier charge · {sale.ReceiptNumber}: {cleanNotes}";
                if (expenseNotes.Length > 2000)
                {
                    expenseNotes = expenseNotes[..2000];
                }
                var courierExpense = new Expense
                {
                    RequestId = Guid.NewGuid(),
                    StockLocationId = sale.StockLocationId,
                    CategoryDefinitionId = courierCategory.Id,
                    Amount = input.CourierChargeExpense,
                    Method = PaymentMethod.BankTransfer,
                    OccurredAt = occurredAt,
                    ReceiptReference = input.Reference?.Trim(),
                    Notes = expenseNotes,
                    CreatedByUserId = actorId
                };
                db.Expenses.Add(courierExpense);
                await FinancialPosting.PostAsync(db, actorId, PaymentMethod.BankTransfer, -input.CourierChargeExpense,
                    CashMovementKind.Expense, expenseNotes, returnDate, ct,
                    expense: courierExpense, cashLocationId: sale.StockLocationId, periodValidated: true, occurredAt: occurredAt);
            }

            if (input.CustomerFineAmount > 0)
            {
                await FinancialPosting.PostAsync(db, actorId, PaymentMethod.BankTransfer, input.CustomerFineAmount,
                    CashMovementKind.CashIn, $"Delivery cancellation fine · {sale.ReceiptNumber}", returnDate, ct,
                    cashLocationId: sale.StockLocationId, periodValidated: true, occurredAt: occurredAt);
            }

            sale.Status = SaleStatus.DeliveryReturned;
            sale.DeliveryReturnRefund = input.RefundAmount;
            sale.DeliveryReturnCourierCost = input.CourierChargeExpense;
            sale.DeliveryReturnFine = totalFineIncome;
            sale.DeliveryReturnedAt = occurredAt;
            sale.DeliveryReturnNotes = cleanNotes;
            sale.UpdatedAt = now;
            sale.UpdatedByUserId = actorId;
            sale.Revision++;

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return sale.Id;
        }, ct);
    }

    public async Task<int> RecordCodPayoutAsync(ClaimsPrincipal actor, RecordPayoutInput input, CancellationToken ct = default)
    {
        return await StoreOperation.RunAsync<int>(async () =>
        {
            if (input.Method != PaymentMethod.CashOnDelivery)
            {
                throw new ValidationException("COD clearing only settles Cash on Delivery payouts.");
            }
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var actorId = await StoreAccess.RequireAsync(db, actor, AppPolicies.ManagePaymentClearing, ct);
            await EnsureEnabledAsync(db, configuration, ct);

            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            var payoutId = await PaymentClearingService.SettleEntriesInTransactionAsync(db, configuration, actorId, input, isCod: true, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return payoutId;
        }, ct);
    }

    public async Task<DeliveryMarginReportDto> GetDeliveryMarginReportAsync(
        ClaimsPrincipal actor, DateOnly? startDate = null, DateOnly? endDate = null,
        int? locationId = null, string? courier = null, CancellationToken ct = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await PaymentClearingService.RequireClearingAccessAsync(db, actor, ct);
        await EnsureEnabledAsync(db, configuration, ct);

        var today = AccountingCalendar.Today(configuration);
        var start = startDate ?? new DateOnly(today.Year, today.Month, 1);
        var end = endDate ?? today;
        if (end < start)
        {
            (start, end) = (end, start);
        }

        var zone = AccountingCalendar.Zone(configuration);
        var fromUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(start.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), zone), TimeSpan.Zero);
        var throughUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(end.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), zone), TimeSpan.Zero);

        var courierFilter = string.IsNullOrWhiteSpace(courier) ? null : courier.Trim();

        var settledEntries = await db.PaymentClearingEntries.AsNoTracking()
            .Include(e => e.Payout)
            .Include(e => e.StockLocation)
            .Include(e => e.Payment)
                .ThenInclude(p => p!.Sale)
                    .ThenInclude(s => s!.Customer)
            .Where(e => e.Method == PaymentMethod.CashOnDelivery
                && e.Status == PaymentClearingStatus.Settled
                && e.Payout != null
                && e.Payout.BusinessDate >= start
                && e.Payout.BusinessDate <= end
                && (locationId == null || locationId == 0 || e.StockLocationId == locationId.Value)
                && e.Payment != null
                && !e.Payment.IsVoided
                && e.Payment.Sale != null
                && !e.Payment.Sale.IsDeleted
                && e.Payment.Sale.Status != SaleStatus.Voided
                && e.Payment.Sale.RequiresDelivery)
            .OrderByDescending(e => e.Payout!.BusinessDate)
            .ThenByDescending(e => e.Id)
            .ToListAsync(ct);

        if (courierFilter is not null)
        {
            settledEntries = settledEntries
                .Where(e => string.Equals(e.Payment!.Sale!.DeliveryCourier?.Trim(), courierFilter, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var orders = new List<DeliveryMarginOrderDto>(settledEntries.Count);
        foreach (var entry in settledEntries)
        {
            var sale = entry.Payment!.Sale!;
            var payout = entry.Payout!;
            var paidViaExpense = payout.FeeAmount <= 0m;
            decimal? actualCost = null;
            decimal? margin = null;
            var isProportional = false;

            if (!paidViaExpense)
            {
                if (entry.DeductedAmount.HasValue)
                {
                    actualCost = entry.DeductedAmount.Value;
                }
                else
                {
                    actualCost = payout.GrossAmount > 0m
                        ? Math.Round(payout.FeeAmount * (entry.GrossAmount / payout.GrossAmount), 2, MidpointRounding.AwayFromZero)
                        : 0m;
                    isProportional = true;
                }
                margin = sale.DeliveryCharge - actualCost.Value;
            }

            orders.Add(new DeliveryMarginOrderDto(
                entry.Id,
                sale.Id,
                sale.ReceiptNumber,
                entry.BusinessDate,
                payout.BusinessDate,
                entry.StockLocation?.Name ?? "Store",
                sale.Customer?.Name,
                sale.DeliveryCourier,
                sale.TrackingNumber,
                entry.GrossAmount,
                sale.DeliveryCharge,
                actualCost,
                margin,
                paidViaExpense,
                isProportional));
        }

        var prepaidSales = await db.Sales.AsNoTracking()
            .Include(s => s.StockLocation)
            .Include(s => s.Customer)
            .Where(s => !s.IsDeleted
                && s.Status == SaleStatus.Completed
                && s.RequiresDelivery
                && s.SoldAt >= fromUtc
                && s.SoldAt < throughUtc
                && (locationId == null || locationId == 0 || s.StockLocationId == locationId.Value)
                && !db.PaymentClearingEntries.Any(e =>
                    e.Method == PaymentMethod.CashOnDelivery
                    && e.Payment != null
                    && !e.Payment.IsVoided
                    && e.Payment.SaleId == s.Id))
            .OrderByDescending(s => s.SoldAt)
            .ThenByDescending(s => s.Id)
            .ToListAsync(ct);

        if (courierFilter is not null)
        {
            prepaidSales = prepaidSales
                .Where(s => string.Equals(s.DeliveryCourier?.Trim(), courierFilter, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        foreach (var sale in prepaidSales)
        {
            var soldLocalDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(sale.SoldAt, zone).DateTime);
            orders.Add(new DeliveryMarginOrderDto(
                0,
                sale.Id,
                sale.ReceiptNumber,
                soldLocalDate,
                soldLocalDate,
                sale.StockLocation?.Name ?? "Store",
                sale.Customer?.Name,
                sale.DeliveryCourier,
                sale.TrackingNumber,
                0m,
                sale.DeliveryCharge,
                null,
                null,
                true,
                false));
        }

        orders = orders
            .OrderByDescending(o => o.SettledDate)
            .ThenByDescending(o => o.SaleId)
            .ToList();

        var byCourier = orders
            .GroupBy(o => string.IsNullOrWhiteSpace(o.DeliveryCourier) ? "Unspecified" : o.DeliveryCourier.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var deducted = g.Where(o => !o.PaidViaCourierExpense).ToList();
                return new DeliveryMarginCourierSummaryDto(
                    g.First().DeliveryCourier is { Length: > 0 } c ? c.Trim() : "Unspecified",
                    g.Count(),
                    deducted.Count,
                    g.Sum(o => o.CodAmount),
                    deducted.Sum(o => o.DeliveryCharged),
                    deducted.Sum(o => o.ActualDeliveryCost ?? 0m),
                    deducted.Sum(o => o.Margin ?? 0m));
            })
            .OrderByDescending(c => c.TotalCodAmount)
            .ToList();

        var byMonth = orders
            .GroupBy(o => new DateOnly(o.SettledDate.Year, o.SettledDate.Month, 1))
            .Select(g =>
            {
                var deducted = g.Where(o => !o.PaidViaCourierExpense).ToList();
                return new DeliveryMarginMonthSummaryDto(
                    g.Key,
                    g.Count(),
                    deducted.Count,
                    g.Sum(o => o.CodAmount),
                    deducted.Sum(o => o.DeliveryCharged),
                    deducted.Sum(o => o.ActualDeliveryCost ?? 0m),
                    deducted.Sum(o => o.Margin ?? 0m));
            })
            .OrderByDescending(m => m.Month)
            .ToList();

        var courierCategoryId = await db.ExpenseCategories.AsNoTracking()
            .Where(c => c.Name == CourierExpenseCategoryName)
            .Select(c => (int?)c.Id)
            .FirstOrDefaultAsync(ct);

        var totalCourierExpense = courierCategoryId.HasValue
            ? (await db.Expenses.AsNoTracking()
                .Where(ex => !ex.IsVoided
                    && ex.CategoryDefinitionId == courierCategoryId.Value
                    && ex.OccurredAt >= fromUtc
                    && ex.OccurredAt < throughUtc
                    && (locationId == null || locationId == 0 || ex.StockLocationId == locationId.Value))
                .Select(ex => (decimal?)ex.Amount)
                .SumAsync(ct) ?? 0m)
            : 0m;

        var returnedInRange = await db.Sales.AsNoTracking()
            .Where(s => !s.IsDeleted
                && s.Status == SaleStatus.DeliveryReturned
                && (s.DeliveryReturnedAt ?? s.SoldAt) >= fromUtc
                && (s.DeliveryReturnedAt ?? s.SoldAt) < throughUtc
                && (locationId == null || locationId == 0 || s.StockLocationId == locationId.Value))
            .Select(s => new { s.DeliveryCourier, s.DeliveryReturnFine, s.DeliveryReturnCourierCost })
            .ToListAsync(ct);

        if (courierFilter is not null)
        {
            returnedInRange = returnedInRange
                .Where(r => string.Equals(r.DeliveryCourier?.Trim(), courierFilter, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var deductedOrders = orders.Where(o => !o.PaidViaCourierExpense).ToList();
        return new DeliveryMarginReportDto(
            start,
            end,
            locationId is > 0 ? locationId : null,
            orders,
            byCourier,
            byMonth,
            deductedOrders.Sum(o => o.DeliveryCharged),
            deductedOrders.Sum(o => o.ActualDeliveryCost ?? 0m),
            deductedOrders.Sum(o => o.Margin ?? 0m),
            totalCourierExpense)
        {
            TotalDeliveryFines = returnedInRange.Sum(r => r.DeliveryReturnFine),
            TotalCourierReturnExpense = returnedInRange.Sum(r => r.DeliveryReturnCourierCost),
            ReturnedOrderCount = returnedInRange.Count,
            TotalDeliveryChargedAllOrders = orders.Sum(o => o.DeliveryCharged)
        };
    }

    private static async Task EnsureEnabledAsync(AppDbContext db, IConfiguration? configuration, CancellationToken ct)
    {
        var settings = await AppSettingsService.ReadAsync(db, configuration, ct);
        if (!settings.OnlineDeliveryEnabled)
        {
            throw new ValidationException("Online delivery and COD is currently disabled in app settings.");
        }
    }
}
