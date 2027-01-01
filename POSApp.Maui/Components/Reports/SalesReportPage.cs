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

public sealed partial class SalesReportPage : HookComponent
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

    public SalesReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public SalesReportPage OnBack(Action onBack)
    {
        _onBack = onBack;
        return this;
    }

    public override VisualNode Render()
    {

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var canViewCost = _session.CurrentSession?.HasPermission("ViewCostPrice") == true;
        var defaultRange = ReportPageChrome.ResolveDateRange("month");
        const int PageSize = ReportPageChrome.DefaultPageSize;

        string CacheKey(string p, DateOnly? s, DateOnly? e, int? loc, string q, int pg) =>
            $"reports:sales:{p}:{s}:{e}:{loc}:{q}:{pg}";

        var (period, setPeriod) = UseState("month");
        var (startInput, setStartInput) = UseState(defaultRange.Start.ToString("yyyy-MM-dd"));
        var (endInput, setEndInput) = UseState(defaultRange.End.ToString("yyyy-MM-dd"));
        var (customStart, setCustomStart) = UseState<DateOnly?>(defaultRange.Start);
        var (customEnd, setCustomEnd) = UseState<DateOnly?>(defaultRange.End);
        var (dateError, setDateError) = UseState<string?>(null);

        var (locationId, setLocationId) = UseState<int?>(null);
        var (statusFilter, setStatusFilter) = UseState<string?>(null);
        var (methodFilter, setMethodFilter) = UseState<string?>(null);
        var (cashierFilter, setCashierFilter) = UseState(string.Empty);
        var (sortFilter, setSortFilter) = UseState("date_desc");
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);
        var (page, setPage) = UseState(1);

        var (report, setReport) = UseState<ReportPage?>(_cache.Get<ReportPage>(CacheKey("month", null, null, null, "", 1)));
        var (loading, setLoading) = UseState(false);
        var (exporting, setExporting) = UseState(false);
        var (printing, setPrinting) = UseState(false);
        var (error, setError) = UseState<string?>(null);
        var (viewingSaleId, setViewingSaleId) = UseState<int?>(null);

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
                var data = await _reportsClient.GetSalesReportAsync(
                    period: isCustom ? null : period,
                    start: s,
                    end: e,
                    page: page,
                    pageSize: PageSize,
                    search: string.IsNullOrWhiteSpace(appliedSearch) ? null : appliedSearch,
                    locationId: locationId,
                    sort: sortFilter,
                    cashier: string.IsNullOrWhiteSpace(cashierFilter) ? null : cashierFilter.Trim(),
                    paymentMethod: methodFilter,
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
        }, [period, customStart, customEnd, locationId, statusFilter, methodFilter, sortFilter, appliedSearch, page]);

        async Task PrintPdfAsync()
        {
            if (report is null || printing) return;
            setPrinting(true);
            try
            {
                var doc = new ReportPrintDocument(
                    Title: "Sales Report",
                    Subtitle: ReportPageChrome.PeriodLabel(period, customStart, customEnd),
                    FilterStrip: $"Status: {statusFilter ?? "All"} · Method: {methodFilter ?? "All"} · Rows: {report.Rows.Count} of {report.Count}",
                    Kpis: [new("Total Sales", UiHelpers.ShortMoney(report.Total, currency), $"{report.Count} receipts"), new("Paid", UiHelpers.ShortMoney(report.Paid, currency)), new("Due", UiHelpers.ShortMoney(Math.Max(0m, report.Total - report.Paid), currency))],
                    Headers: ["Receipt #", "Date", "Customer", "Status", "Total", "Paid", "Due"],
                    Rows: report.Rows.Select(r => (IReadOnlyList<string>)
                    [
                        r.Number, r.At.LocalDateTime.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
                        r.Party, r.Paid >= r.Total ? "Paid" : "Due",
                        UiHelpers.Money(r.Total, currency), UiHelpers.Money(r.Paid, currency), UiHelpers.Money(Math.Max(0m, r.Total - r.Paid), currency)
                    ]).ToList(),
                    RightAlign: [false, false, false, false, true, true, true],
                    Landscape: true);
                await ReportPageChrome.PrintPdfAsync(_printer, _cache, _brand, _toaster, doc, "SalesReport");
            }
            finally { setPrinting(false); }
        }

        printActiveRef.Current = PrintPdfAsync;

        UseEffect(() =>
        {
            mountedRef.Current = true;
            var reg = _printCoordinator.Register(() => printActiveRef.Current(), "Sales Report");
            return () =>
            {
                mountedRef.Current = false;
                reg.Dispose();
                RequestCancellation.CancelSlot(ctsRef);
                RequestCancellation.CancelSlot(searchCtsRef);
            };
        }, []);

        if (viewingSaleId is { } saleId)
        {
            return new SaleBillPanel()
                .Tier(_tier)
                .SaleId(saleId)
                .OnClose(() => setViewingSaleId(null))
                .OnVoided(_voided =>
                {
                    setViewingSaleId(null);
                    _ = LoadAsync(useCache: false);
                });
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
                    kind: "sales", format: format,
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
                if (_toaster is not null) await _toaster.InfoAsync("No sales data loaded yet");
                return;
            }
            var summary = $"{_brand.StoreName} · Sales Report ({ReportPageChrome.PeriodLabel(period, customStart, customEnd)})\n" +
                $"Receipts: {report.Count}\n" +
                $"Total: {UiHelpers.Money(report.Total, currency)}\n" +
                $"Paid: {UiHelpers.Money(report.Paid, currency)}";
            if (canViewCost && report.CanViewCosts && report.Profit is { } profit)
            {
                summary += $"\nProfit: {UiHelpers.Money(profit, currency)}";
            }
            var shared = await _essentials.ShareTextAsync($"{_brand.StoreName} Sales Report", summary);
            if (_toaster is not null) await _toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var showProfit = canViewCost && report?.CanViewCosts == true && report.Profit.HasValue;
        var label = ReportPageChrome.PeriodLabel(period, customStart, customEnd);
        var pageRows = report?.Rows ?? [];
        var pageTotalSum = pageRows.Sum(r => r.Total);
        var pagePaidSum = pageRows.Sum(r => r.Paid);

        return ScrollView(
            VStack(10,
                ReportPageChrome.Header(
                    "Sales Report",
                    $"Receipts, collections & gross profit · {label}",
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
                    UiHelpers.Chip("Voided", statusFilter == "voided", () => { setPage(1); setStatusFilter("voided"); }),
                    UiHelpers.Chip("All Methods", methodFilter is null, () => { setPage(1); setMethodFilter(null); }),
                    UiHelpers.Chip("Cash", methodFilter == "Cash", () => { setPage(1); setMethodFilter("Cash"); }),
                    UiHelpers.Chip("Card", methodFilter == "Card", () => { setPage(1); setMethodFilter("Card"); }),
                    UiHelpers.Chip("Wallet", methodFilter == "MobileWallet", () => { setPage(1); setMethodFilter("MobileWallet"); }),
                    UiHelpers.Chip("Bank", methodFilter == "BankTransfer", () => { setPage(1); setMethodFilter("BankTransfer"); }),
                    UiHelpers.Chip("Newest", sortFilter == "date_desc", () => setSortFilter("date_desc")),
                    UiHelpers.Chip("Highest Total", sortFilter == "total_desc", () => setSortFilter("total_desc"))
                ]).Wrap(Microsoft.Maui.Layouts.FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(4),

                new ShinyTextEntry()
                    .Placeholder("Filter cashier username (optional)…")
                    .Text(cashierFilter)
                    .OnTextChanged((_, e) => setCashierFilter(e.NewTextValue ?? string.Empty))
                    .HeightRequest(40),

                ReportPageChrome.SearchBar(searchText, "Search receipt #, customer or item…", val =>
                {
                    setSearchText(val);
                    _ = DebounceSearchAsync(val);
                }),

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(useCache: false))
                    : null,

                report is not null
                    ? ReportPageChrome.KpiGrid(_tier,
                        UiHelpers.KpiTile("Total Sales", UiHelpers.ShortMoney(report.Total, currency), $"{report.Count} receipts", BrandTheme.Primary, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Paid", UiHelpers.ShortMoney(report.Paid, currency), $"{report.Range.Start:MMM d} – {report.Range.End:MMM d}", BrandTheme.Success, _tier == LayoutTier.Phone),
                        showProfit
                            ? UiHelpers.KpiTile("Gross Profit", UiHelpers.ShortMoney(report!.Profit!.Value, currency), report.Cost.HasValue ? $"Cost {UiHelpers.ShortMoney(report.Cost.Value, currency)}" : "After COGS", BrandTheme.Info, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Due", UiHelpers.ShortMoney(Math.Max(0m, report.Total - report.Paid), currency), "Unpaid balance", BrandTheme.Warning, _tier == LayoutTier.Phone))
                    : null,

                new ShinyDataGrid<ReportRow>()
                    .ItemsSource(pageRows)
                    .Columns($"report:sales:{_tier}:{BrandTheme.IsDark}:{currency}:{canViewCost && report?.CanViewCosts == true}", () =>
                    {
                        var cols = new List<DataGridColumn>
                        {
                            new() { Title = "Receipt #", Width = new GridLength(1.2, GridUnitType.Star), ValueGetter = x => ((ReportRow)x).Number },
                            new() { Title = "Customer", Width = new GridLength(1.5, GridUnitType.Star), ValueGetter = x => ((ReportRow)x).Party }
                        };
                        if (_tier != LayoutTier.Phone)
                        {
                            cols.Add(new()
                            {
                                Title = "Date",
                                Width = new GridLength(1.0, GridUnitType.Star),
                                ValueGetter = x => ((ReportRow)x).At,
                                TextFormatter = v => v is DateTimeOffset dt ? dt.LocalDateTime.ToString("dd MMM") : v?.ToString() ?? "—"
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
                        if (_tier != LayoutTier.Phone && canViewCost && report?.CanViewCosts == true)
                        {
                            cols.Add(new()
                            {
                                Title = "Profit",
                                Width = new GridLength(1.0, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((ReportRow)x).Profit,
                                TextFormatter = v => v is decimal p ? UiHelpers.Money(p, currency) : "—"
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
                    .EmptyText("No sales in this period")
                    .OnItemSelected(row =>
                    {
                        if (row is not null && row.Id > 0)
                        {
                            setViewingSaleId(row.Id);
                        }
                    }),

                ReportPageChrome.PaginationFooter(page, report?.Count ?? 0, PageSize, setPage, loading)
            )
            .Padding(0, 0, 0, 16)
        );
    }
}
