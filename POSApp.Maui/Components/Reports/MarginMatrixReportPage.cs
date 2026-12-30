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
using FlexWrap = Microsoft.Maui.Layouts.FlexWrap;

namespace POSApp.Maui.Components.Reports;

public sealed class MarginMatrixReportPage : HookComponent
{
    private static readonly (string Key, string Label)[] QuadrantChips =
    [
        ("all", "All"),
        ("Star", "Stars"),
        ("CashCow", "Cash Cows"),
        ("Opportunity", "Opportunities"),
        ("Laggard", "Laggards")
    ];

    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onBack;

    public MarginMatrixReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public MarginMatrixReportPage OnBack(Action onBack)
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

        string CacheKey(DateOnly s, DateOnly e, string m, int? loc, string q) =>
            $"reports:margin-matrix:{s}:{e}:{m}:{loc}:{q}";

        var (period, setPeriod) = UseState("month");
        var (startInput, setStartInput) = UseState(defaultRange.Start.ToString("yyyy-MM-dd"));
        var (endInput, setEndInput) = UseState(defaultRange.End.ToString("yyyy-MM-dd"));
        var (customStart, setCustomStart) = UseState<DateOnly?>(defaultRange.Start);
        var (customEnd, setCustomEnd) = UseState<DateOnly?>(defaultRange.End);
        var (dateError, setDateError) = UseState<string?>(null);

        var (mode, setMode) = UseState("ai");
        var (quadrant, setQuadrant) = UseState("all");
        var (locationId, setLocationId) = UseState<int?>(null);
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);

        var (report, setReport) = UseState<MarginMatrixReportData?>(cache.Get<MarginMatrixReportData>(CacheKey(defaultRange.Start, defaultRange.End, "ai", null, "")));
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
            var key = CacheKey(start, end, mode, locationId, appliedSearch);

            if (useCache && cache.Get<MarginMatrixReportData>(key) is { } cached)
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
                var data = await reportsClient.GetMarginMatrixAsync(
                    start, end,
                    locationId: locationId,
                    mode: mode,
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
        }, [period, customStart, customEnd, mode, locationId, appliedSearch]);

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
                    kind: "margin-matrix", format: format,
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
                if (toaster is not null) await toaster.InfoAsync("No margin matrix data loaded yet");
                return;
            }
            var summary = $"{brand.StoreName} · Profit Margin Matrix ({(mode == "ai" ? "AI Forecast" : "Historical")})\n" +
                $"Stars: {report.StarsCount} · Cash Cows: {report.CashCowsCount}\n" +
                $"Opportunities: {report.OpportunitiesCount} · Laggards: {report.LaggardsCount}\n" +
                $"Median Vol: {report.MedianVolume:0.##} · Median Margin: {report.MedianMargin:0.0}%";
            var shared = await essentials.ShareTextAsync($"{brand.StoreName} Profit Margin Matrix", summary);
            if (toaster is not null) await toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var filtered = (report?.Items ?? [])
            .Where(item => quadrant == "all" || item.Quadrant.ToString().Equals(quadrant, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var modeSubtitle = mode == "ai"
            ? (report?.IsFallback == true ? "AI Forecast (fallback heuristic)" : "AI Forecast clustering")
            : "Historical volume vs margin";

        return Grid("Auto,*", "*",
            VStack(10,
                ReportPageChrome.Header(
                    "Profit Margin Matrix",
                    $"{modeSubtitle} · {ReportPageChrome.PeriodLabel(period, customStart, customEnd)}",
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

                new ShinyFlexLayout([
                    UiHelpers.Chip("AI Forecast", mode == "ai", () => setMode("ai")),
                    UiHelpers.Chip("Historical", mode == "historical", () => setMode("historical")),
                    ..QuadrantChips.Select(q => UiHelpers.Chip(q.Label, quadrant == q.Key, () => setQuadrant(q.Key)))
                ])
                .Wrap(FlexWrap.Wrap)
                .ColumnSpacing(6)
                .RowSpacing(6),

                ReportPageChrome.LocationChips(report?.Locations ?? [], locationId, setLocationId),

                ReportPageChrome.SearchBar(searchText, "Search product, category or supplier…", val =>
                {
                    setSearchText(val);
                    _ = DebounceSearchAsync(val);
                }),

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(useCache: false))
                    : null,

                report is not null
                    ? ReportPageChrome.KpiGrid(_tier,
                        UiHelpers.KpiTile("Stars", $"{report.StarsCount}", "High vol · high margin", BrandTheme.Success, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Cash Cows", $"{report.CashCowsCount}", "High vol · low margin", BrandTheme.Info, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Opportunities", $"{report.OpportunitiesCount}", "Low vol · high margin", BrandTheme.Warning, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Laggards", $"{report.LaggardsCount}", "Low vol · low margin", BrandTheme.Danger, _tier == LayoutTier.Phone))
                    : null
            )
            .Margin(0, 0, 0, 10)
            .GridRow(0),

            new ShinyDataGrid<MarginMatrixRow>()
                .ItemsSource(filtered)
                .Columns($"report:margin-matrix:{_tier}:{BrandTheme.IsDark}:{currency}:{canViewCost}:{mode}", () =>
                {
                    var cols = new List<DataGridColumn>
                    {
                        new() { Title = "Product", Width = new GridLength(1.65, GridUnitType.Star), ValueGetter = x => ((MarginMatrixRow)x).ProductName },
                        new()
                        {
                            Title = "Quadrant",
                            Width = new GridLength(0.95, GridUnitType.Star),
                            ValueGetter = x => ((MarginMatrixRow)x).Quadrant switch
                            {
                                MarginQuadrant.Star => "Star",
                                MarginQuadrant.CashCow => "Cash Cow",
                                MarginQuadrant.Opportunity => "Opportunity",
                                MarginQuadrant.Laggard => "Laggard",
                                _ => "—"
                            },
                            CellStyle = x =>
                            {
                                var q = ((MarginMatrixRow)x).Quadrant;
                                return new DataGridCellStyle
                                {
                                    TextColor = q switch
                                    {
                                        MarginQuadrant.Star => BrandTheme.Success,
                                        MarginQuadrant.CashCow => BrandTheme.Info,
                                        MarginQuadrant.Opportunity => BrandTheme.Warning,
                                        MarginQuadrant.Laggard => BrandTheme.Danger,
                                        _ => BrandTheme.TextMuted
                                    },
                                    FontAttributes = FontAttributes.Bold
                                };
                            }
                        },
                        new() { Title = "Units", Width = new GridLength(0.75, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((MarginMatrixRow)x).UnitsSold, TextFormatter = v => v is decimal u ? $"{u:0.##}" : "—" }
                    };
                    if (_tier != LayoutTier.Phone)
                    {
                        cols.Add(new() { Title = "Revenue", Width = new GridLength(1.05, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((MarginMatrixRow)x).TotalRevenue, TextFormatter = v => v is decimal r ? UiHelpers.Money(r, currency) : "—" });
                        if (canViewCost)
                        {
                            cols.Add(new() { Title = "Profit", Width = new GridLength(1.0, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((MarginMatrixRow)x).TotalProfit, TextFormatter = v => v is decimal p ? UiHelpers.Money(p, currency) : "—" });
                        }
                    }
                    if (canViewCost)
                    {
                        cols.Add(new() { Title = "Margin %", Width = new GridLength(0.85, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((MarginMatrixRow)x).MarginPercent, TextFormatter = v => v is decimal m ? $"{m:0.0}%" : "—" });
                    }
                    if (mode == "ai" && _tier != LayoutTier.Phone)
                    {
                        cols.Add(new() { Title = "Trend", Width = new GridLength(1.05, GridUnitType.Star), ValueGetter = x => ((MarginMatrixRow)x).TrendStatus.ToString() });
                    }
                    return cols;
                })
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Menu)
                .Striped(true)
                .Bordered(true)
                .Dense(_tier == LayoutTier.Phone)
                .IsLoading(loading)
                .EmptyText("No products in this margin quadrant")
                .GridRow(1)
        );
    }
}
