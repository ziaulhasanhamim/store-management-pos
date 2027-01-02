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
        var (supplierId, setSupplierId) = UseState<int?>(null);
        var (categoryId, setCategoryId) = UseState<int?>(null);
        var (statusFilter, setStatusFilter) = UseState<string?>(null);
        var (methodFilter, setMethodFilter) = UseState<string?>(null);
        var (cashierFilter, setCashierFilter) = UseState(string.Empty);
        var (sortFilter, setSortFilter) = UseState("date-desc");
        var (filtersOpen, setFiltersOpen) = UseState(false);
        var (showExportCols, setShowExportCols) = UseState(false);
        var (exportColumns, setExportColumns) = UseState<HashSet<string>>([]);
        var (expandedRow, setExpandedRow) = UseState<ReportRow?>(null);
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);
        var (page, setPage) = UseState(1);

        string[] exportAllCols = ["Sale ID", "Receipt", "Customer", "Date", "Sales", "Paid", "Due", "Cost", "Profit"];
        SortOption[] sortOptions = canViewCost
            ? [new("date", "Date", true), new("id", "ID"), new("party", "Customer"), new("total", "Total", true), new("paid", "Paid", true), new("due", "Due", true), new("cost", "Cost", true), new("profit", "Profit", true)]
            : [new("date", "Date", true), new("id", "ID"), new("party", "Customer"), new("total", "Total", true), new("paid", "Paid", true), new("due", "Due", true)];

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
                    supplierId: supplierId,
                    categoryId: categoryId,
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
        }, [period, customStart, customEnd, locationId, supplierId, categoryId, statusFilter, methodFilter, sortFilter, appliedSearch, page]);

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
                    locationId: locationId, supplierId: supplierId, categoryId: categoryId,
                    search: appliedSearch, sort: sortFilter,
                    columns: exportColumns.Count > 0 ? exportColumns.ToList() : null);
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

        var (curSortKey, curSortDesc) = ReportPageChrome.ParseSort(sortFilter);
        var activeFilterCount =
            (locationId.HasValue ? 1 : 0)
            + (supplierId.HasValue ? 1 : 0)
            + (categoryId.HasValue ? 1 : 0)
            + (statusFilter is not null ? 1 : 0)
            + (methodFilter is not null ? 1 : 0)
            + (!string.IsNullOrWhiteSpace(cashierFilter) ? 1 : 0);

        var body = ScrollView(
            VStack(10,
                ReportPageChrome.Header(
                    "Sales Report",
                    $"Receipts, collections & gross profit · {label}",
                    () => _onBack?.Invoke(),
                    () => LoadAsync(useCache: false),
                    ShareAsync,
                    loading,
                    onExportCsv: () => { setShowExportCols(!showExportCols); return Task.CompletedTask; },
                    onExportJson: () => ExportAsync("json"),
                    exporting: exporting,
                    tier: _tier,
                    onPrintPdf: PrintPdfAsync,
                    printing: printing),

                showExportCols
                    ? ReportPageChrome.ExportColumnsPanel(
                        "Export CSV / JSON · Choose Columns",
                        exportAllCols,
                        exportColumns,
                        setExportColumns,
                        () => ExportAsync("csv"),
                        () => ExportAsync("json"),
                        exporting)
                    : null,

                ReportPageChrome.PeriodBar(period, next =>
                {
                    setDateError(null);
                    setPage(1);
                    setPeriod(next);
                }),

                period == "custom"
                    ? ReportPageChrome.CustomDateBar(startInput, endInput, setStartInput, setEndInput, ApplyCustomDates, dateError, _tier)
                    : null,

                new ServerTableToolbar()
                    .Tier(_tier)
                    .SearchText(searchText)
                    .SearchPlaceholder("Search receipt #, customer or item…")
                    .OnSearchChanged(val =>
                    {
                        setSearchText(val);
                        _ = DebounceSearchAsync(val);
                    })
                    .SortOptions(sortOptions)
                    .SortKey(curSortKey)
                    .SortDescending(curSortDesc)
                    .OnSortChanged((k, desc) =>
                    {
                        setPage(1);
                        setSortFilter(ReportPageChrome.BuildSort(k, desc));
                    })
                    .ShowFiltersButton(true)
                    .FiltersOpen(filtersOpen)
                    .ActiveFilterCount(activeFilterCount)
                    .OnToggleFilters(() => setFiltersOpen(!filtersOpen))
                    .OnClear(() =>
                    {
                        setSearchText(string.Empty);
                        setAppliedSearch(string.Empty);
                        setLocationId(null);
                        setSupplierId(null);
                        setCategoryId(null);
                        setStatusFilter(null);
                        setMethodFilter(null);
                        setCashierFilter(string.Empty);
                        setSortFilter("date-desc");
                        setPage(1);
                    }),

                filtersOpen
                    ? UiHelpers.Card(
                        VStack(8,
                            Grid(_tier == LayoutTier.Phone ? "Auto,Auto,Auto" : "Auto", _tier == LayoutTier.Phone ? "*" : "*,*,*",
                                new LocationPicker()
                                    .Label("Location")
                                    .Items(report?.Locations ?? [])
                                    .SelectedId(locationId)
                                    .AllLabel("All Locations")
                                    .AllowClear()
                                    .Compact()
                                    .OnSelectedId(loc => { setPage(1); setLocationId(loc); })
                                    .GridRow(0).GridColumn(0),
                                new SupplierPicker()
                                    .Label("Supplier")
                                    .Items((report?.Suppliers ?? []).Select(s => new SupplierOption(s.Id, s.Name, 0m)).ToList())
                                    .SelectedId(supplierId)
                                    .AllLabel("All Suppliers")
                                    .AllowClear()
                                    .Compact()
                                    .OnSelectedId(sup => { setPage(1); setSupplierId(sup); })
                                    .GridRow(_tier == LayoutTier.Phone ? 1 : 0).GridColumn(_tier == LayoutTier.Phone ? 0 : 1),
                                new CategoryPicker()
                                    .Label("Category")
                                    .Items((report?.Categories ?? []).Select(c => new ProductCategoryRow(c.Id, c.Name, null, 0)).ToList())
                                    .SelectedId(categoryId)
                                    .AllLabel("All Categories")
                                    .AllowClear()
                                    .Compact()
                                    .OnSelectedId(cat => { setPage(1); setCategoryId(cat); })
                                    .GridRow(_tier == LayoutTier.Phone ? 2 : 0).GridColumn(_tier == LayoutTier.Phone ? 0 : 2)
                            ).ColumnSpacing(8).RowSpacing(6),
                            new ShinyFlexLayout([
                                UiHelpers.Chip("All Status", statusFilter is null, () => { setPage(1); setStatusFilter(null); }),
                                UiHelpers.Chip("Paid", statusFilter == "paid", () => { setPage(1); setStatusFilter("paid"); }),
                                UiHelpers.Chip("Due", statusFilter == "due", () => { setPage(1); setStatusFilter("due"); }),
                                UiHelpers.Chip("Voided", statusFilter == "voided", () => { setPage(1); setStatusFilter("voided"); }),
                                UiHelpers.Chip("All Methods", methodFilter is null, () => { setPage(1); setMethodFilter(null); }),
                                UiHelpers.Chip("Cash", methodFilter == "Cash", () => { setPage(1); setMethodFilter("Cash"); }),
                                UiHelpers.Chip("Card", methodFilter == "Card", () => { setPage(1); setMethodFilter("Card"); }),
                                UiHelpers.Chip("Wallet", methodFilter == "MobileWallet", () => { setPage(1); setMethodFilter("MobileWallet"); }),
                                UiHelpers.Chip("Bank", methodFilter == "BankTransfer", () => { setPage(1); setMethodFilter("BankTransfer"); })
                            ]).Wrap(Microsoft.Maui.Layouts.FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(4),
                            new ShinyTextEntry()
                                .Placeholder("Filter cashier username (optional)…")
                                .Text(cashierFilter)
                                .OnTextChanged((_, e) => setCashierFilter(e.NewTextValue ?? string.Empty))
                                .HeightRequest(38)
                        ),
                        padding: 12)
                    : null,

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
                            new() { Title = "ID", Width = new GridLength(68, GridUnitType.Absolute), Alignment = DataGridCellAlignment.Center, ValueGetter = x => $"#{((ReportRow)x).Id}" },
                            new() { Title = "Receipt #", Width = new GridLength(132, GridUnitType.Absolute), ValueGetter = x => ((ReportRow)x).Number },
                            new() { Title = "Customer", Width = new GridLength(195, GridUnitType.Absolute), Wrap = true, ValueGetter = x => ((ReportRow)x).Party },
                            new()
                            {
                                Title = "Date",
                                Width = new GridLength(108, GridUnitType.Absolute),
                                ValueGetter = x => ((ReportRow)x).At,
                                TextFormatter = v => v is DateTimeOffset dt ? dt.LocalDateTime.ToString("dd MMM HH:mm") : v?.ToString() ?? "—"
                            },
                            new()
                            {
                                Title = "Items",
                                Width = new GridLength(112, GridUnitType.Absolute),
                                Alignment = DataGridCellAlignment.Center,
                                ValueGetter = x => ((ReportRow)x).Items.Count,
                                TextFormatter = v => v is int cnt && cnt > 0 ? $"View {cnt} item{(cnt == 1 ? "" : "s")}" : "View bill"
                            },
                            new()
                            {
                                Title = "Total",
                                Width = new GridLength(115, GridUnitType.Absolute),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((ReportRow)x).Total,
                                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                            },
                            new()
                            {
                                Title = "Paid",
                                Width = new GridLength(115, GridUnitType.Absolute),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((ReportRow)x).Paid,
                                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                            },
                            new()
                            {
                                Title = "Due",
                                Width = new GridLength(108, GridUnitType.Absolute),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => Math.Max(0m, ((ReportRow)x).Total - ((ReportRow)x).Paid),
                                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                            },
                            new()
                            {
                                Title = "Status",
                                Width = new GridLength(86, GridUnitType.Absolute),
                                ValueGetter = x =>
                                {
                                    var r = (ReportRow)x;
                                    return r.Total < 0m ? "Return" : r.Paid >= r.Total ? "Paid" : "Due";
                                }
                            }
                        };
                        if (canViewCost && report?.CanViewCosts == true)
                        {
                            cols.Add(new()
                            {
                                Title = "Profit",
                                Width = new GridLength(112, GridUnitType.Absolute),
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
                    .RowHeight(54)
                    .ServerPaginated()
                    .HorizontalScroll(true)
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
                            if (row.Items.Count > 0) setExpandedRow(row);
                            else setViewingSaleId(row.Id);
                        }
                    }),

                ReportPageChrome.PaginationFooter(page, report?.Count ?? 0, PageSize, setPage, loading)
            )
            .Padding(0, 0, 0, 16)
        );

        if (expandedRow is { } exp)
        {
            var modalItems = exp.Items.Select(it =>
            {
                var meta = $"#{it.ProductId}{(string.IsNullOrWhiteSpace(it.Barcode) ? "" : $" · {it.Barcode}")} · {it.Quantity:0.##} {it.Unit} @ {UiHelpers.Money(it.UnitPrice, currency)}";
                var rightBottom = canViewCost && it.Profit.HasValue ? $"Profit {UiHelpers.Money(it.Profit.Value, currency)}" : null;
                return (it.Name, meta, UiHelpers.Money(it.Total, currency), rightBottom);
            }).ToList();

            return Grid("*", "*",
                body,
                ReportPageChrome.RowItemsModal(
                    $"Receipt #{exp.Number} · {exp.Items.Count} item(s)",
                    $"{exp.Party} · {exp.At.LocalDateTime:dd MMM yyyy HH:mm} · Total {UiHelpers.Money(exp.Total, currency)}",
                    modalItems,
                    onClose: () => setExpandedRow(null),
                    primaryActionText: "Open Full Bill",
                    onPrimaryAction: () =>
                    {
                        var id = exp.Id;
                        setExpandedRow(null);
                        setViewingSaleId(id);
                    })
            );
        }

        return body;
    }
}
