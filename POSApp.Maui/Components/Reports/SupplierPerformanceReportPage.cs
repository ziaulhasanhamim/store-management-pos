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

public sealed partial class SupplierPerformanceReportPage : HookComponent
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

    public SupplierPerformanceReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public SupplierPerformanceReportPage OnBack(Action onBack)
    {
        _onBack = onBack;
        return this;
    }

    public override VisualNode Render()
    {

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var canViewCost = _session.CurrentSession?.HasPermission("ViewCostPrice") == true;
        var defaultRange = ReportPageChrome.ResolveDateRange("month");

        string CacheKey(DateOnly s, DateOnly e, int? loc, int? cat, string q) =>
            $"reports:suppliers-sales:{s}:{e}:{loc}:{cat}:{q}";

        var (period, setPeriod) = UseState("month");
        var (startInput, setStartInput) = UseState(defaultRange.Start.ToString("yyyy-MM-dd"));
        var (endInput, setEndInput) = UseState(defaultRange.End.ToString("yyyy-MM-dd"));
        var (customStart, setCustomStart) = UseState<DateOnly?>(defaultRange.Start);
        var (customEnd, setCustomEnd) = UseState<DateOnly?>(defaultRange.End);
        var (dateError, setDateError) = UseState<string?>(null);

        var (locationId, setLocationId) = UseState<int?>(null);
        var (categoryId, setCategoryId) = UseState<int?>(null);
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);

        var (report, setReport) = UseState<SupplierSalesPerformanceReportData?>(_cache.Get<SupplierSalesPerformanceReportData>(CacheKey(defaultRange.Start, defaultRange.End, null, null, "")));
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
                setAppliedSearch(next.Trim());
            }
            RequestCancellation.ReleaseOwned(searchCtsRef, cts);
        }

        async Task LoadAsync(bool useCache = true)
        {
            var (start, end) = ReportPageChrome.ResolveDateRange(period, customStart, customEnd);
            var key = CacheKey(start, end, locationId, categoryId, appliedSearch);

            if (useCache && _cache.Get<SupplierSalesPerformanceReportData>(key) is { } cached)
            {
                setReport(cached);
            }

            var cts = RequestCancellation.Replace(ctsRef, out var token);
            setLoading(true);
            setError(null);
            var loadRes = await ResultTaskExtensions.TryAsync(async () =>
            {
                var data = await _reportsClient.GetSupplierSalesPerformanceAsync(
                    start, end,
                    locationId: locationId,
                    categoryId: categoryId,
                    search: string.IsNullOrWhiteSpace(appliedSearch) ? null : appliedSearch,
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
        }, [period, customStart, customEnd, locationId, categoryId, appliedSearch]);

        async Task PrintPdfAsync()
        {
            if (report is null || printing) return;
            setPrinting(true);
            try
            {
                var rows = report.Suppliers.Select(s => (IReadOnlyList<string>)
                [
                    s.SupplierName, $"{s.UnitsSold:0.##}", UiHelpers.Money(s.TotalRevenue, currency),
                    canViewCost ? UiHelpers.Money(s.GrossProfit, currency) : "—",
                    canViewCost ? $"{s.MarginPercent:0.0}%" : "—",
                    $"{s.CurrentStockUnits:0.##}",
                    canViewCost ? UiHelpers.Money(s.CurrentStockValue, currency) : "—"
                ]).ToList();
                var doc = new ReportPrintDocument(
                    Title: "Supplier Performance",
                    Subtitle: ReportPageChrome.PeriodLabel(period, customStart, customEnd),
                    FilterStrip: $"Category: {(categoryId.HasValue ? report.Categories.FirstOrDefault(c => c.Id == categoryId)?.Name ?? $"#{categoryId}" : "All")}",
                    Kpis: [new("Revenue", UiHelpers.ShortMoney(report.TotalRevenue, currency)), new("Suppliers", $"{report.Suppliers.Count}"), new("Profit", canViewCost ? UiHelpers.ShortMoney(report.TotalProfit, currency) : "Restricted"), new("Stock Value", canViewCost ? UiHelpers.ShortMoney(report.TotalStockValue, currency) : "Restricted")],
                    Headers: ["Supplier", "Units Sold", "Revenue", "Profit", "Margin %", "Stock On Shelf", "Stock Value"],
                    Rows: rows,
                    RightAlign: [false, true, true, true, true, true, true],
                    Landscape: true);
                await ReportPageChrome.PrintPdfAsync(_printer, _cache, _brand, _toaster, doc, "SupplierPerformance");
            }
            finally { setPrinting(false); }
        }

        printActiveRef.Current = PrintPdfAsync;

        UseEffect(() =>
        {
            mountedRef.Current = true;
            var reg = _printCoordinator.Register(() => printActiveRef.Current(), "Supplier Performance Report");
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
            setCustomStart(s);
            setCustomEnd(e);
        }

        async Task ExportAsync(string format)
        {
            setExporting(true);
            try
            {
                var (s, e) = ReportPageChrome.ResolveDateRange(period, customStart, customEnd);
                await ReportPageChrome.ExportAsync(
                    _reportsClient, _essentials, _toaster,
                    kind: "suppliers-sales", format: format,
                    period: period, start: s, end: e,
                    locationId: locationId, categoryId: categoryId, search: appliedSearch);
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
                if (_toaster is not null) await _toaster.InfoAsync("No supplier performance data loaded yet");
                return;
            }
            var summary = $"{_brand.StoreName} · Supplier Performance ({ReportPageChrome.PeriodLabel(period, customStart, customEnd)})\n" +
                $"Suppliers: {report.Suppliers.Count}\n" +
                $"Revenue: {UiHelpers.Money(report.TotalRevenue, currency)}";
            if (canViewCost)
            {
                summary += $"\nGross Profit: {UiHelpers.Money(report.TotalProfit, currency)}" +
                    $"\nCurrent Stock Value: {UiHelpers.Money(report.TotalStockValue, currency)}";
            }
            var shared = await _essentials.ShareTextAsync($"{_brand.StoreName} Supplier Performance", summary);
            if (_toaster is not null) await _toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var label = ReportPageChrome.PeriodLabel(period, customStart, customEnd);
        var supplierRows = report?.Suppliers ?? [];
        var soldSum = supplierRows.Sum(s => s.UnitsSold);
        var revenueSum = supplierRows.Sum(s => s.TotalRevenue);
        var profitSum = supplierRows.Sum(s => s.GrossProfit);
        var stockValSum = supplierRows.Sum(s => s.CurrentStockValue);

        return ScrollView(
            VStack(10,
                ReportPageChrome.Header(
                    "Supplier Performance",
                    $"Revenue, realized margins & current stock by supplier · {label}",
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
                    setPeriod(next);
                }),

                period == "custom"
                    ? ReportPageChrome.CustomDateBar(startInput, endInput, setStartInput, setEndInput, ApplyCustomDates, dateError, _tier)
                    : null,

                ReportPageChrome.LocationChips(report?.Locations ?? [], locationId, setLocationId),

                (report?.Categories.Count ?? 0) > 0
                    ? new SearchablePicker<CategoryOption>()
                        .Placeholder("All Categories…")
                        .Items(report!.Categories)
                        .IdSelector(c => c.Id)
                        .LabelSelector(c => c.Name)
                        .SelectedId(categoryId)
                        .AllowClear(true)
                        .OnSelectedId(setCategoryId)
                    : null,

                ReportPageChrome.SearchBar(searchText, "Search supplier name…", val =>
                {
                    setSearchText(val);
                    _ = DebounceSearchAsync(val);
                }),

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(useCache: false))
                    : null,

                report is not null
                    ? ReportPageChrome.KpiGrid(_tier,
                        UiHelpers.KpiTile("Revenue", UiHelpers.ShortMoney(report.TotalRevenue, currency), $"{report.Suppliers.Count} suppliers", BrandTheme.Primary, _tier == LayoutTier.Phone),
                        canViewCost
                            ? UiHelpers.KpiTile("Gross Profit", UiHelpers.ShortMoney(report.TotalProfit, currency), "After cost of goods", BrandTheme.Success, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Units Sold", $"{report.Suppliers.Sum(s => s.UnitsSold):0.##}", "Total sold", BrandTheme.Success, _tier == LayoutTier.Phone),
                        canViewCost
                            ? UiHelpers.KpiTile("Stock Value", UiHelpers.ShortMoney(report.TotalStockValue, currency), "Current on-hand cost", BrandTheme.Info, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Stock Units", $"{report.Suppliers.Sum(s => s.CurrentStockUnits):0.##}", "Current on hand", BrandTheme.Info, _tier == LayoutTier.Phone))
                    : null,

                new ShinyDataGrid<SupplierSalesRow>()
                    .ItemsSource(supplierRows)
                    .Columns($"report:suppliers-sales:{_tier}:{BrandTheme.IsDark}:{currency}:{canViewCost}", () =>
                    {
                        var cols = new List<DataGridColumn>
                        {
                            new() { Title = "Supplier", Width = new GridLength(200, GridUnitType.Absolute), Wrap = true, ValueGetter = x => ((SupplierSalesRow)x).SupplierName },
                            new() { Title = "Sold", Width = new GridLength(0.75, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((SupplierSalesRow)x).UnitsSold, TextFormatter = v => v is decimal q ? $"{q:0.##}" : "—" },
                            new() { Title = "Revenue", Width = new GridLength(1.1, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((SupplierSalesRow)x).TotalRevenue, TextFormatter = v => v is decimal r ? UiHelpers.Money(r, currency) : "—" }
                        };
                        if (_tier != LayoutTier.Phone)
                        {
                            cols.Add(new() { Title = "Stock On Shelf", Width = new GridLength(0.95, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((SupplierSalesRow)x).CurrentStockUnits, TextFormatter = v => v is decimal s ? $"{s:0.##}" : "—" });
                        }
                        if (canViewCost)
                        {
                            if (_tier != LayoutTier.Phone)
                            {
                                cols.Add(new() { Title = "Profit", Width = new GridLength(1.05, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((SupplierSalesRow)x).GrossProfit, TextFormatter = v => v is decimal p ? UiHelpers.Money(p, currency) : "—" });
                                cols.Add(new() { Title = "Stock Val", Width = new GridLength(1.05, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((SupplierSalesRow)x).CurrentStockValue, TextFormatter = v => v is decimal sv ? UiHelpers.Money(sv, currency) : "—" });
                            }
                            cols.Add(new()
                            {
                                Title = "Margin %",
                                Width = new GridLength(0.85, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((SupplierSalesRow)x).MarginPercent,
                                TextFormatter = v => v is decimal m ? $"{m:0.0}%" : "—",
                                CellStyle = x =>
                                {
                                    var m = ((SupplierSalesRow)x).MarginPercent;
                                    return new DataGridCellStyle
                                    {
                                        TextColor = m >= 25m ? BrandTheme.Success : m >= 10m ? BrandTheme.Warning : BrandTheme.Danger,
                                        FontAttributes = FontAttributes.Bold
                                    };
                                }
                            });
                        }
                        return cols;
                    })
                    .SummaryRows(() =>
                    {
                        var cells = new List<DataGridSummaryCell>
                        {
                            new() { Column = "Supplier", Text = "Total", Bold = true },
                            new() { Column = "Sold", Text = $"{soldSum:0.##}", Bold = true, Alignment = DataGridCellAlignment.End },
                            new() { Column = "Revenue", Text = UiHelpers.Money(revenueSum, currency), Bold = true, Alignment = DataGridCellAlignment.End }
                        };
                        if (_tier != LayoutTier.Phone && canViewCost)
                        {
                            cells.Add(new() { Column = "Profit", Text = UiHelpers.Money(profitSum, currency), Bold = true, Alignment = DataGridCellAlignment.End });
                            cells.Add(new() { Column = "Stock Val", Text = UiHelpers.Money(stockValSum, currency), Bold = true, Alignment = DataGridCellAlignment.End });
                        }
                        var summary = new DataGridSummaryRow();
                        foreach (var c in cells) summary.Cells.Add(c);
                        return [summary];
                    })
                    .RowHeight(54)
                    .HorizontalScroll(true)
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Menu)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(_tier == LayoutTier.Phone)
                    .HeightRequest(ReportPageChrome.EstimateDataGridHeight(supplierRows.Count, dense: _tier == LayoutTier.Phone, hasSummary: true))
                    .IsLoading(loading)
                    .EmptyText("No supplier sales in this period")
            )
            .Padding(0, 0, 0, 16)
        );
    }
}
