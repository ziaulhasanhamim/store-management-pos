using MauiReactor;
using Microsoft.Extensions.DependencyInjection;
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

namespace POSApp.Maui.Components.Reports;

public sealed class StockIntelligenceReportPage : HookComponent
{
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
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var reportsClient = Component.Services.GetRequiredService<IReportsClient>();
        var cache = Component.Services.GetRequiredService<AppDataCache>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var toaster = Component.Services.GetService<IToaster>();

        const string CacheKey = "reports:stock-intel";
        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;

        var (report, setReport) = UseState<StockIntelligenceReportData?>(cache.Get<StockIntelligenceReportData>(CacheKey));
        var (loading, setLoading) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var mountedRef = UseRef(true);
        var ctsRef = UseRef<CancellationTokenSource?>(null);

        void SafeSet(Action update)
        {
            if (!mountedRef.Current) return;
            UiHelpers.OnMainThread(() =>
            {
                if (mountedRef.Current) update();
            });
        }

        async Task LoadAsync(bool forceRefresh = false)
        {
            var cts = RequestCancellation.Replace(ctsRef, out var token);
            SafeSet(() =>
            {
                setLoading(true);
                setError(null);
            });
            try
            {
                var data = await reportsClient.GetStockIntelligenceAsync(forceRefresh: forceRefresh, ct: CancellationToken.None);
                if (!token.IsCancellationRequested)
                {
                    cache.Set(CacheKey, data);
                    SafeSet(() => setReport(data));
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested) SafeSet(() => setError(ex.Message));
            }
            finally
            {
                if (!token.IsCancellationRequested) SafeSet(() => setLoading(false));
                RequestCancellation.ReleaseOwned(ctsRef, cts);
            }
        }

        UseEffect(() =>
        {
            _ = LoadAsync(forceRefresh: false);
        }, []);

        UseEffect(() =>
        {
            mountedRef.Current = true;
            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(ctsRef);
            };
        }, []);

        async Task ShareAsync()
        {
            if (report is null)
            {
                if (toaster is not null) await toaster.InfoAsync("No stock intelligence loaded yet");
                return;
            }
            var summary = $"{brand.StoreName} · Stock Intelligence\n" +
                $"Inventory Value: {UiHelpers.Money(report.TotalInventoryInvestment, currency)}\n" +
                $"Urgent Reorder SKUs: {report.UrgentReorderSkuCount} ({UiHelpers.Money(report.UrgentReorderValue, currency)})\n" +
                $"Dead Stock SKUs: {report.DeadStockSkuCount} ({UiHelpers.Money(report.TrappedDeadStockValue, currency)})";
            var shared = await essentials.ShareTextAsync($"{brand.StoreName} Stock Intelligence", summary);
            if (toaster is not null) await toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        VisualNode? kpis = report is null
            ? null
            : _tier == LayoutTier.Desktop
                ? Grid("Auto", "*,*,*,*",
                    UiHelpers.KpiTile("Inventory Value", UiHelpers.ShortMoney(report.TotalInventoryInvestment, currency), $"{report.Items.Count} SKUs", BrandTheme.Primary).GridColumn(0),
                    UiHelpers.KpiTile("Urgent Reorder", UiHelpers.ShortMoney(report.UrgentReorderValue, currency), $"{report.UrgentReorderSkuCount} SKUs", BrandTheme.Danger).GridColumn(1),
                    UiHelpers.KpiTile("Dead Stock", UiHelpers.ShortMoney(report.TrappedDeadStockValue, currency), $"{report.DeadStockSkuCount} SKUs", BrandTheme.Warning).GridColumn(2),
                    UiHelpers.KpiTile("Top Performers", $"{report.CapitalCompounderCount + report.CashFlowAnchorCount}", $"{report.CapitalCompounderCount} compounders", BrandTheme.Success).GridColumn(3)
                ).ColumnSpacing(10)
                : Grid("Auto,Auto", "*,*",
                    UiHelpers.KpiTile("Inventory Value", UiHelpers.ShortMoney(report.TotalInventoryInvestment, currency), $"{report.Items.Count} SKUs", BrandTheme.Primary, true).GridRow(0).GridColumn(0),
                    UiHelpers.KpiTile("Urgent Reorder", UiHelpers.ShortMoney(report.UrgentReorderValue, currency), $"{report.UrgentReorderSkuCount} SKUs", BrandTheme.Danger, true).GridRow(0).GridColumn(1),
                    UiHelpers.KpiTile("Dead Stock", UiHelpers.ShortMoney(report.TrappedDeadStockValue, currency), $"{report.DeadStockSkuCount} SKUs", BrandTheme.Warning, true).GridRow(1).GridColumn(0),
                    UiHelpers.KpiTile("Top Performers", $"{report.CapitalCompounderCount + report.CashFlowAnchorCount}", $"{report.CashFlowAnchorCount} anchors", BrandTheme.Success, true).GridRow(1).GridColumn(1)
                ).RowSpacing(8).ColumnSpacing(8);

        return Grid("Auto,Auto,Auto,*", "*",
            ReportPageChrome.Header(
                "Stock Intelligence",
                "Reorder urgency, days of supply & dead-stock capital",
                () => _onBack?.Invoke(),
                () => LoadAsync(forceRefresh: true),
                ShareAsync,
                loading,
                refreshLabel: "Recompute")
                .Margin(0, 0, 0, 12)
                .GridRow(0),

            error is not null
                ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(forceRefresh: false))
                    .Margin(0, 0, 0, 12)
                    .GridRow(1)
                : BoxView().WidthRequest(0).HeightRequest(0).GridRow(1),

            kpis is not null
                ? Grid("Auto", "*", kpis).Margin(0, 0, 0, 12).GridRow(2)
                : BoxView().WidthRequest(0).HeightRequest(0).GridRow(2),

            new ShinyDataGrid<StockIntelligenceRow>()
                .ItemsSource(report?.Items ?? [])
                .Columns($"report:stock-intel:{_tier}:{BrandTheme.IsDark}:{currency}", () =>
                {
                    var cols = new List<DataGridColumn>
                    {
                        new() { Title = "Product", Width = new GridLength(1.7, GridUnitType.Star), ValueGetter = x => ((StockIntelligenceRow)x).ProductName },
                        new()
                        {
                            Title = "Priority",
                            Width = new GridLength(1.0, GridUnitType.Star),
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
                            Width = new GridLength(0.85, GridUnitType.Star),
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
                            Width = new GridLength(0.8, GridUnitType.Star),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x => ((StockIntelligenceRow)x).CurrentStock,
                            TextFormatter = v => v is decimal s ? $"{s:0.##}" : "—"
                        });
                        cols.Add(new()
                        {
                            Title = "Order Qty",
                            Width = new GridLength(0.9, GridUnitType.Star),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x => ((StockIntelligenceRow)x).RecommendedOrderQty,
                            TextFormatter = v => v is decimal q ? $"{q:0.##}" : "—"
                        });
                        cols.Add(new()
                        {
                            Title = "Est. Cost",
                            Width = new GridLength(1.0, GridUnitType.Star),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x => ((StockIntelligenceRow)x).EstimatedOrderCost,
                            TextFormatter = v => v is decimal c ? UiHelpers.Money(c, currency) : "—"
                        });
                    }
                    return cols;
                })
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Toolbar)
                .Striped(true)
                .Bordered(true)
                .Dense(_tier == LayoutTier.Phone)
                .IsLoading(loading)
                .EmptyText("No stock intelligence rows")
                .GridRow(3)
        );
    }
}
