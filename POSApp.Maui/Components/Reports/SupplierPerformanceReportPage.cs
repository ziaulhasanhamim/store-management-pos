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

public sealed class SupplierPerformanceReportPage : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onBack;

    public SupplierPerformanceReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public SupplierPerformanceReportPage OnBack(Action onBack)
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
        var canViewCost = session.CurrentSession?.HasPermission("ViewCostPrice") == true;
        var defaultRange = ReportPageChrome.ResolveDateRange("month");

        string CacheKey(DateOnly s, DateOnly e, int? loc, string q) =>
            $"reports:suppliers-sales:{s}:{e}:{loc}:{q}";

        var (period, setPeriod) = UseState("month");
        var (startInput, setStartInput) = UseState(defaultRange.Start.ToString("yyyy-MM-dd"));
        var (endInput, setEndInput) = UseState(defaultRange.End.ToString("yyyy-MM-dd"));
        var (customStart, setCustomStart) = UseState<DateOnly?>(defaultRange.Start);
        var (customEnd, setCustomEnd) = UseState<DateOnly?>(defaultRange.End);
        var (dateError, setDateError) = UseState<string?>(null);

        var (locationId, setLocationId) = UseState<int?>(null);
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);

        var (report, setReport) = UseState<SupplierSalesPerformanceReportData?>(cache.Get<SupplierSalesPerformanceReportData>(CacheKey(defaultRange.Start, defaultRange.End, null, "")));
        var (loading, setLoading) = UseState(false);
        var (exporting, setExporting) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var mountedRef = UseRef(true);
        var ctsRef = UseRef<CancellationTokenSource?>(null);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);

        void SafeSet(Action update)
        {
            if (!mountedRef.Current) return;
            UiHelpers.OnMainThread(() =>
            {
                if (mountedRef.Current) update();
            });
        }

        async Task DebounceSearchAsync(string next)
        {
            var cts = RequestCancellation.Replace(searchCtsRef, out var token);
            try
            {
                if (!await RequestCancellation.DelayAsync(220, token)) return;
                if (!mountedRef.Current || token.IsCancellationRequested) return;
                SafeSet(() => setAppliedSearch(next.Trim()));
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                RequestCancellation.ReleaseOwned(searchCtsRef, cts);
            }
        }

        async Task LoadAsync(bool useCache = true)
        {
            var (start, end) = ReportPageChrome.ResolveDateRange(period, customStart, customEnd);
            var key = CacheKey(start, end, locationId, appliedSearch);

            if (useCache && cache.Get<SupplierSalesPerformanceReportData>(key) is { } cached)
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
                var data = await reportsClient.GetSupplierSalesPerformanceAsync(
                    start, end,
                    locationId: locationId,
                    search: string.IsNullOrWhiteSpace(appliedSearch) ? null : appliedSearch,
                    ct: CancellationToken.None);
                if (mountedRef.Current && !token.IsCancellationRequested)
                {
                    cache.Set(key, data);
                    SafeSet(() => setReport(data));
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (mountedRef.Current && !token.IsCancellationRequested) SafeSet(() => setError(ex.Message));
            }
            finally
            {
                if (mountedRef.Current && !token.IsCancellationRequested) SafeSet(() => setLoading(false));
                RequestCancellation.ReleaseOwned(ctsRef, cts);
            }
        }

        UseEffect(() =>
        {
            _ = LoadAsync();
        }, [period, customStart, customEnd, locationId, appliedSearch]);

        UseEffect(() =>
        {
            mountedRef.Current = true;
            return () =>
            {
                mountedRef.Current = false;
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
            SafeSet(() => setExporting(true));
            try
            {
                var (s, e) = ReportPageChrome.ResolveDateRange(period, customStart, customEnd);
                await ReportPageChrome.ExportAsync(
                    reportsClient, essentials, toaster,
                    kind: "suppliers-sales", format: format,
                    period: period, start: s, end: e,
                    locationId: locationId, search: appliedSearch);
            }
            finally
            {
                SafeSet(() => setExporting(false));
            }
        }

        async Task ShareAsync()
        {
            if (report is null)
            {
                if (toaster is not null) await toaster.InfoAsync("No supplier performance data loaded yet");
                return;
            }
            var summary = $"{brand.StoreName} · Supplier Performance ({ReportPageChrome.PeriodLabel(period, customStart, customEnd)})\n" +
                $"Suppliers: {report.Suppliers.Count}\n" +
                $"Revenue: {UiHelpers.Money(report.TotalRevenue, currency)}";
            if (canViewCost)
            {
                summary += $"\nGross Profit: {UiHelpers.Money(report.TotalProfit, currency)}" +
                    $"\nCurrent Stock Value: {UiHelpers.Money(report.TotalStockValue, currency)}";
            }
            var shared = await essentials.ShareTextAsync($"{brand.StoreName} Supplier Performance", summary);
            if (toaster is not null) await toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var label = ReportPageChrome.PeriodLabel(period, customStart, customEnd);

        return Grid("Auto,*", "*",
            VStack(10,
                ReportPageChrome.Header(
                    "Supplier Performance",
                    $"Revenue, realized margins & current stock by supplier · {label}",
                    () => _onBack?.Invoke(),
                    () => LoadAsync(useCache: false),
                    ShareAsync,
                    loading,
                    onExportCsv: () => ExportAsync("csv"),
                    onExportJson: () => ExportAsync("json"),
                    exporting: exporting,
                    tier: _tier),

                ReportPageChrome.PeriodBar(period, next =>
                {
                    setDateError(null);
                    setPeriod(next);
                }),

                period == "custom"
                    ? ReportPageChrome.CustomDateBar(startInput, endInput, setStartInput, setEndInput, ApplyCustomDates, dateError, _tier)
                    : null,

                ReportPageChrome.LocationChips(report?.Locations ?? [], locationId, setLocationId),

                ReportPageChrome.SearchBar(searchText, "Search supplier name…", val =>
                {
                    setSearchText(val);
                    _ = DebounceSearchAsync(val);
                }),

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(useCache: false))
                    : null,

                report is not null
                    ? ReportPageChrome.KpiGrid(_tier,
                        UiHelpers.KpiTile("Revenue", UiHelpers.ShortMoney(report.TotalRevenue, currency), $"{report.Suppliers.Count} suppliers", BrandTheme.Primary, _tier == LayoutTier.Phone),
                        canViewCost
                            ? UiHelpers.KpiTile("Gross Profit", UiHelpers.ShortMoney(report.TotalProfit, currency), "After cost of goods", BrandTheme.Success, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Units Sold", $"{report.Suppliers.Sum(s => s.UnitsSold):0.##}", "Total sold", BrandTheme.Success, _tier == LayoutTier.Phone),
                        canViewCost
                            ? UiHelpers.KpiTile("Stock Value", UiHelpers.ShortMoney(report.TotalStockValue, currency), "Current on-hand cost", BrandTheme.Info, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Stock Units", $"{report.Suppliers.Sum(s => s.CurrentStockUnits):0.##}", "Current on hand", BrandTheme.Info, _tier == LayoutTier.Phone))
                    : null
            )
            .Margin(0, 0, 0, 10)
            .GridRow(0),

            new ShinyDataGrid<SupplierSalesRow>()
                .ItemsSource(report?.Suppliers ?? [])
                .Columns($"report:suppliers-sales:{_tier}:{BrandTheme.IsDark}:{currency}:{canViewCost}", () =>
                {
                    var cols = new List<DataGridColumn>
                    {
                        new() { Title = "Supplier", Width = new GridLength(1.65, GridUnitType.Star), ValueGetter = x => ((SupplierSalesRow)x).SupplierName },
                        new() { Title = "Sold", Width = new GridLength(0.75, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((SupplierSalesRow)x).UnitsSold, TextFormatter = v => v is decimal q ? $"{q:0.##}" : "—" },
                        new() { Title = "Revenue", Width = new GridLength(1.1, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((SupplierSalesRow)x).TotalRevenue, TextFormatter = v => v is decimal r ? UiHelpers.Money(r, currency) : "—" }
                    };
                    if (canViewCost)
                    {
                        if (_tier != LayoutTier.Phone)
                        {
                            cols.Add(new() { Title = "Profit", Width = new GridLength(1.05, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((SupplierSalesRow)x).GrossProfit, TextFormatter = v => v is decimal p ? UiHelpers.Money(p, currency) : "—" });
                            cols.Add(new() { Title = "Stock Val", Width = new GridLength(1.05, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((SupplierSalesRow)x).CurrentStockValue, TextFormatter = v => v is decimal sv ? UiHelpers.Money(sv, currency) : "—" });
                        }
                        cols.Add(new()
                        {
                            Title = "Margin %",
                            Width = new GridLength(0.85, GridUnitType.Star),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x => ((SupplierSalesRow)x).MarginPercent,
                            TextFormatter = v => v is decimal m ? $"{m:0.0}%" : "—",
                            CellStyle = x =>
                            {
                                var m = ((SupplierSalesRow)x).MarginPercent;
                                return new DataGridCellStyle
                                {
                                    TextColor = m >= 25m ? BrandTheme.Success : m >= 10m ? BrandTheme.Warning : BrandTheme.Danger,
                                    FontAttributes = FontAttributes.Bold
                                };
                            }
                        });
                    }
                    else if (_tier != LayoutTier.Phone)
                    {
                        cols.Add(new() { Title = "Stock Units", Width = new GridLength(0.9, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((SupplierSalesRow)x).CurrentStockUnits, TextFormatter = v => v is decimal s ? $"{s:0.##}" : "—" });
                    }
                    return cols;
                })
                .SummaryRows(() =>
                {
                    var cells = new List<DataGridSummaryCell>
                    {
                        new() { Column = "Supplier", Text = "Total" },
                        new() { Column = "Sold", Aggregate = DataGridAggregateType.Sum },
                        new() { Column = "Revenue", Aggregate = DataGridAggregateType.Sum }
                    };
                    if (_tier != LayoutTier.Phone && canViewCost)
                    {
                        cells.Add(new() { Column = "Profit", Aggregate = DataGridAggregateType.Sum });
                        cells.Add(new() { Column = "Stock Val", Aggregate = DataGridAggregateType.Sum });
                    }
                    var summary = new DataGridSummaryRow();
                    foreach (var c in cells) summary.Cells.Add(c);
                    return [summary];
                })
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Menu)
                .Striped(true)
                .Bordered(true)
                .Dense(_tier == LayoutTier.Phone)
                .IsLoading(loading)
                .EmptyText("No supplier sales in this period")
                .GridRow(1)
        );
    }
}
