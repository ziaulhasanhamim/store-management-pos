using MauiReactor;
using Microsoft.Maui;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Toast;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;

namespace POSApp.Maui.Components.Reports;

public sealed partial class SalesTimingReportPage : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IReportsClient _reportsClient;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] NativePrintService _printer;
    [Inject] PrintCoordinator _printCoordinator;
    [Inject] IToaster? _toaster;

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

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var defaultRange = ReportPageChrome.ResolveDateRange("month");

        string CacheKey(DateOnly s, DateOnly e, int? loc) => $"reports:sales-timing:{s}:{e}:{loc}";

        var (period, setPeriod) = UseState("month");
        var (startInput, setStartInput) = UseState(defaultRange.Start.ToString("yyyy-MM-dd"));
        var (endInput, setEndInput) = UseState(defaultRange.End.ToString("yyyy-MM-dd"));
        var (customStart, setCustomStart) = UseState<DateOnly?>(defaultRange.Start);
        var (customEnd, setCustomEnd) = UseState<DateOnly?>(defaultRange.End);
        var (dateError, setDateError) = UseState<string?>(null);
        var (locationId, setLocationId) = UseState<int?>(null);

        var (report, setReport) = UseState<SalesTimingReport?>(_cache.Get<SalesTimingReport>(CacheKey(defaultRange.Start, defaultRange.End, null)));
        var (loading, setLoading) = UseState(false);
        var (printing, setPrinting) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var mountedRef = UseRef(true);
        var ctsRef = UseRef<CancellationTokenSource?>(null);
        var printActiveRef = UseRef<Func<Task>>(() => Task.CompletedTask);

        async Task LoadAsync(bool useCache = true)
        {
            var (start, end) = ReportPageChrome.ResolveDateRange(period, customStart, customEnd);
            var key = CacheKey(start, end, locationId);

            if (useCache && _cache.Get<SalesTimingReport>(key) is { } cached)
            {
                setReport(cached);
            }

            var cts = RequestCancellation.Replace(ctsRef, out var token);
            setLoading(true);
            setError(null);
            try
            {
                var data = await _reportsClient.GetSalesTimingAsync(start, end, locationId, CancellationToken.None);
                if (mountedRef.Current && !token.IsCancellationRequested)
                {
                    _cache.Set(key, data);
                    setReport(data);
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (mountedRef.Current && !token.IsCancellationRequested) setError(ex.Message);
            }
            finally
            {
                if (mountedRef.Current && !token.IsCancellationRequested) setLoading(false);
                RequestCancellation.ReleaseOwned(ctsRef, cts);
            }
        }

        UseEffect(() =>
        {
            _ = LoadAsync();
        }, [period, customStart, customEnd, locationId]);

        async Task PrintPdfAsync()
        {
            if (report is null || printing) return;
            setPrinting(true);
            try
            {
                var doc = new ReportPrintDocument(
                    Title: "Sales Timing & Heatmap",
                    Subtitle: $"{ReportPageChrome.PeriodLabel(period, customStart, customEnd)} · {report.TimeZone}",
                    FilterStrip: $"Weekdays: {report.Weekdays.Count} · Hours: {report.Hours.Count}",
                    Kpis: [new("Total Orders", $"{report.Weekdays.Sum(w => w.Sales):N0}"), new("Net Sales", UiHelpers.ShortMoney(report.Weekdays.Sum(w => w.NetSales), currency))],
                    Headers: ["Hour", "Sales", "Returns", "Net Sales"],
                    Rows: report.Hours.Select((b, i) => (IReadOnlyList<string>)[$"{i:00}:00", $"{b.Sales}", $"{b.Returns}", UiHelpers.Money(b.NetSales, currency)]).ToList(),
                    RightAlign: [false, true, true, true],
                    Landscape: false);
                await ReportPageChrome.PrintPdfAsync(_printer, _cache, _brand, _toaster, doc, "SalesTiming");
            }
            finally { setPrinting(false); }
        }

        printActiveRef.Current = PrintPdfAsync;

        UseEffect(() =>
        {
            mountedRef.Current = true;
            var reg = _printCoordinator.Register(() => printActiveRef.Current(), "Sales Timing Report");
            return () =>
            {
                mountedRef.Current = false;
                reg.Dispose();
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
                if (_toaster is not null) await _toaster.InfoAsync("No timing data loaded yet");
                return;
            }
            var peakDay = peakDayIdx >= 0 && peakDayIdx < WeekdayNames.Length ? WeekdayNames[peakDayIdx] : "—";
            var peakHour = peakHourIdx >= 0 ? HourLabel(peakHourIdx) : "—";
            var summary = $"{_brand.StoreName} · Sales Timing & Heatmap ({ReportPageChrome.PeriodLabel(period, customStart, customEnd)})\n" +
                $"Timezone: {report.TimeZone}\n" +
                $"Peak Day: {peakDay}\n" +
                $"Peak Hour: {peakHour}\n" +
                $"Total Sales: {totalOrders} · Net: {UiHelpers.Money(totalNetSales, currency)}";
            var shared = await _essentials.ShareTextAsync($"{_brand.StoreName} Sales Timing", summary);
            if (_toaster is not null) await _toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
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
                    : VStack(10,
                        new SkiaBarChart(
                            hours.Select((b, i) => new SkiaChartDatum(
                                $"{i}h",
                                (double)Math.Max(0m, b.NetSales),
                                i == peakHourIdx && b.NetSales > 0m ? BrandTheme.Success : BrandTheme.Primary)).ToArray(),
                            height: 190,
                            valuePrefix: UiHelpers.CurrencySymbol(currency)),
                        VStack(8,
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
                    tier: _tier,
                    onPrintPdf: PrintPdfAsync,
                    printing: printing),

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
