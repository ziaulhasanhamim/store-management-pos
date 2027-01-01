using MauiReactor;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Toast;
using DataGridCellAlignment = Shiny.Maui.Controls.DataGrid.DataGridCellAlignment;
using DataGridCellStyle = Shiny.Maui.Controls.DataGrid.DataGridCellStyle;
using DataGridColumn = Shiny.Maui.Controls.DataGrid.DataGridColumn;
using DataGridFilterMode = Shiny.Maui.Controls.DataGrid.DataGridFilterMode;
using DataGridSortMode = Shiny.Maui.Controls.DataGrid.DataGridSortMode;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;

namespace POSApp.Maui.Components.Reports;

public sealed partial class ProfitLossReportPage : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IReportsClient _reportsClient;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] NativePrintService _printer;
    [Inject] PrintCoordinator _printCoordinator;
    [Inject] IToaster? _toaster;

    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onBack;

    public ProfitLossReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public ProfitLossReportPage OnBack(Action onBack)
    {
        _onBack = onBack;
        return this;
    }

    public override VisualNode Render()
    {

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var defaultRange = ReportPageChrome.ResolveDateRange("month");

        var (period, setPeriod) = UseState("month");
        var (groupBy, setGroupBy) = UseState("month");
        var (startInput, setStartInput) = UseState(defaultRange.Start.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        var (endInput, setEndInput) = UseState(defaultRange.End.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        var (customStart, setCustomStart) = UseState<DateOnly?>(defaultRange.Start);
        var (customEnd, setCustomEnd) = UseState<DateOnly?>(defaultRange.End);
        var (dateError, setDateError) = UseState<string?>(null);

        string CacheKey(string p, DateOnly? s, DateOnly? e, string g) => $"reports:pnl:{p}:{s}:{e}:{g}";

        var (report, setReport) = UseState<ProfitReport?>(_cache.Get<ProfitReport>(CacheKey("month", null, null, "month")));
        var (loading, setLoading) = UseState(false);
        var (printing, setPrinting) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var mountedRef = UseRef(true);
        var ctsRef = UseRef<CancellationTokenSource?>(null);
        var printActiveRef = UseRef<Func<Task>>(() => Task.CompletedTask);

        async Task LoadAsync(bool useCache = true)
        {
            var isCustom = period == "custom";
            var s = isCustom ? customStart : null;
            var e = isCustom ? customEnd : null;
            var key = CacheKey(period, s, e, groupBy);

            if (useCache && _cache.Get<ProfitReport>(key) is { } cached)
            {
                setReport(cached);
            }

            var cts = RequestCancellation.Replace(ctsRef, out var token);
            setLoading(true);
            setError(null);
            var loadRes = await ResultTaskExtensions.TryAsync(async () =>
            {
                var data = await _reportsClient.GetProfitLossAsync(
                    period: isCustom ? null : period,
                    start: s,
                    end: e,
                    group: groupBy,
                    ct: token);
                if (mountedRef.Current && !token.IsCancellationRequested)
                {
                    _cache.Set(key, data);
                    setReport(data);
                }
            }, token);
            if (mountedRef.Current && !token.IsCancellationRequested)
            {
                if (loadRes.IsFailure && !loadRes.IsCanceled()) setError(loadRes.UserMessage());
                setLoading(false);
            }
            RequestCancellation.ReleaseOwned(ctsRef, cts);
        }

        UseEffect(() =>
        {
            _ = LoadAsync();
        }, [period, customStart, customEnd, groupBy]);

        async Task PrintPdfAsync()
        {
            if (report is null || printing) return;
            setPrinting(true);
            try
            {
                var gp = report.Revenue - report.Cogs;
                var np = ProfitLossCalculator.NetProfit(report);
                var doc = new ReportPrintDocument(
                    Title: "Profit & Loss (P&L)",
                    Subtitle: $"{ReportPageChrome.PeriodLabel(period, customStart, customEnd)} · Grouped by {groupBy}",
                    FilterStrip: $"Gross Sales: {UiHelpers.Money(report.GrossSales, currency)} · Returns: {UiHelpers.Money(report.Returns, currency)} · Discounts: {UiHelpers.Money(report.Discount, currency)}",
                    Kpis: [new("Net Revenue", UiHelpers.ShortMoney(report.Revenue, currency)), new("Gross Profit", UiHelpers.ShortMoney(gp, currency)), new("OpEx & Salaries", UiHelpers.ShortMoney(report.Expenses + report.Salaries, currency)), new("Net Profit", UiHelpers.ShortMoney(np, currency), $"{ProfitLossCalculator.NetMarginPercent(report):0.0}%")],
                    Headers: ["Period", "Revenue", "COGS", "Expenses", "Salaries", "Net Profit"],
                    Rows: report.Periods.Select(p => (IReadOnlyList<string>)[p.Label, UiHelpers.Money(p.Revenue, currency), UiHelpers.Money(p.Cogs, currency), UiHelpers.Money(p.Expenses, currency), UiHelpers.Money(p.Salaries, currency), UiHelpers.Money(ProfitLossCalculator.NetProfit(p), currency)]).ToList(),
                    RightAlign: [false, true, true, true, true, true],
                    Landscape: false);
                await ReportPageChrome.PrintPdfAsync(_printer, _cache, _brand, _toaster, doc, "ProfitAndLoss");
            }
            finally { setPrinting(false); }
        }

        printActiveRef.Current = PrintPdfAsync;

        UseEffect(() =>
        {
            mountedRef.Current = true;
            var reg = _printCoordinator.Register(() => printActiveRef.Current(), "Profit & Loss Report");
            return () =>
            {
                mountedRef.Current = false;
                reg.Dispose();
                RequestCancellation.CancelSlot(ctsRef);
            };
        }, []);

        void ApplyCustomDates()
        {
            if (!ReportPageChrome.TryParseDate(startInput, out var s) || !ReportPageChrome.TryParseDate(endInput, out var e))
            {
                setDateError("Enter valid YYYY-MM-DD dates.");
                return;
            }
            if (s > e)
            {
                setDateError("Start date must be on or before end date.");
                return;
            }
            setDateError(null);
            setCustomStart(s);
            setCustomEnd(e);
        }

        var grossProfit = report is null ? 0m : report.Revenue - report.Cogs;
        var netProfit = report is null ? 0m : ProfitLossCalculator.NetProfit(report);
        var netMarginPct = report is null ? 0m : ProfitLossCalculator.NetMarginPercent(report);

        async Task ShareAsync()
        {
            if (report is null)
            {
                if (_toaster is not null) await _toaster.InfoAsync("No P&L data loaded yet");
                return;
            }
            var summary = $"{_brand.StoreName} · Profit & Loss ({ReportPageChrome.PeriodLabel(period, customStart, customEnd)})\n" +
                $"Gross Sales: {UiHelpers.Money(report.GrossSales, currency)}\n" +
                $"Returns: -{UiHelpers.Money(Math.Abs(report.Returns), currency)}\n" +
                $"Discounts: -{UiHelpers.Money(Math.Abs(report.Discount), currency)}\n" +
                $"Net Revenue: {UiHelpers.Money(report.Revenue, currency)}\n" +
                $"COGS: -{UiHelpers.Money(Math.Abs(report.Cogs), currency)}\n" +
                $"Gross Profit: {UiHelpers.Money(grossProfit, currency)}\n" +
                $"Operating Expenses: -{UiHelpers.Money(Math.Abs(report.Expenses), currency)}\n" +
                $"Salaries: -{UiHelpers.Money(Math.Abs(report.Salaries), currency)}\n" +
                $"Net Profit: {UiHelpers.Money(netProfit, currency)} ({netMarginPct:0.0}%)";
            var shared = await _essentials.ShareTextAsync($"{_brand.StoreName} Profit & Loss", summary);
            if (_toaster is not null) await _toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        VisualNode WaterfallRow(string title, decimal amount, bool isTotal = false, bool emphasizeNegative = false, Color? accent = null)
        {
            var color = accent ?? (amount < 0m || emphasizeNegative ? BrandTheme.Danger : isTotal ? BrandTheme.Success : BrandTheme.TextPrimary);
            return Grid("Auto", "*,Auto",
                Label(title)
                    .TextColor(isTotal ? BrandTheme.TextPrimary : BrandTheme.TextSecondary)
                    .FontSize(isTotal ? 13 : 12)
                    .FontAttributes(isTotal ? FontAttributes.Bold : FontAttributes.None)
                    .GridColumn(0),
                Label(UiHelpers.Money(amount, currency))
                    .TextColor(color)
                    .FontSize(isTotal ? 14 : 12)
                    .FontAttributes(isTotal ? FontAttributes.Bold : FontAttributes.None)
                    .GridColumn(1)
            ).Padding(0, isTotal ? 6 : 2);
        }

        VisualNode Divider() =>
            BoxView()
                .HeightRequest(1)
                .Color(BrandTheme.CardBorder)
                .Margin(0, 4);

        var label = ReportPageChrome.PeriodLabel(period, customStart, customEnd);
        var (viewTab, setViewTab) = UseState("statement");
        var periodRows = report?.Periods ?? [];

        return ScrollView(
            VStack(10,
                ReportPageChrome.Header(
                    "Profit & Loss (P&L)",
                    $"Structured income statement & period breakdown · {label}",
                    () => _onBack?.Invoke(),
                    () => LoadAsync(useCache: false),
                    ShareAsync,
                    loading,
                    tier: _tier,
                    onPrintPdf: PrintPdfAsync,
                    printing: printing),

                ReportPageChrome.PeriodBar(period, next =>
                {
                    setDateError(null);
                    setPeriod(next);
                }),

                new ShinyFlexLayout([
                    UiHelpers.SegmentedTabs(
                        [("day", "By Day"), ("week", "By Week"), ("month", "By Month")],
                        groupBy,
                        setGroupBy),
                    UiHelpers.SegmentedTabs(
                        [("statement", "Statement"), ("periods", $"Periods ({periodRows.Count})")],
                        viewTab,
                        setViewTab)
                ]).Wrap(Microsoft.Maui.Layouts.FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6),

                period == "custom"
                    ? ReportPageChrome.CustomDateBar(startInput, endInput, setStartInput, setEndInput, ApplyCustomDates, dateError, _tier)
                    : null,

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(useCache: false))
                    : null,

                viewTab == "periods"
                    ? new ShinyDataGrid<ProfitPeriod>()
                        .ItemsSource(periodRows)
                        .Columns($"report:pnl:{_tier}:{BrandTheme.IsDark}:{currency}", () =>
                        {
                            var cols = new List<DataGridColumn>
                            {
                                new() { Title = "Period", Width = new GridLength(1.2, GridUnitType.Star), ValueGetter = x => ((ProfitPeriod)x).Label },
                                new() { Title = "Revenue", Width = new GridLength(1.05, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((ProfitPeriod)x).Revenue, TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—" }
                            };
                            if (_tier != LayoutTier.Phone)
                            {
                                cols.Add(new() { Title = "COGS", Width = new GridLength(1.0, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((ProfitPeriod)x).Cogs, TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—" });
                                cols.Add(new() { Title = "Expenses", Width = new GridLength(1.0, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((ProfitPeriod)x).Expenses, TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—" });
                                cols.Add(new() { Title = "Salaries", Width = new GridLength(1.0, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((ProfitPeriod)x).Salaries, TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—" });
                            }
                            cols.Add(new()
                            {
                                Title = "Net Profit",
                                Width = new GridLength(1.1, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ProfitLossCalculator.NetProfit((ProfitPeriod)x),
                                TextFormatter = v => v is decimal np ? UiHelpers.Money(np, currency) : "—",
                                CellStyle = x =>
                                {
                                    var np = ProfitLossCalculator.NetProfit((ProfitPeriod)x);
                                    return new DataGridCellStyle
                                    {
                                        TextColor = np >= 0m ? BrandTheme.Success : BrandTheme.Danger,
                                        FontAttributes = FontAttributes.Bold
                                    };
                                }
                            });
                            return cols;
                        })
                        .SortMode(DataGridSortMode.Single)
                        .FilterMode(DataGridFilterMode.Menu)
                        .Striped(true)
                        .Bordered(true)
                        .Dense(_tier == LayoutTier.Phone)
                        .HeightRequest(ReportPageChrome.EstimateDataGridHeight(periodRows.Count, dense: _tier == LayoutTier.Phone))
                        .IsLoading(loading)
                        .EmptyText("No period breakdown available")
                    : VStack(12,
                        report is not null
                            ? ReportPageChrome.KpiGrid(_tier,
                                UiHelpers.KpiTile("Net Revenue", UiHelpers.ShortMoney(report.Revenue, currency), $"Gross {UiHelpers.ShortMoney(report.GrossSales, currency)}", BrandTheme.Primary, _tier == LayoutTier.Phone),
                                UiHelpers.KpiTile("Gross Profit", UiHelpers.ShortMoney(grossProfit, currency), $"COGS {UiHelpers.ShortMoney(report.Cogs, currency)}", BrandTheme.Info, _tier == LayoutTier.Phone),
                                UiHelpers.KpiTile("OpEx & Salaries", UiHelpers.ShortMoney(report.Expenses + report.Salaries, currency), $"Adv. paid {UiHelpers.ShortMoney(report.AdvancesPaid, currency)}", BrandTheme.Warning, _tier == LayoutTier.Phone),
                                UiHelpers.KpiTile("Net Profit", UiHelpers.ShortMoney(netProfit, currency), $"{netMarginPct:0.0}% net margin", netProfit >= 0m ? BrandTheme.Success : BrandTheme.Danger, _tier == LayoutTier.Phone))
                            : null,

                        report is not null
                            ? UiHelpers.Card(
                                VStack(6,
                                    Label("Revenue vs Expenses & Net Profit")
                                        .TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                                    new SkiaBarChart(
                                        [
                                            new SkiaChartDatum("Revenue", (double)report.Revenue, BrandTheme.Primary),
                                            new SkiaChartDatum("COGS", (double)report.Cogs, BrandTheme.Warning),
                                            new SkiaChartDatum("Gross", (double)grossProfit, BrandTheme.Info),
                                            new SkiaChartDatum("OpEx", (double)(report.Expenses + report.Salaries), BrandTheme.Danger),
                                            new SkiaChartDatum("Net Profit", (double)netProfit, netProfit >= 0m ? BrandTheme.Success : BrandTheme.Danger)
                                        ],
                                        height: 200,
                                        valuePrefix: UiHelpers.CurrencySymbol(currency))
                                ),
                                padding: 14)
                            : null,

                        report is not null
                            ? UiHelpers.Card(
                                VStack(4,
                                    Label("P&L Waterfall")
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(15)
                                        .FontAttributes(FontAttributes.Bold)
                                        .Margin(0, 0, 0, 6),
                                    WaterfallRow("Gross Sales", report.GrossSales, accent: BrandTheme.TextPrimary),
                                    WaterfallRow("Less: Returns", -Math.Abs(report.Returns), emphasizeNegative: true),
                                    WaterfallRow("Less: Discounts", -Math.Abs(report.Discount), emphasizeNegative: true),
                                    Divider(),
                                    WaterfallRow("Net Revenue", report.Revenue, isTotal: true, accent: BrandTheme.PrimaryText),
                                    WaterfallRow("Less: Cost of Goods Sold (COGS)", -Math.Abs(report.Cogs), emphasizeNegative: true),
                                    Divider(),
                                    WaterfallRow("Gross Profit", grossProfit, isTotal: true, accent: grossProfit >= 0m ? BrandTheme.Success : BrandTheme.Danger),
                                    report.DeliveryIncome != 0m ? WaterfallRow("Add: Delivery Income", report.DeliveryIncome, accent: BrandTheme.Success) : null,
                                    report.DeliveryFines != 0m ? WaterfallRow("Add: Delivery Fines", report.DeliveryFines, accent: BrandTheme.Success) : null,
                                    report.StockVariance != 0m ? WaterfallRow("Stock Variance", report.StockVariance, accent: report.StockVariance >= 0m ? BrandTheme.Info : BrandTheme.Danger) : null,
                                    WaterfallRow("Less: Operating Expenses", -Math.Abs(report.Expenses), emphasizeNegative: true),
                                    WaterfallRow("Less: Salaries & Payroll", -Math.Abs(report.Salaries), emphasizeNegative: true),
                                    Divider(),
                                    WaterfallRow("Net Profit", netProfit, isTotal: true, accent: netProfit >= 0m ? BrandTheme.Success : BrandTheme.Danger),
                                    report.AdvancesPaid != 0m
                                        ? Label($"Note: Cash advances paid in period ({UiHelpers.Money(report.AdvancesPaid, currency)}) are tracked separately from salary expense.")
                                            .TextColor(BrandTheme.TextMuted)
                                            .FontSize(11)
                                            .Margin(0, 6, 0, 0)
                                        : null
                                ),
                                padding: 18)
                            : null
                    )
            )
            .Padding(0, 0, 0, 16)
        );
    }
}
