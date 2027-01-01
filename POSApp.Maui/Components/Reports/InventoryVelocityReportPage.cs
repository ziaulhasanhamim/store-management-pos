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

public sealed partial class InventoryVelocityReportPage : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IReportsClient _reportsClient;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] NativePrintService _printer;
    [Inject] PrintCoordinator _printCoordinator;
    [Inject] IToaster? _toaster;

    private static readonly int[] ThresholdOptions = [30, 60, 90];

    private static readonly (string Key, string Label)[] TierChips =
    [
        ("all", "All"),
        ("Fast", "Fast"),
        ("Normal", "Normal"),
        ("Slow", "Slow"),
        ("Dead", "Dead")
    ];

    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onBack;

    public InventoryVelocityReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public InventoryVelocityReportPage OnBack(Action onBack)
    {
        _onBack = onBack;
        return this;
    }

    public override VisualNode Render()
    {

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var canViewCost = _session.CurrentSession?.HasPermission("ViewCostPrice") == true;
        static string CacheKey(int days, int? loc, int? cat, int? sup, string q) => $"reports:velocity:{days}:{loc}:{cat}:{sup}:{q}";

        var (daysThreshold, setDaysThreshold) = UseState(60);
        var (locationId, setLocationId) = UseState<int?>(null);
        var (categoryId, setCategoryId) = UseState<int?>(null);
        var (supplierId, setSupplierId) = UseState<int?>(null);
        var (tierFilter, setTierFilter) = UseState("all");
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);

        var (report, setReport) = UseState<InventoryVelocityReportData?>(_cache.Get<InventoryVelocityReportData>(CacheKey(60, null, null, null, "")));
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
            var key = CacheKey(daysThreshold, locationId, categoryId, supplierId, appliedSearch);
            if (useCache && _cache.Get<InventoryVelocityReportData>(key) is { } cached)
            {
                setReport(cached);
            }

            var cts = RequestCancellation.Replace(ctsRef, out var token);
            setLoading(true);
            setError(null);
            var loadRes = await ResultTaskExtensions.TryAsync(async () =>
            {
                var data = await _reportsClient.GetInventoryVelocityAsync(
                    daysThreshold: daysThreshold,
                    locationId: locationId,
                    categoryId: categoryId,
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
        }, [daysThreshold, locationId, categoryId, supplierId, appliedSearch]);

        async Task PrintPdfAsync()
        {
            if (report is null || printing) return;
            setPrinting(true);
            try
            {
                var rows = (report.Items ?? [])
                    .Where(item => tierFilter == "all" || item.Tier.ToString().Equals(tierFilter, StringComparison.OrdinalIgnoreCase))
                    .Select(x => (IReadOnlyList<string>)
                    [
                        x.ProductName, x.CategoryName, x.SupplierName, x.Tier.ToString(),
                        $"{x.QuantityOnHand:0.##}",
                        canViewCost ? UiHelpers.Money(x.CostPrice, currency) : "—",
                        x.LastSoldDate?.ToString("yyyy-MM-dd") ?? "Never",
                        canViewCost ? UiHelpers.Money(x.TiedUpCapital, currency) : "—"
                    ]).ToList();
                var doc = new ReportPrintDocument(
                    Title: "Inventory Velocity & Dead Stock",
                    Subtitle: $"{daysThreshold}-day dead-stock threshold",
                    FilterStrip: $"Tier: {tierFilter} · Items: {rows.Count}",
                    Kpis: [new("Fast Movers", $"{report.FastMoversCount}"), new("Dead Stock", $"{report.DeadStockItemsCount}"), new("Dead Capital", canViewCost ? UiHelpers.ShortMoney(report.TotalDeadStockCapital, currency) : "Restricted")],
                    Headers: ["Product", "Category", "Supplier", "Tier", "On Hand", "Cost Price", "Last Sold", "Tied Capital"],
                    Rows: rows,
                    RightAlign: [false, false, false, false, true, true, false, true],
                    Landscape: true);
                await ReportPageChrome.PrintPdfAsync(_printer, _cache, _brand, _toaster, doc, "InventoryVelocity");
            }
            finally { setPrinting(false); }
        }

        printActiveRef.Current = PrintPdfAsync;

        UseEffect(() =>
        {
            mountedRef.Current = true;
            var reg = _printCoordinator.Register(() => printActiveRef.Current(), "Inventory Velocity Report");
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
                    kind: "inventory-velocity", format: format,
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
                if (_toaster is not null) await _toaster.InfoAsync("No velocity data loaded yet");
                return;
            }
            var summary = $"{_brand.StoreName} · Inventory Velocity ({daysThreshold}d threshold)\n" +
                $"Fast Movers: {report.FastMoversCount}\n" +
                $"Dead Stock Items: {report.DeadStockItemsCount}" +
                (canViewCost ? $"\nDead Stock Capital: {UiHelpers.Money(report.TotalDeadStockCapital, currency)}" : "");
            var shared = await _essentials.ShareTextAsync($"{_brand.StoreName} Inventory Velocity", summary);
            if (_toaster is not null) await _toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var filtered = (report?.Items ?? [])
            .Where(item => tierFilter == "all" || item.Tier.ToString().Equals(tierFilter, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var totalTiedCapital = filtered.Sum(i => i.TiedUpCapital);

        return ScrollView(
            VStack(10,
                ReportPageChrome.Header(
                    "Inventory Velocity & Dead Stock",
                    $"Turnover tiers & tied-up capital · {daysThreshold}-day threshold",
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

                new ShinyFlexLayout([
                    ..ThresholdOptions.Select(d => UiHelpers.Chip($"{d} Days", daysThreshold == d, () => setDaysThreshold(d))),
                    ..TierChips.Select(t => UiHelpers.Chip(t.Label, tierFilter == t.Key, () => setTierFilter(t.Key)))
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
                        UiHelpers.KpiTile("Fast Movers", $"{report.FastMoversCount}", "High velocity SKUs", BrandTheme.Success, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Dead Stock SKUs", $"{report.DeadStockItemsCount}", $"{daysThreshold}d+ no sale", BrandTheme.Danger, _tier == LayoutTier.Phone),
                        canViewCost
                            ? UiHelpers.KpiTile("Dead Stock Capital", UiHelpers.ShortMoney(report.TotalDeadStockCapital, currency), "Trapped working capital", BrandTheme.Warning, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Tracked SKUs", $"{report.Items.Count}", $"{filtered.Count} shown", BrandTheme.Warning, _tier == LayoutTier.Phone),
                        canViewCost
                            ? UiHelpers.KpiTile("Shown Capital", UiHelpers.ShortMoney(totalTiedCapital, currency), $"{filtered.Count} SKUs filtered", BrandTheme.Info, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Threshold", $"{daysThreshold} days", "Dead-stock cutoff", BrandTheme.Info, _tier == LayoutTier.Phone))
                    : null,

                new ShinyDataGrid<InventoryVelocityRow>()
                    .ItemsSource(filtered)
                    .Columns($"report:velocity:{_tier}:{BrandTheme.IsDark}:{currency}:{canViewCost}", () =>
                    {
                        var cols = new List<DataGridColumn>
                        {
                            new() { Title = "Product", Width = new GridLength(1.65, GridUnitType.Star), ValueGetter = x => ((InventoryVelocityRow)x).ProductName },
                            new()
                            {
                                Title = "Tier",
                                Width = new GridLength(0.85, GridUnitType.Star),
                                ValueGetter = x => ((InventoryVelocityRow)x).Tier.ToString(),
                                CellStyle = x =>
                                {
                                    var t = ((InventoryVelocityRow)x).Tier;
                                    return new DataGridCellStyle
                                    {
                                        TextColor = t switch
                                        {
                                            StockVelocityTier.Fast => BrandTheme.Success,
                                            StockVelocityTier.Normal => BrandTheme.Info,
                                            StockVelocityTier.Slow => BrandTheme.Warning,
                                            StockVelocityTier.Dead => BrandTheme.Danger,
                                            _ => BrandTheme.TextMuted
                                        },
                                        FontAttributes = FontAttributes.Bold
                                    };
                                }
                            },
                            new()
                            {
                                Title = "On Hand",
                                Width = new GridLength(0.8, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((InventoryVelocityRow)x).QuantityOnHand,
                                TextFormatter = v => v is decimal q ? $"{q:0.##}" : "—"
                            },
                            new()
                            {
                                Title = "Idle Days",
                                Width = new GridLength(0.8, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((InventoryVelocityRow)x).DaysSinceLastSale,
                                TextFormatter = v => v is int d ? $"{d}d" : "—"
                            }
                        };
                        if (_tier != LayoutTier.Phone)
                        {
                            cols.Add(new() { Title = "Category", Width = new GridLength(1.0, GridUnitType.Star), ValueGetter = x => ((InventoryVelocityRow)x).CategoryName });
                            cols.Add(new() { Title = "Sold (Period)", Width = new GridLength(0.85, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((InventoryVelocityRow)x).UnitsSoldPeriod, TextFormatter = v => v is decimal u ? $"{u:0.##}" : "—" });
                            cols.Add(new() { Title = "Last Sold", Width = new GridLength(0.9, GridUnitType.Star), NullText = "Never", ValueGetter = x => ((InventoryVelocityRow)x).LastSoldDate?.ToString("yyyy-MM-dd") });
                            if (canViewCost)
                            {
                                cols.Add(new() { Title = "Cost Price", Width = new GridLength(0.9, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((InventoryVelocityRow)x).CostPrice, TextFormatter = v => v is decimal c ? UiHelpers.Money(c, currency) : "—" });
                                cols.Add(new() { Title = "Tied Capital", Width = new GridLength(1.1, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((InventoryVelocityRow)x).TiedUpCapital, TextFormatter = v => v is decimal c ? UiHelpers.Money(c, currency) : "—" });
                            }
                            cols.Add(new() { Title = "Supplier", Width = new GridLength(1.1, GridUnitType.Star), ValueGetter = x => ((InventoryVelocityRow)x).SupplierName });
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
                    .EmptyText("No items match this velocity filter")
            )
            .Padding(0, 0, 0, 16)
        );
    }
}
