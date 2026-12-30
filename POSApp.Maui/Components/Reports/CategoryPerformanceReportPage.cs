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

public sealed class CategoryPerformanceReportPage : HookComponent
{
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
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var reportsClient = Component.Services.GetRequiredService<IReportsClient>();
        var cache = Component.Services.GetRequiredService<AppDataCache>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        static string CacheKey(string p) => $"reports:categories:{p}";

        var (period, setPeriod) = UseState("month");
        var (report, setReport) = UseState<CategoryPerformanceReportData?>(cache.Get<CategoryPerformanceReportData>(CacheKey("month")));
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
            if (useCache && cache.Get<CategoryPerformanceReportData>(CacheKey(p)) is { } cached)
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
                var (start, end) = ReportPageChrome.ResolveDateRange(p);
                var data = await reportsClient.GetCategoryPerformanceAsync(start, end, ct: CancellationToken.None);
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
                if (toaster is not null) await toaster.InfoAsync("No category data loaded yet");
                return;
            }
            var summary = $"{brand.StoreName} · Category Performance ({ReportPageChrome.PeriodLabel(period)})\n" +
                $"Categories: {report.Categories.Count}\n" +
                $"Revenue: {UiHelpers.Money(report.TotalRevenue, currency)}\n" +
                $"Gross Profit: {UiHelpers.Money(report.TotalProfit, currency)}\n" +
                $"Gross Margin: {report.OverallMarginPercent:0.0}%";
            var shared = await essentials.ShareTextAsync($"{brand.StoreName} Category Performance", summary);
            if (toaster is not null) await toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        return Grid("Auto,Auto,Auto,Auto,*", "*",
            ReportPageChrome.Header(
                "Category Performance",
                $"Revenue share, units sold & gross margin by category · {ReportPageChrome.PeriodLabel(period)}",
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
                    UiHelpers.KpiTile("Revenue", UiHelpers.ShortMoney(report.TotalRevenue, currency), $"{report.Categories.Count} categories", BrandTheme.Primary).GridColumn(0),
                    UiHelpers.KpiTile("Gross Profit", UiHelpers.ShortMoney(report.TotalProfit, currency), "After cost of goods", BrandTheme.Success).GridColumn(1),
                    UiHelpers.KpiTile("Gross Margin", $"{report.OverallMarginPercent:0.0}%", "Blended margin", BrandTheme.Info).GridColumn(2)
                )
                .ColumnSpacing(10)
                .Margin(0, 0, 0, 12)
                .GridRow(3)
                : BoxView().WidthRequest(0).HeightRequest(0).GridRow(3),

            new ShinyDataGrid<CategoryPerformanceRow>()
                .ItemsSource(report?.Categories ?? [])
                .Columns($"report:categories:{BrandTheme.IsDark}:{currency}", () =>
                [
                    new DataGridColumn { Title = "Category", Width = new GridLength(1.8, GridUnitType.Star), ValueGetter = x => ((CategoryPerformanceRow)x).CategoryName },
                    new DataGridColumn
                    {
                        Title = "Sold",
                        Width = new GridLength(0.9, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((CategoryPerformanceRow)x).UnitsSold,
                        TextFormatter = v => v is decimal d ? $"{d:0.##}" : v?.ToString() ?? "—"
                    },
                    new DataGridColumn
                    {
                        Title = "Revenue",
                        Width = new GridLength(1.2, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((CategoryPerformanceRow)x).TotalRevenue,
                        TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : v?.ToString() ?? "—"
                    },
                    new DataGridColumn
                    {
                        Title = "Margin %",
                        Width = new GridLength(1.0, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((CategoryPerformanceRow)x).MarginPercent,
                        TextFormatter = v => v is decimal m ? $"{m:0.0}%" : v?.ToString() ?? "—",
                        CellStyle = x =>
                        {
                            var row = (CategoryPerformanceRow)x;
                            return new DataGridCellStyle
                            {
                                TextColor = row.MarginPercent >= 25m ? BrandTheme.Success : row.MarginPercent >= 10m ? BrandTheme.Warning : BrandTheme.Danger,
                                FontAttributes = FontAttributes.Bold
                            };
                        }
                    }
                ])
                .SummaryRows(() =>
                [
                    new DataGridSummaryRow
                    {
                        Cells =
                        {
                            new DataGridSummaryCell { Column = "Category", Text = "Total" },
                            new DataGridSummaryCell { Column = "Sold", Aggregate = DataGridAggregateType.Sum },
                            new DataGridSummaryCell { Column = "Revenue", Aggregate = DataGridAggregateType.Sum }
                        }
                    }
                ])
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Toolbar)
                .Striped(true)
                .Bordered(true)
                .Dense(_tier == LayoutTier.Phone)
                .IsLoading(loading)
                .EmptyText("No category data in this period")
                .GridRow(4)
        );
    }
}
