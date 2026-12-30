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
        var canViewCostPerm = session.CurrentSession?.HasPermission("ViewCostPrice") == true;
        var defaultRange = ReportPageChrome.ResolveDateRange("month");

        string CacheKey(DateOnly s, DateOnly e, int? loc, string q) =>
            $"reports:categories:{s}:{e}:{loc}:{q}";

        var (period, setPeriod) = UseState("month");
        var (startInput, setStartInput) = UseState(defaultRange.Start.ToString("yyyy-MM-dd"));
        var (endInput, setEndInput) = UseState(defaultRange.End.ToString("yyyy-MM-dd"));
        var (customStart, setCustomStart) = UseState<DateOnly?>(defaultRange.Start);
        var (customEnd, setCustomEnd) = UseState<DateOnly?>(defaultRange.End);
        var (dateError, setDateError) = UseState<string?>(null);

        var (locationId, setLocationId) = UseState<int?>(null);
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);

        var (report, setReport) = UseState<CategoryPerformanceReportData?>(cache.Get<CategoryPerformanceReportData>(CacheKey(defaultRange.Start, defaultRange.End, null, "")));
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

            if (useCache && cache.Get<CategoryPerformanceReportData>(key) is { } cached)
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
                var data = await reportsClient.GetCategoryPerformanceAsync(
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
                    kind: "categories", format: format,
                    period: period, start: s, end: e,
                    locationId: locationId, search: appliedSearch);
            }
            finally
            {
                SafeSet(() => setExporting(false));
            }
        }

        var showCost = canViewCostPerm && (report?.CanViewCosts ?? false);

        async Task ShareAsync()
        {
            if (report is null)
            {
                if (toaster is not null) await toaster.InfoAsync("No category data loaded yet");
                return;
            }
            var summary = $"{brand.StoreName} · Category Performance ({ReportPageChrome.PeriodLabel(period, customStart, customEnd)})\n" +
                $"Categories: {report.Categories.Count}\n" +
                $"Purchased Units: {report.TotalPurchasedUnits:0.##}\n" +
                $"Units Sold: {report.TotalUnitsSold:0.##}\n" +
                $"Revenue: {UiHelpers.Money(report.TotalRevenue, currency)}";
            if (showCost)
            {
                summary += $"\nPurchased Value: {UiHelpers.Money(report.TotalPurchasedValue, currency)}" +
                    $"\nWholesale Sold (Cost): {UiHelpers.Money(report.TotalCost, currency)}" +
                    $"\nNet Stock In: {UiHelpers.Money(report.NetValueFlow, currency)}" +
                    $"\nGross Profit: {UiHelpers.Money(report.TotalProfit, currency)}" +
                    $"\nGross Margin: {report.OverallMarginPercent:0.0}%";
            }
            var shared = await essentials.ShareTextAsync($"{brand.StoreName} Category Performance", summary);
            if (toaster is not null) await toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var label = ReportPageChrome.PeriodLabel(period, customStart, customEnd);

        return Grid("Auto,*", "*",
            VStack(10,
                ReportPageChrome.Header(
                    "Category Performance",
                    $"Purchased vs sold flow, sell-through & margins · {label}",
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

                ReportPageChrome.SearchBar(searchText, "Search category name…", val =>
                {
                    setSearchText(val);
                    _ = DebounceSearchAsync(val);
                }),

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(useCache: false))
                    : null,

                report is not null
                    ? ReportPageChrome.KpiGrid(_tier,
                        UiHelpers.KpiTile("Revenue", UiHelpers.ShortMoney(report.TotalRevenue, currency), $"{report.TotalUnitsSold:0.##} units sold", BrandTheme.Primary, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Purchased", $"{report.TotalPurchasedUnits:0.##} u", showCost ? UiHelpers.ShortMoney(report.TotalPurchasedValue, currency) : $"{report.Categories.Count} categories", BrandTheme.Info, _tier == LayoutTier.Phone),
                        showCost
                            ? UiHelpers.KpiTile("Net Stock In", UiHelpers.ShortMoney(report.NetValueFlow, currency), $"Wholesale sold {UiHelpers.ShortMoney(report.TotalCost, currency)}", BrandTheme.Warning, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Categories", $"{report.Categories.Count}", $"{report.TotalNetPurchasedUnits:0.##} net bought", BrandTheme.Info, _tier == LayoutTier.Phone),
                        showCost
                            ? UiHelpers.KpiTile("Gross Profit", UiHelpers.ShortMoney(report.TotalProfit, currency), $"{report.OverallMarginPercent:0.0}% margin", BrandTheme.Success, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Net Flow (Units)", $"{report.NetUnitsFlow:0.##}", "Net bought − sold", BrandTheme.Success, _tier == LayoutTier.Phone))
                    : null
            )
            .Margin(0, 0, 0, 10)
            .GridRow(0),

            new ShinyDataGrid<CategoryPerformanceRow>()
                .ItemsSource(report?.Categories ?? [])
                .Columns($"report:categories:{_tier}:{BrandTheme.IsDark}:{currency}:{showCost}", () =>
                {
                    var cols = new List<DataGridColumn>
                    {
                        new() { Title = "Category", Width = new GridLength(1.6, GridUnitType.Star), ValueGetter = x => ((CategoryPerformanceRow)x).CategoryName },
                        new()
                        {
                            Title = "Bought",
                            Width = new GridLength(0.85, GridUnitType.Star),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x => ((CategoryPerformanceRow)x).PurchasedUnits,
                            TextFormatter = v => v is decimal d ? $"{d:0.##}" : "—"
                        },
                        new()
                        {
                            Title = "Sold",
                            Width = new GridLength(0.8, GridUnitType.Star),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x => ((CategoryPerformanceRow)x).UnitsSold,
                            TextFormatter = v => v is decimal d ? $"{d:0.##}" : "—"
                        }
                    };

                    if (_tier != LayoutTier.Phone)
                    {
                        if (showCost)
                        {
                            cols.Add(new()
                            {
                                Title = "Bought Val",
                                Width = new GridLength(1.05, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((CategoryPerformanceRow)x).PurchasedValue,
                                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                            });
                            cols.Add(new()
                            {
                                Title = "Wholesale",
                                Width = new GridLength(1.05, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((CategoryPerformanceRow)x).TotalCost,
                                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                            });
                            cols.Add(new()
                            {
                                Title = "Net Stock In",
                                Width = new GridLength(1.05, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((CategoryPerformanceRow)x).NetValueFlow,
                                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                                CellStyle = x =>
                                {
                                    var row = (CategoryPerformanceRow)x;
                                    return new DataGridCellStyle
                                    {
                                        TextColor = row.NetValueFlow >= 0m ? BrandTheme.Info : BrandTheme.Warning,
                                        FontAttributes = FontAttributes.Bold
                                    };
                                }
                            });
                        }

                        cols.Add(new()
                        {
                            Title = "Sell-Thru %",
                            Width = new GridLength(0.85, GridUnitType.Star),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x => ((CategoryPerformanceRow)x).SellThroughPercent,
                            TextFormatter = v => v is decimal st ? $"{st:0.0}%" : "—"
                        });
                    }

                    cols.Add(new()
                    {
                        Title = "Revenue",
                        Width = new GridLength(1.1, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((CategoryPerformanceRow)x).TotalRevenue,
                        TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                    });

                    if (showCost)
                    {
                        if (_tier != LayoutTier.Phone)
                        {
                            cols.Add(new()
                            {
                                Title = "Profit",
                                Width = new GridLength(1.05, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((CategoryPerformanceRow)x).GrossProfit,
                                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                            });
                        }
                        cols.Add(new()
                        {
                            Title = "Margin %",
                            Width = new GridLength(0.85, GridUnitType.Star),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x => ((CategoryPerformanceRow)x).MarginPercent,
                            TextFormatter = v => v is decimal m ? $"{m:0.0}%" : "—",
                            CellStyle = x =>
                            {
                                var row = (CategoryPerformanceRow)x;
                                return new DataGridCellStyle
                                {
                                    TextColor = row.MarginPercent >= 25m ? BrandTheme.Success : row.MarginPercent >= 10m ? BrandTheme.Warning : BrandTheme.Danger,
                                    FontAttributes = FontAttributes.Bold
                                };
                            }
                        });
                    }

                    return cols;
                })
                .SummaryRows(() =>
                {
                    var cells = new List<DataGridSummaryCell>
                    {
                        new() { Column = "Category", Text = "Total" },
                        new() { Column = "Bought", Aggregate = DataGridAggregateType.Sum },
                        new() { Column = "Sold", Aggregate = DataGridAggregateType.Sum },
                        new() { Column = "Revenue", Aggregate = DataGridAggregateType.Sum }
                    };
                    if (_tier != LayoutTier.Phone && showCost)
                    {
                        cells.Add(new() { Column = "Bought Val", Aggregate = DataGridAggregateType.Sum });
                        cells.Add(new() { Column = "Wholesale", Aggregate = DataGridAggregateType.Sum });
                        cells.Add(new() { Column = "Net Stock In", Aggregate = DataGridAggregateType.Sum });
                        cells.Add(new() { Column = "Profit", Aggregate = DataGridAggregateType.Sum });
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
                .EmptyText("No category data in this period")
                .GridRow(1)
        );
    }
}
