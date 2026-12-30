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

public sealed class CustomerAnalyticsReportPage : HookComponent
{
    private static readonly (string Key, string Label)[] SegmentChips =
    [
        ("all", "All"),
        ("Vip", "VIP"),
        ("Loyal", "Loyal"),
        ("Regular", "Regular"),
        ("New", "New"),
        ("AtRisk", "At-Risk"),
        ("Dormant", "Dormant"),
        ("NoOrders", "No Orders")
    ];

    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onBack;

    public CustomerAnalyticsReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public CustomerAnalyticsReportPage OnBack(Action onBack)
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

        string CacheKey(DateOnly s, DateOnly e, string seg, string q) =>
            $"reports:customers:{s}:{e}:{seg}:{q}";

        var (period, setPeriod) = UseState("month");
        var (startInput, setStartInput) = UseState(defaultRange.Start.ToString("yyyy-MM-dd"));
        var (endInput, setEndInput) = UseState(defaultRange.End.ToString("yyyy-MM-dd"));
        var (customStart, setCustomStart) = UseState<DateOnly?>(defaultRange.Start);
        var (customEnd, setCustomEnd) = UseState<DateOnly?>(defaultRange.End);
        var (dateError, setDateError) = UseState<string?>(null);

        var (segment, setSegment) = UseState("all");
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);

        var (report, setReport) = UseState<CustomerAnalyticsReport?>(cache.Get<CustomerAnalyticsReport>(CacheKey(defaultRange.Start, defaultRange.End, "all", "")));
        var (loading, setLoading) = UseState(false);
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
            var key = CacheKey(start, end, segment, appliedSearch);

            if (useCache && cache.Get<CustomerAnalyticsReport>(key) is { } cached)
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
                var data = await reportsClient.GetCustomerAnalyticsAsync(
                    startDate: start,
                    endDate: end,
                    segment: segment == "all" ? null : segment,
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
        }, [period, customStart, customEnd, segment, appliedSearch]);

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

        var showProfit = canViewCost && (report?.CanSeeProfit ?? false);

        async Task ShareAsync()
        {
            if (report is null)
            {
                if (toaster is not null) await toaster.InfoAsync("No customer analytics loaded yet");
                return;
            }
            var summary = $"{brand.StoreName} · Customer Analytics ({ReportPageChrome.PeriodLabel(period, customStart, customEnd)})\n" +
                $"Active Customers: {report.ActiveCustomers} / {report.TotalCustomers}\n" +
                $"Repeat Buyer Rate: {report.RepeatBuyerRatePercent:0.0}%\n" +
                $"Named Sales: {UiHelpers.Money(report.NamedCustomerSales, currency)}\n" +
                $"Walk-In Sales: {UiHelpers.Money(report.WalkInSales, currency)} ({report.WalkInSharePercent:0.0}%)\n" +
                $"Avg LTV: {UiHelpers.Money(report.AverageCustomerLifetimeValue, currency)}\n" +
                $"Outstanding Due: {UiHelpers.Money(report.TotalOutstandingDue, currency)}";
            var shared = await essentials.ShareTextAsync($"{brand.StoreName} Customer Analytics", summary);
            if (toaster is not null) await toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var label = ReportPageChrome.PeriodLabel(period, customStart, customEnd);

        return Grid("Auto,*", "*",
            VStack(10,
                ReportPageChrome.Header(
                    "Customer Analytics",
                    $"Segments, repeat buyers, LTV & walk-in share · {label}",
                    () => _onBack?.Invoke(),
                    () => LoadAsync(useCache: false),
                    ShareAsync,
                    loading,
                    tier: _tier),

                ReportPageChrome.PeriodBar(period, next =>
                {
                    setDateError(null);
                    setPeriod(next);
                }),

                period == "custom"
                    ? ReportPageChrome.CustomDateBar(startInput, endInput, setStartInput, setEndInput, ApplyCustomDates, dateError, _tier)
                    : null,

                new ShinyFlexLayout(
                    SegmentChips.Select(c =>
                    {
                        var count = c.Key == "all"
                            ? report?.TotalCustomers
                            : report?.Segments.FirstOrDefault(s => s.Segment.ToString().Equals(c.Key, StringComparison.OrdinalIgnoreCase))?.CustomerCount;
                        var chipLabel = count.HasValue ? $"{c.Label} ({count.Value})" : c.Label;
                        return UiHelpers.Chip(chipLabel, segment == c.Key, () => setSegment(c.Key));
                    }).ToArray()
                )
                .Wrap(FlexWrap.Wrap)
                .ColumnSpacing(6)
                .RowSpacing(6),

                ReportPageChrome.SearchBar(searchText, "Search customer name or phone…", val =>
                {
                    setSearchText(val);
                    _ = DebounceSearchAsync(val);
                }),

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(useCache: false))
                    : null,

                report is not null
                    ? ReportPageChrome.KpiGrid(_tier,
                        UiHelpers.KpiTile("Active Customers", $"{report.ActiveCustomers}", $"{report.TotalCustomers} total", BrandTheme.Primary, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Repeat Rate", $"{report.RepeatBuyerRatePercent:0.0}%", $"{report.RepeatCustomers} repeat buyers", BrandTheme.Success, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Avg LTV", UiHelpers.ShortMoney(report.AverageCustomerLifetimeValue, currency), $"Walk-in {report.WalkInSharePercent:0.0}%", BrandTheme.Info, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Total Due", UiHelpers.ShortMoney(report.TotalOutstandingDue, currency), $"Named {UiHelpers.ShortMoney(report.NamedCustomerSales, currency)}", BrandTheme.Warning, _tier == LayoutTier.Phone))
                    : null
            )
            .Margin(0, 0, 0, 10)
            .GridRow(0),

            new ShinyDataGrid<CustomerAnalyticsRow>()
                .ItemsSource(report?.Customers ?? [])
                .Columns($"report:customers:{_tier}:{BrandTheme.IsDark}:{currency}:{showProfit}", () =>
                {
                    var cols = new List<DataGridColumn>
                    {
                        new() { Title = "Customer", Width = new GridLength(1.6, GridUnitType.Star), ValueGetter = x => ((CustomerAnalyticsRow)x).Name },
                        new()
                        {
                            Title = "Segment",
                            Width = new GridLength(0.95, GridUnitType.Star),
                            ValueGetter = x => ((CustomerAnalyticsRow)x).Segment.ToString(),
                            CellStyle = x =>
                            {
                                var seg = ((CustomerAnalyticsRow)x).Segment;
                                return new DataGridCellStyle
                                {
                                    TextColor = seg switch
                                    {
                                        CustomerSegment.Vip => BrandTheme.Success,
                                        CustomerSegment.Loyal => BrandTheme.PrimaryText,
                                        CustomerSegment.AtRisk => BrandTheme.Warning,
                                        CustomerSegment.Dormant => BrandTheme.Danger,
                                        _ => BrandTheme.TextSecondary
                                    },
                                    FontAttributes = seg is CustomerSegment.Vip or CustomerSegment.AtRisk ? FontAttributes.Bold : FontAttributes.None
                                };
                            }
                        },
                        new() { Title = "Orders", Width = new GridLength(0.7, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((CustomerAnalyticsRow)x).OrderCount },
                        new() { Title = "Spend", Width = new GridLength(1.1, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((CustomerAnalyticsRow)x).TotalSpend, TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—" }
                    };
                    if (_tier != LayoutTier.Phone)
                    {
                        cols.Add(new() { Title = "Avg Order", Width = new GridLength(0.95, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((CustomerAnalyticsRow)x).AverageOrderValue, TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—" });
                        if (showProfit)
                        {
                            cols.Add(new() { Title = "Est. Profit", Width = new GridLength(1.0, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((CustomerAnalyticsRow)x).EstimatedProfit, TextFormatter = v => v is decimal p ? UiHelpers.Money(p, currency) : "—" });
                        }
                        cols.Add(new() { Title = "Due", Width = new GridLength(0.95, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((CustomerAnalyticsRow)x).CurrentBalance, TextFormatter = v => v is decimal b ? UiHelpers.Money(b, currency) : "—" });
                        cols.Add(new() { Title = "Last Order", Width = new GridLength(0.85, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((CustomerAnalyticsRow)x).DaysSinceLastOrder, TextFormatter = v => v is int d ? $"{d}d ago" : "—" });
                    }
                    return cols;
                })
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Menu)
                .Striped(true)
                .Bordered(true)
                .Dense(_tier == LayoutTier.Phone)
                .IsLoading(loading)
                .EmptyText("No customers match the selected filters")
                .GridRow(1)
        );
    }
}
