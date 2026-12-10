using Microsoft.EntityFrameworkCore;
using POSApp.Persistence;

namespace POSApp.Services;

internal static class MonthlyFinanceBuilder
{
    public const int AssetCalculationVersion = 2;

    public static async Task<MonthlyFinanceDetails> BuildAsync(
        AppDbContext db, IConfiguration configuration, ClosingTotals totals, CancellationToken ct, int? locationId = null, bool includeDelivery = true)
    {
        var zone = AccountingCalendar.Zone(configuration);
        DateTimeOffset Utc(DateOnly date) => new(TimeZoneInfo.ConvertTimeToUtc(
            date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), zone), TimeSpan.Zero);
        DateOnly Date(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
        var from = Utc(totals.Start);
        var through = Utc(totals.End.AddDays(1));
        var sales = await db.Sales.AsNoTracking().Where(sale => !sale.IsDeleted && sale.Status == SaleStatus.Completed
                && sale.SoldAt >= from && sale.SoldAt < through
                && (locationId == null || sale.StockLocationId == locationId.Value))
            .Select(sale => new { sale.Id, sale.SoldAt, sale.TotalAmount, sale.DeliveryCharge }).ToArrayAsync(ct);
        var returnedFines = includeDelivery
            ? await db.Sales.AsNoTracking()
                .Where(sale => !sale.IsDeleted && sale.Status == SaleStatus.DeliveryReturned
                    && sale.DeliveryReturnFine > 0
                    && (sale.DeliveryReturnedAt ?? sale.SoldAt) >= from && (sale.DeliveryReturnedAt ?? sale.SoldAt) < through
                    && (locationId == null || sale.StockLocationId == locationId.Value))
                .Select(sale => new { At = sale.DeliveryReturnedAt ?? sale.SoldAt, sale.DeliveryReturnFine })
                .ToArrayAsync(ct)
            : [];
        var dailyFines = returnedFines.GroupBy(sale => Date(sale.At))
            .ToDictionary(group => group.Key, group => group.Sum(sale => sale.DeliveryReturnFine));
        var lines = await db.SaleItems.AsNoTracking().Where(item => !item.Sale!.IsDeleted && item.Sale.Status == SaleStatus.Completed
                && item.Sale.SoldAt >= from && item.Sale.SoldAt < through
                && (locationId == null || item.Sale.StockLocationId == locationId.Value))
            .Select(item => new { item.SaleId, item.UnitCost, item.Quantity }).ToArrayAsync(ct);
        var expenses = await db.Expenses.AsNoTracking()
            .Where(expense => !expense.IsVoided && expense.OccurredAt >= from && expense.OccurredAt < through
                && (locationId == null || expense.StockLocationId == locationId.Value))
            .Select(expense => new
            {
                expense.OccurredAt,
                expense.Category,
                expense.CategoryDefinitionId,
                Name = expense.CategoryDefinition == null ? null : expense.CategoryDefinition.Name,
                expense.Amount
            }).ToArrayAsync(ct);
        var payroll = await db.PayrollEntries.AsNoTracking().Where(entry => !entry.IsVoided && entry.OccurredAt >= from && entry.OccurredAt < through)
            .Select(entry => new
            {
                entry.StaffAccount!.EmployeeId,
                Name = entry.StaffAccount.Employee!.Name,
                entry.OccurredAt,
                entry.Kind,
                entry.PaidAmount,
                entry.AdvanceCreated
            }).ToArrayAsync(ct);
        var salaries = await db.MonthlySalaries.Where(salary => salary.Month == totals.Start)
            .Select(salary => new { salary.EmployeeId, salary.Amount }).ToArrayAsync(ct);
        var costs = lines.GroupBy(line => line.SaleId).ToDictionary(group => group.Key,
            group => group.Sum(line => decimal.Round(line.UnitCost * line.Quantity, 2, MidpointRounding.AwayFromZero)));
        var byDay = sales.GroupBy(sale => Date(sale.SoldAt)).ToDictionary(group => group.Key,
            group => (
                Sales: group.Sum(sale => Calculations.SaleRevenue.ProductAmount(sale.TotalAmount, sale.DeliveryCharge)),
                Delivery: group.Sum(sale => Calculations.SaleRevenue.DeliveryAmount(sale.DeliveryCharge)),
                Cogs: group.Sum(sale => costs.GetValueOrDefault(sale.Id))));
        var adjustments = await db.InventoryMovements.AsNoTracking()
            .Where(move => (move.StockTakeItemId != null || move.StockAdjustmentItemId != null || move.Type == InventoryMovementType.Adjustment)
                && (move.StockAdjustmentItem == null || !move.StockAdjustmentItem.StockAdjustment!.IsVoided)
                && (move.StockTakeItem == null || !move.StockTakeItem.StockTake!.IsVoided)
                && move.OccurredAt >= from && move.OccurredAt < through
                && (locationId == null || move.StockLocationId == locationId.Value))
            .Select(move => new { move.OccurredAt, move.Quantity, move.UnitCost }).ToArrayAsync(ct);
        var dailyVariance = adjustments.GroupBy(move => Date(move.OccurredAt))
            .ToDictionary(group => group.Key, group => group.Sum(move =>
                decimal.Round(move.Quantity * move.UnitCost, 2, MidpointRounding.AwayFromZero)));
        var dailyExpense = expenses.GroupBy(expense => Date(expense.OccurredAt)).ToDictionary(group => group.Key, group => group.Sum(expense => expense.Amount));
        var dailyPayroll = payroll.GroupBy(entry => Date(entry.OccurredAt)).ToDictionary(group => group.Key, group => group.Sum(entry => entry.PaidAmount));

        var cashSupplierPayments = await db.CashMovements.AsNoTracking()
            .Where(move => move.OccurredAt >= from && move.OccurredAt < through
                && move.Kind == CashMovementKind.SupplierPayment
                && move.CashTransferId == null
                && move.ReversesMovementId == null
                && !db.CashMovements.Any(reverse => reverse.ReversesMovementId == move.Id)
                && (locationId == null || (move.CashDrawer != null && move.CashDrawer.StockLocationId == locationId.Value) || (move.CashSession != null && move.CashSession.StockLocationId == locationId.Value)))
            .Select(move => new { move.OccurredAt, SupplierId = move.SupplierPayment == null ? (int?)null : move.SupplierPayment.SupplierBalance!.SupplierId, Amount = -move.Amount })
            .ToArrayAsync(ct);

        var bankSupplierPayments = locationId == null
            ? await db.BankMovements.AsNoTracking()
                .Where(move => move.OccurredAt >= from && move.OccurredAt < through
                    && move.Kind == CashMovementKind.SupplierPayment
                    && move.ReversesMovementId == null
                    && !db.BankMovements.Any(reverse => reverse.ReversesMovementId == move.Id))
                .Select(move => new { move.OccurredAt, SupplierId = move.SupplierPayment == null ? (int?)null : move.SupplierPayment.SupplierBalance!.SupplierId, Amount = -move.Amount })
                .ToArrayAsync(ct)
            : [];

        var unpostedSupplierPayments = await FinancePaymentReader.LegacySupplierPayments(db, from, through, locationId)
            .Select(payment => new
            {
                OccurredAt = payment.PaidAt,
                SupplierId = (int?)payment.SupplierBalance!.SupplierId,
                payment.Amount
            }).ToArrayAsync(ct);
        var supplierPayments = cashSupplierPayments.Concat(bankSupplierPayments).Concat(unpostedSupplierPayments).ToArray();
        var dailySupplierPaid = supplierPayments.GroupBy(row => Date(row.OccurredAt))
            .ToDictionary(group => group.Key, group => group.Sum(row => row.Amount));

        var purchases = await db.Purchases.AsNoTracking()
            .Where(purchase => !purchase.IsDeleted && purchase.ReceivedAt >= from && purchase.ReceivedAt < through
                && (locationId == null || purchase.StockLocationId == locationId.Value))
            .Select(purchase => new { ReceivedAt = purchase.ReceivedAt!.Value, purchase.TotalAmount })
            .ToArrayAsync(ct);

        var dailyStockReceived = purchases.GroupBy(purchase => Date(purchase.ReceivedAt))
            .ToDictionary(group => group.Key, group => group.Sum(purchase => purchase.TotalAmount));

        var dayCategoriesByDate = expenses
            .GroupBy(expense => Date(expense.OccurredAt))
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<ExpenseCategoryTotal>)group
                    .GroupBy(expense => new
                    {
                        Id = expense.CategoryDefinitionId ?? -(int)expense.Category,
                        Name = expense.Name ?? (expense.Category == ExpenseCategory.Refreshments ? "Snacks / refreshments" : expense.Category.ToString()),
                        expense.Category
                    })
                    .Select(subgroup => new ExpenseCategoryTotal(subgroup.Key.Id, subgroup.Key.Name, subgroup.Sum(expense => expense.Amount), subgroup.Key.Category))
                    .OrderBy(category => category.Name)
                    .ToArray());

        var sessionVariances = (await FinancePaymentReader.CashVariancesAsync(db, from, through, locationId, ct))
            .GroupBy(row => Date(row.At))
            .ToDictionary(group => group.Key, group => group.Sum(row => row.Amount));

        var totalDays = totals.End.DayNumber - totals.Start.DayNumber + 1;
        var candidateDays = Enumerable.Range(0, totalDays).Select(offset => totals.Start.AddDays(offset)).ToList();

        var workingDates = candidateDays.Where(date =>
            byDay.ContainsKey(date)
            || dailyFines.ContainsKey(date)
            || dailyExpense.ContainsKey(date)
            || dailyPayroll.ContainsKey(date)
            || dailySupplierPaid.ContainsKey(date)
            || dailyStockReceived.ContainsKey(date)
            || (dailyVariance.TryGetValue(date, out var variance) && variance != 0)
            || (sessionVariances.TryGetValue(date, out var cashDiff) && cashDiff != 0)
        ).ToList();

        var hasActivity = workingDates.Count > 0;
        if (!hasActivity && candidateDays.Count > 0)
        {
            workingDates.Add(totals.Start);
        }

        var days = workingDates.Select(date =>
        {
            var business = byDay.GetValueOrDefault(date);
            return new DailyBusinessResult(date, business.Sales, business.Cogs,
                dailyExpense.GetValueOrDefault(date), dailyPayroll.GetValueOrDefault(date))
            {
                StockVariance = dailyVariance.GetValueOrDefault(date),
                CashVariance = sessionVariances.GetValueOrDefault(date),
                SupplierPaid = dailySupplierPaid.GetValueOrDefault(date),
                StockReceived = dailyStockReceived.GetValueOrDefault(date),
                ExpenseCategories = dayCategoriesByDate.GetValueOrDefault(date) ?? [],
                IsWorkingDay = hasActivity,
                DeliveryIncome = includeDelivery ? business.Delivery : 0m,
                DeliveryFines = includeDelivery ? dailyFines.GetValueOrDefault(date) : 0m
            };
        }).ToArray();
        var categories = expenses.GroupBy(expense => new
            {
                Id = expense.CategoryDefinitionId ?? -(int)expense.Category,
                Name = expense.Name ?? (expense.Category == ExpenseCategory.Refreshments ? "Snacks / refreshments" : expense.Category.ToString()),
                expense.Category
            })
            .Select(group => new ExpenseCategoryTotal(group.Key.Id, group.Key.Name, group.Sum(expense => expense.Amount), group.Key.Category))
            .OrderBy(category => category.Name).ToArray();
        var employees = payroll.GroupBy(entry => entry.EmployeeId).OrderBy(group => group.First().Name)
            .Select(group => new EmployeeMonthlyPaid(group.Key, group.First().Name,
                salaries.Where(salary => salary.EmployeeId == group.Key).Select(salary => (decimal?)salary.Amount).SingleOrDefault(),
                group.Where(entry => entry.Kind == PayrollKind.Salary).Sum(entry => entry.PaidAmount - entry.AdvanceCreated),
                group.Where(entry => entry.Kind == PayrollKind.Bonus).Sum(entry => entry.PaidAmount),
                group.Sum(entry => entry.AdvanceCreated))).ToArray();

        // Purchases by supplier in this month
        var purchasesBySupplier = await db.Purchases.AsNoTracking()
            .Where(p => !p.IsDeleted && p.ReceivedAt >= from && p.ReceivedAt < through
                && (locationId == null || p.StockLocationId == locationId.Value))
            .GroupBy(p => p.SupplierId)
            .Select(g => new { SupplierId = g.Key, StockTotal = g.Sum(p => p.TotalAmount) })
            .ToDictionaryAsync(x => x.SupplierId, x => x.StockTotal, ct);

        var paymentsBySupplier = supplierPayments.Where(row => row.SupplierId.HasValue)
            .GroupBy(row => row.SupplierId!.Value)
            .ToDictionary(group => group.Key, group => group.Sum(row => row.Amount));

        var allSupplierIds = purchasesBySupplier.Keys.Concat(paymentsBySupplier.Keys).Distinct().ToList();

        var supplierList = await db.Suppliers.AsNoTracking()
            .Where(s => !s.IsDeleted && (allSupplierIds.Contains(s.Id) || (s.Balance != null && s.Balance.CurrentBalance != 0)))
            .Select(s => new
            {
                s.Id,
                s.Name,
                CurrentBalance = s.Balance == null ? 0 : s.Balance.CurrentBalance
            })
            .OrderBy(s => s.Name)
            .ToArrayAsync(ct);

        var supplierSummaries = supplierList.Select(s => new SupplierMonthlySummary(
            s.Id,
            s.Name,
            purchasesBySupplier.GetValueOrDefault(s.Id),
            paymentsBySupplier.GetValueOrDefault(s.Id),
            s.CurrentBalance)).ToArray();

        var (calcSupplierDue, calcCustomerDue) = await FinancePositionReader.DuesAtAsync(db, from, ct);
        decimal openingStock = await FinancePositionReader.StockValueAtAsync(db, from, ct, locationId);
        decimal openingCash = totals.OpeningCash;
        decimal openingBank = totals.OpeningBank;
        decimal openingSupplierDue = calcSupplierDue;
        decimal openingCustomerDue = calcCustomerDue;
        decimal openingDebt = await DebtService.OutstandingBeforeAsync(db, totals.Start, ct);
        decimal openingInTransit = includeDelivery ? await FinancePositionReader.InTransitStockAtAsync(db, from, ct, locationId) : 0m;
        decimal openingAwaitingClearing = await FinancePositionReader.AwaitingClearingAtAsync(db, from, ct, locationId, includeCod: includeDelivery);
        decimal openingPendingAdvances = includeDelivery ? await FinancePositionReader.PendingAdvancesAtAsync(db, from, ct, locationId) : 0m;

        string? selectedLocationName = null;
        if (locationId != null)
        {
            selectedLocationName = await db.StockLocations.AsNoTracking()
                .Where(l => l.Id == locationId.Value)
                .Select(l => l.Name)
                .FirstOrDefaultAsync(ct);
        }

        var closingCash = await CashAtAsync(db, totals.End.AddDays(1), ct, configuration);
        var closingInTransit = includeDelivery ? await FinancePositionReader.InTransitStockAtAsync(db, through, ct, locationId) : 0m;
        var closingAwaitingClearing = await FinancePositionReader.AwaitingClearingAtAsync(db, through, ct, locationId, includeCod: includeDelivery);
        var closingPendingAdvances = includeDelivery ? await FinancePositionReader.PendingAdvancesAtAsync(db, through, ct, locationId) : 0m;
        var forecast = await MonthlyForecastLoader.LoadAsync(
            db,
            configuration,
            totals.Start,
            AccountingCalendar.Today(configuration),
            locationId,
            includeDelivery,
            ct,
            actualExpensesOverride: categories.Sum(c => c.Amount),
            actualPayrollOverride: employees.Sum(e => e.TotalPaid),
            stockVariance: days.Sum(d => d.StockVariance),
            cashVariance: days.Sum(d => d.CashVariance));
        return new(days, categories, employees,
            new(openingStock, openingCash, openingBank, openingSupplierDue, openingCustomerDue)
            {
                Debt = openingDebt,
                InTransitStock = openingInTransit,
                AwaitingClearing = openingAwaitingClearing,
                PendingDeliveryAdvances = openingPendingAdvances
            },
            new(totals.StockValue, closingCash, totals.ClosingBank, totals.SupplierDue, totals.CustomerDue)
            {
                Debt = totals.OutstandingDebt,
                InTransitStock = closingInTransit,
                AwaitingClearing = closingAwaitingClearing,
                PendingDeliveryAdvances = closingPendingAdvances
            })
        {
            AssetCalculationVersion = AssetCalculationVersion,
            Suppliers = supplierSummaries,
            SelectedLocationId = locationId,
            SelectedLocationName = selectedLocationName,
            LocationBreakdown = locationId == null ? await BuildLocationBreakdownAsync(db, from, through, ct, totals.Start, totals.End, includeDelivery) : [],
            Forecast = forecast
        };
    }

    public static async Task<IReadOnlyList<LocationFinanceSummary>> BuildLocationBreakdownAsync(
        AppDbContext db, DateTimeOffset from, DateTimeOffset through, CancellationToken ct, DateOnly? startDate = null, DateOnly? endDate = null, bool includeDelivery = true)
    {
        var locations = await db.StockLocations.AsNoTracking()
            .Where(l => !l.IsDeleted)
            .OrderBy(l => l.Name)
            .Select(l => new { l.Id, l.Name })
            .ToArrayAsync(ct);

        if (locations.Length == 0) return [];

        var startDay = startDate ?? DateOnly.FromDateTime(from.Date);
        var endDay = endDate ?? DateOnly.FromDateTime(through.AddTicks(-1).Date);

        var salesByLoc = await db.Sales.AsNoTracking()
            .Where(s => !s.IsDeleted && s.Status == SaleStatus.Completed && s.SoldAt >= from && s.SoldAt < through)
            .GroupBy(s => s.StockLocationId)
            .Select(g => new { LocationId = g.Key, Total = g.Sum(s => s.TotalAmount - s.DeliveryCharge), Delivery = g.Sum(s => s.DeliveryCharge) })
            .ToDictionaryAsync(x => x.LocationId, ct);

        var finesByLoc = await db.Sales.AsNoTracking()
            .Where(s => !s.IsDeleted && s.Status == SaleStatus.DeliveryReturned
                && s.DeliveryReturnFine > 0
                && (s.DeliveryReturnedAt ?? s.SoldAt) >= from && (s.DeliveryReturnedAt ?? s.SoldAt) < through)
            .GroupBy(s => s.StockLocationId)
            .Select(g => new { LocationId = g.Key, Fines = g.Sum(s => s.DeliveryReturnFine) })
            .ToDictionaryAsync(x => x.LocationId, x => x.Fines, ct);

        var lines = await db.SaleItems.AsNoTracking()
            .Where(i => !i.Sale!.IsDeleted && i.Sale.Status == SaleStatus.Completed && i.Sale.SoldAt >= from && i.Sale.SoldAt < through)
            .Select(i => new { i.Sale!.StockLocationId, i.UnitCost, i.Quantity })
            .ToArrayAsync(ct);

        var cogsByLoc = lines.GroupBy(l => l.StockLocationId)
            .ToDictionary(g => g.Key, g => g.Sum(l => decimal.Round(l.UnitCost * l.Quantity, 2, MidpointRounding.AwayFromZero)));

        var purchasesByLoc = await db.Purchases.AsNoTracking()
            .Where(p => !p.IsDeleted && p.ReceivedAt >= from && p.ReceivedAt < through)
            .GroupBy(p => p.StockLocationId)
            .Select(g => new { LocationId = g.Key, Total = g.Sum(p => p.TotalAmount) })
            .ToDictionaryAsync(x => x.LocationId, x => x.Total, ct);

        var stockValuesByLoc = await db.InventoryBalances.AsNoTracking()
            .GroupBy(b => b.StockLocationId)
            .Select(g => new
            {
                LocationId = g.Key,
                Value = g.Sum(b => b.QuantityOnHand * b.Product!.CostPrice)
            })
            .ToDictionaryAsync(x => x.LocationId, x => x.Value, ct);

        return locations.Select(l =>
        {
            var locSales = salesByLoc.GetValueOrDefault(l.Id);
            var sales = locSales?.Total ?? 0m;
            var delivery = locSales?.Delivery ?? 0m;
            var cogs = cogsByLoc.GetValueOrDefault(l.Id);
            var profit = sales - cogs;
            var received = purchasesByLoc.GetValueOrDefault(l.Id);
            var stockVal = stockValuesByLoc.GetValueOrDefault(l.Id);
            return new LocationFinanceSummary(l.Id, l.Name, sales, cogs, profit, received, stockVal)
            {
                DeliveryIncome = includeDelivery ? delivery : 0m,
                DeliveryFines = includeDelivery ? finesByLoc.GetValueOrDefault(l.Id) : 0m
            };
        }).ToArray();
    }

    public static async Task<MonthlyFinanceDetails> CorrectLegacyAssetsAsync(
        AppDbContext db, IConfiguration configuration, ClosingTotals totals,
        MonthlyFinanceDetails details, CancellationToken ct)
    {
        var zone = AccountingCalendar.Zone(configuration);
        DateTimeOffset Utc(DateOnly date) => new(TimeZoneInfo.ConvertTimeToUtc(
            date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified), zone), TimeSpan.Zero);

        async Task<AssetPosition> CorrectAsync(AssetPosition saved, DateOnly before)
        {
            var cutoff = Utc(before);
            var (supplierDue, customerDue) = await FinancePositionReader.DuesAtAsync(db, cutoff, ct);
            var stock = await FinancePositionReader.StockValueAtAsync(db, cutoff, ct);
            var inTransit = await FinancePositionReader.InTransitStockAtAsync(db, cutoff, ct);
            var awaitingClearing = await FinancePositionReader.AwaitingClearingAtAsync(db, cutoff, ct);
            var pendingAdvances = await FinancePositionReader.PendingAdvancesAtAsync(db, cutoff, ct);

            return saved with
            {
                Stock = stock,
                SupplierDue = supplierDue,
                CustomerDue = customerDue,
                InTransitStock = inTransit,
                AwaitingClearing = awaitingClearing,
                PendingDeliveryAdvances = pendingAdvances
            };
        }

        // Older JSON snapshots used ledger-only totals. Correct only the asset
        // fields; retain the saved cash counts, payroll, names and trading results.
        return details with
        {
            OpeningAssets = await CorrectAsync(details.OpeningAssets, totals.Start),
            ClosingAssets = await CorrectAsync(details.ClosingAssets, totals.End.AddDays(1)),
            AssetCalculationVersion = AssetCalculationVersion
        };
    }

    private static async Task<decimal> CashAtAsync(AppDbContext db, DateOnly before, CancellationToken ct, IConfiguration? configuration = null)
    {
        var drawers = await db.CashDrawers.AsNoTracking().ToListAsync(ct);
        var beforeUtc = AccountingCalendar.At(before, TimeOnly.MinValue, configuration);
        var now = DateTimeOffset.UtcNow;
        var effective = beforeUtc > now ? null : (DateTimeOffset?)beforeUtc;
        decimal total = 0m;
        foreach (var drawer in drawers)
        {
            total += await CashDrawerService.CalculateLiveBalanceAsync(db, drawer, effective, ct, configuration);
        }
        return total;
    }

}
