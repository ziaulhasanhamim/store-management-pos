using MauiReactor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Toast;
using DataGridAggregateType = Shiny.Maui.Controls.DataGrid.DataGridAggregateType;
using DataGridCellAlignment = Shiny.Maui.Controls.DataGrid.DataGridCellAlignment;
using DataGridCellStyle = Shiny.Maui.Controls.DataGrid.DataGridCellStyle;
using DataGridColumn = Shiny.Maui.Controls.DataGrid.DataGridColumn;
using DataGridFilterMode = Shiny.Maui.Controls.DataGrid.DataGridFilterMode;
using DataGridSortMode = Shiny.Maui.Controls.DataGrid.DataGridSortMode;
using DataGridSummaryCell = Shiny.Maui.Controls.DataGrid.DataGridSummaryCell;
using DataGridSummaryRow = Shiny.Maui.Controls.DataGrid.DataGridSummaryRow;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;

namespace POSApp.Maui.Components.Reports;

public sealed class PurchaseItemsReportPage : HookComponent
{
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
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var reportsClient = Component.Services.GetRequiredService<IReportsClient>();
        var cache = Component.Services.GetRequiredService<AppDataCache>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        static string CacheKey(string p) => $"reports:purchase-items:{p}";

        var (period, setPeriod) = UseState("month");
        var (report, setReport) = UseState<PurchaseItemsReport?>(cache.Get<PurchaseItemsReport>(CacheKey("month")));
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

        async Task LoadAsync(string p, bool useCache = true)
        {
            if (useCache && cache.Get<PurchaseItemsReport>(CacheKey(p)) is { } cached)
            {
                SafeSet(() => setReport(cached));
            }

            var cts = RequestCancellation.Replace(ctsRef, out var token);
            SafeSet(() =>
            {
                setLoading(true);
                setError(null);
            });
            try
            {
                var data = await reportsClient.GetPurchaseItemsReportAsync(period: p, page: 1, pageSize: 100, ct: CancellationToken.None);
                if (!token.IsCancellationRequested)
                {
                    cache.Set(CacheKey(p), data);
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
            _ = LoadAsync(period);
        }, [period]);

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
                if (toaster is not null) await toaster.InfoAsync("No purchase item data loaded yet");
                return;
            }
            var summary = $"{brand.StoreName} · Purchase Items ({ReportPageChrome.PeriodLabel(period)})\n" +
                $"SKUs: {report.Count}\n" +
                $"Net Units: {report.TotalNetQuantity:0.##}\n" +
                $"Net Value: {UiHelpers.Money(report.TotalNetValue, currency)}\n" +
                $"Suppliers: {report.DistinctSuppliers} · Receipts: {report.TotalReceipts}";
            var shared = await essentials.ShareTextAsync($"{brand.StoreName} Purchase Items", summary);
            if (toaster is not null) await toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        return Grid("Auto,Auto,Auto,Auto,*", "*",
            ReportPageChrome.Header(
                "Purchase Items",
                $"Per-item quantities, returns & average unit cost · {ReportPageChrome.PeriodLabel(period)}",
                () => _onBack?.Invoke(),
                () => LoadAsync(period, useCache: false),
                ShareAsync,
                loading)
                .Margin(0, 0, 0, 12)
                .GridRow(0),

            ReportPageChrome.PeriodBar(period, setPeriod)
                .Margin(0, 0, 0, 12)
                .GridRow(1),

            error is not null
                ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(period, useCache: false))
                    .Margin(0, 0, 0, 12)
                    .GridRow(2)
                : BoxView().WidthRequest(0).HeightRequest(0).GridRow(2),

            report is not null
                ? Grid("Auto", "*,*,*",
                    UiHelpers.KpiTile("Net Purchase Value", UiHelpers.ShortMoney(report.TotalNetValue, currency), $"{report.Count} SKUs", BrandTheme.Info).GridColumn(0),
                    UiHelpers.KpiTile("Net Units", $"{report.TotalNetQuantity:0.##}", $"Returned {report.TotalReturnedQuantity:0.##}", BrandTheme.Primary).GridColumn(1),
                    UiHelpers.KpiTile("Suppliers", $"{report.DistinctSuppliers}", $"{report.TotalReceipts} receipts", BrandTheme.Success).GridColumn(2)
                )
                .ColumnSpacing(10)
                .Margin(0, 0, 0, 12)
                .GridRow(3)
                : BoxView().WidthRequest(0).HeightRequest(0).GridRow(3),

            new ShinyDataGrid<PurchaseItemRow>()
                .ItemsSource(report?.Rows ?? [])
                .Columns($"report:purchase-items:{_tier}:{BrandTheme.IsDark}:{currency}", () =>
                {
                    var cols = new List<DataGridColumn>
                    {
                        new() { Title = "Product", Width = new GridLength(1.8, GridUnitType.Star), ValueGetter = x => ((PurchaseItemRow)x).Name },
                        new() { Title = "Net Qty", Width = new GridLength(0.9, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((PurchaseItemRow)x).NetQuantity, TextFormatter = v => v is decimal q ? $"{q:0.##}" : "—" }
                    };
                    if (_tier != LayoutTier.Phone)
                    {
                        cols.Add(new() { Title = "Supplier", Width = new GridLength(1.2, GridUnitType.Star), ValueGetter = x => ((PurchaseItemRow)x).SupplierSummary });
                        cols.Add(new() { Title = "Avg Cost", Width = new GridLength(1.0, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((PurchaseItemRow)x).AverageUnitCost, TextFormatter = v => v is decimal c ? UiHelpers.Money(c, currency) : "—" });
                    }
                    cols.Add(new()
                    {
                        Title = "Net Value",
                        Width = new GridLength(1.1, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((PurchaseItemRow)x).NetValue,
                        TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                        CellStyle = _ => new DataGridCellStyle { TextColor = BrandTheme.TextPrimary, FontAttributes = FontAttributes.Bold }
                    });
                    return cols;
                })
                .SummaryRows(() =>
                [
                    new DataGridSummaryRow
                    {
                        Cells =
                        {
                            new DataGridSummaryCell { Column = "Product", Text = "Total" },
                            new DataGridSummaryCell { Column = "Net Qty", Aggregate = DataGridAggregateType.Sum },
                            new DataGridSummaryCell { Column = "Net Value", Aggregate = DataGridAggregateType.Sum }
                        }
                    }
                ])
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Toolbar)
                .Striped(true)
                .Bordered(true)
                .Dense(_tier == LayoutTier.Phone)
                .IsLoading(loading)
                .EmptyText("No purchase items in this period")
                .GridRow(4)
        );
    }
}
