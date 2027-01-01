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

public sealed partial class StockIntelligenceReportPage : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IReportsClient _reportsClient;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] NativePrintService _printer;
    [Inject] PrintCoordinator _printCoordinator;
    [Inject] IToaster? _toaster;

    private static readonly (string Key, string Label)[] SegmentChips =
    [
        ("all", "All"),
        ("urgent", "Urgent"),
        ("stockouts", "Stockouts"),
        ("compounders", "Compounders"),
        ("cashflow", "Cashflow"),
        ("raregems", "Rare Gems"),
        ("dead", "Dead Stock")
    ];

    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onBack;

    public StockIntelligenceReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public StockIntelligenceReportPage OnBack(Action onBack)
    {
        _onBack = onBack;
        return this;
    }

    public override VisualNode Render()
    {

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var canViewCost = _session.CurrentSession?.HasPermission("ViewCostPrice") == true;
        static string CacheKey(int? loc) => $"reports:stock-intel:{loc}";

        var (locationId, setLocationId) = UseState<int?>(null);
        var (segment, setSegment) = UseState("all");
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);

        var (report, setReport) = UseState<StockIntelligenceReportData?>(_cache.Get<StockIntelligenceReportData>(CacheKey(null)));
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

        async Task LoadAsync(bool forceRefresh = false)
        {
            var key = CacheKey(locationId);
            if (!forceRefresh && _cache.Get<StockIntelligenceReportData>(key) is { } cached)
            {
                setReport(cached);
            }

            var cts = RequestCancellation.Replace(ctsRef, out var token);
            setLoading(true);
            setError(null);
            var loadRes = await ResultTaskExtensions.TryAsync(async () =>
            {
                var data = await _reportsClient.GetStockIntelligenceAsync(
                    locationId: locationId,
                    forceRefresh: forceRefresh,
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
            _ = LoadAsync(forceRefresh: false);
        }, [locationId]);

        async Task PrintPdfAsync()
        {
            if (report is null || printing) return;
            setPrinting(true);
            try
            {
                var doc = new ReportPrintDocument(
                    Title: "Stock Intelligence",
                    Subtitle: $"Updated {report.ModelTrainedAt.LocalDateTime:yyyy-MM-dd HH:mm}",
                    FilterStrip: $"Segment: {segment} · SKUs: {report.Items.Count}",
                    Kpis: [new("Urgent Reorder", $"{report.UrgentReorderSkuCount}"), new("Dead Stock", $"{report.DeadStockSkuCount}"), new("Inventory Value", canViewCost ? UiHelpers.ShortMoney(report.TotalInventoryInvestment, currency) : "Restricted")],
                    Headers: ["Product", "Priority", "Cover (d)", "Stock", "Order Qty", "Est. Cost", "Margin %"],
                    Rows: report.Items.Select(r => (IReadOnlyList<string>)[r.ProductName, r.ReorderUrgency.ToString(), $"{r.DaysOfSupply:0}", $"{r.CurrentStock:0.##}", $"{r.RecommendedOrderQty:0.##}", canViewCost ? UiHelpers.Money(r.EstimatedOrderCost, currency) : "—", canViewCost ? $"{r.RealizedMarginPercent:0.0}%" : "—"]).ToList(),
                    RightAlign: [false, false, true, true, true, true, true],
                    Landscape: true);
                await ReportPageChrome.PrintPdfAsync(_printer, _cache, _brand, _toaster, doc, "StockIntelligence");
            }
            finally { setPrinting(false); }
        }

        printActiveRef.Current = PrintPdfAsync;

        UseEffect(() =>
        {
            mountedRef.Current = true;
            var reg = _printCoordinator.Register(() => printActiveRef.Current(), "Stock Intelligence Report");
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
                    kind: "stock-intelligence", format: format,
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
                if (_toaster is not null) await _toaster.InfoAsync("No stock intelligence loaded yet");
                return;
            }
            var summary = $"{_brand.StoreName} · Stock Intelligence\n" +
                $"SKUs: {report.Items.Count}\n" +
                $"Urgent Reorder SKUs: {report.UrgentReorderSkuCount}" +
                (canViewCost ? $" ({UiHelpers.Money(report.UrgentReorderValue, currency)})" : "") + "\n" +
                $"Dead Stock SKUs: {report.DeadStockSkuCount}" +
                (canViewCost ? $" ({UiHelpers.Money(report.TrappedDeadStockValue, currency)})" : "");
            if (canViewCost)
            {
                summary = $"{_brand.StoreName} · Stock Intelligence\nInventory Value: {UiHelpers.Money(report.TotalInventoryInvestment, currency)}\n" +
                    summary.Split('\n', 2)[1];
            }
            var shared = await _essentials.ShareTextAsync($"{_brand.StoreName} Stock Intelligence", summary);
            if (_toaster is not null) await _toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var filtered = (report?.Items ?? [])
            .Where(item => segment switch
            {
                "urgent" => item.ReorderUrgency is StockReorderUrgency.Critical or StockReorderUrgency.OrderSoon,
                "stockouts" => item.CurrentStock <= 0m,
                "compounders" => item.Segment == StockIntelligenceSegment.CapitalCompounder,
                "cashflow" => item.Segment == StockIntelligenceSegment.CashFlowAnchor,
                "raregems" => item.Segment == StockIntelligenceSegment.RareGem,
                "dead" => item.IsDeadStock || item.Segment == StockIntelligenceSegment.DeadStockTrap || item.ReorderUrgency == StockReorderUrgency.Liquidate,
                _ => true
            })
            .Where(item => string.IsNullOrWhiteSpace(appliedSearch)
                || item.ProductName.Contains(appliedSearch, StringComparison.OrdinalIgnoreCase)
                || (item.Barcode?.Contains(appliedSearch, StringComparison.OrdinalIgnoreCase) == true)
                || item.CategoryName.Contains(appliedSearch, StringComparison.OrdinalIgnoreCase)
                || item.SupplierName.Contains(appliedSearch, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var trainedHint = report is not null
            ? $"Updated {report.ModelTrainedAt.LocalDateTime:MMM d, HH:mm}" + (report.IsCached ? " · cached" : " · fresh")
            : "Reorder urgency, days of supply & dead-stock capital";

        return ScrollView(
            VStack(10,
                ReportPageChrome.Header(
                    "Stock Intelligence",
                    trainedHint,
                    () => _onBack?.Invoke(),
                    () => LoadAsync(forceRefresh: true),
                    ShareAsync,
                    loading,
                    refreshLabel: "Refresh / Retrain",
                    onExportCsv: () => ExportAsync("csv"),
                    onExportJson: () => ExportAsync("json"),
                    exporting: exporting,
                    tier: _tier,
                    onPrintPdf: PrintPdfAsync,
                    printing: printing),

                new ShinyFlexLayout(
                    SegmentChips.Select(c => UiHelpers.Chip(c.Label, segment == c.Key, () => setSegment(c.Key))).ToArray()
                )
                .Wrap(FlexWrap.Wrap)
                .ColumnSpacing(6)
                .RowSpacing(6),

                ReportPageChrome.LocationChips(report?.Locations ?? [], locationId, setLocationId),

                ReportPageChrome.SearchBar(searchText, "Filter product, barcode, category or supplier…", val =>
                {
                    setSearchText(val);
                    _ = DebounceSearchAsync(val);
                }),

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(forceRefresh: false))
                    : null,

                report is not null
                    ? ReportPageChrome.KpiGrid(_tier,
                        canViewCost
                            ? UiHelpers.KpiTile("Inventory Value", UiHelpers.ShortMoney(report.TotalInventoryInvestment, currency), $"{report.Items.Count} SKUs", BrandTheme.Primary, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Tracked SKUs", $"{report.Items.Count}", $"{filtered.Count} shown", BrandTheme.Primary, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Urgent Reorder", $"{report.UrgentReorderSkuCount} SKUs", canViewCost ? UiHelpers.ShortMoney(report.UrgentReorderValue, currency) : "Critical / Order Soon", BrandTheme.Danger, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Dead Stock", $"{report.DeadStockSkuCount} SKUs", canViewCost ? UiHelpers.ShortMoney(report.TrappedDeadStockValue, currency) : "Liquidation candidates", BrandTheme.Warning, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Top Performers", $"{report.CapitalCompounderCount + report.CashFlowAnchorCount}", $"{report.CapitalCompounderCount} compound · {report.CashFlowAnchorCount} anchor", BrandTheme.Success, _tier == LayoutTier.Phone))
                    : null,

                new ShinyDataGrid<StockIntelligenceRow>()
                    .ItemsSource(filtered)
                    .Columns($"report:stock-intel:{_tier}:{BrandTheme.IsDark}:{currency}:{canViewCost}", () =>
                    {
                        var cols = new List<DataGridColumn>
                        {
                            new() { Title = "Product", Width = new GridLength(1.65, GridUnitType.Star), ValueGetter = x => ((StockIntelligenceRow)x).ProductName },
                            new()
                            {
                                Title = "Priority",
                                Width = new GridLength(0.95, GridUnitType.Star),
                                ValueGetter = x => ((StockIntelligenceRow)x).ReorderUrgency.ToString(),
                                CellStyle = x =>
                                {
                                    var u = ((StockIntelligenceRow)x).ReorderUrgency;
                                    return new DataGridCellStyle
                                    {
                                        TextColor = u switch
                                        {
                                            StockReorderUrgency.Critical => BrandTheme.Danger,
                                            StockReorderUrgency.OrderSoon => BrandTheme.Warning,
                                            StockReorderUrgency.Liquidate => BrandTheme.DangerSoftFg,
                                            StockReorderUrgency.Healthy => BrandTheme.Success,
                                            _ => BrandTheme.TextMuted
                                        },
                                        FontAttributes = u is StockReorderUrgency.Critical or StockReorderUrgency.OrderSoon
                                            ? FontAttributes.Bold
                                            : FontAttributes.None
                                    };
                                }
                            },
                            new()
                            {
                                Title = "Cover",
                                Width = new GridLength(0.75, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((StockIntelligenceRow)x).DaysOfSupply,
                                TextFormatter = v => v is decimal d ? $"{d:0}d" : "—",
                                CellStyle = x =>
                                {
                                    var row = (StockIntelligenceRow)x;
                                    return new DataGridCellStyle
                                    {
                                        TextColor = row.DaysOfSupply <= row.LeadTimeDays ? BrandTheme.Danger
                                            : row.DaysOfSupply <= 14 ? BrandTheme.Warning
                                            : BrandTheme.Success,
                                        FontAttributes = FontAttributes.Bold
                                    };
                                }
                            }
                        };
                        if (_tier != LayoutTier.Phone)
                        {
                            cols.Add(new()
                            {
                                Title = "Stock",
                                Width = new GridLength(0.75, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((StockIntelligenceRow)x).CurrentStock,
                                TextFormatter = v => v is decimal s ? $"{s:0.##}" : "—"
                            });
                            cols.Add(new()
                            {
                                Title = "Order Qty",
                                Width = new GridLength(0.85, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((StockIntelligenceRow)x).RecommendedOrderQty,
                                TextFormatter = v => v is decimal q ? $"{q:0.##}" : "—"
                            });
                            if (canViewCost)
                            {
                                cols.Add(new()
                                {
                                    Title = "Est. Cost",
                                    Width = new GridLength(1.0, GridUnitType.Star),
                                    Alignment = DataGridCellAlignment.End,
                                    ValueGetter = x => ((StockIntelligenceRow)x).EstimatedOrderCost,
                                    TextFormatter = v => v is decimal c ? UiHelpers.Money(c, currency) : "—"
                                });
                                cols.Add(new()
                                {
                                    Title = "Margin %",
                                    Width = new GridLength(0.8, GridUnitType.Star),
                                    Alignment = DataGridCellAlignment.End,
                                    ValueGetter = x => ((StockIntelligenceRow)x).RealizedMarginPercent,
                                    TextFormatter = v => v is decimal m ? $"{m:0.0}%" : "—"
                                });
                            }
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
                    .EmptyText("No items match the selected filter")
            )
            .Padding(0, 0, 0, 16)
        );
    }
}
