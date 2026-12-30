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
using DataGridColumn = Shiny.Maui.Controls.DataGrid.DataGridColumn;
using DataGridFilterMode = Shiny.Maui.Controls.DataGrid.DataGridFilterMode;
using DataGridSortMode = Shiny.Maui.Controls.DataGrid.DataGridSortMode;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;

namespace POSApp.Maui.Components.Reports;

public sealed class ExpenseReportPage : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onBack;

    public ExpenseReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public ExpenseReportPage OnBack(Action onBack)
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

        string CacheKey(string p, DateOnly? s, DateOnly? e, int? loc, string q) =>
            $"reports:expenses:{p}:{s}:{e}:{loc}:{q}";

        var (period, setPeriod) = UseState("month");
        var (startInput, setStartInput) = UseState(defaultRange.Start.ToString("yyyy-MM-dd"));
        var (endInput, setEndInput) = UseState(defaultRange.End.ToString("yyyy-MM-dd"));
        var (customStart, setCustomStart) = UseState<DateOnly?>(defaultRange.Start);
        var (customEnd, setCustomEnd) = UseState<DateOnly?>(defaultRange.End);
        var (dateError, setDateError) = UseState<string?>(null);

        var (locationId, setLocationId) = UseState<int?>(null);
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);

        var (report, setReport) = UseState<ExpenseReportDto?>(cache.Get<ExpenseReportDto>(CacheKey("month", null, null, null, "")));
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
            var isCustom = period == "custom";
            var s = isCustom ? customStart : null;
            var e = isCustom ? customEnd : null;
            var key = CacheKey(period, s, e, locationId, appliedSearch);

            if (useCache && cache.Get<ExpenseReportDto>(key) is { } cached)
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
                var data = await reportsClient.GetExpensesReportAsync(
                    period: isCustom ? null : period,
                    start: s,
                    end: e,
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
                DateOnly? s = null, e = null;
                if (period == "custom") (s, e) = ReportPageChrome.ResolveDateRange("custom", customStart, customEnd);
                await ReportPageChrome.ExportAsync(
                    reportsClient, essentials, toaster,
                    kind: "expenses", format: format,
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
                if (toaster is not null) await toaster.InfoAsync("No expense data loaded yet");
                return;
            }
            var summary = $"{brand.StoreName} · Expense Analysis ({ReportPageChrome.PeriodLabel(period, customStart, customEnd)})\n" +
                $"Total Expenses: {UiHelpers.Money(report.TotalExpenses, currency)}\n" +
                $"Processing Fees: {UiHelpers.Money(report.ProcessingFeesTotal, currency)}\n" +
                $"Top Category: {report.TopCategoryName ?? "—"} ({report.TopCategoryPercentage:0.0}%)\n" +
                $"Top Location: {report.TopLocationName ?? "—"} ({report.TopLocationPercentage:0.0}%)";
            var shared = await essentials.ShareTextAsync($"{brand.StoreName} Expense Analysis", summary);
            if (toaster is not null) await toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var locLookups = (report?.Locations ?? [])
            .Where(l => l.LocationId > 0)
            .Select(l => new Lookup(l.LocationId, l.LocationName))
            .ToList();

        var catBreakdownCard = UiHelpers.Card(
            VStack(10,
                Label("Category Breakdown")
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(14)
                    .FontAttributes(FontAttributes.Bold),
                (report?.Categories ?? []).Count == 0
                    ? Label("No expense categories in this period")
                        .TextColor(BrandTheme.TextMuted)
                        .FontSize(12)
                    : VStack(8,
                        report!.Categories.Select(c =>
                            ReportPageChrome.HorizontalBarRow(
                                c.CategoryName,
                                $"{UiHelpers.ShortMoney(c.TotalAmount, currency)} · {c.SharePercentage:0.0}%",
                                (double)(c.SharePercentage / 100m),
                                BrandTheme.Danger)).ToArray())
            ),
            padding: 14);

        var locComparisonCard = UiHelpers.Card(
            VStack(10,
                Label("Location Comparison")
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(14)
                    .FontAttributes(FontAttributes.Bold),
                (report?.Locations ?? []).Count == 0
                    ? Label("No location expense breakdown available")
                        .TextColor(BrandTheme.TextMuted)
                        .FontSize(12)
                    : VStack(8,
                        report!.Locations.Select(l =>
                            ReportPageChrome.HorizontalBarRow(
                                l.LocationName,
                                $"{UiHelpers.ShortMoney(l.TotalExpense, currency)} ({l.SharePercentage:0.0}%)",
                                (double)(l.SharePercentage / 100m),
                                BrandTheme.Warning,
                                $"Rev {UiHelpers.ShortMoney(l.SalesRevenue, currency)} · Fees {UiHelpers.ShortMoney(l.ProcessingFees, currency)}")).ToArray())
            ),
            padding: 14);

        var label = ReportPageChrome.PeriodLabel(period, customStart, customEnd);

        return ScrollView(
            VStack(12,
                ReportPageChrome.Header(
                    "Expense Analysis",
                    $"Categories, location comparison & processing fees · {label}",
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

                ReportPageChrome.LocationChips(locLookups, locationId, setLocationId),

                ReportPageChrome.SearchBar(searchText, "Search expense notes, reference or category…", val =>
                {
                    setSearchText(val);
                    _ = DebounceSearchAsync(val);
                }),

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(useCache: false))
                    : null,

                report is not null
                    ? ReportPageChrome.KpiGrid(_tier,
                        UiHelpers.KpiTile("Total Expenses", UiHelpers.ShortMoney(report.TotalExpenses, currency), $"{report.Items.Count} entries", BrandTheme.Danger, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Top Category", report.TopCategoryName ?? "—", $"{report.TopCategoryPercentage:0.0}% share", BrandTheme.Warning, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Top Location", report.TopLocationName ?? "—", $"{report.TopLocationPercentage:0.0}% share", BrandTheme.Info, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Card Fees", UiHelpers.ShortMoney(report.ProcessingFeesTotal, currency), "Payment processing", BrandTheme.Primary, _tier == LayoutTier.Phone))
                    : null,

                _tier == LayoutTier.Desktop
                    ? Grid("Auto", "*,*",
                        catBreakdownCard.VStart().GridColumn(0),
                        locComparisonCard.VStart().GridColumn(1)
                    ).ColumnSpacing(12)
                    : VStack(10, catBreakdownCard, locComparisonCard),

                VStack(6,
                    Label("Expense Entries")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(14)
                        .FontAttributes(FontAttributes.Bold),
                    ContentView(
                        new ShinyDataGrid<ExpenseReportItemDto>()
                            .ItemsSource(report?.Items ?? [])
                            .Columns($"report:expenses:{_tier}:{BrandTheme.IsDark}:{currency}", () =>
                            {
                                var cols = new List<DataGridColumn>
                                {
                                    new() { Title = "Category", Width = new GridLength(1.25, GridUnitType.Star), ValueGetter = x => ((ExpenseReportItemDto)x).CategoryName },
                                    new() { Title = "Notes", Width = new GridLength(1.6, GridUnitType.Star), ValueGetter = x => ((ExpenseReportItemDto)x).Notes }
                                };
                                if (_tier != LayoutTier.Phone)
                                {
                                    cols.Add(new() { Title = "Date", Width = new GridLength(0.9, GridUnitType.Star), ValueGetter = x => ((ExpenseReportItemDto)x).OccurredAt, TextFormatter = v => v is DateTimeOffset dt ? dt.LocalDateTime.ToString("dd MMM") : "—" });
                                    cols.Add(new() { Title = "Location", Width = new GridLength(1.0, GridUnitType.Star), ValueGetter = x => ((ExpenseReportItemDto)x).LocationName });
                                    cols.Add(new() { Title = "Method", Width = new GridLength(0.85, GridUnitType.Star), ValueGetter = x => ((ExpenseReportItemDto)x).Method.ToString() });
                                }
                                cols.Add(new() { Title = "Amount", Width = new GridLength(1.05, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((ExpenseReportItemDto)x).Amount, TextFormatter = v => v is decimal a ? UiHelpers.Money(a, currency) : "—" });
                                return cols;
                            })
                            .SortMode(DataGridSortMode.Single)
                            .FilterMode(DataGridFilterMode.Menu)
                            .Striped(true)
                            .Bordered(true)
                            .Dense(_tier == LayoutTier.Phone)
                            .IsLoading(loading)
                            .EmptyText("No expenses recorded in this period")
                    )
                    .HeightRequest(340)
                )
            )
            .Padding(0, 0, 0, 24)
        );
    }
}
