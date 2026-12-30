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
using DataGridColumn = Shiny.Maui.Controls.DataGrid.DataGridColumn;
using DataGridFilterMode = Shiny.Maui.Controls.DataGrid.DataGridFilterMode;
using DataGridSelectionMode = Shiny.Maui.Controls.DataGrid.DataGridSelectionMode;
using DataGridSortMode = Shiny.Maui.Controls.DataGrid.DataGridSortMode;
using DataGridSummaryCell = Shiny.Maui.Controls.DataGrid.DataGridSummaryCell;
using DataGridSummaryRow = Shiny.Maui.Controls.DataGrid.DataGridSummaryRow;

namespace POSApp.Maui.Components.Reports;

public sealed class SalesReportPage : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onBack;

    public SalesReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public SalesReportPage OnBack(Action onBack)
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
        static string CacheKey(string p) => $"reports:sales:{p}";

        var (period, setPeriod) = UseState("month");
        var (report, setReport) = UseState<ReportPage?>(cache.Get<ReportPage>(CacheKey("month")));
        var (loading, setLoading) = UseState(false);
        var (error, setError) = UseState<string?>(null);
        var (viewingSaleId, setViewingSaleId) = UseState<int?>(null);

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
            if (useCache && cache.Get<ReportPage>(CacheKey(p)) is { } cached)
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
                var data = await reportsClient.GetSalesReportAsync(period: p, page: 1, pageSize: 50, ct: CancellationToken.None);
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

        if (viewingSaleId is { } saleId)
        {
            return new SaleBillPanel()
                .Tier(_tier)
                .SaleId(saleId)
                .OnClose(() => setViewingSaleId(null))
                .OnVoided(_voided =>
                {
                    setViewingSaleId(null);
                    _ = LoadAsync(period, useCache: false);
                });
        }

        async Task ShareAsync()
        {
            if (report is null)
            {
                if (toaster is not null) await toaster.InfoAsync("No sales data loaded yet");
                return;
            }
            var summary = $"{brand.StoreName} · Sales Report ({ReportPageChrome.PeriodLabel(period)})\n" +
                $"Receipts: {report.Count}\n" +
                $"Total: {UiHelpers.Money(report.Total, currency)}\n" +
                $"Paid: {UiHelpers.Money(report.Paid, currency)}";
            if (report.Profit is { } profit)
            {
                summary += $"\nProfit: {UiHelpers.Money(profit, currency)}";
            }
            var shared = await essentials.ShareTextAsync($"{brand.StoreName} Sales Report", summary);
            if (toaster is not null) await toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        return Grid("Auto,Auto,Auto,Auto,*", "*",
            ReportPageChrome.Header(
                "Sales Report",
                $"Receipts, collections & gross profit · {ReportPageChrome.PeriodLabel(period)}",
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
                ? Grid("Auto", "*,*",
                    UiHelpers.KpiTile("Total Sales", UiHelpers.ShortMoney(report.Total, currency), $"{report.Count} receipts", BrandTheme.Primary).GridColumn(0),
                    UiHelpers.KpiTile(report.Profit.HasValue ? "Profit" : "Paid",
                        report.Profit.HasValue ? UiHelpers.ShortMoney(report.Profit.Value, currency) : UiHelpers.ShortMoney(report.Paid, currency),
                        $"{report.Range.Start:MMM d} – {report.Range.End:MMM d}",
                        BrandTheme.Success).GridColumn(1)
                )
                .ColumnSpacing(10)
                .Margin(0, 0, 0, 12)
                .GridRow(3)
                : BoxView().WidthRequest(0).HeightRequest(0).GridRow(3),

            new ShinyDataGrid<ReportRow>()
                .ItemsSource(report?.Rows ?? [])
                .Columns($"report:sales:{_tier}:{BrandTheme.IsDark}:{currency}", () =>
                {
                    var cols = new List<DataGridColumn>
                    {
                        new() { Title = "Receipt #", Width = new GridLength(1.2, GridUnitType.Star), ValueGetter = x => ((ReportRow)x).Number },
                        new() { Title = "Customer", Width = new GridLength(1.6, GridUnitType.Star), ValueGetter = x => ((ReportRow)x).Party }
                    };
                    if (_tier != LayoutTier.Phone)
                    {
                        cols.Add(new()
                        {
                            Title = "Date",
                            Width = new GridLength(1.0, GridUnitType.Star),
                            ValueGetter = x => ((ReportRow)x).At,
                            TextFormatter = v => v is DateTimeOffset dt ? dt.LocalDateTime.ToString("dd MMM") : v?.ToString() ?? "—"
                        });
                    }
                    cols.Add(new()
                    {
                        Title = "Total",
                        Width = new GridLength(1.1, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((ReportRow)x).Total,
                        TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : v?.ToString() ?? "—"
                    });
                    cols.Add(new()
                    {
                        Title = "Paid",
                        Width = new GridLength(1.1, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((ReportRow)x).Paid,
                        TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : v?.ToString() ?? "—"
                    });
                    return cols;
                })
                .SummaryRows(() =>
                [
                    new DataGridSummaryRow
                    {
                        Cells =
                        {
                            new DataGridSummaryCell { Column = "Receipt #", Text = "Total" },
                            new DataGridSummaryCell { Column = "Total", Aggregate = DataGridAggregateType.Sum },
                            new DataGridSummaryCell { Column = "Paid", Aggregate = DataGridAggregateType.Sum }
                        }
                    }
                ])
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Toolbar)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(_tier == LayoutTier.Phone)
                .IsLoading(loading)
                .EmptyText("No sales in this period")
                .OnItemSelected(row =>
                {
                    if (row is not null && row.Id > 0)
                    {
                        setViewingSaleId(row.Id);
                    }
                })
                .GridRow(4)
        );
    }
}
