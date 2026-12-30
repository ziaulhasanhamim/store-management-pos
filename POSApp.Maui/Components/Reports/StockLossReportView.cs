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

public sealed class StockLossReportView : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onBack;

    public StockLossReportView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public StockLossReportView OnBack(Action onBack)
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
        static string CacheKey(string p) => $"reports:loss:{p}";

        var (period, setPeriod) = UseState("month");
        var (report, setReport) = UseState<StockLossReportPage?>(cache.Get<StockLossReportPage>(CacheKey("month")));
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
            if (useCache && cache.Get<StockLossReportPage>(CacheKey(p)) is { } cached)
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
                var data = await reportsClient.GetStockLossReportAsync(period: p, page: 1, pageSize: 50, ct: CancellationToken.None);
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
                if (toaster is not null) await toaster.InfoAsync("No stock loss data loaded yet");
                return;
            }
            var summary = $"{brand.StoreName} · Stock Loss Report ({ReportPageChrome.PeriodLabel(period)})\n" +
                $"Events: {report.Rows.Count}\n" +
                $"Units Lost: {report.TotalQuantity:0.##}\n" +
                $"Financial Loss: {UiHelpers.Money(report.TotalFinancialLoss, currency)}";
            var shared = await essentials.ShareTextAsync($"{brand.StoreName} Stock Loss Report", summary);
            if (toaster is not null) await toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        return Grid("Auto,Auto,Auto,Auto,*", "*",
            ReportPageChrome.Header(
                "Stock Loss & Write-offs",
                $"Damaged goods, expired items, samples & shrinkage · {ReportPageChrome.PeriodLabel(period)}",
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
                    UiHelpers.KpiTile("Financial Loss", UiHelpers.ShortMoney(report.TotalFinancialLoss, currency), "Total write-off cost", BrandTheme.Danger).GridColumn(0),
                    UiHelpers.KpiTile("Units Lost", $"{report.TotalQuantity:0.##}", "Quantity adjusted out", BrandTheme.Warning).GridColumn(1),
                    UiHelpers.KpiTile("Events", report.Rows.Count.ToString(), $"{report.Reasons.Count} reasons", BrandTheme.Info).GridColumn(2)
                )
                .ColumnSpacing(10)
                .Margin(0, 0, 0, 12)
                .GridRow(3)
                : BoxView().WidthRequest(0).HeightRequest(0).GridRow(3),

            new ShinyDataGrid<StockLossReportRow>()
                .ItemsSource(report?.Rows ?? [])
                .Columns($"report:loss:{_tier}:{BrandTheme.IsDark}:{currency}", () =>
                {
                    var cols = new List<DataGridColumn>
                    {
                        new() { Title = "Product", Width = new GridLength(1.8, GridUnitType.Star), ValueGetter = x => ((StockLossReportRow)x).ProductName }
                    };
                    if (_tier != LayoutTier.Phone)
                    {
                        cols.Add(new() { Title = "Location", Width = new GridLength(1.1, GridUnitType.Star), ValueGetter = x => ((StockLossReportRow)x).LocationName });
                    }
                    cols.Add(new() { Title = "Reason", Width = new GridLength(1.1, GridUnitType.Star), ValueGetter = x => ((StockLossReportRow)x).Reason });
                    cols.Add(new()
                    {
                        Title = "Qty",
                        Width = new GridLength(0.8, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((StockLossReportRow)x).Quantity,
                        TextFormatter = v => v is decimal q ? $"{q:0.##}" : v?.ToString() ?? "—"
                    });
                    cols.Add(new()
                    {
                        Title = "Loss",
                        Width = new GridLength(1.1, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((StockLossReportRow)x).TotalLoss,
                        TextFormatter = v => v is decimal l ? UiHelpers.Money(l, currency) : v?.ToString() ?? "—",
                        CellStyle = _ => new DataGridCellStyle
                        {
                            TextColor = BrandTheme.Danger,
                            FontAttributes = FontAttributes.Bold
                        }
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
                            new DataGridSummaryCell { Column = "Qty", Aggregate = DataGridAggregateType.Sum },
                            new DataGridSummaryCell { Column = "Loss", Aggregate = DataGridAggregateType.Sum }
                        }
                    }
                ])
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Toolbar)
                .Striped(true)
                .Bordered(true)
                .Dense(_tier == LayoutTier.Phone)
                .IsLoading(loading)
                .EmptyText("No stock loss events in this period")
                .GridRow(4)
        );
    }
}
