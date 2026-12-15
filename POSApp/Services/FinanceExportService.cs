using System.Globalization;
using ClosedXML.Excel;
using POSApp.Client.DTOs;
using POSApp.Client.Enums;

namespace POSApp.Services;

public static class FinanceExportService
{
    private const string CurrencyFormat = "#,##0.00";
    private static readonly XLColor BrandDark = XLColor.FromHtml("#0F172A");
    private static readonly XLColor BrandBlue = XLColor.FromHtml("#1E40AF");
    private static readonly XLColor HeaderBg = XLColor.FromHtml("#1E293B");
    private static readonly XLColor ZebraBg = XLColor.FromHtml("#F8FAFC");
    private static readonly XLColor TotalBg = XLColor.FromHtml("#E2E8F0");
    private static readonly XLColor SuccessGreen = XLColor.FromHtml("#047857");
    private static readonly XLColor DangerRed = XLColor.FromHtml("#B91C1C");

    public static byte[] GenerateMonthRangeExcel(FinancialMonthRange range, string currency)
    {
        using var workbook = new XLWorkbook();
        foreach (var section in FinanceReportTables.VisibleSections(range))
        {
            var sheet = workbook.AddWorksheet(section.Label.Replace("/", " and "));
            sheet.Cell(1, 1).Value = $"{range.First:MMMM yyyy} – {range.Last:MMMM yyyy}";
            sheet.Cell(2, 1).Value = $"{range.LocationName} · {currency}"
                + (range.First <= range.Through ? $" · Recorded through {range.Through:dd MMM yyyy}" : " · Future period");
            var index = 4;
            var width = 1;
            foreach (var table in FinanceReportTables.For(range, section.Id))
            {
                sheet.Cell(index, 1).Value = table.Title;
                sheet.Cell(index++, 1).Style.Font.Bold = true;
                for (var column = 0; column < table.Headings.Length; column++)
                {
                    sheet.Cell(index, column + 1).Value = table.Headings[column];
                }
                var header = sheet.Range(index, 1, index, table.Headings.Length);
                index++;
                header.Style.Font.Bold = true;
                header.Style.Font.FontColor = XLColor.White;
                header.Style.Fill.BackgroundColor = HeaderBg;
                width = Math.Max(width, table.Headings.Length);
                foreach (var row in table.Rows)
                {
                    for (var column = 0; column < row.Length; column++)
                    {
                        var cell = sheet.Cell(index, column + 1);
                        switch (row[column])
                        {
                            case FinanceReportLink link:
                                cell.Value = link.Text;
                                break;
                            case decimal value:
                                cell.Value = value;
                                cell.Style.NumberFormat.Format = CurrencyFormat;
                                break;
                            case int count:
                                cell.Value = count;
                                break;
                            case DateOnly date:
                                cell.Value = date.ToDateTime(TimeOnly.MinValue);
                                cell.Style.DateFormat.Format = "dd mmm yyyy";
                                break;
                            case string text:
                                cell.Value = text;
                                break;
                        }
                    }
                    index++;
                }
                index++;
            }
            sheet.Columns(1, width).AdjustToContents(4, Math.Max(4, index - 1), 12, 50);
        }
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public static byte[] GenerateMonthExcel(ClosingTotals totals, string currencyCode = "BDT", string storeName = "RetailPOS", bool includeDelivery = true)
    {
        using var workbook = new XLWorkbook();
        var monthName = totals.Start.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

        BuildSummarySheet(workbook, totals, monthName, currencyCode, storeName, includeDelivery);
        if (totals.Monthly?.Forecast != null)
        {
            BuildForecastSheet(workbook, totals, currencyCode, includeDelivery);
        }
        if (totals.SelectedLocationId == null && (totals.LocationBreakdown.Count > 0 || (totals.Monthly?.LocationBreakdown.Count ?? 0) > 0))
        {
            BuildLocationsSheet(workbook, totals, currencyCode);
        }
        BuildDailyBreakdownSheet(workbook, totals, currencyCode);
        BuildSuppliersSheet(workbook, totals, currencyCode);
        BuildExpensesPayrollSheet(workbook, totals, currencyCode);
        BuildAssetsSheet(workbook, totals, currencyCode, includeDelivery);

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    public static byte[] GenerateDayExcel(ClosingTotals totals, string currencyCode = "BDT", string storeName = "RetailPOS", bool includeDelivery = true)
    {
        using var workbook = new XLWorkbook();
        var dateStr = totals.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        BuildDaySummarySheet(workbook, totals, dateStr, currencyCode, storeName, includeDelivery);
        if (totals.SelectedLocationId == null && totals.LocationBreakdown.Count > 0)
        {
            BuildLocationsSheet(workbook, totals, currencyCode);
        }
        if (totals.Locations.Count > 0)
        {
            BuildDayDrawersSheet(workbook, totals, currencyCode);
        }
        if (totals.Daily?.Categories.Count > 0)
        {
            BuildDayExpensesSheet(workbook, totals, currencyCode);
        }
        if (totals.Daily?.Payments.Count > 0)
        {
            BuildDayPaymentsSheet(workbook, totals, currencyCode);
        }
        if (totals.Daily?.StockActivity is not null && (totals.Daily.StockActivity.Inward.Count > 0 || totals.Daily.StockActivity.Outward.Count > 0))
        {
            BuildDayStockSheet(workbook, totals, currencyCode);
        }

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static void BuildDaySummarySheet(XLWorkbook workbook, ClosingTotals totals, string dateStr, string currency, string storeName, bool includeDelivery)
    {
        var ws = workbook.Worksheets.Add("Day Overview");
        ws.ShowGridLines = true;

        ws.Cell("A1").Value = (storeName ?? "RetailPOS").ToUpperInvariant();
        ws.Cell("A1").Style.Font.Bold = true;
        ws.Cell("A1").Style.Font.FontSize = 16;
        ws.Cell("A1").Style.Font.FontColor = BrandBlue;

        var subtitle = totals.SelectedLocationName != null
            ? $"Daily Financial Closing Report · {totals.SelectedLocationName} · {dateStr}"
            : $"Daily Financial Closing Report · {dateStr}";
        ws.Cell("A2").Value = subtitle;
        ws.Cell("A2").Style.Font.Bold = true;
        ws.Cell("A2").Style.Font.FontSize = 12;
        ws.Cell("A2").Style.Font.FontColor = BrandDark;

        var locationTag = totals.SelectedLocationName != null ? $"Location: {totals.SelectedLocationName} · " : "";
        var closedText = totals.ClosedAt is { } closedAt
            ? $"Closed at {TimeZoneInfo.ConvertTime(closedAt.ToUniversalTime(), BusinessTime.AmbientZone ?? TimeZoneInfo.Utc):yyyy-MM-dd HH:mm}"
            : "Provisional (Open)";
        ws.Cell("A3").Value = $"{locationTag}Status: {closedText} · Currency: {currency}";
        ws.Cell("A3").Style.Font.Italic = true;
        ws.Cell("A3").Style.Font.FontSize = 10;
        ws.Cell("A3").Style.Font.FontColor = XLColor.SlateGray;

        var r = 5;

        void DrawKpiTable(string title, (string Label, decimal Value, bool Highlight, bool IsNegativeGood)[] rows)
        {
            ws.Cell(r, 1).Value = title;
            ws.Cell(r, 1).Style.Font.Bold = true;
            ws.Cell(r, 1).Style.Font.FontSize = 11;
            ws.Cell(r, 1).Style.Font.FontColor = BrandBlue;
            r++;

            var header = ws.Range(r, 1, r, 2);
            ws.Cell(r, 1).Value = "Metric";
            ws.Cell(r, 2).Value = $"Amount ({currency})";
            header.Style.Font.Bold = true;
            header.Style.Font.FontColor = XLColor.White;
            header.Style.Fill.BackgroundColor = BrandDark;
            ws.Cell(r, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
            ws.Cell(r, 2).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            r++;

            foreach (var row in rows)
            {
                ws.Cell(r, 1).Value = row.Label;
                ws.Cell(r, 2).Value = row.Value;
                ws.Cell(r, 2).Style.NumberFormat.Format = CurrencyFormat;

                if (row.Highlight)
                {
                    ws.Range(r, 1, r, 2).Style.Font.Bold = true;
                    ws.Range(r, 1, r, 2).Style.Fill.BackgroundColor = TotalBg;
                    ws.Cell(r, 2).Style.Font.FontColor = (row.Value >= 0 != row.IsNegativeGood) ? SuccessGreen : DangerRed;
                }
                r++;
            }
            r++;
        }

        var grossProfit = totals.Revenue - totals.Cogs;

        var tradingRows = new List<(string Label, decimal Value, bool Highlight, bool IsNegativeGood)>
        {
            ("Gross Sales Revenue", totals.Revenue, false, false),
            ("Cost of Goods Sold (COGS)", -totals.Cogs, false, true),
            ("Gross Profit on Sales", grossProfit, true, false)
        };
        if (includeDelivery)
        {
            tradingRows.Add(("Delivery Income", totals.DeliveryIncome, false, false));
            tradingRows.Add(("Delivery Return Fines", totals.DeliveryFines, false, false));
        }
        tradingRows.AddRange(
        [
            ("Operating Expenses", -totals.Expenses, false, true),
            ("Staff Salaries / Payroll", -totals.Salaries, false, true),
            ("Stock Adjustment / Variance", totals.StockVariance, false, false),
            ("Cash count difference", FinanceProfit.CashVariance(totals), false, false),
            ("Net Operating Profit", FinanceProfit.Net(totals), true, false)
        ]);
        DrawKpiTable("Trading & Profitability", tradingRows.ToArray());

        var totalInflows = totals.CashIn + totals.BankIn;
        var totalOutflows = totals.CashOut + totals.BankOut;
        var netCashFlow = totalInflows - totalOutflows;

        DrawKpiTable("Cash & Bank Liquidity",
        [
            ("Opening Drawer Cash", totals.OpeningCash, false, false),
            ("Opening Bank Balance", totals.OpeningBank, false, false),
            ("Total Inflows (Cash & Bank)", totalInflows, false, false),
            ("Total Outflows (Cash & Bank)", -totalOutflows, false, true),
            ("Net Day Cash Flow", netCashFlow, true, false),
            ("Expected Closing Cash", totals.ClosingCash, false, false),
            ("Expected Closing Bank", totals.ClosingBank, false, false),
            ("Counted Cash (Drawers)", totals.CountedCash ?? totals.ClosingCash, false, false),
            ("Cash Variance / Drawer Discrepancy", FinanceProfit.CashVariance(totals), true, false)
        ]);

        DrawKpiTable("Receivables & Payables Position",
        [
            ("Outstanding Customer Due (Receivable)", totals.CustomerDue, false, false),
            ("Outstanding Supplier Due (Payable)", totals.SupplierDue, false, true),
            ("Outstanding Lender Debt (Payable)", totals.OutstandingDebt, false, true),
            ("Closing Stock Valuation", totals.StockValue, true, false)
        ]);

        ws.Columns(1, 2).AdjustToContents();
        ws.Column(1).Width = Math.Max(ws.Column(1).Width, 40);
        ws.Column(2).Width = Math.Max(ws.Column(2).Width, 22);
    }

    private static void BuildDayDrawersSheet(XLWorkbook workbook, ClosingTotals totals, string currency)
    {
        var ws = workbook.Worksheets.Add("Cash Drawers");
        ws.ShowGridLines = true;

        ws.Cell("A1").Value = "Stock Location / Drawer";
        ws.Cell("B1").Value = "Status";
        ws.Cell("C1").Value = "Opening Cash";
        ws.Cell("D1").Value = "Expected Cash";
        ws.Cell("E1").Value = "Counted Cash";
        ws.Cell("F1").Value = "Discrepancy";

        var header = ws.Range("A1:F1");
        header.Style.Font.Bold = true;
        header.Style.Font.FontColor = XLColor.White;
        header.Style.Fill.BackgroundColor = BrandDark;
        for (var c = 3; c <= 6; c++)
        {
            ws.Cell(1, c).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        }

        var r = 2;
        foreach (var drawer in totals.Locations)
        {
            ws.Cell(r, 1).Value = drawer.Location;
            ws.Cell(r, 2).Value = drawer.Status;
            ws.Cell(r, 3).Value = drawer.Opening;
            ws.Cell(r, 4).Value = drawer.Expected;
            ws.Cell(r, 5).Value = drawer.Counted ?? drawer.Expected;
            ws.Cell(r, 6).Value = drawer.Difference ?? 0m;

            for (var c = 3; c <= 6; c++)
            {
                ws.Cell(r, c).Style.NumberFormat.Format = CurrencyFormat;
            }

            if ((drawer.Difference ?? 0m) != 0)
            {
                ws.Cell(r, 6).Style.Font.Bold = true;
                ws.Cell(r, 6).Style.Font.FontColor = (drawer.Difference ?? 0m) > 0 ? SuccessGreen : DangerRed;
            }

            r++;
        }

        ws.Columns(1, 6).AdjustToContents();
    }

    private static void BuildDayExpensesSheet(XLWorkbook workbook, ClosingTotals totals, string currency)
    {
        var categories = totals.Daily?.Categories ?? [];
        if (categories.Count == 0) return;

        var ws = workbook.Worksheets.Add("Expense Categories");
        ws.ShowGridLines = true;

        ws.Cell("A1").Value = "Expense Category";
        ws.Cell("B1").Value = $"Total Amount ({currency})";
        ws.Cell("C1").Value = "% of Total Spend";

        var header = ws.Range("A1:C1");
        header.Style.Font.Bold = true;
        header.Style.Font.FontColor = XLColor.White;
        header.Style.Fill.BackgroundColor = BrandDark;
        ws.Cell("B1").Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        ws.Cell("C1").Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;

        var totalSpend = categories.Sum(c => c.Amount);
        var r = 2;

        foreach (var cat in categories.OrderByDescending(c => c.Amount))
        {
            ws.Cell(r, 1).Value = cat.Name;
            ws.Cell(r, 2).Value = cat.Amount;
            ws.Cell(r, 2).Style.NumberFormat.Format = CurrencyFormat;
            ws.Cell(r, 3).Value = totalSpend > 0 ? (cat.Amount / totalSpend) : 0m;
            ws.Cell(r, 3).Style.NumberFormat.Format = "0.0%";
            r++;
        }

        ws.Cell(r, 1).Value = "Total Operating Spend";
        ws.Cell(r, 2).FormulaA1 = $"=SUM(B2:B{r - 1})";
        ws.Cell(r, 3).Value = 1.0m;
        ws.Cell(r, 2).Style.NumberFormat.Format = CurrencyFormat;
        ws.Cell(r, 3).Style.NumberFormat.Format = "0.0%";

        var totalRange = ws.Range(r, 1, r, 3);
        totalRange.Style.Font.Bold = true;
        totalRange.Style.Fill.BackgroundColor = TotalBg;
        totalRange.Style.Border.TopBorder = XLBorderStyleValues.Thin;
        totalRange.Style.Border.BottomBorder = XLBorderStyleValues.Double;

        ws.Columns(1, 3).AdjustToContents();
        ws.Column(1).Width = Math.Max(ws.Column(1).Width, 32);
    }

    private static void BuildDayPaymentsSheet(XLWorkbook workbook, ClosingTotals totals, string currency)
    {
        var payments = totals.Daily?.Payments ?? [];
        if (payments.Count == 0) return;

        var ws = workbook.Worksheets.Add("Itemized Transactions");
        ws.ShowGridLines = true;

        ws.Cell("A1").Value = "Time";
        ws.Cell("B1").Value = "Type";
        ws.Cell("C1").Value = "Party / Description";
        ws.Cell("D1").Value = "Account";
        ws.Cell("E1").Value = "Payment Method";
        ws.Cell("F1").Value = $"Amount ({currency})";
        ws.Cell("G1").Value = "Notes";

        var header = ws.Range("A1:G1");
        header.Style.Font.Bold = true;
        header.Style.Font.FontColor = XLColor.White;
        header.Style.Fill.BackgroundColor = BrandDark;
        ws.Cell("F1").Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;

        var zone = BusinessTime.AmbientZone ?? TimeZoneInfo.Utc;
        var r = 2;
        foreach (var p in payments.OrderBy(payment => payment.At))
        {
            ws.Cell(r, 1).Value = TimeZoneInfo.ConvertTime(p.At.ToUniversalTime(), zone).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            ws.Cell(r, 2).Value = p.IsStockIn ? "Stock In (Supplier)" : p.Type;
            ws.Cell(r, 3).Value = p.Party;
            ws.Cell(r, 4).Value = p.Account;
            ws.Cell(r, 5).Value = p.CustomMethod ?? p.Method.ToString();
            ws.Cell(r, 6).Value = p.Amount;
            ws.Cell(r, 6).Style.NumberFormat.Format = CurrencyFormat;
            ws.Cell(r, 7).Value = p.Notes ?? "";

            if (r % 2 == 1)
            {
                ws.Range(r, 1, r, 7).Style.Fill.BackgroundColor = ZebraBg;
            }
            r++;
        }

        ws.Cell(r, 1).Value = "Total Net Flow";
        ws.Cell(r, 6).FormulaA1 = $"=SUMIF(B2:B{r - 1},\"<>Stock In (Supplier)\",F2:F{r - 1})";
        ws.Cell(r, 6).Style.NumberFormat.Format = CurrencyFormat;

        var totalRange = ws.Range(r, 1, r, 7);
        totalRange.Style.Font.Bold = true;
        totalRange.Style.Fill.BackgroundColor = TotalBg;
        totalRange.Style.Border.TopBorder = XLBorderStyleValues.Thin;
        totalRange.Style.Border.BottomBorder = XLBorderStyleValues.Double;

        ws.Columns(1, 7).AdjustToContents();
        ws.Column(3).Width = Math.Max(ws.Column(3).Width, 24);
        ws.Column(7).Width = Math.Max(ws.Column(7).Width, 30);
    }

    private static void BuildDayStockSheet(XLWorkbook workbook, ClosingTotals totals, string currency)
    {
        var stock = totals.Daily?.StockActivity;
        if (stock == null || (stock.Inward.Count == 0 && stock.Outward.Count == 0)) return;

        var ws = workbook.Worksheets.Add("Stock Activity (In-Out)");
        ws.ShowGridLines = true;

        var zone = BusinessTime.AmbientZone ?? TimeZoneInfo.Utc;

        // KPI Summary Block
        ws.Cell("A1").Value = "STOCK ACTIVITY SUMMARY";
        ws.Cell("A1").Style.Font.Bold = true;
        ws.Cell("A1").Style.Font.FontSize = 13;
        ws.Cell("A1").Style.Font.FontColor = BrandBlue;

        ws.Cell("A3").Value = "Metric";
        ws.Cell("B3").Value = "Units";
        ws.Cell("C3").Value = $"Value ({currency})";
        var kpiHeader = ws.Range("A3:C3");
        kpiHeader.Style.Font.Bold = true;
        kpiHeader.Style.Font.FontColor = XLColor.White;
        kpiHeader.Style.Fill.BackgroundColor = BrandDark;

        ws.Cell("A4").Value = "Total Stock In (Purchases / Inward)";
        ws.Cell("B4").Value = stock.TotalStockInUnits;
        ws.Cell("C4").Value = stock.TotalStockInValue;
        ws.Cell("C4").Style.NumberFormat.Format = CurrencyFormat;

        ws.Cell("A5").Value = "Total Stock Out (Sales COGS / Waste)";
        ws.Cell("B5").Value = stock.TotalStockOutUnits;
        ws.Cell("C5").Value = stock.TotalStockOutValue;
        ws.Cell("C5").Style.NumberFormat.Format = CurrencyFormat;

        ws.Cell("A6").Value = "Net Stock Change";
        ws.Cell("B6").Value = stock.NetStockUnitsChange;
        ws.Cell("C6").Value = stock.NetStockValueChange;
        ws.Cell("C6").Style.NumberFormat.Format = CurrencyFormat;
        ws.Range("A6:C6").Style.Font.Bold = true;
        ws.Range("A6:C6").Style.Fill.BackgroundColor = TotalBg;

        var r = 8;
        if (stock.Inward.Count > 0)
        {
            ws.Cell(r, 1).Value = "INWARD DELIVERIES (STOCK IN)";
            ws.Cell(r, 1).Style.Font.Bold = true;
            ws.Cell(r, 1).Style.Font.FontColor = SuccessGreen;
            r++;

            string[] inHeaders = ["Time", "Supplier", "Stock Location", "Reference", "Items", "Units", $"Value ({currency})", "Notes"];
            for (var c = 0; c < inHeaders.Length; c++)
            {
                var cell = ws.Cell(r, c + 1);
                cell.Value = inHeaders[c];
                cell.Style.Font.Bold = true;
                cell.Style.Font.FontColor = XLColor.White;
                cell.Style.Fill.BackgroundColor = BrandDark;
                if (c >= 4 && c <= 6) cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            }
            r++;

            foreach (var item in stock.Inward)
            {
                ws.Cell(r, 1).Value = TimeZoneInfo.ConvertTime(item.At.ToUniversalTime(), zone).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                ws.Cell(r, 2).Value = item.SupplierName;
                ws.Cell(r, 3).Value = item.LocationName;
                ws.Cell(r, 4).Value = $"#{item.PurchaseId} " + (string.IsNullOrWhiteSpace(item.PurchaseNumber) ? "" : item.PurchaseNumber);
                ws.Cell(r, 5).Value = item.ItemCount;
                ws.Cell(r, 6).Value = item.TotalQuantity;
                ws.Cell(r, 7).Value = item.TotalAmount;
                ws.Cell(r, 7).Style.NumberFormat.Format = CurrencyFormat;
                ws.Cell(r, 8).Value = item.Notes ?? "";

                if (r % 2 == 1) ws.Range(r, 1, r, 8).Style.Fill.BackgroundColor = ZebraBg;
                r++;
            }
            r++;
        }

        if (stock.Outward.Count > 0)
        {
            ws.Cell(r, 1).Value = "OUTWARD MOVEMENTS (STOCK OUT)";
            ws.Cell(r, 1).Style.Font.Bold = true;
            ws.Cell(r, 1).Style.Font.FontColor = DangerRed;
            r++;

            string[] outHeaders = ["Time", "Type", "Description", "Location", "Units", $"Cost Value ({currency})", "Notes"];
            for (var c = 0; c < outHeaders.Length; c++)
            {
                var cell = ws.Cell(r, c + 1);
                cell.Value = outHeaders[c];
                cell.Style.Font.Bold = true;
                cell.Style.Font.FontColor = XLColor.White;
                cell.Style.Fill.BackgroundColor = BrandDark;
                if (c >= 4 && c <= 5) cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            }
            r++;

            foreach (var item in stock.Outward)
            {
                ws.Cell(r, 1).Value = TimeZoneInfo.ConvertTime(item.At.ToUniversalTime(), zone).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
                ws.Cell(r, 2).Value = item.Type;
                ws.Cell(r, 3).Value = item.Description;
                ws.Cell(r, 4).Value = item.LocationName;
                ws.Cell(r, 5).Value = item.TotalQuantity;
                ws.Cell(r, 6).Value = item.TotalCostValue;
                ws.Cell(r, 6).Style.NumberFormat.Format = CurrencyFormat;
                ws.Cell(r, 7).Value = item.Notes ?? "";

                if (r % 2 == 1) ws.Range(r, 1, r, 7).Style.Fill.BackgroundColor = ZebraBg;
                r++;
            }
        }

        ws.Columns(1, 8).AdjustToContents();
    }

    private static void BuildSummarySheet(XLWorkbook workbook, ClosingTotals totals, string monthName, string currency, string storeName, bool includeDelivery)
    {
        var ws = workbook.Worksheets.Add("Overview");
        ws.ShowGridLines = true;

        // Title Block
        ws.Cell("A1").Value = (storeName ?? "RetailPOS").ToUpperInvariant();
        ws.Cell("A1").Style.Font.Bold = true;
        ws.Cell("A1").Style.Font.FontSize = 16;
        ws.Cell("A1").Style.Font.FontColor = BrandBlue;

        var subtitle = totals.SelectedLocationName != null
            ? $"Monthly Financial Closing Report · {totals.SelectedLocationName} · {monthName}"
            : $"Monthly Financial Closing Report · {monthName}";
        ws.Cell("A2").Value = subtitle;
        ws.Cell("A2").Style.Font.Bold = true;
        ws.Cell("A2").Style.Font.FontSize = 12;
        ws.Cell("A2").Style.Font.FontColor = BrandDark;

        var locationTag = totals.SelectedLocationName != null ? $"Location: {totals.SelectedLocationName} · " : "";
        var closedText = totals.ClosedAt is { } closedAt
            ? $"Closed at {TimeZoneInfo.ConvertTime(closedAt.ToUniversalTime(), BusinessTime.AmbientZone ?? TimeZoneInfo.Utc):yyyy-MM-dd HH:mm}"
            : "Provisional (Open)";
        ws.Cell("A3").Value = $"{locationTag}Status: {closedText} · Currency: {currency}";
        ws.Cell("A3").Style.Font.Italic = true;
        ws.Cell("A3").Style.Font.FontSize = 10;
        ws.Cell("A3").Style.Font.FontColor = XLColor.SlateGray;

        var monthly = totals.Monthly;
        var r = 5;

        // Helper to draw a KPI summary table
        void DrawKpiTable(string title, (string Label, decimal Value, bool Highlight, bool IsNegativeGood)[] rows)
        {
            ws.Cell(r, 1).Value = title;
            ws.Range(r, 1, r, 2).Merge();
            ws.Cell(r, 1).Style.Fill.BackgroundColor = HeaderBg;
            ws.Cell(r, 1).Style.Font.Bold = true;
            ws.Cell(r, 1).Style.Font.FontColor = XLColor.White;
            ws.Cell(r, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;
            r++;

            foreach (var row in rows)
            {
                ws.Cell(r, 1).Value = row.Label;
                ws.Cell(r, 2).Value = row.Value;
                ws.Cell(r, 2).Style.NumberFormat.Format = CurrencyFormat;

                if (row.Highlight)
                {
                    ws.Cell(r, 1).Style.Font.Bold = true;
                    ws.Cell(r, 2).Style.Font.Bold = true;
                    if (row.Value >= 0)
                    {
                        ws.Cell(r, 2).Style.Font.FontColor = row.IsNegativeGood ? DangerRed : SuccessGreen;
                    }
                    else
                    {
                        ws.Cell(r, 2).Style.Font.FontColor = row.IsNegativeGood ? SuccessGreen : DangerRed;
                    }
                }
                r++;
            }
            r++;
        }

        DrawKpiTable("1. PRESENT OFFICE CASH & FUNDS",
        [
            ("Physical cash in location drawers", monthly?.ClosingAssets.Cash ?? totals.ClosingCash, false, false),
            ("Bank / digital balance (MAIN)", totals.ClosingBank, false, false),
            ("Total available closing funds", (monthly?.ClosingAssets.Cash ?? totals.ClosingCash) + totals.ClosingBank, true, false)
        ]);

        DrawKpiTable("2. DUE & PAY STATUS",
        [
            ("Total supplier payments made (tSupPayment)", monthly?.TotalSupplierPaid ?? totals.SupplierPaid, false, false),
            ("Total stock inventory received (Stock in)", monthly?.TotalStockReceived ?? totals.PurchaseTotal, false, false),
            ("Outstanding suppliers due (Payable)", monthly?.ClosingAssets.SupplierDue ?? totals.SupplierDue, true, true),
            ("Customer balance due (Receivable)", monthly?.ClosingAssets.CustomerDue ?? totals.CustomerDue, false, false)
        ]);

        var salesStatusRows = new List<(string Label, decimal Value, bool Highlight, bool IsNegativeGood)>
        {
            ("Total net sales", monthly?.TotalSales ?? totals.Revenue, true, false),
            ("Cost of goods sold (COGS)", totals.Cogs, false, false),
            ("Sales profit (Gross profit)", monthly?.SalesProfit ?? (totals.Revenue - totals.Cogs), true, false)
        };
        if (includeDelivery)
        {
            salesStatusRows.Add(("Delivery income", monthly?.DeliveryIncome ?? totals.DeliveryIncome, false, false));
            salesStatusRows.Add(("Delivery return fines", monthly?.DeliveryFines ?? totals.DeliveryFines, false, false));
        }
        salesStatusRows.AddRange(
        [
            ("Operational expenses", monthly?.Expenses ?? totals.Expenses, false, true),
            ("Payroll payouts (Salaries & advances)", monthly?.Payroll ?? totals.PayrollPaid, false, true),
            ("Total spend (Expenses + Payroll)", (monthly?.Expenses ?? totals.Expenses) + (monthly?.Payroll ?? totals.PayrollPaid), false, true),
            ("Net trading profit", monthly?.NetProfit ?? FinanceProfit.Net(totals), true, false)
        ]);
        DrawKpiTable("3. SALES STATUS & TRADING RESULTS", salesStatusRows.ToArray());

        if (monthly is not null)
        {
            DrawKpiTable("4. ASSET BUILT & EQUITY GROWTH",
            [
                ("Opening net assets (Month start)", monthly.OpeningAssets.NetAssets, false, false),
                ("Closing net assets (Month end)", monthly.ClosingAssets.NetAssets, false, false),
                ("Assets built this month (Net asset growth)", monthly.AssetGrowth, true, false)
            ]);
        }

        ws.Columns(1, 2).AdjustToContents();
        ws.Column(1).Width = Math.Max(ws.Column(1).Width, 42);
        ws.Column(2).Width = Math.Max(ws.Column(2).Width, 22);
    }

    private static void BuildLocationsSheet(XLWorkbook workbook, ClosingTotals totals, string currency)
    {
        var ws = workbook.Worksheets.Add("Stock Locations");
        ws.ShowGridLines = true;

        string[] headers =
        [
            "Store Location", "Net Sales", "Cost of Goods (COGS)", "Sales Profit",
            "Margin %", "Stock Received (tStok In)", "Inventory Value"
        ];

        for (var col = 0; col < headers.Length; col++)
        {
            var cell = ws.Cell(1, col + 1);
            cell.Value = headers[col];
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Fill.BackgroundColor = BrandDark;
            cell.Style.Alignment.Horizontal = col == 0 ? XLAlignmentHorizontalValues.Left : XLAlignmentHorizontalValues.Right;
        }

        var locations = totals.Monthly?.LocationBreakdown.Count > 0
            ? totals.Monthly.LocationBreakdown
            : totals.LocationBreakdown;
        var row = 2;

        foreach (var loc in locations)
        {
            ws.Cell(row, 1).Value = loc.LocationName;
            ws.Cell(row, 2).Value = loc.Sales;
            ws.Cell(row, 3).Value = loc.Cogs;
            ws.Cell(row, 4).Value = loc.SalesProfit;
            ws.Cell(row, 5).FormulaA1 = $"=IF(B{row}>0, D{row}/B{row}, 0)";
            ws.Cell(row, 6).Value = loc.StockReceived;
            ws.Cell(row, 7).Value = loc.StockValue;

            ws.Cell(row, 2).Style.NumberFormat.Format = CurrencyFormat;
            ws.Cell(row, 3).Style.NumberFormat.Format = CurrencyFormat;
            ws.Cell(row, 4).Style.NumberFormat.Format = CurrencyFormat;
            ws.Cell(row, 5).Style.NumberFormat.Format = "0.0%";
            ws.Cell(row, 6).Style.NumberFormat.Format = CurrencyFormat;
            ws.Cell(row, 7).Style.NumberFormat.Format = CurrencyFormat;

            if (row % 2 == 0)
            {
                ws.Range(row, 1, row, 7).Style.Fill.BackgroundColor = ZebraBg;
            }

            row++;
        }

        if (locations.Count > 0)
        {
            ws.Cell(row, 1).Value = $"Total ({locations.Count} locations)";
            ws.Cell(row, 2).FormulaA1 = $"=SUM(B2:B{row - 1})";
            ws.Cell(row, 3).FormulaA1 = $"=SUM(C2:C{row - 1})";
            ws.Cell(row, 4).FormulaA1 = $"=SUM(D2:D{row - 1})";
            ws.Cell(row, 5).FormulaA1 = $"=IF(B{row}>0, D{row}/B{row}, 0)";
            ws.Cell(row, 6).FormulaA1 = $"=SUM(F2:F{row - 1})";
            ws.Cell(row, 7).FormulaA1 = $"=SUM(G2:G{row - 1})";

            ws.Cell(row, 2).Style.NumberFormat.Format = CurrencyFormat;
            ws.Cell(row, 3).Style.NumberFormat.Format = CurrencyFormat;
            ws.Cell(row, 4).Style.NumberFormat.Format = CurrencyFormat;
            ws.Cell(row, 5).Style.NumberFormat.Format = "0.0%";
            ws.Cell(row, 6).Style.NumberFormat.Format = CurrencyFormat;
            ws.Cell(row, 7).Style.NumberFormat.Format = CurrencyFormat;

            var totalRange = ws.Range(row, 1, row, 7);
            totalRange.Style.Font.Bold = true;
            totalRange.Style.Fill.BackgroundColor = TotalBg;
            totalRange.Style.Border.TopBorder = XLBorderStyleValues.Thin;
            totalRange.Style.Border.BottomBorder = XLBorderStyleValues.Double;
        }

        ws.Columns(1, 7).AdjustToContents();
        ws.Column(1).Width = Math.Max(ws.Column(1).Width, 28);
    }

    private static void BuildDailyBreakdownSheet(XLWorkbook workbook, ClosingTotals totals, string currency)
    {
        var ws = workbook.Worksheets.Add("Daily Breakdown");
        ws.ShowGridLines = true;

        string[] headers =
        [
            "Date", "Day", "Sales", "COGS", "Sales profit", "Supplier paid",
            "Stock received", "Expenses", "Payroll paid", "Total spend", "Stock variance", "Net result"
        ];

        for (var col = 0; col < headers.Length; col++)
        {
            var cell = ws.Cell(1, col + 1);
            cell.Value = headers[col];
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Fill.BackgroundColor = BrandBlue;
            cell.Style.Alignment.Horizontal = col <= 1 ? XLAlignmentHorizontalValues.Left : XLAlignmentHorizontalValues.Right;
        }

        var days = totals.Monthly?.Days ?? [];
        var row = 2;

        foreach (var day in days)
        {
            ws.Cell(row, 1).Value = day.Date.ToString("yyyy-MM-dd");
            ws.Cell(row, 2).Value = day.Date.ToString("ddd");
            ws.Cell(row, 3).Value = day.Sales;
            ws.Cell(row, 4).Value = day.Cogs;
            ws.Cell(row, 5).Value = day.SalesProfit;
            ws.Cell(row, 6).Value = day.SupplierPaid;
            ws.Cell(row, 7).Value = day.StockReceived;
            ws.Cell(row, 8).Value = day.Expenses;
            ws.Cell(row, 9).Value = day.Payroll;
            ws.Cell(row, 10).Value = day.TotalSpend;
            ws.Cell(row, 11).Value = day.StockVariance;
            ws.Cell(row, 12).Value = day.NetProfit;

            for (var c = 3; c <= 12; c++)
            {
                ws.Cell(row, c).Style.NumberFormat.Format = CurrencyFormat;
            }

            if (row % 2 == 0)
            {
                ws.Range(row, 1, row, 12).Style.Fill.BackgroundColor = ZebraBg;
            }

            row++;
        }

        // Totals row
        if (days.Count > 0)
        {
            ws.Cell(row, 1).Value = "Total";
            ws.Cell(row, 2).Value = $"{days.Count} days";
            for (var c = 3; c <= 12; c++)
            {
                var colLetter = ws.Column(c).ColumnLetter();
                ws.Cell(row, c).FormulaA1 = $"=SUM({colLetter}2:{colLetter}{row - 1})";
                ws.Cell(row, c).Style.NumberFormat.Format = CurrencyFormat;
            }

            var totalRange = ws.Range(row, 1, row, 12);
            totalRange.Style.Font.Bold = true;
            totalRange.Style.Fill.BackgroundColor = TotalBg;
            totalRange.Style.Border.TopBorder = XLBorderStyleValues.Thin;
            totalRange.Style.Border.BottomBorder = XLBorderStyleValues.Double;
        }

        ws.Columns(1, 12).AdjustToContents();
    }

    private static void BuildSuppliersSheet(XLWorkbook workbook, ClosingTotals totals, string currency)
    {
        var ws = workbook.Worksheets.Add("Suppliers");
        ws.ShowGridLines = true;

        string[] headers = ["Supplier Name", "Stock Received (tStok In)", "Payments Paid (supPayment)", "Current Balance / Due"];

        for (var col = 0; col < headers.Length; col++)
        {
            var cell = ws.Cell(1, col + 1);
            cell.Value = headers[col];
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Fill.BackgroundColor = BrandDark;
            cell.Style.Alignment.Horizontal = col == 0 ? XLAlignmentHorizontalValues.Left : XLAlignmentHorizontalValues.Right;
        }

        var suppliers = totals.Monthly?.Suppliers ?? [];
        var row = 2;

        foreach (var sup in suppliers)
        {
            ws.Cell(row, 1).Value = sup.SupplierName;
            ws.Cell(row, 2).Value = sup.StockReceived;
            ws.Cell(row, 3).Value = sup.PaymentsMade;
            ws.Cell(row, 4).Value = sup.CurrentDue;

            for (var c = 2; c <= 4; c++)
            {
                ws.Cell(row, c).Style.NumberFormat.Format = CurrencyFormat;
            }

            if (row % 2 == 0)
            {
                ws.Range(row, 1, row, 4).Style.Fill.BackgroundColor = ZebraBg;
            }

            row++;
        }

        if (suppliers.Count > 0)
        {
            ws.Cell(row, 1).Value = "Total";
            for (var c = 2; c <= 4; c++)
            {
                var colLetter = ws.Column(c).ColumnLetter();
                ws.Cell(row, c).FormulaA1 = $"=SUM({colLetter}2:{colLetter}{row - 1})";
                ws.Cell(row, c).Style.NumberFormat.Format = CurrencyFormat;
            }

            var totalRange = ws.Range(row, 1, row, 4);
            totalRange.Style.Font.Bold = true;
            totalRange.Style.Fill.BackgroundColor = TotalBg;
            totalRange.Style.Border.TopBorder = XLBorderStyleValues.Thin;
            totalRange.Style.Border.BottomBorder = XLBorderStyleValues.Double;
        }

        ws.Columns(1, 4).AdjustToContents();
        ws.Column(1).Width = Math.Max(ws.Column(1).Width, 32);
    }

    private static void BuildExpensesPayrollSheet(XLWorkbook workbook, ClosingTotals totals, string currency)
    {
        var ws = workbook.Worksheets.Add("Expenses & Payroll");
        ws.ShowGridLines = true;

        // Table 1: Expenses by category
        ws.Cell("A1").Value = "Expense Category";
        ws.Cell("B1").Value = "Amount Spent";
        ws.Range("A1:B1").Style.Font.Bold = true;
        ws.Range("A1:B1").Style.Font.FontColor = XLColor.White;
        ws.Range("A1:B1").Style.Fill.BackgroundColor = HeaderBg;
        ws.Cell("B1").Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;

        var categories = totals.Monthly?.Categories ?? [];
        var r = 2;
        foreach (var cat in categories)
        {
            ws.Cell(r, 1).Value = string.IsNullOrWhiteSpace(cat.Name) ? (cat.Category == ExpenseCategory.Refreshments ? "Snacks / refreshments" : cat.Category.ToString()) : cat.Name;
            ws.Cell(r, 2).Value = cat.Amount;
            ws.Cell(r, 2).Style.NumberFormat.Format = CurrencyFormat;
            r++;
        }

        if (categories.Count > 0)
        {
            ws.Cell(r, 1).Value = "Total expenses";
            ws.Cell(r, 2).FormulaA1 = $"=SUM(B2:B{r - 1})";
            ws.Cell(r, 2).Style.NumberFormat.Format = CurrencyFormat;
            ws.Range(r, 1, r, 2).Style.Font.Bold = true;
            ws.Range(r, 1, r, 2).Style.Fill.BackgroundColor = TotalBg;
            ws.Range(r, 1, r, 2).Style.Border.TopBorder = XLBorderStyleValues.Thin;
            r += 2;
        }

        // Table 2: Payroll taken by employee
        ws.Cell(r, 1).Value = "Employee Name";
        ws.Cell(r, 2).Value = "Monthly Salary";
        ws.Cell(r, 3).Value = "Salary Paid";
        ws.Cell(r, 4).Value = "Bonus Paid";
        ws.Cell(r, 5).Value = "Advance Paid";
        ws.Cell(r, 6).Value = "Total Taken";

        var payrollHeader = ws.Range(r, 1, r, 6);
        payrollHeader.Style.Font.Bold = true;
        payrollHeader.Style.Font.FontColor = XLColor.White;
        payrollHeader.Style.Fill.BackgroundColor = BrandBlue;

        for (var c = 2; c <= 6; c++)
        {
            ws.Cell(r, c).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        }

        var startPayroll = r + 1;
        r++;

        var employees = totals.Monthly?.Employees ?? [];
        foreach (var emp in employees)
        {
            ws.Cell(r, 1).Value = emp.Employee;
            ws.Cell(r, 2).Value = emp.Salary ?? 0;
            ws.Cell(r, 3).Value = emp.SalaryPaid;
            ws.Cell(r, 4).Value = emp.BonusPaid;
            ws.Cell(r, 5).Value = emp.AdvancePaid;
            ws.Cell(r, 6).Value = emp.TotalPaid;

            for (var c = 2; c <= 6; c++)
            {
                ws.Cell(r, c).Style.NumberFormat.Format = CurrencyFormat;
            }
            r++;
        }

        if (employees.Count > 0)
        {
            ws.Cell(r, 1).Value = "Total payroll";
            for (var c = 2; c <= 6; c++)
            {
                var colLetter = ws.Column(c).ColumnLetter();
                ws.Cell(r, c).FormulaA1 = $"=SUM({colLetter}{startPayroll}:{colLetter}{r - 1})";
                ws.Cell(r, c).Style.NumberFormat.Format = CurrencyFormat;
            }
            var empTotal = ws.Range(r, 1, r, 6);
            empTotal.Style.Font.Bold = true;
            empTotal.Style.Fill.BackgroundColor = TotalBg;
            empTotal.Style.Border.TopBorder = XLBorderStyleValues.Thin;
        }

        ws.Columns(1, 6).AdjustToContents();
    }

    private static void BuildAssetsSheet(XLWorkbook workbook, ClosingTotals totals, string currency, bool includeDelivery)
    {
        var ws = workbook.Worksheets.Add("Balance Sheet");
        ws.ShowGridLines = true;

        ws.Cell("A1").Value = "Asset / Liability";
        ws.Cell("B1").Value = "Opening Position";
        ws.Cell("C1").Value = "Closing Position";
        ws.Cell("D1").Value = "Net Change";

        var header = ws.Range("A1:D1");
        header.Style.Font.Bold = true;
        header.Style.Font.FontColor = XLColor.White;
        header.Style.Fill.BackgroundColor = BrandDark;
        header.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        ws.Cell("A1").Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Left;

        var monthly = totals.Monthly;
        if (monthly is null)
        {
            ws.Columns(1, 4).AdjustToContents();
            return;
        }

        var rows = new List<(string Label, decimal Opening, decimal Closing)>
        {
            ("Inventory / Stock Value", monthly.OpeningAssets.Stock, monthly.ClosingAssets.Stock),
            ("Physical Cash in Drawers", monthly.OpeningAssets.Cash, monthly.ClosingAssets.Cash),
            ("Bank / Digital Funds (MAIN)", monthly.OpeningAssets.Bank, monthly.ClosingAssets.Bank),
            ("Customer Due / Credit (Receivable)", monthly.OpeningAssets.CustomerDue, monthly.ClosingAssets.CustomerDue),
            ("Supplier Due (Payable - Subtract)", -monthly.OpeningAssets.SupplierDue, -monthly.ClosingAssets.SupplierDue),
            ("Lender Debt (Subtract)", -monthly.OpeningAssets.Debt, -monthly.ClosingAssets.Debt)
        };

        if (includeDelivery && (monthly.OpeningAssets.InTransitStock != 0 || monthly.ClosingAssets.InTransitStock != 0))
        {
            rows.Add(("Goods in Transit (Pending Delivery)", monthly.OpeningAssets.InTransitStock, monthly.ClosingAssets.InTransitStock));
        }

        if (monthly.OpeningAssets.AwaitingClearing != 0 || monthly.ClosingAssets.AwaitingClearing != 0)
        {
            rows.Add((includeDelivery ? "Awaiting Clearing (Card / Wallet / COD)" : "Awaiting Clearing (Card / Wallet)", monthly.OpeningAssets.AwaitingClearing, monthly.ClosingAssets.AwaitingClearing));
        }

        if (includeDelivery && (monthly.OpeningAssets.PendingDeliveryAdvances != 0 || monthly.ClosingAssets.PendingDeliveryAdvances != 0))
        {
            rows.Add(("Pending Delivery Advances (Liability - Subtract)", -monthly.OpeningAssets.PendingDeliveryAdvances, -monthly.ClosingAssets.PendingDeliveryAdvances));
        }

        var r = 2;
        foreach (var row in rows)
        {
            ws.Cell(r, 1).Value = row.Label;
            ws.Cell(r, 2).Value = row.Opening;
            ws.Cell(r, 3).Value = row.Closing;
            ws.Cell(r, 4).FormulaA1 = $"=C{r}-B{r}";

            for (var c = 2; c <= 4; c++)
            {
                ws.Cell(r, c).Style.NumberFormat.Format = CurrencyFormat;
            }
            r++;
        }

        // Net assets row
        ws.Cell(r, 1).Value = "Net Assets";
        ws.Cell(r, 2).FormulaA1 = $"=SUM(B2:B{r - 1})";
        ws.Cell(r, 3).FormulaA1 = $"=SUM(C2:C{r - 1})";
        ws.Cell(r, 4).FormulaA1 = $"=C{r}-B{r}";

        for (var c = 2; c <= 4; c++)
        {
            ws.Cell(r, c).Style.NumberFormat.Format = CurrencyFormat;
        }

        var totalRange = ws.Range(r, 1, r, 4);
        totalRange.Style.Font.Bold = true;
        totalRange.Style.Fill.BackgroundColor = TotalBg;
        totalRange.Style.Border.TopBorder = XLBorderStyleValues.Thin;
        totalRange.Style.Border.BottomBorder = XLBorderStyleValues.Double;

        r += 2;
        ws.Cell(r, 1).Value = "Assets Built This Month";
        ws.Cell(r, 1).Style.Font.Bold = true;
        ws.Cell(r, 2).FormulaA1 = $"=D{r - 2}";
        ws.Cell(r, 2).Style.Font.Bold = true;
        ws.Cell(r, 2).Style.Font.FontSize = 12;
        ws.Cell(r, 2).Style.NumberFormat.Format = CurrencyFormat;
        ws.Cell(r, 2).Style.Font.FontColor = monthly.AssetGrowth >= 0 ? SuccessGreen : DangerRed;

        ws.Columns(1, 4).AdjustToContents();
        ws.Column(1).Width = Math.Max(ws.Column(1).Width, 38);
    }

    private static void BuildForecastSheet(XLWorkbook workbook, ClosingTotals totals, string currencyCode, bool includeDelivery)
    {
        var forecast = totals.Monthly?.Forecast;
        var monthly = totals.Monthly;
        if (forecast == null || monthly == null) return;

        var ws = workbook.Worksheets.Add("Forecast & Pace");
        ws.Cell(1, 1).Value = $"Monthly Forecast & Pace — {totals.Start:MMMM yyyy}";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        ws.Cell(1, 1).Style.Font.FontColor = BrandDark;

        ws.Cell(2, 1).Value = $"Health Status: {forecast.HealthLabel} | Method: {forecast.ForecastMethod} ({forecast.ConfidenceLabel}, {forecast.HistoricalDaysAnalyzed} history days) | Break-Even: {forecast.BreakEvenCoveragePercent:0.#}%";
        ws.Cell(2, 1).Style.Font.Italic = true;
        ws.Cell(2, 1).Style.Font.FontColor = BrandBlue;
        if (forecast.BacktestWeeklySalesError is decimal error)
        {
            ws.Cell(3, 1).Value = $"Sales backtest ({forecast.BacktestCalendarDays} calendar days): average error per week {error:N2} {currencyCode}. Baseline {forecast.BacktestBaselineWeeklySalesError:N2} {currencyCode}.";
        }

        var headers = new[] { "Metric", $"Actual MTD ({currencyCode})", $"Projected Month ({currencyCode})", $"Low Est. ({currencyCode})", $"High Est. ({currencyCode})", $"Last Month ({currencyCode})", $"3-Mo Avg ({currencyCode})" };
        for (var i = 0; i < headers.Length; i++)
        {
            var cell = ws.Cell(4, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Fill.BackgroundColor = HeaderBg;
        }

        var metricRows = new List<(string Label, decimal Mtd, decimal Projected, decimal? Low, decimal? High, decimal? LastMonth, decimal? Avg3Mo)>
        {
            ("Net Sales", monthly.TotalSales, forecast.ProjectedSales, forecast.ProjectedSalesLow, forecast.ProjectedSalesHigh, forecast.LastMonthFullSales, forecast.Trailing3MonthAvgSales),
            ($"Sales Gross Profit ({forecast.ProjectedGrossMarginPercent:0.#}% est. margin)", monthly.SalesProfit, forecast.ProjectedGrossProfit, null, null, null, null)
        };
        if (includeDelivery && (monthly.DeliveryIncome + monthly.DeliveryFines != 0 || forecast.ProjectedDeliveryContribution != 0))
        {
            metricRows.Add(("Delivery Charges & Fines", monthly.DeliveryIncome + monthly.DeliveryFines, forecast.ProjectedDeliveryContribution, null, null, null, null));
        }
        metricRows.Add(("Total Operating Expenses", -monthly.Expenses, -forecast.ProjectedExpenses, null, null, null, null));
        if (forecast.ProjectedFixedExpenses > 0 || forecast.ProjectedVariableExpenses > 0)
        {
            metricRows.Add(("  Fixed / Recurring Bills (Est.)", 0m, -forecast.ProjectedFixedExpenses, null, null, null, null));
            metricRows.Add(("  Variable Expenses (Est.)", 0m, -forecast.ProjectedVariableExpenses, null, null, null, null));
        }
        metricRows.Add(("Payroll", -monthly.Payroll, -forecast.ProjectedPayroll, null, null, null, null));
        metricRows.Add(("Net Profit", monthly.NetProfit, forecast.ProjectedNetProfit, forecast.ProjectedNetProfitLow, forecast.ProjectedNetProfitHigh, forecast.LastMonthFullNetProfit, forecast.Trailing3MonthAvgNetProfit));
        if (forecast.SameMonthLastYearSales is > 0m)
        {
            metricRows.Add(("Same Month Last Year Sales (Benchmark)", 0m, 0m, null, null, forecast.SameMonthLastYearSales, null));
        }

        var r = 5;
        foreach (var row in metricRows)
        {
            ws.Cell(r, 1).Value = row.Label;
            ws.Cell(r, 2).Value = row.Mtd;
            ws.Cell(r, 3).Value = row.Projected;
            if (row.Low.HasValue) ws.Cell(r, 4).Value = row.Low.Value;
            if (row.High.HasValue) ws.Cell(r, 5).Value = row.High.Value;
            if (row.LastMonth.HasValue) ws.Cell(r, 6).Value = row.LastMonth.Value;
            if (row.Avg3Mo.HasValue) ws.Cell(r, 7).Value = row.Avg3Mo.Value;
            for (var c = 2; c <= 7; c++) ws.Cell(r, c).Style.NumberFormat.Format = CurrencyFormat;
            if (row.Label == "Net Profit")
            {
                var range = ws.Range(r, 1, r, 7);
                range.Style.Font.Bold = true;
                range.Style.Fill.BackgroundColor = TotalBg;
            }
            r++;
        }

        if (forecast.Insights.Count > 0)
        {
            r++;
            ws.Cell(r, 1).Value = "Key Takeaways & Pace Signals";
            ws.Cell(r, 1).Style.Font.Bold = true;
            r++;
            foreach (var insight in forecast.Insights)
            {
                ws.Cell(r, 1).Value = "• " + insight;
                r++;
            }
        }

        if (forecast.CumulativeSeries.Count > 0)
        {
            r++;
            var seriesHeaders = new[] { "Date", $"Actual Cumulative ({currencyCode})", $"Projected Cumulative ({currencyCode})", $"Last Month Cumulative ({currencyCode})" };
            for (var i = 0; i < seriesHeaders.Length; i++)
            {
                var cell = ws.Cell(r, i + 1);
                cell.Value = seriesHeaders[i];
                cell.Style.Font.Bold = true;
                cell.Style.Font.FontColor = XLColor.White;
                cell.Style.Fill.BackgroundColor = HeaderBg;
            }
            r++;
            foreach (var pt in forecast.CumulativeSeries)
            {
                ws.Cell(r, 1).Value = pt.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                if (pt.ActualCumulativeSales.HasValue) ws.Cell(r, 2).Value = pt.ActualCumulativeSales.Value;
                if (pt.ProjectedCumulativeSales.HasValue) ws.Cell(r, 3).Value = pt.ProjectedCumulativeSales.Value;
                if (pt.LastMonthCumulativeSales.HasValue) ws.Cell(r, 4).Value = pt.LastMonthCumulativeSales.Value;
                for (var c = 2; c <= 4; c++) ws.Cell(r, c).Style.NumberFormat.Format = CurrencyFormat;
                r++;
            }
        }

        ws.Columns(1, 7).AdjustToContents();
        ws.Column(1).Width = Math.Max(ws.Column(1).Width, 34);
    }
}
