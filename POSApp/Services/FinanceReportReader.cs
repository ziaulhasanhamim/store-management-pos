using Microsoft.EntityFrameworkCore;
using POSApp.Client.DTOs;
using POSApp.Persistence;

namespace POSApp.Services;

internal static class FinanceReportReader
{
    public static async Task<FinanceReportActivity> ReadAsync(AppDbContext db, IConfiguration configuration,
        DateOnly first, DateOnly last, int? locationId, bool includeDelivery, CancellationToken ct)
    {
        var from = AccountingCalendar.At(first, TimeOnly.MinValue, configuration);
        var through = AccountingCalendar.At(last.AddDays(1), TimeOnly.MinValue, configuration);
        DateOnly Date(DateTimeOffset at) => DateOnly.FromDateTime(at.ToBusinessTime(configuration).DateTime);

        var updates = await StockMovements(db, from, through, locationId)
            .OrderByDescending(move => move.OccurredAt).ThenByDescending(move => move.Id)
            .Select(move => new
            {
                move.OccurredAt, Location = move.StockLocation!.Name,
                Product = move.StockTakeItem != null ? move.StockTakeItem.ProductName
                    : move.StockAdjustmentItem != null ? move.StockAdjustmentItem.ProductName : move.Product!.Name,
                Unit = move.StockTakeItem != null ? move.StockTakeItem.Unit
                    : move.StockAdjustmentItem != null ? move.StockAdjustmentItem.Unit : move.Product!.Unit,
                move.Quantity, move.UnitCost, move.Notes,
                Take = move.StockTakeItem == null ? (int?)null : move.StockTakeItem.StockTakeId
            }).ToArrayAsync(ct);
        var stock = updates.Select(move => new FinanceStockMovement(Date(move.OccurredAt), move.Location, move.Product,
            move.Unit, move.Take != null ? (move.Quantity < 0 ? "Stocktake shortage" : "Stocktake overage")
                : move.Quantity < 0 ? ReportService.DetermineReason(false, move.Notes) : "Stock adjustment gain",
            move.Quantity, move.UnitCost, move.Take, move.Notes)).ToArray();

        var takes = await db.StockTakes.AsNoTracking().Where(take => !take.IsVoided && take.CompletedAt != null
                && take.BusinessDate >= first && take.BusinessDate <= last
                && (locationId == null || take.StockLocationId == locationId))
            .OrderByDescending(take => take.BusinessDate).ThenByDescending(take => take.Id)
            .Select(take => new FinanceStocktake(take.Id, take.BusinessDate, take.StockLocation!.Name, take.Reason,
                take.Items.Count(item => item.IsIncluded && item.CountedQuantity != null))).ToArrayAsync(ct);
        var transfers = await db.StockTransfers.AsNoTracking()
            .Where(transfer => !transfer.IsVoided && transfer.OccurredAt >= from && transfer.OccurredAt < through
                && (locationId == null || transfer.SourceLocationId == locationId || transfer.DestinationLocationId == locationId))
            .OrderByDescending(transfer => transfer.OccurredAt).ThenByDescending(transfer => transfer.Id)
            .Select(transfer => new
            {
                transfer.OccurredAt, From = transfer.SourceLocation!.Name, To = transfer.DestinationLocation!.Name,
                Items = transfer.Items.Count, Value = transfer.Items.Sum(item => item.Quantity * item.UnitCost), transfer.Notes
            }).ToArrayAsync(ct);
        var counts = await db.CashCounts.AsNoTracking().Where(count => !count.IsDeleted && count.CountedAt >= from
                && count.CountedAt < through && (locationId == null || count.StockLocationId == locationId))
            .OrderByDescending(count => count.CountedAt).ThenByDescending(count => count.Id)
            .Select(count => new FinanceCashCount(count.BusinessDate, count.StockLocation!.Name, count.ExpectedCash,
                count.CountedCash, count.AcceptedVariance, count.Status, count.Notes)).ToArrayAsync(ct);
        var variances = await FinancePaymentReader.CashVariancesAsync(db, from, through, locationId, ct);
        var expenses = await db.Expenses.AsNoTracking().Where(expense => !expense.IsVoided
                && expense.OccurredAt >= from && expense.OccurredAt < through
                && (locationId == null || expense.StockLocationId == locationId))
            .OrderByDescending(expense => expense.OccurredAt).ThenByDescending(expense => expense.Id)
            .Select(expense => new
            {
                expense.OccurredAt, expense.Category, CategoryName = expense.CategoryDefinition == null ? null : expense.CategoryDefinition.Name,
                Location = expense.StockLocation == null ? "Business-wide" : expense.StockLocation.Name,
                expense.Method, expense.Amount, expense.Notes,
                IsCodFee = includeDelivery && expense.CategoryDefinition != null
                    && expense.CategoryDefinition.Name == DeliveryClearingService.CourierExpenseCategoryName
                    && db.PaymentPayouts.Any(payout => payout.ExpenseId == expense.Id && payout.Method == PaymentMethod.CashOnDelivery)
            }).ToArrayAsync(ct);
        var cash = await db.CashMovements.AsNoTracking().Where(move => move.OccurredAt >= from && move.OccurredAt < through
                && (locationId == null || move.CashDrawer!.StockLocationId == locationId
                    || (move.CashSession != null && move.CashSession.StockLocationId == locationId)))
            .GroupBy(move => move.Kind).Select(group => new
            {
                Kind = group.Key,
                In = group.Sum(move => move.Amount > 0 ? move.Amount : 0),
                Out = group.Sum(move => move.Amount < 0 ? -move.Amount : 0)
            }).ToArrayAsync(ct);
        var bank = await db.BankMovements.AsNoTracking().Where(move => move.OccurredAt >= from && move.OccurredAt < through
                && move.Kind != CashMovementKind.OpeningBalance && move.BankAccount!.Code == "MAIN")
            .GroupBy(move => move.Kind).Select(group => new
            {
                Kind = group.Key,
                In = group.Sum(move => move.Amount > 0 ? move.Amount : 0),
                Out = group.Sum(move => move.Amount < 0 ? -move.Amount : 0)
            }).ToArrayAsync(ct);

        // Like the balance summary, these figures are reconstructed from the ledger as of
        // each boundary. Later collections and payments must not change a closed period.
        var suppliers = await db.SupplierBalances.AsNoTracking().Where(balance => balance.OpenedAt == null || balance.OpenedAt < through)
            .Select(balance => new FinancePartyBalance(balance.SupplierId, balance.Supplier!.Name, true,
                balance.OpenedAt >= from ? 0m : balance.CurrentBalance
                    - (balance.Entries.Where(entry => entry.OccurredAt >= from).Sum(entry => (decimal?)entry.Amount) ?? 0m),
                balance.CurrentBalance - (balance.Entries.Where(entry => entry.OccurredAt >= through)
                    .Sum(entry => (decimal?)entry.Amount) ?? 0m))).ToArrayAsync(ct);
        var customers = await db.CustomerBalances.AsNoTracking().Where(balance => balance.OpenedAt == null || balance.OpenedAt < through)
            .Select(balance => new FinancePartyBalance(balance.CustomerId, balance.Customer!.Name, false,
                balance.OpenedAt >= from ? 0m : balance.CurrentBalance
                    - (balance.Entries.Where(entry => entry.OccurredAt >= from).Sum(entry => (decimal?)entry.Amount) ?? 0m),
                balance.CurrentBalance - (balance.Entries.Where(entry => entry.OccurredAt >= through)
                    .Sum(entry => (decimal?)entry.Amount) ?? 0m))).ToArrayAsync(ct);

        var delivery = includeDelivery
            ? await ReadDeliveriesAsync(db, configuration, from, through, locationId, expenses
                .Where(expense => expense.CategoryName == DeliveryClearingService.CourierExpenseCategoryName)
                .Select(expense => new FinanceDeliveryExpense(Date(expense.OccurredAt), expense.Location,
                    expense.IsCodFee ? "COD payout deductions" : expense.Notes.StartsWith("Delivery return courier charge", StringComparison.Ordinal)
                        ? "Return courier fees" : "Other courier bills", expense.Amount, expense.Notes)).ToArray(), ct)
            : null;

        return new FinanceReportActivity
        {
            StockMovements = stock,
            Delivery = delivery,
            Stocktakes = takes,
            StockTransfers = transfers.Select(row => new FinanceStockTransfer(Date(row.OccurredAt), row.From, row.To, row.Items, row.Value, row.Notes)).ToArray(),
            CashCounts = counts,
            CashVariances = variances.Where(row => row.Amount != 0).OrderByDescending(row => row.At)
                .Select(row => new FinanceRecognizedCashVariance(Date(row.At), row.Location, row.Source, row.Amount)).ToArray(),
            PartyBalances = suppliers.Concat(customers).Where(row => row.Opening != 0m || row.Closing != 0m)
                .OrderBy(row => row.Name).ToArray(),
            Expenses = expenses.Select(expense => new FinanceExpenseLine(Date(expense.OccurredAt), expense.CategoryName ?? expense.Category.ToString(),
                expense.Location, expense.Method, expense.Amount, expense.Notes)).ToArray(),
            MoneyFlows = cash.OrderBy(row => row.Kind).Select(row => new FinanceMoneyFlow("Drawer cash", Label(row.Kind), row.In, row.Out))
                .Concat(bank.OrderBy(row => row.Kind).Select(row => new FinanceMoneyFlow("Bank / digital (business-wide)", Label(row.Kind), row.In, row.Out)))
                .ToArray()
        };
    }

    private static async Task<FinanceDeliveryActivity> ReadDeliveriesAsync(AppDbContext db, IConfiguration configuration,
        DateTimeOffset from, DateTimeOffset through, int? locationId, IReadOnlyList<FinanceDeliveryExpense> costs, CancellationToken ct)
    {
        var sales = db.Sales.AsNoTracking().Where(sale => !sale.IsDeleted
            && (sale.RequiresDelivery || (sale.OriginalSale != null && sale.OriginalSale.RequiresDelivery))
            && (locationId == null || sale.StockLocationId == locationId));
        var delivered = await sales.Where(sale => sale.Status == SaleStatus.Completed && sale.SoldAt >= from && sale.SoldAt < through)
            .Select(sale => new
            {
                sale.Id, sale.ReceiptNumber, sale.SoldAt, Location = sale.StockLocation!.Name,
                Courier = sale.DeliveryCourier ?? (sale.OriginalSale == null ? null : sale.OriginalSale.DeliveryCourier),
                sale.TotalAmount, sale.DeliveryCharge,
                ProductReturn = sale.OriginalSaleId != null && sale.Items.Any(line => line.Quantity < 0),
                Refund = -sale.Payments.Where(payment => !payment.IsVoided && payment.Amount < 0).Sum(payment => payment.Amount),
                Costs = sale.Items.Select(line => line.Quantity * line.UnitCost).ToArray()
            }).ToArrayAsync(ct);
        var returned = await sales.Where(sale => sale.Status == SaleStatus.DeliveryReturned
                && (sale.DeliveryReturnedAt ?? sale.SoldAt) >= from && (sale.DeliveryReturnedAt ?? sale.SoldAt) < through)
            .Select(sale => new
            {
                sale.Id, sale.ReceiptNumber, Date = sale.DeliveryReturnedAt ?? sale.SoldAt, Location = sale.StockLocation!.Name,
                sale.DeliveryCourier, sale.DeliveryReturnFine, sale.DeliveryReturnRefund
            }).ToArrayAsync(ct);

        DateOnly Date(DateTimeOffset at) => DateOnly.FromDateTime(at.ToBusinessTime(configuration).DateTime);
        var orders = delivered.Select(sale => new FinanceDeliveryOrder(Date(sale.SoldAt), sale.Id, sale.ReceiptNumber,
                sale.Location, sale.Courier, Calculations.SaleRevenue.ProductAmount(sale.TotalAmount, sale.DeliveryCharge),
                sale.Costs.Sum(cost => decimal.Round(cost, 2, MidpointRounding.AwayFromZero)), sale.DeliveryCharge,
                0m, sale.Refund, false, sale.ProductReturn))
            .Concat(returned.Select(sale => new FinanceDeliveryOrder(Date(sale.Date), sale.Id, sale.ReceiptNumber,
                sale.Location, sale.DeliveryCourier, 0m, 0m, 0m, sale.DeliveryReturnFine, sale.DeliveryReturnRefund, true)))
            .OrderByDescending(order => order.Date).ThenByDescending(order => order.Id).ToArray();
        return new(orders, costs);
    }

    internal static async Task<(decimal Opening, decimal Closing)> BankBalancesAsync(AppDbContext db, DateOnly first,
        DateOnly last, DateTimeOffset from, DateTimeOffset through, CancellationToken ct)
    {
        var bank = await db.BankAccounts.AsNoTracking().SingleOrDefaultAsync(account => account.Code == "MAIN", ct);
        if (bank is null)
        {
            return (0m, 0m);
        }

        var movements = db.BankMovements.AsNoTracking()
            .Where(move => move.BankAccountId == bank.Id && move.Kind != CashMovementKind.OpeningBalance);
        var sums = await movements
            .GroupBy(_ => 1)
            .Select(g => new
            {
                All = g.Sum(move => (decimal?)move.Amount) ?? 0m,
                BeforeFrom = g.Where(move => move.OccurredAt < from).Sum(move => (decimal?)move.Amount) ?? 0m,
                BeforeThrough = g.Where(move => move.OccurredAt < through).Sum(move => (decimal?)move.Amount) ?? 0m
            })
            .SingleOrDefaultAsync(ct);
        var initial = bank.OpeningBalance != 0 ? bank.OpeningBalance
            : bank.CurrentBalance - (sums?.All ?? 0m);
        var opening = (bank.OpeningDate == null || bank.OpeningDate <= first ? initial : 0m)
            + (sums?.BeforeFrom ?? 0m);
        var closing = (bank.OpeningDate == null || bank.OpeningDate <= last ? initial : 0m)
            + (sums?.BeforeThrough ?? 0m);
        return (opening, closing);
    }

    internal static IQueryable<InventoryMovement> StockMovements(AppDbContext db, DateTimeOffset from,
        DateTimeOffset through, int? locationId) => db.InventoryMovements.AsNoTracking()
        .Where(move => (move.StockTakeItemId != null || move.StockAdjustmentItemId != null || move.Type == InventoryMovementType.Adjustment)
            && (move.StockAdjustmentItem == null || !move.StockAdjustmentItem.StockAdjustment!.IsVoided)
            && (move.StockTakeItem == null || !move.StockTakeItem.StockTake!.IsVoided)
            && move.OccurredAt >= from && move.OccurredAt < through
            && (locationId == null || move.StockLocationId == locationId));

    private static string Label(CashMovementKind kind) => kind switch
    {
        CashMovementKind.Sale => "Sales and customer collections",
        CashMovementKind.SupplierPayment => "Supplier payments",
        CashMovementKind.CashIn => "Cash added",
        CashMovementKind.Payout => "Payment clearing payouts",
        CashMovementKind.OpeningBalance => "Opening balances",
        CashMovementKind.Transfer => "Transfers",
        CashMovementKind.DebtBorrowing => "Loan proceeds",
        CashMovementKind.DebtRepayment => "Loan repayments",
        CashMovementKind.OwnerContribution => "Owner contributions",
        CashMovementKind.OwnerWithdrawal => "Owner withdrawals",
        CashMovementKind.Variance => "Cash count adjustments",
        _ => kind.ToString()
    };
}
