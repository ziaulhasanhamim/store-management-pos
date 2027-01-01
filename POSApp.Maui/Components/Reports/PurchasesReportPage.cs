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
using DataGridSelectionMode = Shiny.Maui.Controls.DataGrid.DataGridSelectionMode;
using DataGridSortMode = Shiny.Maui.Controls.DataGrid.DataGridSortMode;
using DataGridSummaryCell = Shiny.Maui.Controls.DataGrid.DataGridSummaryCell;
using DataGridSummaryRow = Shiny.Maui.Controls.DataGrid.DataGridSummaryRow;

namespace POSApp.Maui.Components.Reports;

public sealed partial class PurchasesReportPage : HookComponent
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

    public PurchasesReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public PurchasesReportPage OnBack(Action onBack)
    {
        _onBack = onBack;
        return this;
    }

    public override VisualNode Render()
    {

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var defaultRange = ReportPageChrome.ResolveDateRange("month");
        const int PageSize = ReportPageChrome.DefaultPageSize;

        string CacheKey(string p, DateOnly? s, DateOnly? e, int? loc, string q, int pg) =>
            $"reports:purchases:{p}:{s}:{e}:{loc}:{q}:{pg}";

        var (period, setPeriod) = UseState("month");
        var (startInput, setStartInput) = UseState(defaultRange.Start.ToString("yyyy-MM-dd"));
        var (endInput, setEndInput) = UseState(defaultRange.End.ToString("yyyy-MM-dd"));
        var (customStart, setCustomStart) = UseState<DateOnly?>(defaultRange.Start);
        var (customEnd, setCustomEnd) = UseState<DateOnly?>(defaultRange.End);
        var (dateError, setDateError) = UseState<string?>(null);

        var (locationId, setLocationId) = UseState<int?>(null);
        var (statusFilter, setStatusFilter) = UseState<string?>(null);
        var (sortFilter, setSortFilter) = UseState("date_desc");
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);
        var (page, setPage) = UseState(1);

        var (report, setReport) = UseState<ReportPage?>(_cache.Get<ReportPage>(CacheKey("month", null, null, null, "", 1)));
        var (loading, setLoading) = UseState(false);
        var (exporting, setExporting) = UseState(false);
        var (printing, setPrinting) = UseState(false);
        var (error, setError) = UseState<string?>(null);
        var (viewingReceiptId, setViewingReceiptId) = UseState<int?>(null);

        var mountedRef = UseRef(true);
        var ctsRef = UseRef<CancellationTokenSource?>(null);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);
        var printActiveRef = UseRef<Func<Task>>(() => Task.CompletedTask);

        async Task DebounceSearchAsync(string next)
        {
            var cts = RequestCancellation.Replace(searchCtsRef, out var token);
            if (await RequestCancellation.DelayAsync(220, token) && mountedRef.Current && !token.IsCancellationRequested)
            {
                setPage(1);
                setAppliedSearch(next.Trim());
            }
            RequestCancellation.ReleaseOwned(searchCtsRef, cts);
        }

        async Task LoadAsync(bool useCache = true)
        {
            var isCustom = period == "custom";
            var s = isCustom ? customStart : null;
            var e = isCustom ? customEnd : null;
            var key = CacheKey(period, s, e, locationId, appliedSearch, page);

            if (useCache && _cache.Get<ReportPage>(key) is { } cached)
            {
                setReport(cached);
            }

            var cts = RequestCancellation.Replace(ctsRef, out var token);
            setLoading(true);
            setError(null);
            var loadRes = await ResultTaskExtensions.TryAsync(async () =>
            {
                var data = await _reportsClient.GetPurchasesReportAsync(
                    period: isCustom ? null : period,
                    start: s,
                    end: e,
                    page: page,
                    pageSize: PageSize,
                    search: string.IsNullOrWhiteSpace(appliedSearch) ? null : appliedSearch,
                    locationId: locationId,
                    sort: sortFilter,
                    status: statusFilter,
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
        }, [period, customStart, customEnd, locationId, statusFilter, sortFilter, appliedSearch, page]);

        async Task PrintPdfAsync()
        {
            if (report is null || printing) return;
            setPrinting(true);
            try
            {
                var doc = new ReportPrintDocument(
                    Title: "Purchases & Receiving",
                    Subtitle: ReportPageChrome.PeriodLabel(period, customStart, customEnd),
                    FilterStrip: $"Status: {statusFilter ?? "All"} · Rows: {report.Rows.Count} of {report.Count}",
                    Kpis: [new("Total Purchases", UiHelpers.ShortMoney(report.Total, currency), $"{report.Count} receipts"), new("Paid", UiHelpers.ShortMoney(report.Paid, currency)), new("Due", UiHelpers.ShortMoney(Math.Max(0m, report.Total - report.Paid), currency))],
                    Headers: ["Receipt #", "Date", "Supplier", "Status", "Total", "Paid", "Due"],
                    Rows: report.Rows.Select(r => (IReadOnlyList<string>)
                    [
                        r.Number, r.At.LocalDateTime.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
                        r.Party, r.Total < 0m ? "Return" : r.Paid >= r.Total ? "Paid" : "Due",
                        UiHelpers.Money(r.Total, currency), UiHelpers.Money(r.Paid, currency), UiHelpers.Money(Math.Max(0m, r.Total - r.Paid), currency)
                    ]).ToList(),
                    RightAlign: [false, false, false, false, true, true, true],
                    Landscape: true);
                await ReportPageChrome.PrintPdfAsync(_printer, _cache, _brand, _toaster, doc, "PurchasesReport");
            }
            finally { setPrinting(false); }
        }

        printActiveRef.Current = PrintPdfAsync;

        UseEffect(() =>
        {
            mountedRef.Current = true;
            var reg = _printCoordinator.Register(() => printActiveRef.Current(), "Purchases Report");
            return () =>
            {
                mountedRef.Current = false;
                reg.Dispose();
                RequestCancellation.CancelSlot(ctsRef);
                RequestCancellation.CancelSlot(searchCtsRef);
            };
        }, []);

        if (viewingReceiptId is { } receiptId)
        {
            return new PurchaseReceiptPanel()
                .ReceiptId(receiptId)
                .Tier(_tier)
                .OnClose(() => setViewingReceiptId(null));
        }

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
            setPage(1);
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
                    kind: "receiving", format: format,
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
                if (_toaster is not null) await _toaster.InfoAsync("No purchase data loaded yet");
                return;
            }
            var due = Math.Max(0m, report.Total - report.Paid);
            var summary = $"{_brand.StoreName} · Purchases & Receiving ({ReportPageChrome.PeriodLabel(period, customStart, customEnd)})\n" +
                $"Receipts: {report.Count}\n" +
                $"Total: {UiHelpers.Money(report.Total, currency)}\n" +
                $"Paid: {UiHelpers.Money(report.Paid, currency)}\n" +
                $"Due: {UiHelpers.Money(due, currency)}";
            var shared = await _essentials.ShareTextAsync($"{_brand.StoreName} Purchases Report", summary);
            if (_toaster is not null) await _toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var label = ReportPageChrome.PeriodLabel(period, customStart, customEnd);
        var pageRows = report?.Rows ?? [];
        var pageTotalSum = pageRows.Sum(r => r.Total);
        var pagePaidSum = pageRows.Sum(r => r.Paid);

        return ScrollView(
            VStack(10,
                ReportPageChrome.Header(
                    "Purchases & Receiving",
                    $"Supplier bills & receipt drill-down · {label}",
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
                    setPage(1);
                    setPeriod(next);
                }),

                period == "custom"
                    ? ReportPageChrome.CustomDateBar(startInput, endInput, setStartInput, setEndInput, ApplyCustomDates, dateError, _tier)
                    : null,

                ReportPageChrome.LocationChips(report?.Locations ?? [], locationId, loc =>
                {
                    setPage(1);
                    setLocationId(loc);
                }),

                new ShinyFlexLayout([
                    UiHelpers.Chip("All Status", statusFilter is null, () => { setPage(1); setStatusFilter(null); }),
                    UiHelpers.Chip("Paid", statusFilter == "paid", () => { setPage(1); setStatusFilter("paid"); }),
                    UiHelpers.Chip("Due", statusFilter == "due", () => { setPage(1); setStatusFilter("due"); }),
                    UiHelpers.Chip("Return", statusFilter == "return", () => { setPage(1); setStatusFilter("return"); }),
                    UiHelpers.Chip("Newest", sortFilter == "date_desc", () => setSortFilter("date_desc")),
                    UiHelpers.Chip("Highest Total", sortFilter == "total_desc", () => setSortFilter("total_desc"))
                ]).Wrap(Microsoft.Maui.Layouts.FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(4),

                ReportPageChrome.SearchBar(searchText, "Search receipt #, supplier or invoice…", val =>
                {
                    setSearchText(val);
                    _ = DebounceSearchAsync(val);
                }),

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(useCache: false))
                    : null,

                report is not null
                    ? ReportPageChrome.KpiGrid(_tier,
                        UiHelpers.KpiTile("Total Purchases", UiHelpers.ShortMoney(report.Total, currency), $"{report.Count} receipts", BrandTheme.Info, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Paid", UiHelpers.ShortMoney(report.Paid, currency), "Settled to suppliers", BrandTheme.Success, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Due", UiHelpers.ShortMoney(Math.Max(0m, report.Total - report.Paid), currency), "Outstanding payable", BrandTheme.Warning, _tier == LayoutTier.Phone))
                    : null,

                new ShinyDataGrid<ReportRow>()
                    .ItemsSource(pageRows)
                    .Columns($"report:purchases:{_tier}:{BrandTheme.IsDark}:{currency}", () =>
                    {
                        var cols = new List<DataGridColumn>
                        {
                            new() { Title = "Receipt #", Width = new GridLength(1.2, GridUnitType.Star), ValueGetter = x => ((ReportRow)x).Number },
                            new() { Title = "Supplier", Width = new GridLength(1.6, GridUnitType.Star), ValueGetter = x => ((ReportRow)x).Party }
                        };
                        if (_tier != LayoutTier.Phone)
                        {
                            cols.Add(new()
                            {
                                Title = "Date",
                                Width = new GridLength(1.0, GridUnitType.Star),
                                ValueGetter = x => ((ReportRow)x).At,
                                TextFormatter = v => v is DateTimeOffset dt ? dt.LocalDateTime.ToString("dd MMM") : "—"
                            });
                        }
                        cols.Add(new()
                        {
                            Title = "Total",
                            Width = new GridLength(1.1, GridUnitType.Star),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x => ((ReportRow)x).Total,
                            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                        });
                        cols.Add(new()
                        {
                            Title = "Paid",
                            Width = new GridLength(1.1, GridUnitType.Star),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x => ((ReportRow)x).Paid,
                            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                        });
                        if (_tier != LayoutTier.Phone)
                        {
                            cols.Add(new()
                            {
                                Title = "Due",
                                Width = new GridLength(0.95, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => Math.Max(0m, ((ReportRow)x).Total - ((ReportRow)x).Paid),
                                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                            });
                            cols.Add(new()
                            {
                                Title = "Status",
                                Width = new GridLength(0.8, GridUnitType.Star),
                                ValueGetter = x =>
                                {
                                    var r = (ReportRow)x;
                                    return r.Total < 0m ? "Return" : r.Paid >= r.Total ? "Paid" : "Due";
                                }
                            });
                        }
                        return cols;
                    })
                    .SummaryRows(() =>
                    [
                        new DataGridSummaryRow
                        {
                            Cells =
                            {
                                new DataGridSummaryCell { Column = "Receipt #", Text = "Page Total", Bold = true },
                                new DataGridSummaryCell { Column = "Total", Text = UiHelpers.Money(pageTotalSum, currency), Bold = true, Alignment = DataGridCellAlignment.End },
                                new DataGridSummaryCell { Column = "Paid", Text = UiHelpers.Money(pagePaidSum, currency), Bold = true, Alignment = DataGridCellAlignment.End }
                            }
                        }
                    ])
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Menu)
                    .SelectionMode(DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(_tier == LayoutTier.Phone)
                    .HeightRequest(ReportPageChrome.EstimateDataGridHeight(pageRows.Count, dense: _tier == LayoutTier.Phone, hasSummary: true))
                    .IsLoading(loading)
                    .EmptyText("No purchases in this period")
                    .OnItemSelected(row =>
                    {
                        if (row is not null && row.Id > 0)
                        {
                            setViewingReceiptId(row.Id);
                        }
                    }),

                ReportPageChrome.PaginationFooter(page, report?.Count ?? 0, PageSize, setPage, loading)
            )
            .Padding(0, 0, 0, 16)
        );
    }
}
