using MauiReactor;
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
using DataGridSummaryCell = Shiny.Maui.Controls.DataGrid.DataGridSummaryCell;
using DataGridSummaryRow = Shiny.Maui.Controls.DataGrid.DataGridSummaryRow;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;

namespace POSApp.Maui.Components.Reports;

public sealed partial class StockLossReportView : HookComponent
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

    public StockLossReportView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public StockLossReportView OnBack(Action onBack)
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

        string CacheKey(string p, DateOnly? s, DateOnly? e, int? loc, string? rsn, int? cat, int? sup, string q, int pg) =>
            $"reports:loss:{p}:{s}:{e}:{loc}:{rsn}:{cat}:{sup}:{q}:{pg}";

        var (period, setPeriod) = UseState("month");
        var (startInput, setStartInput) = UseState(defaultRange.Start.ToString("yyyy-MM-dd"));
        var (endInput, setEndInput) = UseState(defaultRange.End.ToString("yyyy-MM-dd"));
        var (customStart, setCustomStart) = UseState<DateOnly?>(defaultRange.Start);
        var (customEnd, setCustomEnd) = UseState<DateOnly?>(defaultRange.End);
        var (dateError, setDateError) = UseState<string?>(null);

        var (locationId, setLocationId) = UseState<int?>(null);
        var (reasonFilter, setReasonFilter) = UseState<string?>(null);
        var (categoryId, setCategoryId) = UseState<int?>(null);
        var (supplierId, setSupplierId) = UseState<int?>(null);
        var (sortFilter, setSortFilter) = UseState("date-desc");
        var (filtersOpen, setFiltersOpen) = UseState(false);
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);
        var (page, setPage) = UseState(1);

        SortOption[] sortOptions =
        [
            new("date", "Date", true),
            new("id", "ID"),
            new("quantity", "Quantity", true),
            new("value", "Loss Value", true)
        ];

        var (report, setReport) = UseState<StockLossReportPage?>(_cache.Get<StockLossReportPage>(CacheKey("month", null, null, null, null, null, null, "", 1)));
        var (loading, setLoading) = UseState(false);
        var (exporting, setExporting) = UseState(false);
        var (printing, setPrinting) = UseState(false);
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
            var key = CacheKey(period, s, e, locationId, reasonFilter, categoryId, supplierId, appliedSearch, page);

            if (useCache && _cache.Get<StockLossReportPage>(key) is { } cached)
            {
                setReport(cached);
            }

            var cts = RequestCancellation.Replace(ctsRef, out var token);
            setLoading(true);
            setError(null);
            var loadRes = await ResultTaskExtensions.TryAsync(async () =>
            {
                var data = await _reportsClient.GetStockLossReportAsync(
                    period: isCustom ? null : period,
                    start: s,
                    end: e,
                    locationId: locationId,
                    reason: reasonFilter,
                    categoryId: categoryId,
                    supplierId: supplierId,
                    search: string.IsNullOrWhiteSpace(appliedSearch) ? null : appliedSearch,
                    page: page,
                    pageSize: PageSize,
                    ct: CancellationToken.None,
                    sort: sortFilter);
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
        }, [period, customStart, customEnd, locationId, reasonFilter, categoryId, supplierId, sortFilter, appliedSearch, page]);

        async Task PrintPdfAsync()
        {
            if (report is null || printing) return;
            setPrinting(true);
            try
            {
                var rows = report.Rows.Select(x => (IReadOnlyList<string>)
                [
                    x.OccurredAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
                    x.ProductName, x.LocationName, x.Reason, $"{x.Quantity:0.##} {x.Unit}",
                    canViewCost ? UiHelpers.Money(x.UnitCost, currency) : "—",
                    canViewCost ? UiHelpers.Money(x.TotalLoss, currency) : "—",
                    x.Notes ?? ""
                ]).ToList();
                var doc = new ReportPrintDocument(
                    Title: "Stock Loss & Waste",
                    Subtitle: ReportPageChrome.PeriodLabel(period, customStart, customEnd),
                    FilterStrip: $"Reason: {reasonFilter ?? "All"} · Events: {report.Pagination?.Total ?? report.Rows.Count}",
                    Kpis: [new("Loss Value", canViewCost ? UiHelpers.ShortMoney(report.TotalFinancialLoss, currency) : "Restricted"), new("Units Lost", $"{report.TotalQuantity:0.##}"), new("Reasons", $"{report.Reasons.Count}")],
                    Headers: ["Date & Time", "Product", "Location", "Reason", "Qty", "Unit Cost", "Total Loss", "Notes"],
                    Rows: rows,
                    RightAlign: [false, false, false, false, true, true, true, false],
                    Landscape: true);
                await ReportPageChrome.PrintPdfAsync(_printer, _cache, _brand, _toaster, doc, "StockLoss");
            }
            finally { setPrinting(false); }
        }

        printActiveRef.Current = PrintPdfAsync;

        UseEffect(() =>
        {
            mountedRef.Current = true;
            var reg = _printCoordinator.Register(() => printActiveRef.Current(), "Stock Loss Report");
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
                    kind: "stock-loss", format: format,
                    period: period, start: s, end: e,
                    locationId: locationId, categoryId: categoryId, supplierId: supplierId, reason: reasonFilter, search: appliedSearch, sort: sortFilter);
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
                if (_toaster is not null) await _toaster.InfoAsync("No stock loss data loaded yet");
                return;
            }
            var totalEvents = report.Pagination?.Total ?? report.Rows.Count;
            var summary = $"{_brand.StoreName} · Stock Loss & Waste ({ReportPageChrome.PeriodLabel(period, customStart, customEnd)})\n" +
                $"Events: {totalEvents}\n" +
                $"Units Lost: {report.TotalQuantity:0.##}" +
                (canViewCost ? $"\nFinancial Loss: {UiHelpers.Money(report.TotalFinancialLoss, currency)}" : "");
            var shared = await _essentials.ShareTextAsync($"{_brand.StoreName} Stock Loss Report", summary);
            if (_toaster is not null) await _toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var totalRows = report?.Pagination?.Total ?? report?.Rows.Count ?? 0;
        var label = ReportPageChrome.PeriodLabel(period, customStart, customEnd);
        var pageRows = report?.Rows ?? [];
        var pageQtySum = pageRows.Sum(r => r.Quantity);
        var pageLossSum = pageRows.Sum(r => r.TotalLoss);
        var (curSortKey, curSortDesc) = ReportPageChrome.ParseSort(sortFilter);
        var activeFilterCount =
            (locationId.HasValue ? 1 : 0)
            + (categoryId.HasValue ? 1 : 0)
            + (supplierId.HasValue ? 1 : 0)
            + (reasonFilter is not null ? 1 : 0);

        return ScrollView(
            VStack(10,
                ReportPageChrome.Header(
                    "Stock Loss & Waste",
                    $"Damaged goods, expired items, samples & shrinkage · {label}",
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

                new ServerTableToolbar()
                    .Tier(_tier)
                    .SearchText(searchText)
                    .SearchPlaceholder("Search product, barcode, reason or note…")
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
                        setCategoryId(null);
                        setSupplierId(null);
                        setReasonFilter(null);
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
                                new CategoryPicker()
                                    .Label("Category")
                                    .Items((report?.Categories ?? []).Select(c => new ProductCategoryRow(c.Id, c.Name, null, 0)).ToList())
                                    .SelectedId(categoryId)
                                    .AllLabel("All Categories")
                                    .AllowClear()
                                    .Compact()
                                    .OnSelectedId(id => { setPage(1); setCategoryId(id); })
                                    .GridRow(_tier == LayoutTier.Phone ? 1 : 0).GridColumn(_tier == LayoutTier.Phone ? 0 : 1),
                                new SupplierPicker()
                                    .Label("Supplier")
                                    .Items((report?.Suppliers ?? []).Select(s => new SupplierOption(s.Id, s.Name, 0m)).ToList())
                                    .SelectedId(supplierId)
                                    .AllLabel("All Suppliers")
                                    .AllowClear()
                                    .Compact()
                                    .OnSelectedId(id => { setPage(1); setSupplierId(id); })
                                    .GridRow(_tier == LayoutTier.Phone ? 2 : 0).GridColumn(_tier == LayoutTier.Phone ? 0 : 2)
                            ).ColumnSpacing(8).RowSpacing(6),
                            (report?.Reasons.Count ?? 0) > 0
                                ? new ShinyFlexLayout([
                                    UiHelpers.Chip("All Reasons", reasonFilter is null, () => { setPage(1); setReasonFilter(null); }),
                                    ..report!.Reasons.Select(r => UiHelpers.Chip(
                                        $"{r.Reason} ({(canViewCost ? UiHelpers.ShortMoney(r.Amount, currency) : $"{r.Quantity:0.##}")})",
                                        reasonFilter == r.Reason,
                                        () => { setPage(1); setReasonFilter(reasonFilter == r.Reason ? null : r.Reason); }))
                                ]).Wrap(Microsoft.Maui.Layouts.FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(4)
                                : null
                        ),
                        padding: 12)
                    : null,

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(useCache: false))
                    : null,

                report is not null
                    ? ReportPageChrome.KpiGrid(_tier,
                        canViewCost
                            ? UiHelpers.KpiTile("Financial Loss", UiHelpers.ShortMoney(report.TotalFinancialLoss, currency), "Total write-off cost", BrandTheme.Danger, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Reasons", $"{report.Reasons.Count}", "Active loss categories", BrandTheme.Danger, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Units Lost", $"{report.TotalQuantity:0.##}", "Quantity adjusted out", BrandTheme.Warning, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Events", $"{totalRows}", $"{report.Reasons.Count} reasons", BrandTheme.Info, _tier == LayoutTier.Phone))
                    : null,

                new ShinyDataGrid<StockLossReportRow>()
                    .ItemsSource(pageRows)
                    .Columns($"report:loss:{_tier}:{BrandTheme.IsDark}:{currency}:{canViewCost}", () =>
                    {
                        var cols = new List<DataGridColumn>
                        {
                            new() { Title = "ID", Width = new GridLength(68, GridUnitType.Absolute), Alignment = DataGridCellAlignment.Center, ValueGetter = x => $"#{((StockLossReportRow)x).ProductId}" },
                            new() { Title = "Product", Width = new GridLength(210, GridUnitType.Absolute), Wrap = true, ValueGetter = x => ((StockLossReportRow)x).ProductName },
                            new()
                            {
                                Title = "Date & Time",
                                Width = new GridLength(122, GridUnitType.Absolute),
                                ValueGetter = x => ((StockLossReportRow)x).OccurredAt,
                                TextFormatter = v => v is DateTimeOffset dt ? dt.LocalDateTime.ToString("dd MMM HH:mm") : "—"
                            },
                            new() { Title = "Location", Width = new GridLength(135, GridUnitType.Absolute), Wrap = true, ValueGetter = x => ((StockLossReportRow)x).LocationName },
                            new() { Title = "Reason", Width = new GridLength(125, GridUnitType.Absolute), ValueGetter = x => ((StockLossReportRow)x).Reason },
                            new()
                            {
                                Title = "Qty",
                                Width = new GridLength(90, GridUnitType.Absolute),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((StockLossReportRow)x).Quantity,
                                TextFormatter = v => v is decimal q ? $"{q:0.##}" : "—"
                            }
                        };
                        if (canViewCost)
                        {
                            cols.Add(new() { Title = "Unit Cost", Width = new GridLength(108, GridUnitType.Absolute), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((StockLossReportRow)x).UnitCost, TextFormatter = v => v is decimal uc ? UiHelpers.Money(uc, currency) : "—" });
                            cols.Add(new()
                            {
                                Title = "Loss",
                                Width = new GridLength(116, GridUnitType.Absolute),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((StockLossReportRow)x).TotalLoss,
                                TextFormatter = v => v is decimal l ? UiHelpers.Money(l, currency) : "—",
                                CellStyle = _ => new DataGridCellStyle
                                {
                                    TextColor = BrandTheme.Danger,
                                    FontAttributes = FontAttributes.Bold
                                }
                            });
                        }
                        cols.Add(new() { Title = "Notes", Width = new GridLength(175, GridUnitType.Absolute), Wrap = true, NullText = "—", ValueGetter = x => ((StockLossReportRow)x).Notes });
                        return cols;
                    })
                    .SummaryRows(() =>
                    {
                        var cells = new List<DataGridSummaryCell>
                        {
                            new() { Column = "Product", Text = "Page Total", Bold = true },
                            new() { Column = "Qty", Text = $"{pageQtySum:0.##}", Bold = true, Alignment = DataGridCellAlignment.End }
                        };
                        if (canViewCost)
                        {
                            cells.Add(new() { Column = "Loss", Text = UiHelpers.Money(pageLossSum, currency), Bold = true, Alignment = DataGridCellAlignment.End });
                        }
                        var summary = new DataGridSummaryRow();
                        foreach (var c in cells) summary.Cells.Add(c);
                        return [summary];
                    })
                    .RowHeight(54)
                    .ServerPaginated()
                    .HorizontalScroll(true)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(_tier == LayoutTier.Phone)
                    .HeightRequest(ReportPageChrome.EstimateDataGridHeight(pageRows.Count, dense: _tier == LayoutTier.Phone, hasSummary: true))
                    .IsLoading(loading)
                    .EmptyText("No stock loss events in this period"),

                ReportPageChrome.PaginationFooter(page, totalRows, PageSize, setPage, loading)
            )
            .Padding(0, 0, 0, 16)
        );
    }
}
