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

public sealed partial class CategoryPerformanceReportPage : HookComponent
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

    public CategoryPerformanceReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public CategoryPerformanceReportPage OnBack(Action onBack)
    {
        _onBack = onBack;
        return this;
    }

    public override VisualNode Render()
    {

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var canViewCostPerm = _session.CurrentSession?.HasPermission("ViewCostPrice") == true;
        var defaultRange = ReportPageChrome.ResolveDateRange("month");

        string CacheKey(DateOnly s, DateOnly e, int? loc, int? sup, string q) =>
            $"reports:categories:{s}:{e}:{loc}:{sup}:{q}";

        var (period, setPeriod) = UseState("month");
        var (startInput, setStartInput) = UseState(defaultRange.Start.ToString("yyyy-MM-dd"));
        var (endInput, setEndInput) = UseState(defaultRange.End.ToString("yyyy-MM-dd"));
        var (customStart, setCustomStart) = UseState<DateOnly?>(defaultRange.Start);
        var (customEnd, setCustomEnd) = UseState<DateOnly?>(defaultRange.End);
        var (dateError, setDateError) = UseState<string?>(null);

        var (locationId, setLocationId) = UseState<int?>(null);
        var (supplierId, setSupplierId) = UseState<int?>(null);
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);

        var (report, setReport) = UseState<CategoryPerformanceReportData?>(_cache.Get<CategoryPerformanceReportData>(CacheKey(defaultRange.Start, defaultRange.End, null, null, "")));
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
            var key = CacheKey(start, end, locationId, supplierId, appliedSearch);

            if (useCache && _cache.Get<CategoryPerformanceReportData>(key) is { } cached)
            {
                setReport(cached);
            }

            var cts = RequestCancellation.Replace(ctsRef, out var token);
            setLoading(true);
            setError(null);
            var loadRes = await ResultTaskExtensions.TryAsync(async () =>
            {
                var data = await _reportsClient.GetCategoryPerformanceAsync(
                    start, end,
                    locationId: locationId,
                    supplierId: supplierId,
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
        }, [period, customStart, customEnd, locationId, supplierId, appliedSearch]);

        async Task PrintPdfAsync()
        {
            if (report is null || printing) return;
            setPrinting(true);
            try
            {
                var canC = canViewCostPerm && report.CanViewCosts;
                var headers = canC
                    ? new[] { "Category", "Top Product", "Bought", "Sold", "Revenue", "Profit", "Margin %" }
                    : new[] { "Category", "Top Product", "Bought", "Sold", "Sell-Thru %", "Revenue" };
                var rows = report.Categories.Select(c => (IReadOnlyList<string>)(canC
                    ? [c.CategoryName, c.TopProductName, $"{c.PurchasedUnits:0.##}", $"{c.UnitsSold:0.##}", UiHelpers.Money(c.TotalRevenue, currency), UiHelpers.Money(c.GrossProfit, currency), $"{c.MarginPercent:0.0}%"]
                    : [c.CategoryName, c.TopProductName, $"{c.PurchasedUnits:0.##}", $"{c.UnitsSold:0.##}", $"{c.SellThroughPercent:0.0}%", UiHelpers.Money(c.TotalRevenue, currency)])).ToList();
                var doc = new ReportPrintDocument(
                    Title: "Category Performance",
                    Subtitle: ReportPageChrome.PeriodLabel(period, customStart, customEnd),
                    FilterStrip: $"Location: {(locationId.HasValue ? report.Locations.FirstOrDefault(l => l.Id == locationId)?.Name ?? $"#{locationId}" : "All")} · Supplier: {(supplierId.HasValue ? report.Suppliers.FirstOrDefault(s => s.Id == supplierId)?.Name ?? $"#{supplierId}" : "All")}",
                    Kpis: [new("Revenue", UiHelpers.ShortMoney(report.TotalRevenue, currency)), new("Units Sold", $"{report.TotalUnitsSold:0.##}"), new("Purchased", $"{report.TotalPurchasedUnits:0.##}"), new("Categories", $"{report.Categories.Count}")],
                    Headers: headers,
                    Rows: rows,
                    RightAlign: canC ? [false, false, true, true, true, true, true] : [false, false, true, true, true, true],
                    Landscape: true);
                await ReportPageChrome.PrintPdfAsync(_printer, _cache, _brand, _toaster, doc, "CategoryPerformance");
            }
            finally { setPrinting(false); }
        }

        printActiveRef.Current = PrintPdfAsync;

        UseEffect(() =>
        {
            mountedRef.Current = true;
            var reg = _printCoordinator.Register(() => printActiveRef.Current(), "Category Performance Report");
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
                    kind: "categories", format: format,
                    period: period, start: s, end: e,
                    locationId: locationId, supplierId: supplierId, search: appliedSearch);
            }
            finally
            {
                setExporting(false);
            }
        }

        var showCost = canViewCostPerm && (report?.CanViewCosts ?? false);

        async Task ShareAsync()
        {
            if (report is null)
            {
                if (_toaster is not null) await _toaster.InfoAsync("No category data loaded yet");
                return;
            }
            var summary = $"{_brand.StoreName} · Category Performance ({ReportPageChrome.PeriodLabel(period, customStart, customEnd)})\n" +
                $"Categories: {report.Categories.Count}\n" +
                $"Purchased Units: {report.TotalPurchasedUnits:0.##}\n" +
                $"Units Sold: {report.TotalUnitsSold:0.##}\n" +
                $"Revenue: {UiHelpers.Money(report.TotalRevenue, currency)}";
            if (showCost)
            {
                summary += $"\nPurchased Value: {UiHelpers.Money(report.TotalPurchasedValue, currency)}" +
                    $"\nWholesale Sold (Cost): {UiHelpers.Money(report.TotalCost, currency)}" +
                    $"\nNet Stock In: {UiHelpers.Money(report.NetValueFlow, currency)}" +
                    $"\nGross Profit: {UiHelpers.Money(report.TotalProfit, currency)}" +
                    $"\nGross Margin: {report.OverallMarginPercent:0.0}%";
            }
            var shared = await _essentials.ShareTextAsync($"{_brand.StoreName} Category Performance", summary);
            if (_toaster is not null) await _toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var label = ReportPageChrome.PeriodLabel(period, customStart, customEnd);
        var categoryRows = report?.Categories ?? [];
        var boughtSum = categoryRows.Sum(c => c.PurchasedUnits);
        var soldSum = categoryRows.Sum(c => c.UnitsSold);
        var revenueSum = categoryRows.Sum(c => c.TotalRevenue);
        var boughtValSum = categoryRows.Sum(c => c.PurchasedValue);
        var wholesaleSum = categoryRows.Sum(c => c.TotalCost);
        var netFlowSum = categoryRows.Sum(c => c.NetValueFlow);
        var profitSum = categoryRows.Sum(c => c.GrossProfit);

        return ScrollView(
            VStack(10,
                ReportPageChrome.Header(
                    "Category Performance",
                    $"Purchased vs sold flow, sell-through & margins · {label}",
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

                (report?.Suppliers.Count ?? 0) > 0
                    ? new SearchablePicker<Lookup>()
                        .Placeholder("All Suppliers…")
                        .Items(report!.Suppliers)
                        .IdSelector(s => s.Id)
                        .LabelSelector(s => s.Name)
                        .SelectedId(supplierId)
                        .AllowClear(true)
                        .OnSelectedId(setSupplierId)
                    : null,

                ReportPageChrome.SearchBar(searchText, "Search category name…", val =>
                {
                    setSearchText(val);
                    _ = DebounceSearchAsync(val);
                }),

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(useCache: false))
                    : null,

                report is not null
                    ? ReportPageChrome.KpiGrid(_tier,
                        UiHelpers.KpiTile("Revenue", UiHelpers.ShortMoney(report.TotalRevenue, currency), $"{report.TotalUnitsSold:0.##} units sold", BrandTheme.Primary, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Purchased", $"{report.TotalPurchasedUnits:0.##} u", showCost ? UiHelpers.ShortMoney(report.TotalPurchasedValue, currency) : $"{report.Categories.Count} categories", BrandTheme.Info, _tier == LayoutTier.Phone),
                        showCost
                            ? UiHelpers.KpiTile("Net Stock In", UiHelpers.ShortMoney(report.NetValueFlow, currency), $"Wholesale sold {UiHelpers.ShortMoney(report.TotalCost, currency)}", BrandTheme.Warning, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Categories", $"{report.Categories.Count}", $"{report.TotalNetPurchasedUnits:0.##} net bought", BrandTheme.Info, _tier == LayoutTier.Phone),
                        showCost
                            ? UiHelpers.KpiTile("Gross Profit", UiHelpers.ShortMoney(report.TotalProfit, currency), $"{report.OverallMarginPercent:0.0}% margin", BrandTheme.Success, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Net Flow (Units)", $"{report.NetUnitsFlow:0.##}", "Net bought − sold", BrandTheme.Success, _tier == LayoutTier.Phone))
                    : null,

                report is not null && report.Categories.Count > 0
                    ? UiHelpers.Card(
                        VStack(6,
                            Label("Top Categories by Revenue")
                                .TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                            new SkiaHorizontalBarChart(
                                report.Categories
                                    .OrderByDescending(c => c.TotalRevenue)
                                    .Take(7)
                                    .Select(c => new SkiaChartDatum(c.CategoryName, (double)c.TotalRevenue))
                                    .ToArray(),
                                height: 185,
                                valuePrefix: UiHelpers.CurrencySymbol(currency))
                        ),
                        padding: 12)
                    : null,

                new ShinyDataGrid<CategoryPerformanceRow>()
                    .ItemsSource(categoryRows)
                    .Columns($"report:categories:{_tier}:{BrandTheme.IsDark}:{currency}:{showCost}", () =>
                    {
                        var cols = new List<DataGridColumn>
                        {
                            new() { Title = "Category", Width = new GridLength(180, GridUnitType.Absolute), Wrap = true, ValueGetter = x => ((CategoryPerformanceRow)x).CategoryName },
                            new() { Title = "Top Product", Width = new GridLength(185, GridUnitType.Absolute), Wrap = true, NullText = "—", ValueGetter = x => ((CategoryPerformanceRow)x).TopProductName },
                            new()
                            {
                                Title = "Bought",
                                Width = new GridLength(0.85, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((CategoryPerformanceRow)x).PurchasedUnits,
                                TextFormatter = v => v is decimal d ? $"{d:0.##}" : "—"
                            },
                            new()
                            {
                                Title = "Sold",
                                Width = new GridLength(0.8, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((CategoryPerformanceRow)x).UnitsSold,
                                TextFormatter = v => v is decimal d ? $"{d:0.##}" : "—"
                            }
                        };

                        if (_tier != LayoutTier.Phone)
                        {
                            if (showCost)
                            {
                                cols.Add(new()
                                {
                                    Title = "Bought Val",
                                    Width = new GridLength(1.05, GridUnitType.Star),
                                    Alignment = DataGridCellAlignment.End,
                                    ValueGetter = x => ((CategoryPerformanceRow)x).PurchasedValue,
                                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                                });
                                cols.Add(new()
                                {
                                    Title = "Wholesale",
                                    Width = new GridLength(1.05, GridUnitType.Star),
                                    Alignment = DataGridCellAlignment.End,
                                    ValueGetter = x => ((CategoryPerformanceRow)x).TotalCost,
                                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                                });
                                cols.Add(new()
                                {
                                    Title = "Net Stock In",
                                    Width = new GridLength(1.05, GridUnitType.Star),
                                    Alignment = DataGridCellAlignment.End,
                                    ValueGetter = x => ((CategoryPerformanceRow)x).NetValueFlow,
                                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                                    CellStyle = x =>
                                    {
                                        var row = (CategoryPerformanceRow)x;
                                        return new DataGridCellStyle
                                        {
                                            TextColor = row.NetValueFlow >= 0m ? BrandTheme.Info : BrandTheme.Warning,
                                            FontAttributes = FontAttributes.Bold
                                        };
                                    }
                                });
                            }

                            cols.Add(new()
                            {
                                Title = "Sell-Thru %",
                                Width = new GridLength(0.85, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((CategoryPerformanceRow)x).SellThroughPercent,
                                TextFormatter = v => v is decimal st ? $"{st:0.0}%" : "—"
                            });
                        }

                        cols.Add(new()
                        {
                            Title = "Revenue",
                            Width = new GridLength(1.1, GridUnitType.Star),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x => ((CategoryPerformanceRow)x).TotalRevenue,
                            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                        });

                        if (showCost)
                        {
                            if (_tier != LayoutTier.Phone)
                            {
                                cols.Add(new()
                                {
                                    Title = "Profit",
                                    Width = new GridLength(1.05, GridUnitType.Star),
                                    Alignment = DataGridCellAlignment.End,
                                    ValueGetter = x => ((CategoryPerformanceRow)x).GrossProfit,
                                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                                });
                            }
                            cols.Add(new()
                            {
                                Title = "Margin %",
                                Width = new GridLength(0.85, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((CategoryPerformanceRow)x).MarginPercent,
                                TextFormatter = v => v is decimal m ? $"{m:0.0}%" : "—",
                                CellStyle = x =>
                                {
                                    var row = (CategoryPerformanceRow)x;
                                    return new DataGridCellStyle
                                    {
                                        TextColor = row.MarginPercent >= 25m ? BrandTheme.Success : row.MarginPercent >= 10m ? BrandTheme.Warning : BrandTheme.Danger,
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
                            new() { Column = "Category", Text = "Total", Bold = true },
                            new() { Column = "Bought", Text = $"{boughtSum:0.##}", Bold = true, Alignment = DataGridCellAlignment.End },
                            new() { Column = "Sold", Text = $"{soldSum:0.##}", Bold = true, Alignment = DataGridCellAlignment.End },
                            new() { Column = "Revenue", Text = UiHelpers.Money(revenueSum, currency), Bold = true, Alignment = DataGridCellAlignment.End }
                        };
                        if (_tier != LayoutTier.Phone && showCost)
                        {
                            cells.Add(new() { Column = "Bought Val", Text = UiHelpers.Money(boughtValSum, currency), Bold = true, Alignment = DataGridCellAlignment.End });
                            cells.Add(new() { Column = "Wholesale", Text = UiHelpers.Money(wholesaleSum, currency), Bold = true, Alignment = DataGridCellAlignment.End });
                            cells.Add(new() { Column = "Net Stock In", Text = UiHelpers.Money(netFlowSum, currency), Bold = true, Alignment = DataGridCellAlignment.End });
                            cells.Add(new() { Column = "Profit", Text = UiHelpers.Money(profitSum, currency), Bold = true, Alignment = DataGridCellAlignment.End });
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
                    .HeightRequest(ReportPageChrome.EstimateDataGridHeight(categoryRows.Count, dense: _tier == LayoutTier.Phone, hasSummary: true))
                    .IsLoading(loading)
                    .EmptyText("No category data in this period")
            )
            .Padding(0, 0, 0, 16)
        );
    }
}
