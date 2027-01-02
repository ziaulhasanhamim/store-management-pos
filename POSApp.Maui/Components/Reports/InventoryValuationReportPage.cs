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

public sealed partial class InventoryValuationReportPage : HookComponent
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

    public InventoryValuationReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public InventoryValuationReportPage OnBack(Action onBack)
    {
        _onBack = onBack;
        return this;
    }

    public override VisualNode Render()
    {

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var canViewCost = _session.CurrentSession?.HasPermission("ViewCostPrice") == true;
        const int PageSize = ReportPageChrome.DefaultPageSize;

        string CacheKey(int? loc, string q, int pg) => $"reports:inventory:{loc}:{q}:{pg}";

        var (locationId, setLocationId) = UseState<int?>(null);
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);
        var (page, setPage) = UseState(1);

        var (report, setReport) = UseState<InventoryValueReport?>(_cache.Get<InventoryValueReport>(CacheKey(null, "", 1)));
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
            var key = CacheKey(locationId, appliedSearch, page);
            if (useCache && _cache.Get<InventoryValueReport>(key) is { } cached)
            {
                setReport(cached);
            }

            var cts = RequestCancellation.Replace(ctsRef, out var token);
            setLoading(true);
            setError(null);
            var loadRes = await ResultTaskExtensions.TryAsync(async () =>
            {
                var data = await _reportsClient.GetInventoryValuationAsync(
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
        }, [locationId, appliedSearch, page]);

        async Task PrintPdfAsync()
        {
            if (report is null || printing) return;
            setPrinting(true);
            try
            {
                var doc = new ReportPrintDocument(
                    Title: "Inventory Valuation",
                    Subtitle: $"Current stock valuation · {report.Count} SKUs",
                    FilterStrip: $"Location: {(locationId.HasValue ? report.Locations.FirstOrDefault(l => l.Id == locationId)?.Name ?? $"#{locationId}" : "All")}",
                    Kpis: [new("Stock Value", canViewCost ? UiHelpers.ShortMoney(report.TotalValue, currency) : "Restricted"), new("Active SKUs", $"{report.Count}"), new("Locations", $"{report.Locations.Count}")],
                    Headers: ["Product", "Category", "Supplier", "Qty", "Unit Cost", "Stock Value"],
                    Rows: report.Rows.Select(r => (IReadOnlyList<string>)[r.Name, r.Category ?? "—", r.Supplier, $"{r.Quantity:0.##}", canViewCost ? UiHelpers.Money(r.UnitCost, currency) : "—", canViewCost ? UiHelpers.Money(r.Value, currency) : "—"]).ToList(),
                    RightAlign: [false, false, false, true, true, true],
                    Landscape: true);
                await ReportPageChrome.PrintPdfAsync(_printer, _cache, _brand, _toaster, doc, "InventoryValuation");
            }
            finally { setPrinting(false); }
        }

        printActiveRef.Current = PrintPdfAsync;

        UseEffect(() =>
        {
            mountedRef.Current = true;
            var reg = _printCoordinator.Register(() => printActiveRef.Current(), "Inventory Valuation Report");
            return () =>
            {
                mountedRef.Current = false;
                reg.Dispose();
                RequestCancellation.CancelSlot(ctsRef);
                RequestCancellation.CancelSlot(searchCtsRef);
            };
        }, []);

        async Task ExportAsync(string format)
        {
            setExporting(true);
            try
            {
                await ReportPageChrome.ExportAsync(
                    _reportsClient, _essentials, _toaster,
                    kind: "inventory", format: format,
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
                if (_toaster is not null) await _toaster.InfoAsync("No inventory valuation loaded yet");
                return;
            }
            var summary = $"{_brand.StoreName} · Inventory Valuation\n" +
                $"Active SKUs: {report.Count}";
            if (canViewCost)
            {
                summary += $"\nTotal Valuation: {UiHelpers.Money(report.TotalValue, currency)}";
                if (report.SupplierDue.HasValue)
                {
                    summary += $"\nSupplier Due: {UiHelpers.Money(report.SupplierDue.Value, currency)}";
                }
            }
            var shared = await _essentials.ShareTextAsync($"{_brand.StoreName} Inventory Valuation", summary);
            if (_toaster is not null) await _toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var pageRows = report?.Rows ?? [];
        var pageQtySum = pageRows.Sum(r => r.Quantity);
        var pageValSum = pageRows.Sum(r => r.Value);

        return ScrollView(
            VStack(10,
                ReportPageChrome.Header(
                    "Inventory Valuation",
                    "Current stock on hand valuation by location & supplier",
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
                        canViewCost
                            ? UiHelpers.KpiTile("Total Stock Value", UiHelpers.ShortMoney(report.TotalValue, currency), $"{report.Count} SKUs", BrandTheme.Success, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Stocked SKUs", $"{report.Count}", "Across selected location", BrandTheme.Success, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Locations", $"{report.Locations.Count}", locationId.HasValue ? "Filtered" : "All locations", BrandTheme.Info, _tier == LayoutTier.Phone),
                        canViewCost && report.SupplierDue.HasValue
                            ? UiHelpers.KpiTile("Supplier Due", UiHelpers.ShortMoney(report.SupplierDue.Value, currency), "Current payable", BrandTheme.Warning, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Suppliers", $"{report.Suppliers.Count}", "Active suppliers", BrandTheme.Primary, _tier == LayoutTier.Phone))
                    : null,

                new ShinyDataGrid<InventoryValueRow>()
                    .ItemsSource(pageRows)
                    .Columns($"report:inventory:{_tier}:{BrandTheme.IsDark}:{currency}:{canViewCost}", () =>
                    {
                        var cols = new List<DataGridColumn>
                        {
                            new() { Title = "ID", Width = new GridLength(68, GridUnitType.Absolute), Alignment = DataGridCellAlignment.Center, ValueGetter = x => $"#{((InventoryValueRow)x).Id}" },
                            new() { Title = "Product", Width = new GridLength(220, GridUnitType.Absolute), Wrap = true, ValueGetter = x => ((InventoryValueRow)x).Name },
                            new() { Title = "Qty", Width = new GridLength(90, GridUnitType.Absolute), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((InventoryValueRow)x).Quantity, TextFormatter = v => v is decimal q ? $"{q:0.##}" : "—" },
                            new() { Title = "Supplier", Width = new GridLength(160, GridUnitType.Absolute), Wrap = true, ValueGetter = x => ((InventoryValueRow)x).Supplier },
                            new() { Title = "Category", Width = new GridLength(145, GridUnitType.Absolute), Wrap = true, ValueGetter = x => ((InventoryValueRow)x).Category ?? "—" }
                        };
                        if (canViewCost)
                        {
                            cols.Add(new() { Title = "Unit Cost", Width = new GridLength(110, GridUnitType.Absolute), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((InventoryValueRow)x).UnitCost, TextFormatter = v => v is decimal c ? UiHelpers.Money(c, currency) : "—" });
                            cols.Add(new()
                            {
                                Title = "Stock Value",
                                Width = new GridLength(122, GridUnitType.Absolute),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((InventoryValueRow)x).Value,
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
                            new() { Column = "Qty", Text = $"{pageQtySum:0.##}", Bold = true, Alignment = DataGridCellAlignment.End }
                        };
                        if (canViewCost)
                        {
                            cells.Add(new() { Column = "Stock Value", Text = UiHelpers.Money(pageValSum, currency), Bold = true, Alignment = DataGridCellAlignment.End });
                        }
                        var summary = new DataGridSummaryRow();
                        foreach (var c in cells) summary.Cells.Add(c);
                        return [summary];
                    })
                    .RowHeight(54)
                    .ServerPaginated()
                    .HorizontalScroll(true)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(_tier == LayoutTier.Phone)
                    .HeightRequest(ReportPageChrome.EstimateDataGridHeight(pageRows.Count, dense: _tier == LayoutTier.Phone, hasSummary: true))
                    .IsLoading(loading)
                    .EmptyText("No inventory items found"),

                ReportPageChrome.PaginationFooter(page, report?.Count ?? 0, PageSize, setPage, loading)
            )
            .Padding(0, 0, 0, 16)
        );
    }
}
