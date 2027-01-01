using MauiReactor;
using Microsoft.Maui;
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
using DataGridSummaryCell = Shiny.Maui.Controls.DataGrid.DataGridSummaryCell;
using DataGridSummaryRow = Shiny.Maui.Controls.DataGrid.DataGridSummaryRow;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;

namespace POSApp.Maui.Components.Reports;

public sealed partial class ItemSalesReportPage : HookComponent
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

    public ItemSalesReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public ItemSalesReportPage OnBack(Action onBack)
    {
        _onBack = onBack;
        return this;
    }

    public override VisualNode Render()
    {

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var canViewCost = _session.CurrentSession?.HasPermission("ViewCostPrice") == true;
        var defaultRange = ReportPageChrome.ResolveDateRange("month");
        const int PageSize = ReportPageChrome.DefaultPageSize;

        string CacheKey(string p, DateOnly? s, DateOnly? e, int? loc, string q, int pg) =>
            $"reports:items:{p}:{s}:{e}:{loc}:{q}:{pg}";

        var (period, setPeriod) = UseState("month");
        var (startInput, setStartInput) = UseState(defaultRange.Start.ToString("yyyy-MM-dd"));
        var (endInput, setEndInput) = UseState(defaultRange.End.ToString("yyyy-MM-dd"));
        var (customStart, setCustomStart) = UseState<DateOnly?>(defaultRange.Start);
        var (customEnd, setCustomEnd) = UseState<DateOnly?>(defaultRange.End);
        var (dateError, setDateError) = UseState<string?>(null);

        var (locationId, setLocationId) = UseState<int?>(null);
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);
        var (page, setPage) = UseState(1);

        var (report, setReport) = UseState<ProductSalesReport?>(_cache.Get<ProductSalesReport>(CacheKey("month", null, null, null, "", 1)));
        var (loading, setLoading) = UseState(false);
        var (exporting, setExporting) = UseState(false);
        var (printing, setPrinting) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var mountedRef = UseRef(true);
        var ctsRef = UseRef<CancellationTokenSource?>(null);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);
        var printActiveRef = UseRef<Func<Task>>(() => Task.CompletedTask);

        async Task DebounceSearchAsync(string next)
        {
            var cts = RequestCancellation.Replace(searchCtsRef, out var token);
            if (await RequestCancellation.DelayAsync(220, token) && mountedRef.Current && !token.IsCancellationRequested)
            {
                setPage(1);
                setAppliedSearch(next.Trim());
            }
            RequestCancellation.ReleaseOwned(searchCtsRef, cts);
        }

        async Task LoadAsync(bool useCache = true)
        {
            var isCustom = period == "custom";
            var s = isCustom ? customStart : null;
            var e = isCustom ? customEnd : null;
            var key = CacheKey(period, s, e, locationId, appliedSearch, page);

            if (useCache && _cache.Get<ProductSalesReport>(key) is { } cached)
            {
                setReport(cached);
            }

            var cts = RequestCancellation.Replace(ctsRef, out var token);
            setLoading(true);
            setError(null);
            var loadRes = await ResultTaskExtensions.TryAsync(async () =>
            {
                var data = await _reportsClient.GetProductSalesReportAsync(
                    period: isCustom ? null : period,
                    start: s,
                    end: e,
                    page: page,
                    pageSize: PageSize,
                    search: string.IsNullOrWhiteSpace(appliedSearch) ? null : appliedSearch,
                    locationId: locationId,
                    ct: CancellationToken.None);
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
        }, [period, customStart, customEnd, locationId, appliedSearch, page]);

        async Task PrintPdfAsync()
        {
            if (report is null || printing) return;
            setPrinting(true);
            try
            {
                var doc = new ReportPrintDocument(
                    Title: "Item Sales Report",
                    Subtitle: ReportPageChrome.PeriodLabel(period, customStart, customEnd),
                    FilterStrip: $"SKUs: {report.Count} · Search: {(string.IsNullOrWhiteSpace(appliedSearch) ? "None" : appliedSearch)}",
                    Kpis: [new("Net Revenue", UiHelpers.ShortMoney(report.Total, currency)), new("Discounts", UiHelpers.ShortMoney(report.Discount, currency)), new("Cost", canViewCost ? UiHelpers.ShortMoney(report.Cost, currency) : "Restricted"), new("Profit", canViewCost ? UiHelpers.ShortMoney(report.Profit, currency) : "Restricted")],
                    Headers: ["Product", "Category", "Qty", "Avg Price", "Total", "Cost", "Profit"],
                    Rows: report.Rows.Select(r => (IReadOnlyList<string>)[r.Name, r.Category ?? "—", $"{r.Quantity:0.##}", r.AveragePrice.HasValue ? UiHelpers.Money(r.AveragePrice.Value, currency) : "—", UiHelpers.Money(r.Total, currency), canViewCost ? UiHelpers.Money(r.Cost, currency) : "—", canViewCost ? UiHelpers.Money(r.Profit, currency) : "—"]).ToList(),
                    RightAlign: [false, false, true, true, true, true, true],
                    Landscape: true);
                await ReportPageChrome.PrintPdfAsync(_printer, _cache, _brand, _toaster, doc, "ItemSales");
            }
            finally { setPrinting(false); }
        }

        printActiveRef.Current = PrintPdfAsync;

        UseEffect(() =>
        {
            mountedRef.Current = true;
            var reg = _printCoordinator.Register(() => printActiveRef.Current(), "Item Sales Report");
            return () =>
            {
                mountedRef.Current = false;
                reg.Dispose();
                RequestCancellation.CancelSlot(ctsRef);
                RequestCancellation.CancelSlot(searchCtsRef);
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
            setPage(1);
            setCustomStart(s);
            setCustomEnd(e);
        }

        async Task ExportAsync(string format)
        {
            setExporting(true);
            try
            {
                DateOnly? s = null, e = null;
                if (period == "custom") (s, e) = ReportPageChrome.ResolveDateRange("custom", customStart, customEnd);
                await ReportPageChrome.ExportAsync(
                    _reportsClient, _essentials, _toaster,
                    kind: "items", format: format,
                    period: period, start: s, end: e,
                    locationId: locationId, search: appliedSearch);
            }
            finally
            {
                setExporting(false);
            }
        }

        async Task ShareAsync()
        {
            if (report is null)
            {
                if (_toaster is not null) await _toaster.InfoAsync("No item sales data loaded yet");
                return;
            }
            var summary = $"{_brand.StoreName} · Item Sales Report ({ReportPageChrome.PeriodLabel(period, customStart, customEnd)})\n" +
                $"SKUs Sold: {report.Count}\n" +
                $"Revenue: {UiHelpers.Money(report.Total, currency)}\n" +
                $"Discount: {UiHelpers.Money(report.Discount, currency)}";
            if (canViewCost)
            {
                summary += $"\nCost: {UiHelpers.Money(report.Cost, currency)}\nProfit: {UiHelpers.Money(report.Profit, currency)}";
            }
            var shared = await _essentials.ShareTextAsync($"{_brand.StoreName} Item Sales Report", summary);
            if (_toaster is not null) await _toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var label = ReportPageChrome.PeriodLabel(period, customStart, customEnd);
        var marginPct = report is not null && report.Total > 0m ? (report.Profit / report.Total) * 100m : 0m;
        var pageRows = report?.Rows ?? [];
        var pageQtySum = pageRows.Sum(r => r.Quantity);
        var pageTotalSum = pageRows.Sum(r => r.Total);
        var pageProfitSum = pageRows.Sum(r => r.Profit);

        return ScrollView(
            VStack(10,
                ReportPageChrome.Header(
                    "Item Sales Report",
                    $"Per-item revenue, exact cost & realized profit · {label}",
                    () => _onBack?.Invoke(),
                    () => LoadAsync(useCache: false),
                    ShareAsync,
                    loading,
                    onExportCsv: () => ExportAsync("csv"),
                    onExportJson: () => ExportAsync("json"),
                    exporting: exporting,
                    tier: _tier,
                    onPrintPdf: PrintPdfAsync,
                    printing: printing),

                ReportPageChrome.PeriodBar(period, next =>
                {
                    setDateError(null);
                    setPage(1);
                    setPeriod(next);
                }),

                period == "custom"
                    ? ReportPageChrome.CustomDateBar(startInput, endInput, setStartInput, setEndInput, ApplyCustomDates, dateError, _tier)
                    : null,

                ReportPageChrome.LocationChips(report?.Locations ?? [], locationId, loc =>
                {
                    setPage(1);
                    setLocationId(loc);
                }),

                ReportPageChrome.SearchBar(searchText, "Search product, barcode, category or supplier…", val =>
                {
                    setSearchText(val);
                    _ = DebounceSearchAsync(val);
                }),

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(useCache: false))
                    : null,

                report is not null
                    ? ReportPageChrome.KpiGrid(_tier,
                        UiHelpers.KpiTile("Net Revenue", UiHelpers.ShortMoney(report.Total, currency), $"{report.Count} SKUs", BrandTheme.Primary, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Discounts", UiHelpers.ShortMoney(report.Discount, currency), $"Subtotal {UiHelpers.ShortMoney(report.Subtotal, currency)}", BrandTheme.Warning, _tier == LayoutTier.Phone),
                        canViewCost
                            ? UiHelpers.KpiTile("Total Cost", UiHelpers.ShortMoney(report.Cost, currency), "Captured at sale time", BrandTheme.Info, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Range", $"{report.Range.Start:MMM d}", $"to {report.Range.End:MMM d}", BrandTheme.Info, _tier == LayoutTier.Phone),
                        canViewCost
                            ? UiHelpers.KpiTile("Realized Profit", UiHelpers.ShortMoney(report.Profit, currency), $"{marginPct:0.0}% margin", BrandTheme.Success, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Active SKUs", $"{report.Count}", "With sales/returns", BrandTheme.Success, _tier == LayoutTier.Phone))
                    : null,

                new ShinyDataGrid<ProductSalesRow>()
                    .ItemsSource(pageRows)
                    .Columns($"report:items:{_tier}:{BrandTheme.IsDark}:{currency}:{canViewCost}", () =>
                    {
                        var cols = new List<DataGridColumn>
                        {
                            new() { Title = "Product", Width = new GridLength(1.75, GridUnitType.Star), ValueGetter = x => ((ProductSalesRow)x).Name },
                            new() { Title = "Qty", Width = new GridLength(0.75, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((ProductSalesRow)x).Quantity, TextFormatter = v => v is decimal q ? $"{q:0.##}" : "—" }
                        };
                        if (_tier != LayoutTier.Phone)
                        {
                            cols.Add(new() { Title = "Category", Width = new GridLength(1.0, GridUnitType.Star), ValueGetter = x => ((ProductSalesRow)x).Category ?? "—" });
                            cols.Add(new() { Title = "Avg Price", Width = new GridLength(0.95, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((ProductSalesRow)x).AveragePrice, TextFormatter = v => v is decimal p ? UiHelpers.Money(p, currency) : "—" });
                            if (canViewCost)
                            {
                                cols.Add(new() { Title = "Cost", Width = new GridLength(1.0, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((ProductSalesRow)x).Cost, TextFormatter = v => v is decimal c ? UiHelpers.Money(c, currency) : "—" });
                            }
                        }
                        cols.Add(new() { Title = "Total", Width = new GridLength(1.1, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((ProductSalesRow)x).Total, TextFormatter = v => v is decimal t ? UiHelpers.Money(t, currency) : "—" });
                        if (canViewCost)
                        {
                            cols.Add(new()
                            {
                                Title = "Profit",
                                Width = new GridLength(1.05, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((ProductSalesRow)x).Profit,
                                TextFormatter = v => v is decimal p ? UiHelpers.Money(p, currency) : "—",
                                CellStyle = x => new DataGridCellStyle
                                {
                                    TextColor = ((ProductSalesRow)x).Profit >= 0m ? BrandTheme.Success : BrandTheme.Danger,
                                    FontAttributes = FontAttributes.Bold
                                }
                            });
                        }
                        return cols;
                    })
                    .SummaryRows(() =>
                    {
                        var cells = new List<DataGridSummaryCell>
                        {
                            new() { Column = "Product", Text = "Page Total", Bold = true },
                            new() { Column = "Qty", Text = $"{pageQtySum:0.##}", Bold = true, Alignment = DataGridCellAlignment.End },
                            new() { Column = "Total", Text = UiHelpers.Money(pageTotalSum, currency), Bold = true, Alignment = DataGridCellAlignment.End }
                        };
                        if (canViewCost)
                        {
                            cells.Add(new() { Column = "Profit", Text = UiHelpers.Money(pageProfitSum, currency), Bold = true, Alignment = DataGridCellAlignment.End });
                        }
                        var summary = new DataGridSummaryRow();
                        foreach (var c in cells) summary.Cells.Add(c);
                        return [summary];
                    })
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Menu)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(_tier == LayoutTier.Phone)
                    .HeightRequest(ReportPageChrome.EstimateDataGridHeight(pageRows.Count, dense: _tier == LayoutTier.Phone, hasSummary: true))
                    .IsLoading(loading)
                    .EmptyText("No item sales in this period"),

                ReportPageChrome.PaginationFooter(page, report?.Count ?? 0, PageSize, setPage, loading)
            )
            .Padding(0, 0, 0, 16)
        );
    }
}
