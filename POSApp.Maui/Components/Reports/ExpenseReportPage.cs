using MauiReactor;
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

public sealed partial class ExpenseReportPage : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IReportsClient _reportsClient;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] NativePrintService _printer;
    [Inject] PrintCoordinator _printCoordinator;
    [Inject] IToaster? _toaster;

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

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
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

        var (report, setReport) = UseState<ExpenseReportDto?>(_cache.Get<ExpenseReportDto>(CacheKey("month", null, null, null, "")));
        var (loading, setLoading) = UseState(false);
        var (exporting, setExporting) = UseState(false);
        var (printing, setPrinting) = UseState(false);
        var (entriesPage, setEntriesPage) = UseState(1);
        var (error, setError) = UseState<string?>(null);

        var mountedRef = UseRef(true);
        var ctsRef = UseRef<CancellationTokenSource?>(null);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);
        var printActiveRef = UseRef<Func<Task>>(() => Task.CompletedTask);

        async Task DebounceSearchAsync(string next)
        {
            var cts = RequestCancellation.Replace(searchCtsRef, out var token);
            if (await RequestCancellation.DelayAsync(220, token) && mountedRef.Current && !token.IsCancellationRequested)
            {
                setAppliedSearch(next.Trim());
            }
            RequestCancellation.ReleaseOwned(searchCtsRef, cts);
        }

        async Task LoadAsync(bool useCache = true)
        {
            var isCustom = period == "custom";
            var s = isCustom ? customStart : null;
            var e = isCustom ? customEnd : null;
            var key = CacheKey(period, s, e, locationId, appliedSearch);

            if (useCache && _cache.Get<ExpenseReportDto>(key) is { } cached)
            {
                setReport(cached);
            }

            var cts = RequestCancellation.Replace(ctsRef, out var token);
            setLoading(true);
            setError(null);
            var loadRes = await ResultTaskExtensions.TryAsync(async () =>
            {
                var data = await _reportsClient.GetExpensesReportAsync(
                    period: isCustom ? null : period,
                    start: s,
                    end: e,
                    locationId: locationId,
                    search: string.IsNullOrWhiteSpace(appliedSearch) ? null : appliedSearch,
                    ct: CancellationToken.None);
                if (mountedRef.Current && !token.IsCancellationRequested)
                {
                    _cache.Set(key, data);
                    setReport(data);
                }
            }, token);
            if (mountedRef.Current && !token.IsCancellationRequested)
            {
                if (loadRes.IsFailure && !loadRes.IsCanceled()) setError(loadRes.UserMessage());
                setLoading(false);
            }
            RequestCancellation.ReleaseOwned(ctsRef, cts);
        }

        UseEffect(() =>
        {
            _ = LoadAsync();
        }, [period, customStart, customEnd, locationId, appliedSearch]);

        async Task PrintPdfAsync()
        {
            if (report is null || printing) return;
            setPrinting(true);
            try
            {
                var doc = new ReportPrintDocument(
                    Title: "Expense Analysis",
                    Subtitle: ReportPageChrome.PeriodLabel(period, customStart, customEnd),
                    FilterStrip: $"Location: {(locationId.HasValue ? report.Locations.FirstOrDefault(l => l.LocationId == locationId)?.LocationName ?? $"#{locationId}" : "All")} · Search: {(string.IsNullOrWhiteSpace(appliedSearch) ? "None" : appliedSearch)}",
                    Kpis:
                    [
                        new("Total Expenses", UiHelpers.ShortMoney(report.TotalExpenses, currency), $"{report.Items.Count} entries"),
                        new("Top Category", report.TopCategoryName ?? "—", $"{report.TopCategoryPercentage:0.0}%"),
                        new("Top Location", report.TopLocationName ?? "—", $"{report.TopLocationPercentage:0.0}%"),
                        new("Card Fees", UiHelpers.ShortMoney(report.ProcessingFeesTotal, currency))
                    ],
                    Headers: ["Category", "Date", "Location", "Method", "Notes", "Amount"],
                    Rows: report.Items.Select(x => (IReadOnlyList<string>)
                    [
                        x.CategoryName,
                        x.OccurredAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
                        x.LocationName,
                        x.Method.ToString(),
                        x.Notes ?? "",
                        UiHelpers.Money(x.Amount, currency)
                    ]).ToList(),
                    RightAlign: [false, false, false, false, false, true],
                    Landscape: true);
                await ReportPageChrome.PrintPdfAsync(_printer, _cache, _brand, _toaster, doc, "ExpenseAnalysis");
            }
            finally
            {
                setPrinting(false);
            }
        }

        printActiveRef.Current = PrintPdfAsync;

        UseEffect(() =>
        {
            mountedRef.Current = true;
            var reg = _printCoordinator.Register(() => printActiveRef.Current(), "Expense Analysis Report");
            return () =>
            {
                mountedRef.Current = false;
                reg.Dispose();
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
            setExporting(true);
            try
            {
                DateOnly? s = null, e = null;
                if (period == "custom") (s, e) = ReportPageChrome.ResolveDateRange("custom", customStart, customEnd);
                await ReportPageChrome.ExportAsync(
                    _reportsClient, _essentials, _toaster,
                    kind: "expenses", format: format,
                    period: period, start: s, end: e,
                    locationId: locationId, search: appliedSearch);
            }
            finally
            {
                setExporting(false);
            }
        }

        async Task ShareAsync()
        {
            if (report is null)
            {
                if (_toaster is not null) await _toaster.InfoAsync("No expense data loaded yet");
                return;
            }
            var summary = $"{_brand.StoreName} · Expense Analysis ({ReportPageChrome.PeriodLabel(period, customStart, customEnd)})\n" +
                $"Total Expenses: {UiHelpers.Money(report.TotalExpenses, currency)}\n" +
                $"Processing Fees: {UiHelpers.Money(report.ProcessingFeesTotal, currency)}\n" +
                $"Top Category: {report.TopCategoryName ?? "—"} ({report.TopCategoryPercentage:0.0}%)\n" +
                $"Top Location: {report.TopLocationName ?? "—"} ({report.TopLocationPercentage:0.0}%)";
            var shared = await _essentials.ShareTextAsync($"{_brand.StoreName} Expense Analysis", summary);
            if (_toaster is not null) await _toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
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
                    : VStack(10,
                        new SkiaDonutChart(
                            report!.Categories
                                .OrderByDescending(c => c.TotalAmount)
                                .Take(7)
                                .Select(c => new SkiaChartDatum(c.CategoryName, (double)c.TotalAmount))
                                .ToArray(),
                            height: 190,
                            centerLabel: "Total",
                            centerValue: UiHelpers.ShortMoney(report.TotalExpenses, currency)),
                        VStack(8,
                            report!.Categories.Select(c =>
                                ReportPageChrome.HorizontalBarRow(
                                    c.CategoryName,
                                    $"{UiHelpers.ShortMoney(c.TotalAmount, currency)} · {c.SharePercentage:0.0}%",
                                    (double)(c.SharePercentage / 100m),
                                    BrandTheme.Danger)).ToArray()))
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
                        {
                            var netImpact = l.SalesRevenue - l.TotalExpense - l.ProcessingFees;
                            return ReportPageChrome.HorizontalBarRow(
                                l.LocationName,
                                $"{UiHelpers.ShortMoney(l.TotalExpense, currency)} ({l.SharePercentage:0.0}%)",
                                (double)(l.SharePercentage / 100m),
                                BrandTheme.Warning,
                                $"Rev {UiHelpers.ShortMoney(l.SalesRevenue, currency)} · Fees {UiHelpers.ShortMoney(l.ProcessingFees, currency)} · Net Impact {UiHelpers.ShortMoney(netImpact, currency)}");
                        }).ToArray())
            ),
            padding: 14);

        var label = ReportPageChrome.PeriodLabel(period, customStart, customEnd);
        var (viewTab, setViewTab) = UseState("overview");
        var pagedItems = (report?.Items ?? [])
            .Skip((entriesPage - 1) * ReportPageChrome.DefaultPageSize)
            .Take(ReportPageChrome.DefaultPageSize)
            .ToList();

        return ScrollView(
            VStack(10,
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

                ReportPageChrome.LocationChips(locLookups, locationId, setLocationId),

                ReportPageChrome.SearchBar(searchText, "Search expense notes, reference or category…", val =>
                {
                    setSearchText(val);
                    _ = DebounceSearchAsync(val);
                }),

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(useCache: false))
                    : null,

                UiHelpers.SegmentedTabs(
                    [("overview", "Overview"), ("entries", $"Entries ({report?.Items.Count ?? 0})")],
                    viewTab,
                    setViewTab),

                viewTab == "entries"
                    ? VStack(10,
                        new ShinyDataGrid<ExpenseReportItemDto>()
                            .ItemsSource(pagedItems)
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
                            .HeightRequest(ReportPageChrome.EstimateDataGridHeight(pagedItems.Count, dense: _tier == LayoutTier.Phone))
                            .IsLoading(loading)
                            .EmptyText("No expenses recorded in this period"),
                        ReportPageChrome.PaginationFooter(entriesPage, report?.Items.Count ?? 0, ReportPageChrome.DefaultPageSize, setEntriesPage, loading))
                    : VStack(12,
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
                            : VStack(10, catBreakdownCard, locComparisonCard)
                    )
            )
            .Padding(0, 0, 0, 16)
        );
    }
}
