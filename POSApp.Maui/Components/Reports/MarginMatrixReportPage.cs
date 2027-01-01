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
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using FlexWrap = Microsoft.Maui.Layouts.FlexWrap;

namespace POSApp.Maui.Components.Reports;

public sealed partial class MarginMatrixReportPage : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IReportsClient _reportsClient;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] NativePrintService _printer;
    [Inject] PrintCoordinator _printCoordinator;
    [Inject] IToaster? _toaster;

    private static readonly (string Key, string Label)[] QuadrantChips =
    [
        ("all", "All"),
        ("Star", "Stars"),
        ("CashCow", "Cash Cows"),
        ("Opportunity", "Opportunities"),
        ("Laggard", "Laggards")
    ];

    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onBack;

    public MarginMatrixReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public MarginMatrixReportPage OnBack(Action onBack)
    {
        _onBack = onBack;
        return this;
    }

    public override VisualNode Render()
    {

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var canViewCost = _session.CurrentSession?.HasPermission("ViewCostPrice") == true;
        var defaultRange = ReportPageChrome.ResolveDateRange("month");

        string CacheKey(DateOnly s, DateOnly e, string m, int? loc, int? cat, int? sup, string q) =>
            $"reports:margin-matrix:{s}:{e}:{m}:{loc}:{cat}:{sup}:{q}";

        var (period, setPeriod) = UseState("month");
        var (startInput, setStartInput) = UseState(defaultRange.Start.ToString("yyyy-MM-dd"));
        var (endInput, setEndInput) = UseState(defaultRange.End.ToString("yyyy-MM-dd"));
        var (customStart, setCustomStart) = UseState<DateOnly?>(defaultRange.Start);
        var (customEnd, setCustomEnd) = UseState<DateOnly?>(defaultRange.End);
        var (dateError, setDateError) = UseState<string?>(null);

        var (mode, setMode) = UseState("ai");
        var (quadrant, setQuadrant) = UseState("all");
        var (locationId, setLocationId) = UseState<int?>(null);
        var (categoryId, setCategoryId) = UseState<int?>(null);
        var (supplierId, setSupplierId) = UseState<int?>(null);
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);

        var (report, setReport) = UseState<MarginMatrixReportData?>(_cache.Get<MarginMatrixReportData>(CacheKey(defaultRange.Start, defaultRange.End, "ai", null, null, null, "")));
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
            var key = CacheKey(start, end, mode, locationId, categoryId, supplierId, appliedSearch);

            if (useCache && _cache.Get<MarginMatrixReportData>(key) is { } cached)
            {
                setReport(cached);
            }

            var cts = RequestCancellation.Replace(ctsRef, out var token);
            setLoading(true);
            setError(null);
            var loadRes = await ResultTaskExtensions.TryAsync(async () =>
            {
                var data = await _reportsClient.GetMarginMatrixAsync(
                    start, end,
                    locationId: locationId,
                    categoryId: categoryId,
                    supplierId: supplierId,
                    mode: mode,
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
        }, [period, customStart, customEnd, mode, locationId, categoryId, supplierId, appliedSearch]);

        static string StrategicAction(MarginQuadrant q) => q switch
        {
            MarginQuadrant.Star => "Protect Stock & Promote",
            MarginQuadrant.CashCow => "Negotiate Cost / Bundle",
            MarginQuadrant.Opportunity => "Increase Visibility",
            MarginQuadrant.Laggard => "Discount / Phase Out",
            _ => "Review"
        };

        async Task PrintPdfAsync()
        {
            if (report is null || printing) return;
            setPrinting(true);
            try
            {
                var rows = (report.Items ?? [])
                    .Where(item => quadrant == "all" || item.Quadrant.ToString().Equals(quadrant, StringComparison.OrdinalIgnoreCase))
                    .Select(x => (IReadOnlyList<string>)
                    [
                        x.ProductName, x.CategoryName, x.SupplierName ?? "—", x.Quadrant.ToString(),
                        $"{x.UnitsSold:0.##}", UiHelpers.Money(x.TotalRevenue, currency),
                        canViewCost ? UiHelpers.Money(x.TotalCost, currency) : "—",
                        canViewCost ? $"{x.MarginPercent:0.0}%" : "—",
                        StrategicAction(x.Quadrant)
                    ]).ToList();
                var doc = new ReportPrintDocument(
                    Title: "Profit Margin Matrix",
                    Subtitle: $"{(mode == "ai" ? "AI Forecast" : "Historical")} · {ReportPageChrome.PeriodLabel(period, customStart, customEnd)}",
                    FilterStrip: $"Quadrant: {quadrant} · Items: {rows.Count}",
                    Kpis: [new("Stars", $"{report.StarsCount}"), new("Cash Cows", $"{report.CashCowsCount}"), new("Opportunities", $"{report.OpportunitiesCount}"), new("Laggards", $"{report.LaggardsCount}")],
                    Headers: ["Product", "Category", "Supplier", "Quadrant", "Units", "Revenue", "Total Cost", "Margin %", "Strategic Action"],
                    Rows: rows,
                    RightAlign: [false, false, false, false, true, true, true, true, false],
                    Landscape: true);
                await ReportPageChrome.PrintPdfAsync(_printer, _cache, _brand, _toaster, doc, "MarginMatrix");
            }
            finally { setPrinting(false); }
        }

        printActiveRef.Current = PrintPdfAsync;

        UseEffect(() =>
        {
            mountedRef.Current = true;
            var reg = _printCoordinator.Register(() => printActiveRef.Current(), "Margin Matrix Report");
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
                    kind: "margin-matrix", format: format,
                    period: period, start: s, end: e,
                    locationId: locationId, categoryId: categoryId, supplierId: supplierId, search: appliedSearch);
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
                if (_toaster is not null) await _toaster.InfoAsync("No margin matrix data loaded yet");
                return;
            }
            var summary = $"{_brand.StoreName} · Profit Margin Matrix ({(mode == "ai" ? "AI Forecast" : "Historical")})\n" +
                $"Stars: {report.StarsCount} · Cash Cows: {report.CashCowsCount}\n" +
                $"Opportunities: {report.OpportunitiesCount} · Laggards: {report.LaggardsCount}\n" +
                $"Median Vol: {report.MedianVolume:0.##} · Median Margin: {report.MedianMargin:0.0}%";
            var shared = await _essentials.ShareTextAsync($"{_brand.StoreName} Profit Margin Matrix", summary);
            if (_toaster is not null) await _toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var filtered = (report?.Items ?? [])
            .Where(item => quadrant == "all" || item.Quadrant.ToString().Equals(quadrant, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var modeSubtitle = mode == "ai"
            ? (report?.IsFallback == true ? "AI Forecast (fallback heuristic)" : "AI Forecast clustering")
            : "Historical volume vs margin";

        return ScrollView(
            VStack(10,
                ReportPageChrome.Header(
                    "Profit Margin Matrix",
                    $"{modeSubtitle} · {ReportPageChrome.PeriodLabel(period, customStart, customEnd)}",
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

                new ShinyFlexLayout([
                    UiHelpers.Chip("AI Forecast", mode == "ai", () => setMode("ai")),
                    UiHelpers.Chip("Historical", mode == "historical", () => setMode("historical")),
                    ..QuadrantChips.Select(q => UiHelpers.Chip(q.Label, quadrant == q.Key, () => setQuadrant(q.Key)))
                ])
                .Wrap(FlexWrap.Wrap)
                .ColumnSpacing(6)
                .RowSpacing(6),

                ReportPageChrome.LocationChips(report?.Locations ?? [], locationId, setLocationId),

                (report?.Categories.Count ?? 0) > 0 || (report?.Suppliers.Count ?? 0) > 0
                    ? Grid("Auto", "*,*",
                        (report?.Categories.Count ?? 0) > 0
                            ? new SearchablePicker<CategoryOption>().Placeholder("All Categories…").Items(report!.Categories).IdSelector(c => c.Id).LabelSelector(c => c.Name).SelectedId(categoryId).AllowClear(true).OnSelectedId(setCategoryId).GridColumn(0)
                            : BoxView().HeightRequest(0).GridColumn(0),
                        (report?.Suppliers.Count ?? 0) > 0
                            ? new SearchablePicker<Lookup>().Placeholder("All Suppliers…").Items(report!.Suppliers).IdSelector(s => s.Id).LabelSelector(s => s.Name).SelectedId(supplierId).AllowClear(true).OnSelectedId(setSupplierId).GridColumn(1)
                            : BoxView().HeightRequest(0).GridColumn(1)
                    ).ColumnSpacing(8)
                    : null,

                ReportPageChrome.SearchBar(searchText, "Search product, category or supplier…", val =>
                {
                    setSearchText(val);
                    _ = DebounceSearchAsync(val);
                }),

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(useCache: false))
                    : null,

                report is not null
                    ? ReportPageChrome.KpiGrid(_tier,
                        UiHelpers.KpiTile("Stars", $"{report.StarsCount}", "High vol · high margin", BrandTheme.Success, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Cash Cows", $"{report.CashCowsCount}", "High vol · low margin", BrandTheme.Info, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Opportunities", $"{report.OpportunitiesCount}", "Low vol · high margin", BrandTheme.Warning, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Laggards", $"{report.LaggardsCount}", "Low vol · low margin", BrandTheme.Danger, _tier == LayoutTier.Phone))
                    : null,

                new ShinyDataGrid<MarginMatrixRow>()
                    .ItemsSource(filtered)
                    .Columns($"report:margin-matrix:{_tier}:{BrandTheme.IsDark}:{currency}:{canViewCost}:{mode}", () =>
                    {
                        var cols = new List<DataGridColumn>
                        {
                            new() { Title = "Product", Width = new GridLength(1.65, GridUnitType.Star), ValueGetter = x => ((MarginMatrixRow)x).ProductName },
                            new()
                            {
                                Title = "Quadrant",
                                Width = new GridLength(0.95, GridUnitType.Star),
                                ValueGetter = x => ((MarginMatrixRow)x).Quadrant switch
                                {
                                    MarginQuadrant.Star => "Star",
                                    MarginQuadrant.CashCow => "Cash Cow",
                                    MarginQuadrant.Opportunity => "Opportunity",
                                    MarginQuadrant.Laggard => "Laggard",
                                    _ => "—"
                                },
                                CellStyle = x =>
                                {
                                    var q = ((MarginMatrixRow)x).Quadrant;
                                    return new DataGridCellStyle
                                    {
                                        TextColor = q switch
                                        {
                                            MarginQuadrant.Star => BrandTheme.Success,
                                            MarginQuadrant.CashCow => BrandTheme.Info,
                                            MarginQuadrant.Opportunity => BrandTheme.Warning,
                                            MarginQuadrant.Laggard => BrandTheme.Danger,
                                            _ => BrandTheme.TextMuted
                                        },
                                        FontAttributes = FontAttributes.Bold
                                    };
                                }
                            },
                            new() { Title = "Units", Width = new GridLength(0.75, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((MarginMatrixRow)x).UnitsSold, TextFormatter = v => v is decimal u ? $"{u:0.##}" : "—" }
                        };
                        if (_tier != LayoutTier.Phone)
                        {
                            cols.Add(new() { Title = "Category", Width = new GridLength(0.95, GridUnitType.Star), ValueGetter = x => ((MarginMatrixRow)x).CategoryName });
                            cols.Add(new() { Title = "Supplier", Width = new GridLength(0.95, GridUnitType.Star), NullText = "—", ValueGetter = x => ((MarginMatrixRow)x).SupplierName });
                            cols.Add(new() { Title = "Revenue", Width = new GridLength(1.05, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((MarginMatrixRow)x).TotalRevenue, TextFormatter = v => v is decimal r ? UiHelpers.Money(r, currency) : "—" });
                            if (canViewCost)
                            {
                                cols.Add(new() { Title = "Total Cost", Width = new GridLength(1.0, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((MarginMatrixRow)x).TotalCost, TextFormatter = v => v is decimal c ? UiHelpers.Money(c, currency) : "—" });
                                cols.Add(new() { Title = "Profit", Width = new GridLength(1.0, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((MarginMatrixRow)x).TotalProfit, TextFormatter = v => v is decimal p ? UiHelpers.Money(p, currency) : "—" });
                            }
                        }
                        if (canViewCost)
                        {
                            cols.Add(new() { Title = "Margin %", Width = new GridLength(0.85, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((MarginMatrixRow)x).MarginPercent, TextFormatter = v => v is decimal m ? $"{m:0.0}%" : "—" });
                        }
                        if (_tier != LayoutTier.Phone)
                        {
                            cols.Add(new() { Title = "Strategic Action", Width = new GridLength(1.3, GridUnitType.Star), ValueGetter = x => StrategicAction(((MarginMatrixRow)x).Quadrant) });
                        }
                        return cols;
                    })
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Menu)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(_tier == LayoutTier.Phone)
                    .HeightRequest(ReportPageChrome.EstimateDataGridHeight(filtered.Count, dense: _tier == LayoutTier.Phone))
                    .IsLoading(loading)
                    .EmptyText("No products in this margin quadrant")
            )
            .Padding(0, 0, 0, 16)
        );
    }
}
