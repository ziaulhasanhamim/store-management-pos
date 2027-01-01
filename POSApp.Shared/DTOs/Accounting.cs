using POSApp.Shared.Enums;

namespace POSApp.Shared.DTOs;

public sealed class BankInput
{
    public Guid RequestId { get; set; } = Guid.NewGuid();
    public decimal Amount { get; set; }
    public DateOnly Date { get; set; }
    public string Notes { get; set; } = "";
    public string Action { get; set; } = "opening";
    public bool IsBackdate { get; set; }
    public DateTimeOffset? OccurredAt { get; set; }
}

public sealed record BankRow(DateOnly Date, string Kind, PaymentMethod Method, decimal Amount, decimal BalanceAfter, string Notes);
public sealed record BankPage(decimal Opening, decimal Balance, DateOnly? OpeningDate, IReadOnlyList<BankRow> History, decimal MonthOpening = 0, DateOnly? MonthDate = null);

public sealed class ClosingInput
{
    public bool Confirmed { get; set; }
    public string? ExpectedRevision { get; set; }
    public DateOnly Date { get; set; }
    public decimal? CountedCash { get; set; }
    public ClosingKind Kind { get; set; } = ClosingKind.Day;
    public decimal OpeningCash { get; set; }
    public string? Notes { get; set; }
}

public sealed record StockLocationOption(int Id, string Name);

public sealed record LocationFinanceSummary(
    int LocationId,
    string LocationName,
    decimal Sales,
    decimal Cogs,
    decimal SalesProfit,
    decimal StockReceived,
    decimal StockValue)
{
    public decimal DeliveryIncome { get; init; }
    public decimal DeliveryFines { get; init; }
}

public sealed record ClosingTotals(DateOnly Start, DateOnly End, decimal OpeningCash, decimal OpeningBank,
    decimal CashIn, decimal CashOut, decimal BankIn, decimal BankOut, decimal ClosingCash, decimal ClosingBank,
    decimal Revenue, decimal Cogs, decimal Expenses, decimal Salaries, decimal SupplierPaid, decimal PayrollPaid,
    decimal SupplierDue, decimal CustomerDue, decimal StockValue, DateTimeOffset? ClosedAt, string? Notes)
{
    public int? SelectedLocationId { get; init; }
    public string? SelectedLocationName { get; init; }
    public IReadOnlyList<StockLocationOption> AvailableLocations { get; init; } = [];
    public IReadOnlyList<LocationFinanceSummary> LocationBreakdown { get; init; } = [];
    public decimal ServicingTotal { get; init; }
    public decimal ServicingPartsCost { get; init; }
    public decimal ServicingTechCut { get; init; }
    public decimal ServicingProfit { get; init; }
    public decimal OwnerContributions { get; init; }
    public decimal OwnerWithdrawals { get; init; }
    public decimal StockVariance { get; init; }
    public decimal DebtBorrowed { get; init; }
    public decimal DebtRepaid { get; init; }
    public decimal OutstandingDebt { get; init; }
    public MonthlyFinanceDetails? Monthly { get; init; }
    public DailyFinanceDetails? Daily { get; init; }
    public IReadOnlyList<LocationCashClosing> Locations { get; init; } = [];
    public decimal? CountedCash { get; init; }
    public decimal? Difference { get; init; }
    public bool DayOpened { get; init; }
    public bool OpeningLocked { get; init; }
    public bool IsWorkingDay { get; init; }
    public decimal SalesReceipts { get; init; }
    public decimal CustomerCollections { get; init; }
    public decimal PurchaseTotal { get; init; }
    public decimal AdvancesPaid { get; init; }
    public decimal CashVariance { get; init; }
    public decimal DeliveryIncome { get; init; }
    public decimal DeliveryFines { get; init; }
    public AwaitingPayoutSummary? AwaitingPayout { get; init; }
}

public sealed record AwaitingPayoutSummary(
    decimal CardAmount,
    decimal MobileWalletAmount,
    int UnsettledCount,
    DateOnly? OldestDate)
{
    public decimal CodAmount { get; init; }
    public decimal TotalAmount => CardAmount + MobileWalletAmount + CodAmount;
}

public sealed record DailyStockActivity(
    decimal TotalStockInValue,
    decimal TotalStockInUnits,
    decimal TotalStockOutValue,
    decimal TotalStockOutUnits,
    decimal NetStockValueChange,
    decimal NetStockUnitsChange,
    IReadOnlyList<DailyStockInItem> Inward,
    IReadOnlyList<DailyStockOutItem> Outward);

public sealed record DailyStockInItem(
    DateTimeOffset At,
    int PurchaseId,
    string PurchaseNumber,
    string? SupplierInvoiceNumber,
    string SupplierName,
    string LocationName,
    int ItemCount,
    decimal TotalQuantity,
    decimal TotalAmount,
    string? Notes);

public sealed record DailyStockOutItem(
    DateTimeOffset At,
    string Type,
    string Description,
    string LocationName,
    decimal TotalQuantity,
    decimal TotalCostValue,
    string? Notes);

public sealed record DailyFinanceDetails(IReadOnlyList<ExpenseCategoryTotal> Categories,
    IReadOnlyList<DayPayment> Payments)
{
    public AwaitingPayoutSummary? AwaitingPayout { get; init; }
    public DailyStockActivity? StockActivity { get; init; }
}

public sealed record DayPayment(DateTimeOffset At, string Type, string Party, string Account,
    PaymentMethod Method, decimal Amount, string Notes)
{
    public string? CustomMethod { get; init; }
    public bool IsStockIn { get; init; }
}

public sealed class PartyInput
{
    public string Name { get; set; } = "";
    public string? Phone { get; set; }
    public decimal OpeningBalance { get; set; }
}

public sealed class BalanceAdjustmentInput
{
    public Guid RequestId { get; set; } = Guid.NewGuid();
    public int PartyId { get; set; }
    public decimal Amount { get; set; }
    public bool Opening { get; set; }
    public string Reason { get; set; } = "";
}

public sealed record PartyRow(int Id, string Name, string? Phone, decimal Opening, decimal Balance);
public sealed record PartyEntry(DateTimeOffset At, string Kind, decimal Amount, decimal BalanceAfter, string? Notes);
public sealed record PartyPage(IReadOnlyList<PartyRow> Parties, IReadOnlyList<PartyEntry> History)
{
    public PageInfo? Pagination { get; init; }
    public PageInfo? HistoryPagination { get; init; }
    public IReadOnlyList<PartyRow>? AllParties { get; init; }
}

public sealed record ClosingDay(DateOnly Date, decimal CashIn, decimal CashOut, decimal BankIn, decimal BankOut);

public sealed class CustomerPaymentInput
{
    public Guid RequestId { get; set; } = Guid.NewGuid();
    public int CustomerId { get; set; }
    public decimal Amount { get; set; }
    public PaymentMethod Method { get; set; } = PaymentMethod.Cash;
    public string Notes { get; set; } = "";
    public bool IsBackdate { get; set; }
    public DateTimeOffset? TransactionTime { get; set; }
}

public sealed record DayOverview(DateOnly Date, decimal OpeningCash, decimal CashIn, decimal CashOut,
    decimal ExpectedCash, decimal? CountedCash, DateTimeOffset? ClosedAt);

public sealed record LocationCashClosing(string Location, int? SessionId, string Status,
    decimal Opening, decimal Expected, decimal? Counted, decimal? Difference);

public sealed record DailyBusinessResult(DateOnly Date, decimal Sales, decimal Cogs, decimal Expenses, decimal Payroll)
{
    public decimal StockVariance { get; init; }
    public decimal CashVariance { get; init; }
    public decimal CashShortage => CashVariance < 0 ? Math.Abs(CashVariance) : 0m;
    public decimal CashOverage => CashVariance > 0 ? CashVariance : 0m;
    public decimal SupplierPaid { get; init; }
    public decimal StockReceived { get; init; }
    public decimal DeliveryIncome { get; init; }
    public decimal DeliveryFines { get; init; }
    public IReadOnlyList<ExpenseCategoryTotal> ExpenseCategories { get; init; } = [];
    public bool IsWorkingDay { get; init; } = true;
    public decimal SalesProfit => Sales - Cogs;
    public decimal TotalSpend => Expenses + Payroll;
    public decimal NetProfit => SalesProfit + DeliveryIncome + DeliveryFines - TotalSpend + StockVariance + CashVariance;
}

public sealed record ExpenseCategoryTotal(int CategoryId, string Name, decimal Amount, ExpenseCategory Category = ExpenseCategory.Other)
{
    public ExpenseCategory Category { get; init; } = Category;
    public string Name { get; init; } = Name;

    public ExpenseCategoryTotal(ExpenseCategory category, decimal amount)
        : this(-(int)category, category == ExpenseCategory.Refreshments ? "Snacks / refreshments" : category.ToString(), amount, category)
    {
    }
}

public sealed record EmployeeMonthlyPaid(int EmployeeId, string Employee, decimal? Salary,
    decimal SalaryPaid, decimal BonusPaid, decimal AdvancePaid)
{
    public decimal TotalPaid => SalaryPaid + BonusPaid + AdvancePaid;
}

public sealed record AssetPosition(decimal Stock, decimal Cash, decimal Bank, decimal SupplierDue, decimal CustomerDue)
{
    public decimal Debt { get; init; }
    public decimal InTransitStock { get; init; }
    public decimal AwaitingClearing { get; init; }
    public decimal PendingDeliveryAdvances { get; init; }
    public decimal NetAssets => Stock + InTransitStock + Cash + Bank + AwaitingClearing - SupplierDue + CustomerDue - Debt - PendingDeliveryAdvances;
}

public sealed record SupplierMonthlySummary(
    int SupplierId,
    string SupplierName,
    decimal StockReceived,
    decimal PaymentsMade,
    decimal CurrentDue);

public sealed record MonthlyForecastPoint(
    DateOnly Date,
    decimal? ActualCumulativeSales,
    decimal? ProjectedCumulativeSales,
    decimal? LastMonthCumulativeSales);

public sealed record FinancialMonthValues(decimal Sales, decimal Cogs, decimal Expenses, decimal Payroll,
    decimal Delivery, decimal Servicing, decimal StockVariance, decimal CashVariance)
{
    public decimal GrossProfit => Sales - Cogs;
    public decimal NetProfit => GrossProfit + Delivery + Servicing - Expenses - Payroll + StockVariance + CashVariance;

    public static FinancialMonthValues FromDays(IEnumerable<DailyBusinessResult> days)
    {
        var rows = days.ToArray();
        return new(rows.Sum(d => d.Sales), rows.Sum(d => d.Cogs), rows.Sum(d => d.Expenses),
            rows.Sum(d => d.Payroll), rows.Sum(d => d.DeliveryIncome + d.DeliveryFines), 0m,
            rows.Sum(d => d.StockVariance), rows.Sum(d => d.CashVariance));
    }
}

public sealed record FinancialMonthRow(DateOnly Month, FinancialMonthValues Actual);

public sealed record FinancialMonthRange(DateOnly First, DateOnly Last, DateOnly Today, int? LocationId,
    string LocationName, IReadOnlyList<FinancialMonthRow> Months, MonthlyFinanceDetails? Details,
    FinanceReportActivity Activity, bool DeliveryEnabled)
{
    public DateOnly End => Last.AddMonths(1).AddDays(-1);
    public DateOnly Through => Today < End ? Today : End;
    public FinancialMonthValues Actual => FinancialMonthValues.FromDays(Details?.Days ?? []);

    public static bool TryParseMonth(string? value, out DateOnly month) => DateOnly.TryParseExact(
        value + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
        System.Globalization.DateTimeStyles.None, out month);
}

public sealed record FinanceReportActivity
{
    public FinanceDeliveryActivity? Delivery { get; init; }
    public IReadOnlyList<FinanceStockMovement> StockMovements { get; init; } = [];
    public IReadOnlyList<FinanceStockTransfer> StockTransfers { get; init; } = [];
    public IReadOnlyList<FinanceStocktake> Stocktakes { get; init; } = [];
    public IReadOnlyList<FinanceCashCount> CashCounts { get; init; } = [];
    public IReadOnlyList<FinanceRecognizedCashVariance> CashVariances { get; init; } = [];
    public IReadOnlyList<FinanceExpenseLine> Expenses { get; init; } = [];
    public IReadOnlyList<FinancePartyBalance> PartyBalances { get; init; } = [];
    public IReadOnlyList<FinanceMoneyFlow> MoneyFlows { get; init; } = [];
    public decimal DamageAndWaste => -StockMovements.Where(row => row.IsDamageAndWaste).Sum(row => row.Value);
    public decimal StocktakeShortages => -StockMovements.Where(row => row.StocktakeId != null && row.Value < 0).Sum(row => row.Value);
    public decimal StocktakeOverages => StockMovements.Where(row => row.StocktakeId != null && row.Value > 0).Sum(row => row.Value);
    public decimal OtherStockVariance => StockMovements.Where(row => row.StocktakeId == null && !row.IsDamageAndWaste).Sum(row => row.Value);
    public decimal CashShortages => -CashVariances.Where(row => row.Amount < 0).Sum(row => row.Amount);
    public decimal CashOverages => CashVariances.Where(row => row.Amount > 0).Sum(row => row.Amount);
}

public sealed record FinanceDeliveryOrder(DateOnly Date, int Id, string Receipt, string Location, string? Courier,
    decimal ProductSales, decimal ProductCost, decimal DeliveryCharge, decimal ReturnFine, decimal Refund, bool Returned, bool ProductReturn = false)
{
    public decimal GrossProfit => ProductSales - ProductCost;
}

public sealed record FinanceDeliveryExpense(DateOnly Date, string Location, string Source, decimal Amount, string Notes);
public sealed record FinanceDeliveryActivity(IReadOnlyList<FinanceDeliveryOrder> Orders, IReadOnlyList<FinanceDeliveryExpense> Costs)
{
    public decimal ProductSales => Orders.Sum(order => order.ProductSales);
    public decimal ProductCost => Orders.Sum(order => order.ProductCost);
    public decimal DeliveryCharges => Orders.Sum(order => order.DeliveryCharge);
    public decimal ReturnFines => Orders.Sum(order => order.ReturnFine);
    public decimal ShippingResult => DeliveryCharges + ReturnFines - Costs.Sum(cost => cost.Amount);
    public decimal NetContribution => ProductSales - ProductCost + ShippingResult;
}

public sealed record FinanceStockMovement(DateOnly Date, string Location, string Product, string Unit, string Reason,
    decimal Quantity, decimal Cost, int? StocktakeId, string? Notes)
{
    public decimal Value => decimal.Round(Quantity * Cost, 2, MidpointRounding.AwayFromZero);
    public bool IsDamageAndWaste => StocktakeId == null && Quantity < 0 && Reason is "Damaged / Broken" or "Expired" or "Damage / Waste";
}

public sealed record FinanceStockTransfer(DateOnly Date, string From, string To, int Items, decimal Value, string Notes);
public sealed record FinanceStocktake(int Id, DateOnly Date, string Location, string Reason, int ItemsCounted);
public sealed record FinanceCashCount(DateOnly Date, string Location, decimal Expected, decimal Counted,
    decimal? AcceptedVariance, CashCountStatus Status, string? Notes)
{
    public decimal Difference => Counted - Expected;
}
public sealed record FinanceRecognizedCashVariance(DateOnly Date, string Location, string Source, decimal Amount);
public sealed record FinanceExpenseLine(DateOnly Date, string Category, string Location, PaymentMethod Method, decimal Amount, string Notes);
public sealed record FinancePartyBalance(int Id, string Name, bool IsSupplier, decimal Opening, decimal Closing);
public sealed record FinanceMoneyFlow(string Account, string Activity, decimal In, decimal Out)
{
    public decimal Net => In - Out;
}

public sealed record MonthlyProjectionSummary
{
    public bool IsCurrentMonth { get; init; }
    public bool IsFutureMonth { get; init; }
    public int ElapsedCalendarDays { get; init; }
    public int TotalCalendarDays { get; init; }
    public int RemainingCalendarDays { get; init; }
    public int ElapsedTradingDays { get; init; }
    public int RemainingTradingDays { get; init; }
    public int ElapsedOffDays { get; init; }
    public int RemainingOffDays { get; init; }
    public string HealthStatus { get; init; } = "OnTrack";
    public string HealthLabel { get; init; } = "On Track";
    public string ForecastMethod { get; init; } = "Run-Rate Estimate";
    public string ConfidenceLabel { get; init; } = "Early Estimate";
    public int HistoricalDaysAnalyzed { get; init; }
    public int BacktestCalendarDays { get; init; }
    public decimal? BacktestWeeklySalesError { get; init; }
    public decimal? BacktestBaselineWeeklySalesError { get; init; }
    public decimal ActualMtdSales { get; init; }
    public decimal ActualMtdNetProfit { get; init; }
    public decimal ProjectedSales { get; init; }
    public decimal ProjectedSalesLow { get; init; }
    public decimal ProjectedSalesHigh { get; init; }
    public decimal ProjectedGrossProfit { get; init; }
    public decimal ProjectedGrossMarginPercent { get; init; }
    public decimal ProjectedServicingProfit { get; init; }
    public decimal ProjectedDeliveryContribution { get; init; }
    public decimal ProjectedExpenses { get; init; }
    public decimal ProjectedFixedExpenses { get; init; }
    public decimal ProjectedVariableExpenses { get; init; }
    public decimal ProjectedPayroll { get; init; }
    public decimal UnpaidScheduledSalaries { get; init; }
    public decimal ProjectedNetProfit { get; init; }
    public decimal ProjectedNetProfitLow { get; init; }
    public decimal ProjectedNetProfitHigh { get; init; }
    public decimal? SameMonthLastYearSales { get; init; }
    public decimal WeightedBaselineMonthlySales { get; init; }
    public int PriorMonthsUsedCount { get; init; }
    public bool UsedYearOverYearSeasonality { get; init; }
    public decimal LastMonthMtdSales { get; init; }
    public decimal LastMonthMtdNetProfit { get; init; }
    public decimal LastMonthFullSales { get; init; }
    public decimal LastMonthFullGrossProfit { get; init; }
    public decimal LastMonthFullServicingProfit { get; init; }
    public decimal LastMonthFullDeliveryContribution { get; init; }
    public decimal LastMonthFullExpenses { get; init; }
    public decimal LastMonthFullPayroll { get; init; }
    public decimal LastMonthFullNetProfit { get; init; }
    public decimal Trailing3MonthAvgSales { get; init; }
    public decimal Trailing3MonthAvgGrossProfit { get; init; }
    public decimal Trailing3MonthAvgServicingProfit { get; init; }
    public decimal Trailing3MonthAvgDeliveryContribution { get; init; }
    public decimal Trailing3MonthAvgExpenses { get; init; }
    public decimal Trailing3MonthAvgPayroll { get; init; }
    public decimal Trailing3MonthAvgNetProfit { get; init; }
    public decimal? SalesVsLastMonthMtdPercent { get; init; }
    public decimal? ProjectedSalesVsLastMonthPercent { get; init; }
    public decimal? ProjectedSalesVs3MonthAvgPercent { get; init; }
    public decimal? ProjectedProfitVsLastMonthPercent { get; init; }
    public decimal AverageDailySales { get; init; }
    public decimal RequiredDailySalesToBeatLastMonth { get; init; }
    public decimal FixedCostsEstimate { get; init; }
    public decimal ContributionToDate { get; init; }
    public decimal BreakEvenCoveragePercent { get; init; }
    public bool BreakEvenReached { get; init; }
    public DateOnly? EstimatedBreakEvenDate { get; init; }
    public IReadOnlyList<MonthlyForecastPoint> CumulativeSeries { get; init; } = [];
    public IReadOnlyList<string> Insights { get; init; } = [];
}

public sealed record MonthlyFinanceDetails(IReadOnlyList<DailyBusinessResult> Days,
    IReadOnlyList<ExpenseCategoryTotal> Categories, IReadOnlyList<EmployeeMonthlyPaid> Employees,
    AssetPosition OpeningAssets, AssetPosition ClosingAssets)
{
    public int AssetCalculationVersion { get; init; }
    public IReadOnlyList<SupplierMonthlySummary> Suppliers { get; init; } = [];
    public int? SelectedLocationId { get; init; }
    public string? SelectedLocationName { get; init; }
    public IReadOnlyList<LocationFinanceSummary> LocationBreakdown { get; init; } = [];
    public MonthlyProjectionSummary? Forecast { get; init; }

    public decimal StockVariance => Days.Sum(day => day.StockVariance);
    public decimal CashVariance => Days.Sum(day => day.CashVariance);
    public decimal CashShortage => Days.Where(day => day.CashVariance < 0).Sum(day => Math.Abs(day.CashVariance));
    public decimal CashOverage => Days.Where(day => day.CashVariance > 0).Sum(day => day.CashVariance);
    public decimal TotalSales => Days.Sum(day => day.Sales);
    public decimal SalesProfit => Days.Sum(day => day.SalesProfit);
    public decimal DeliveryIncome => Days.Sum(day => day.DeliveryIncome);
    public decimal DeliveryFines => Days.Sum(day => day.DeliveryFines);
    public decimal TotalSupplierPaid => Days.Sum(day => day.SupplierPaid);
    public decimal TotalStockReceived => Days.Sum(day => day.StockReceived);
    public decimal Expenses => Categories.Sum(category => category.Amount);
    public decimal Payroll => Employees.Sum(employee => employee.TotalPaid);
    public decimal TotalSpend => Expenses + Payroll;
    public decimal NetProfit => SalesProfit + DeliveryIncome + DeliveryFines - TotalSpend + StockVariance + CashVariance;
    public decimal AssetGrowth => ClosingAssets.NetAssets - OpeningAssets.NetAssets;
}

public sealed class OpeningAssetsInput
{
    public DateOnly Month { get; set; }
    public decimal OpeningStock { get; set; }
    public decimal OpeningCash { get; set; }
    public decimal OpeningBank { get; set; }
    public decimal OpeningSupplierDue { get; set; }
    public decimal OpeningCustomerDue { get; set; }
    public decimal OpeningDebt { get; set; }
}

public sealed class ReopenInput
{
    public Guid RequestId { get; set; } = Guid.NewGuid();
    public string Kind { get; set; } = "day";
    public int Id { get; set; }
    public DateOnly Date { get; set; }
    public string Revision { get; set; } = "";
    public string Reason { get; set; } = "";
    public bool Confirmed { get; set; }
}

public sealed record ReopenTarget(int Id, string Kind, DateOnly Date, string Title,
    DateTimeOffset ClosedAt, string Revision);
public sealed record OperatingDay(DateOnly Date, bool Opened, bool Closed,
    int OpenDrawers, int ClosedDrawers, int UnopenedDrawers, bool MonthClosed);

public sealed record BalanceIssue(string Account, string Reference, decimal Stored, decimal Expected);
public sealed record PayrollBoardData(FinancePage Finance, PayrollSetup Setup);
public sealed record VoidCountInput(string Reason);
public sealed record PartyUpdateInput(string Name, string? Phone)
{
    public string? Address { get; init; }
}

