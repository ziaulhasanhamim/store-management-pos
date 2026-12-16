using POSApp.Client.DTOs;
using POSApp.Client.Enums;

namespace POSApp.Services;

internal sealed record FinanceReportLink(string Text, string Url);
internal sealed record FinanceReportTable(
    string Title,
    string[] Headings,
    IEnumerable<object?[]> Rows,
    bool Detail = false,
    string? Description = null,
    bool ShowTotals = false,
    bool Wide = false);

internal static class FinanceReportTables
{
    public static readonly (string Id, string Label)[] Sections =
    [
        ("profit", "Profit & activity"),
        ("expenses", "Expenses & payroll"),
        ("stock", "Stock & losses"),
        ("deliveries", "Online deliveries"),
        ("cash", "Cash & bank"),
        ("accounts", "Balances & suppliers")
    ];

    public static IEnumerable<(string Id, string Label)> VisibleSections(FinancialMonthRange report) =>
        Sections.Where(section => section.Id != "deliveries" || report.DeliveryEnabled);

    public static IEnumerable<FinanceReportTable> For(FinancialMonthRange report, string section) => section switch
    {
        "expenses" => Expenses(report),
        "stock" => Stock(report),
        "deliveries" => Deliveries(report),
        "cash" => Cash(report),
        "accounts" => Accounts(report),
        _ => Profit(report)
    };

    private static IEnumerable<FinanceReportTable> Profit(FinancialMonthRange report)
    {
        var actual = report.Actual;
        var activity = report.Activity;
        var rows = new List<object?[]>
        {
            new object?[] { "Net product sales", actual.Sales },
            new object?[] { "Cost of goods sold", -actual.Cogs },
            new object?[] { "Gross profit", actual.GrossProfit },
            new object?[] { "Operating expenses", -actual.Expenses },
            new object?[] { "Payroll paid", -actual.Payroll },
            new object?[] { "Damage and waste cost", -activity.DamageAndWaste },
            new object?[] { "Stocktake shortages", -activity.StocktakeShortages },
            new object?[] { "Stocktake overages", activity.StocktakeOverages },
            new object?[] { "Other stock adjustments", activity.OtherStockVariance },
            new object?[] { "Cash shortages", -activity.CashShortages },
            new object?[] { "Cash overages", activity.CashOverages },
            new object?[] { "Net profit", actual.NetProfit }
        };
        if (report.DeliveryEnabled)
        {
            rows.Insert(3, ["Delivery charges and fines", actual.Delivery]);
        }
        yield return new("Profit and loss", ["Activity", "Amount"], rows,
            Description: "Revenue, direct costs, expenses, adjustments, and net profit for the selected period.");

        string[] monthHeadings = ["Month", "Net sales", "Cost of goods", "Gross profit", "Expenses", "Payroll",
                ..(report.DeliveryEnabled ? new[] { "Delivery" } : Array.Empty<string>()), "Stock adjustments", "Cash discrepancies", "Net profit"];
        yield return new("Results by month", monthHeadings,
            report.Months.Select(row =>
            {
                var values = row.Actual;
                return (object?[])
                [
                    new FinanceReportLink(row.Month.ToString("MMM yyyy"),
                        $"/finance/month?month={row.Month:yyyy-MM}&locationId={report.LocationId}"),
                    values.Sales, values.Cogs, values.GrossProfit, values.Expenses, values.Payroll,
                    ..(report.DeliveryEnabled ? new object?[] { values.Delivery } : Array.Empty<object?>()),
                    values.StockVariance, values.CashVariance, values.NetProfit
                ];
            }),
            Description: "Month-by-month revenue, costs, adjustments, and net profit. Select any month to open its full breakdown.",
            ShowTotals: true,
            Wide: true);

        if (report.Details is { LocationBreakdown.Count: > 0 } details)
        {
            yield return new("Sales and stock by location", ["Location", "Net sales", "Cost of goods", "Gross profit", "Stock received", "Closing stock at cost"],
                details.LocationBreakdown.Select(row => new object?[]
                    { row.LocationName, row.Sales, row.Cogs, row.SalesProfit, row.StockReceived, row.StockValue }),
                Description: "Performance, stock receipts, and closing inventory valuation across active locations.",
                ShowTotals: true,
                Wide: true);
        }
    }

    private static IEnumerable<FinanceReportTable> Expenses(FinancialMonthRange report)
    {
        var details = report.Details;
        yield return new("Operating expenses by category", ["Category", "Amount"],
            (details?.Categories ?? []).OrderByDescending(row => row.Amount).Select(row => new object?[] { row.Name, row.Amount }),
            Description: "Total recorded operating expenses grouped by category.",
            ShowTotals: true);
        yield return new("Payroll by employee (business-wide)", ["Employee", "Salary paid", "Bonus paid", "Advances paid", "Total paid"],
            (details?.Employees ?? []).Select(row => new object?[]
                { row.Employee, row.SalaryPaid, row.BonusPaid, row.AdvancePaid, row.TotalPaid }),
            Description: "Salary, bonus, and advance payouts across all staff members.",
            ShowTotals: true,
            Wide: true);
        yield return new("Expense entries", ["Date", "Location", "Category", "Method", "Amount", "Notes"],
            report.Activity.Expenses.Select(row => new object?[] { row.Date, row.Location, row.Category, row.Method.ToString(), row.Amount, row.Notes }),
            Detail: true,
            Description: "Individual posted expense transactions during the selected period.");
    }

    private static IEnumerable<FinanceReportTable> Stock(FinancialMonthRange report)
    {
        var activity = report.Activity;
        var details = report.Details;
        yield return new("Inventory at cost", ["Measure", "Value"],
        [
            ["Opening stock", details?.OpeningAssets.Stock],
            ["Closing stock", details?.ClosingAssets.Stock],
            ["Stock received during period", details?.TotalStockReceived],
            ["Cost of goods sold", report.Actual.Cogs],
            ["Damage and waste cost", activity.DamageAndWaste],
            ["Stocktake shortages", activity.StocktakeShortages],
            ["Stocktake overages", activity.StocktakeOverages],
            ["Other net stock adjustments", activity.OtherStockVariance],
            ["Net effect of stock adjustments on profit", report.Actual.StockVariance]
        ],
            Description: "Opening vs closing stock valuation alongside COGS, receipts, and write-offs.");
        yield return new("Stock adjustments by reason", ["Reason", "Loss at cost", "Gain at cost", "Net adjustment"],
            activity.StockMovements.GroupBy(row => row.Reason).OrderBy(group => group.Key).Select(group => new object?[]
            {
                group.Key, -group.Where(row => row.Value < 0).Sum(row => row.Value),
                group.Where(row => row.Value > 0).Sum(row => row.Value), group.Sum(row => row.Value)
            }),
            Description: "Inventory losses and gains grouped by recorded reason.",
            ShowTotals: true);
        yield return new("Completed stocktakes", ["Date", "Location", "Stocktake", "Items counted", "Shortage at cost", "Overage at cost", "Reason"],
            StocktakeRows(activity), Detail: true, Description: "Physical inventory counts completed in this period.");
        yield return new("Stock adjustment entries", ["Date", "Location", "Item", "Reason", "Quantity change", "Unit cost", "Value change", "Notes"],
            activity.StockMovements.Select(row => new object?[]
            {
                row.Date, row.Location, row.Product, row.Reason, $"{row.Quantity:0.###} {row.Unit}", row.Cost, row.Value, row.Notes
            }), Detail: true, Description: "Item-level inventory adjustments, damages, and write-offs.");
        yield return new("Stock transfers", ["Date", "From", "To", "Items", "Transfer value", "Notes"],
            activity.StockTransfers.Select(row => new object?[] { row.Date, row.From, row.To, row.Items, row.Value, row.Notes }), Detail: true,
            Description: "Inter-location stock transfers recorded in the period.");
    }

    private static IEnumerable<object?[]> StocktakeRows(FinanceReportActivity activity)
    {
        var changes = activity.StockMovements.ToLookup(row => row.StocktakeId);
        foreach (var take in activity.Stocktakes)
        {
            var values = changes[take.Id];
            yield return [take.Date, take.Location, new FinanceReportLink($"#{take.Id}", $"/stock/takes/{take.Id}"), take.ItemsCounted,
                -values.Where(row => row.Value < 0).Sum(row => row.Value), values.Where(row => row.Value > 0).Sum(row => row.Value), take.Reason];
        }
    }

    private static IEnumerable<FinanceReportTable> Deliveries(FinancialMonthRange report)
    {
        if (report.Activity.Delivery is not { } activity) yield break;

        var breakdown = activity.Costs.ToLookup(cost => cost.Source);
        yield return new("Online delivery profit and loss", ["Activity", "Amount"],
        [
            ["Net online product sales", activity.ProductSales],
            ["Cost of products sold online", -activity.ProductCost],
            ["Online product gross profit", activity.ProductSales - activity.ProductCost],
            ["Delivery charges billed", activity.DeliveryCharges],
            ["Return fines retained", activity.ReturnFines],
            ["COD payout deductions", -breakdown["COD payout deductions"].Sum(cost => cost.Amount)],
            ["Return courier fees", -breakdown["Return courier fees"].Sum(cost => cost.Amount)],
            ["Other courier bills", -breakdown["Other courier bills"].Sum(cost => cost.Amount)],
            ["Net delivery charges and courier costs", activity.ShippingResult],
            ["Online delivery contribution before shared expenses", activity.NetContribution]
        ],
            Description: "Online order margin, delivery billing, retained fines, and posted courier expenses.");

        var periodOrders = activity.Orders.ToLookup(order => new DateOnly(order.Date.Year, order.Date.Month, 1));
        var periodCosts = activity.Costs.ToLookup(cost => new DateOnly(cost.Date.Year, cost.Date.Month, 1));
        yield return new("Online delivery results by month",
            ["Month", "Delivered", "Failed deliveries", "Product returns", "Product gross profit", "Delivery charges", "Return fines",
                "Courier costs", "Delivery result", "Online contribution"],
            report.Months.Select(month =>
            {
                var orders = periodOrders[month.Month];
                var productProfit = orders.Sum(order => order.GrossProfit);
                var charged = orders.Sum(order => order.DeliveryCharge);
                var fines = orders.Sum(order => order.ReturnFine);
                var cost = periodCosts[month.Month].Sum(row => row.Amount);
                var deliveryResult = charged + fines - cost;
                return new object?[] { month.Month.ToString("MMM yyyy"), orders.Count(order => !order.Returned && !order.ProductReturn),
                    orders.Count(order => order.Returned), orders.Count(order => order.ProductReturn), productProfit, charged, fines, cost, deliveryResult, productProfit + deliveryResult };
            }),
            Description: "Monthly order counts, returns, shipping charges, courier fees, and net contribution.",
            ShowTotals: true,
            Wide: true);
        yield return new("Delivered and returned orders", ["Date", "Bill", "Location", "Courier", "Status", "Product gross profit", "Delivery charge", "Fine", "Refund issued"],
            activity.Orders.Select(row => new object?[]
            {
                row.Date, new FinanceReportLink(row.Receipt, $"/sales/{row.Id}/bill"), row.Location, row.Courier,
                row.Returned ? "Failed delivery" : row.ProductReturn ? "Product return" : "Delivered", row.GrossProfit, row.DeliveryCharge, row.ReturnFine, row.Refund
            }), Detail: true, Description: "Order-level delivery outcomes, margins, charges, and refunds.");
        yield return new("Posted courier expenses", ["Date", "Location", "Source", "Expense", "Notes"],
            activity.Costs.Select(row => new object?[] { row.Date, row.Location, row.Source, row.Amount, row.Notes }), Detail: true,
            Description: "Courier payout deductions and return fees posted in this period.");
    }

    private static IEnumerable<FinanceReportTable> Cash(FinancialMonthRange report)
    {
        var activity = report.Activity;
        yield return new("Drawer reconciliation", ["Measure", "Amount"],
        [
            ["Opening drawer cash", report.Details?.OpeningAssets.Cash],
            ["Closing drawer cash", report.Details?.ClosingAssets.Cash],
            ["Recorded cash shortages", activity.CashShortages],
            ["Recorded cash overages", activity.CashOverages],
            ["Net effect of cash discrepancies on profit", report.Actual.CashVariance],
            ["Pending review · shortages", -activity.CashCounts.Where(row => row.Status == CashCountStatus.PendingReview && row.Difference < 0).Sum(row => row.Difference)],
            ["Pending review · overages", activity.CashCounts.Where(row => row.Status == CashCountStatus.PendingReview && row.Difference > 0).Sum(row => row.Difference)]
        ],
            Description: "Opening/closing cash balances, accepted variances, and unreviewed drawer differences.");
        yield return new("Cash and bank ledger activity", ["Account", "Activity", "Money in", "Money out", "Net movement"],
            activity.MoneyFlows.Select(row => new object?[] { row.Account, row.Activity, row.In, row.Out, row.Net }),
            Description: "Cash and bank inflows, outflows, and net movement grouped by account and activity.",
            ShowTotals: true,
            Wide: true);
        yield return new("Recorded cash discrepancies", ["Date", "Location", "Source", "Amount"],
            activity.CashVariances.Select(row => new object?[] { row.Date, row.Location, row.Source, row.Amount }), Detail: true,
            Description: "Accepted cash count variances posted into profit.");
        yield return new("Drawer cash counts", ["Date", "Location", "Expected", "Counted", "Difference", "Accepted variance", "Status", "Notes"],
            activity.CashCounts.Select(row => new object?[] { row.Date, row.Location, row.Expected, row.Counted, row.Difference,
                row.AcceptedVariance, row.Status == CashCountStatus.PendingReview ? "Pending review" : row.Status.ToString(), row.Notes }), Detail: true,
            Description: "End-of-day physical drawer count submissions and review status.");
    }

    private static IEnumerable<FinanceReportTable> Accounts(FinancialMonthRange report)
    {
        if (report.Details is not { } details) yield break;

        var opening = details.OpeningAssets;
        var closing = details.ClosingAssets;
        var balances = new List<object?[]>
        {
            new object?[] { "Drawer cash", opening.Cash, closing.Cash },
            new object?[] { "Bank / digital (business-wide)", opening.Bank, closing.Bank },
            new object?[] { "Inventory at cost", opening.Stock, closing.Stock },
            new object?[] { "Inventory in transit", opening.InTransitStock, closing.InTransitStock },
            new object?[] { "Awaiting payment clearing", opening.AwaitingClearing, closing.AwaitingClearing },
            new object?[] { "Pending delivery advances", opening.PendingDeliveryAdvances, closing.PendingDeliveryAdvances },
            new object?[] { "Customer receivables (business-wide)", opening.CustomerDue, closing.CustomerDue },
            new object?[] { "Supplier payables (business-wide)", opening.SupplierDue, closing.SupplierDue },
            new object?[] { "Loan balances (business-wide)", opening.Debt, closing.Debt }
        };
        if (report.LocationId == null)
        {
            balances.Add(["Net assets", opening.NetAssets, closing.NetAssets]);
        }
        yield return new("Opening and closing balances", ["Account", "Opening", "Closing"], balances,
            Description: "Cash, bank, inventory, receivables, payables, and loan balances from period start to end.");

        yield return new("Supplier activity", ["Supplier", "Stock received", "Payments recorded"],
            details.Suppliers.Where(row => row.StockReceived != 0m || row.PaymentsMade != 0m)
                .Select(row => new object?[]
                {
                    new FinanceReportLink(row.SupplierName,
                        $"/suppliers/{row.SupplierId}/ledger?period=custom&start={report.First:yyyy-MM-dd}&end={report.Through:yyyy-MM-dd}"),
                    row.StockReceived, row.PaymentsMade
                }),
            Description: "Stock inward value and payments recorded per active supplier.",
            ShowTotals: true);

        foreach (var (supplier, title) in new[] { (true, "Supplier balances (business-wide)"), (false, "Customer balances (business-wide)") })
        {
            var party = supplier ? "suppliers" : "customers";
            yield return new(title, ["Account", "Opening", "Closing"],
                report.Activity.PartyBalances.Where(row => row.IsSupplier == supplier).Select(row => new object?[]
                {
                    new FinanceReportLink(row.Name, $"/{party}/{row.Id}/ledger?period=custom&start={report.First:yyyy-MM-dd}&end={report.Through:yyyy-MM-dd}"),
                    row.Opening, row.Closing
                }), Detail: true, Description: supplier ? "Opening vs closing payable balance per supplier." : "Opening vs closing receivable balance per customer.");
        }
    }
}
