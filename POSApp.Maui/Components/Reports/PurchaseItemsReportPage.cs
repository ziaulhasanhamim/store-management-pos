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

public sealed partial class PurchaseItemsReportPage : HookComponent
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

    public PurchaseItemsReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public PurchaseItemsReportPage OnBack(Action onBack)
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
            $"reports:purchase-items:{p}:{s}:{e}:{loc}:{q}:{pg}";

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

        var (report, setReport) = UseState<PurchaseItemsReport?>(_cache.Get<PurchaseItemsReport>(CacheKey("month", null, null, null, "", 1)));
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

            if (useCache && _cache.Get<PurchaseItemsReport>(key) is { } cached)
            {
                setReport(cached);
            }

            var cts = RequestCancellation.Replace(ctsRef, out var token);
            setLoading(true);
            setError(null);
            var loadRes = await ResultTaskExtensions.TryAsync(async () =>
            {
                var data = await _reportsClient.GetPurchaseItemsReportAsync(
                    period: isCustom ? null : period,
                    start: s,
                    end: e,
                    locationId: locationId,
                    search: string.IsNullOrWhiteSpace(appliedSearch) ? null : appliedSearch,
                    page: page,
                    pageSize: PageSize,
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
                    Title: "Purchase Items Report",
                    Subtitle: ReportPageChrome.PeriodLabel(period, customStart, customEnd),
                    FilterStrip: $"SKUs: {report.Count} · Suppliers: {report.DistinctSuppliers}",
                    Kpis: [new("Net Units", $"{report.TotalNetQuantity:0.##}"), new("Returned", $"{report.TotalReturnedQuantity:0.##}"), new("Net Value", canViewCost ? UiHelpers.ShortMoney(report.TotalNetValue, currency) : "Restricted")],
                    Headers: ["Product", "Supplier", "Net Qty", "Returned", "Avg Cost", "Net Value"],
                    Rows: report.Rows.Select(r => (IReadOnlyList<string>)[r.Name, r.SupplierSummary, $"{r.NetQuantity:0.##}", $"{r.ReturnedQuantity:0.##}", canViewCost && r.AverageUnitCost.HasValue ? UiHelpers.Money(r.AverageUnitCost.Value, currency) : "—", canViewCost ? UiHelpers.Money(r.NetValue, currency) : "—"]).ToList(),
                    RightAlign: [false, false, true, true, true, true],
                    Landscape: true);
                await ReportPageChrome.PrintPdfAsync(_printer, _cache, _brand, _toaster, doc, "PurchaseItems");
            }
            finally { setPrinting(false); }
        }

        printActiveRef.Current = PrintPdfAsync;

        UseEffect(() =>
        {
            mountedRef.Current = true;
            var reg = _printCoordinator.Register(() => printActiveRef.Current(), "Purchase Items Report");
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
                    kind: "purchase-items", format: format,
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
                if (_toaster is not null) await _toaster.InfoAsync("No purchase item data loaded yet");
                return;
            }
            var summary = $"{_brand.StoreName} · Purchase Items ({ReportPageChrome.PeriodLabel(period, customStart, customEnd)})\n" +
                $"SKUs: {report.Count}\n" +
                $"Net Units: {report.TotalNetQuantity:0.##}\n" +
                (canViewCost ? $"Net Value: {UiHelpers.Money(report.TotalNetValue, currency)}\n" : string.Empty) +
                $"Suppliers: {report.DistinctSuppliers} · Receipts: {report.TotalReceipts}";
            var shared = await _essentials.ShareTextAsync($"{_brand.StoreName} Purchase Items", summary);
            if (_toaster is not null) await _toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var label = ReportPageChrome.PeriodLabel(period, customStart, customEnd);
        var pageRows = report?.Rows ?? [];
        var pageNetQtySum = pageRows.Sum(r => r.NetQuantity);
        var pageNetValSum = pageRows.Sum(r => r.NetValue);

        return ScrollView(
            VStack(10,
                ReportPageChrome.Header(
                    "Purchase Items",
                    $"Per-item quantities, returns & average unit cost · {label}",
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

                ReportPageChrome.SearchBar(searchText, "Search product, barcode or supplier…", val =>
                {
                    setSearchText(val);
                    _ = DebounceSearchAsync(val);
                }),

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(useCache: false))
                    : null,

                report is not null
                    ? ReportPageChrome.KpiGrid(_tier,
                        canViewCost
                            ? UiHelpers.KpiTile("Net Purchase Value", UiHelpers.ShortMoney(report.TotalNetValue, currency), $"{report.Count} SKUs", BrandTheme.Info, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Purchased Units", $"{report.TotalPurchasedQuantity:0.##}", $"{report.Count} SKUs", BrandTheme.Info, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Net Units", $"{report.TotalNetQuantity:0.##}", $"Returned {report.TotalReturnedQuantity:0.##}", BrandTheme.Primary, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Suppliers", $"{report.DistinctSuppliers}", $"{report.TotalReceipts} receipts", BrandTheme.Success, _tier == LayoutTier.Phone))
                    : null,

                new ShinyDataGrid<PurchaseItemRow>()
                    .ItemsSource(pageRows)
                    .Columns($"report:purchase-items:{_tier}:{BrandTheme.IsDark}:{currency}:{canViewCost}", () =>
                    {
                        var cols = new List<DataGridColumn>
                        {
                            new() { Title = "ID", Width = new GridLength(68, GridUnitType.Absolute), Alignment = DataGridCellAlignment.Center, ValueGetter = x => $"#{((PurchaseItemRow)x).ProductId}" },
                            new() { Title = "Product", Width = new GridLength(220, GridUnitType.Absolute), Wrap = true, ValueGetter = x => ((PurchaseItemRow)x).Name },
                            new() { Title = "Net Qty", Width = new GridLength(95, GridUnitType.Absolute), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((PurchaseItemRow)x).NetQuantity, TextFormatter = v => v is decimal q ? $"{q:0.##}" : "—" },
                            new() { Title = "Supplier", Width = new GridLength(165, GridUnitType.Absolute), Wrap = true, ValueGetter = x => ((PurchaseItemRow)x).SupplierSummary }
                        };
                        if (canViewCost)
                        {
                            cols.Add(new() { Title = "Avg Cost", Width = new GridLength(110, GridUnitType.Absolute), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((PurchaseItemRow)x).AverageUnitCost, TextFormatter = v => v is decimal c ? UiHelpers.Money(c, currency) : "—" });
                        }
                        cols.Add(new() { Title = "Returned", Width = new GridLength(95, GridUnitType.Absolute), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((PurchaseItemRow)x).ReturnedQuantity, TextFormatter = v => v is decimal r ? $"{r:0.##}" : "—" });
                        if (canViewCost)
                        {
                            cols.Add(new()
                            {
                                Title = "Net Value",
                                Width = new GridLength(120, GridUnitType.Absolute),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((PurchaseItemRow)x).NetValue,
                                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                                CellStyle = _ => new DataGridCellStyle { TextColor = BrandTheme.TextPrimary, FontAttributes = FontAttributes.Bold }
                            });
                        }
                        return cols;
                    })
                    .SummaryRows(() =>
                    {
                        var cells = new List<DataGridSummaryCell>
                        {
                            new() { Column = "Product", Text = "Page Total", Bold = true },
                            new() { Column = "Net Qty", Text = $"{pageNetQtySum:0.##}", Bold = true, Alignment = DataGridCellAlignment.End }
                        };
                        if (canViewCost)
                        {
                            cells.Add(new() { Column = "Net Value", Text = UiHelpers.Money(pageNetValSum, currency), Bold = true, Alignment = DataGridCellAlignment.End });
                        }
                        var row = new DataGridSummaryRow();
                        foreach (var c in cells) row.Cells.Add(c);
                        return [row];
                    })
                    .RowHeight(54)
                    .ServerPaginated()
                    .HorizontalScroll(true)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(_tier == LayoutTier.Phone)
                    .HeightRequest(ReportPageChrome.EstimateDataGridHeight(pageRows.Count, dense: _tier == LayoutTier.Phone, hasSummary: true))
                    .IsLoading(loading)
                    .EmptyText("No purchase items in this period"),

                ReportPageChrome.PaginationFooter(page, report?.Count ?? 0, PageSize, setPage, loading)
            )
            .Padding(0, 0, 0, 16)
        );
    }
}
