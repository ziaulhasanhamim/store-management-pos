using MauiReactor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Toast;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;

namespace POSApp.Maui.Components.Reports;

public sealed class SalesTimingReportPage : HookComponent
{
    private static readonly string[] WeekdayNames = ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"];

    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onBack;

    public SalesTimingReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public SalesTimingReportPage OnBack(Action onBack)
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
        var defaultRange = ReportPageChrome.ResolveDateRange("month");

        string CacheKey(DateOnly s, DateOnly e, int? loc) => $"reports:sales-timing:{s}:{e}:{loc}";

        var (period, setPeriod) = UseState("month");
        var (startInput, setStartInput) = UseState(defaultRange.Start.ToString("yyyy-MM-dd"));
        var (endInput, setEndInput) = UseState(defaultRange.End.ToString("yyyy-MM-dd"));
        var (customStart, setCustomStart) = UseState<DateOnly?>(defaultRange.Start);
        var (customEnd, setCustomEnd) = UseState<DateOnly?>(defaultRange.End);
        var (dateError, setDateError) = UseState<string?>(null);
        var (locationId, setLocationId) = UseState<int?>(null);

        var (report, setReport) = UseState<SalesTimingReport?>(cache.Get<SalesTimingReport>(CacheKey(defaultRange.Start, defaultRange.End, null)));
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

        async Task LoadAsync(bool useCache = true)
        {
            var (start, end) = ReportPageChrome.ResolveDateRange(period, customStart, customEnd);
            var key = CacheKey(start, end, locationId);

            if (useCache && cache.Get<SalesTimingReport>(key) is { } cached)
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
                var data = await reportsClient.GetSalesTimingAsync(start, end, locationId, CancellationToken.None);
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
        }, [period, customStart, customEnd, locationId]);

        UseEffect(() =>
        {
            mountedRef.Current = true;
            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(ctsRef);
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

        string HourLabel(int h)
        {
            var suffix = h < 12 ? "AM" : "PM";
            var h12 = h % 12 == 0 ? 12 : h % 12;
            return $"{h12}:00 {suffix}";
        }

        var weekdays = report?.Weekdays ?? [];
        var hours = report?.Hours ?? [];

        var maxWeekdayNet = weekdays.Count > 0 ? Math.Max(1m, weekdays.Max(w => Math.Max(0m, w.NetSales))) : 1m;
        var maxHourNet = hours.Count > 0 ? Math.Max(1m, hours.Max(h => Math.Max(0m, h.NetSales))) : 1m;

        var peakDayIdx = weekdays.Count > 0
            ? weekdays.Select((b, i) => (b.NetSales, i)).OrderByDescending(x => x.NetSales).First().i
            : -1;
        var peakHourIdx = hours.Count > 0
            ? hours.Select((b, i) => (b.NetSales, i)).OrderByDescending(x => x.NetSales).First().i
            : -1;

        var totalOrders = weekdays.Sum(w => w.Sales);
        var totalNetSales = weekdays.Sum(w => w.NetSales);

        async Task ShareAsync()
        {
            if (report is null)
            {
                if (toaster is not null) await toaster.InfoAsync("No timing data loaded yet");
                return;
            }
            var peakDay = peakDayIdx >= 0 && peakDayIdx < WeekdayNames.Length ? WeekdayNames[peakDayIdx] : "—";
            var peakHour = peakHourIdx >= 0 ? HourLabel(peakHourIdx) : "—";
            var summary = $"{brand.StoreName} · Sales Timing & Heatmap ({ReportPageChrome.PeriodLabel(period, customStart, customEnd)})\n" +
                $"Timezone: {report.TimeZone}\n" +
                $"Peak Day: {peakDay}\n" +
                $"Peak Hour: {peakHour}\n" +
                $"Total Sales: {totalOrders} · Net: {UiHelpers.Money(totalNetSales, currency)}";
            var shared = await essentials.ShareTextAsync($"{brand.StoreName} Sales Timing", summary);
            if (toaster is not null) await toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        Border weekdayCard = UiHelpers.Card(
            VStack(12,
                VStack(2,
                    Label("Sales by Weekday")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(15)
                        .FontAttributes(FontAttributes.Bold),
                    Label(report is not null ? $"Grouped in {report.TimeZone}" : "Loading weekday distribution…")
                        .TextColor(BrandTheme.TextMuted)
                        .FontSize(11)
                ),
                weekdays.Count == 0
                    ? UiHelpers.EmptyState("No weekday data", "Sales activity will appear here.")
                    : VStack(10,
                        weekdays.Select((b, i) =>
                        {
                            var frac = (double)(Math.Max(0m, b.NetSales) / maxWeekdayNet);
                            var isPeak = i == peakDayIdx && b.NetSales > 0m;
                            var dayName = i < WeekdayNames.Length ? WeekdayNames[i] : $"Day {i + 1}";
                            return ReportPageChrome.HorizontalBarRow(
                                isPeak ? $"{dayName} · Peak" : dayName,
                                UiHelpers.ShortMoney(b.NetSales, currency),
                                frac,
                                isPeak ? BrandTheme.Success : BrandTheme.Primary,
                                $"{b.Sales} sales · {b.Returns} returns");
                        }).ToArray()
                    )
            ),
            padding: 16);

        Border hourCard = UiHelpers.Card(
            VStack(12,
                VStack(2,
                    Label("24-Hour Heatmap")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(15)
                        .FontAttributes(FontAttributes.Bold),
                    Label("Hourly net sales intensity across all selected days")
                        .TextColor(BrandTheme.TextMuted)
                        .FontSize(11)
                ),
                hours.Count == 0
                    ? UiHelpers.EmptyState("No hourly data", "Hourly sales bars will appear here.")
                    : VStack(8,
                        hours.Select((b, i) =>
                        {
                            var frac = (double)(Math.Max(0m, b.NetSales) / maxHourNet);
                            var color = frac >= 0.75 ? BrandTheme.Success
                                : frac >= 0.45 ? BrandTheme.Primary
                                : frac >= 0.15 ? BrandTheme.Info
                                : BrandTheme.TextMuted;
                            return ReportPageChrome.HorizontalBarRow(
                                i == peakHourIdx && b.NetSales > 0m ? $"{HourLabel(i)} · Peak" : HourLabel(i),
                                $"{UiHelpers.ShortMoney(b.NetSales, currency)} ({b.Sales})",
                                frac,
                                color,
                                b.Returns > 0 ? $"{b.Returns} returns" : null);
                        }).ToArray()
                    )
            ),
            padding: 16);

        var label = ReportPageChrome.PeriodLabel(period, customStart, customEnd);

        return ScrollView(
            VStack(12,
                ReportPageChrome.Header(
                    "Sales Timing & Heatmap",
                    $"Peak days & hourly trading volume · {label}",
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

                ReportPageChrome.LocationChips(report?.Locations ?? [], locationId, setLocationId),

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(useCache: false))
                    : null,

                report is not null
                    ? ReportPageChrome.KpiGrid(_tier,
                        UiHelpers.KpiTile("Peak Day", peakDayIdx >= 0 && peakDayIdx < WeekdayNames.Length ? WeekdayNames[peakDayIdx] : "—",
                            peakDayIdx >= 0 ? UiHelpers.ShortMoney(weekdays[peakDayIdx].NetSales, currency) : "No data", BrandTheme.Success, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Peak Hour", peakHourIdx >= 0 ? HourLabel(peakHourIdx) : "—",
                            peakHourIdx >= 0 ? $"{hours[peakHourIdx].Sales} sales" : "No data", BrandTheme.Primary, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Total Orders", $"{totalOrders:N0}", $"{weekdays.Sum(w => w.Returns)} returns", BrandTheme.Info, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Net Sales", UiHelpers.ShortMoney(totalNetSales, currency), report.TimeZone, BrandTheme.Warning, _tier == LayoutTier.Phone))
                    : null,

                _tier == LayoutTier.Desktop
                    ? Grid("Auto", "*,*",
                        weekdayCard.VStart().GridColumn(0),
                        hourCard.VStart().GridColumn(1)
                    ).ColumnSpacing(12)
                    : VStack(12, weekdayCard, hourCard)
            )
            .Padding(0, 0, 0, 24)
        );
    }
}
