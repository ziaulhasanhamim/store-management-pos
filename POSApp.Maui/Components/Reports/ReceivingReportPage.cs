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
using DataGridSelectionMode = Shiny.Maui.Controls.DataGrid.DataGridSelectionMode;
using DataGridSummaryCell = Shiny.Maui.Controls.DataGrid.DataGridSummaryCell;
using DataGridSummaryRow = Shiny.Maui.Controls.DataGrid.DataGridSummaryRow;

namespace POSApp.Maui.Components.Reports;

/// <summary>
/// Receiving activity report (purchases &amp; transfers) mirroring web <c>/reports/receiving</c>.
/// </summary>
public sealed partial class ReceivingReportPage : HookComponent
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

    public ReceivingReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public ReceivingReportPage OnBack(Action onBack)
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

        string CacheKey(string p, DateOnly? s, DateOnly? e, int? loc, int? sup, int? cat, string sort, string q, int pg) =>
            $"reports:receiving:{p}:{s}:{e}:{loc}:{sup}:{cat}:{sort}:{q}:{pg}";

        var (period, setPeriod) = UseState("month");
        var (startInput, setStartInput) = UseState(defaultRange.Start.ToString("yyyy-MM-dd"));
        var (endInput, setEndInput) = UseState(defaultRange.End.ToString("yyyy-MM-dd"));
        var (customStart, setCustomStart) = UseState<DateOnly?>(defaultRange.Start);
        var (customEnd, setCustomEnd) = UseState<DateOnly?>(defaultRange.End);
        var (dateError, setDateError) = UseState<string?>(null);

        var (locationId, setLocationId) = UseState<int?>(null);
        var (supplierId, setSupplierId) = UseState<int?>(null);
        var (categoryId, setCategoryId) = UseState<int?>(null);
        var (sortFilter, setSortFilter) = UseState("date-desc");
        var (filtersOpen, setFiltersOpen) = UseState(false);
        var (showExportCols, setShowExportCols) = UseState(false);
        var (exportColumns, setExportColumns) = UseState<HashSet<string>>([]);
        var (expandedRow, setExpandedRow) = UseState<ReceivingActivityRow?>(null);
        var (viewingReceiptId, setViewingReceiptId) = UseState<int?>(null);
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);
        var (page, setPage) = UseState(1);

        var (report, setReport) = UseState<ReceivingActivityReport?>(_cache.Get<ReceivingActivityReport>(CacheKey("month", null, null, null, null, null, "date-desc", "", 1)));
        var (loading, setLoading) = UseState(false);
        var (exporting, setExporting) = UseState(false);
        var (printing, setPrinting) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        string[] exportAllCols = ["ID", "Type", "Date", "Item", "Barcode", "From", "To", "Quantity", "Unit cost", "Value"];
        SortOption[] sortOptions = canViewCost
            ? [new("date", "Date", true), new("id", "ID"), new("product", "Product"), new("source", "From / To"), new("quantity", "Quantity", true), new("cost", "Unit Cost", true), new("value", "Value", true)]
            : [new("date", "Date", true), new("id", "ID"), new("product", "Product"), new("source", "From / To"), new("quantity", "Quantity", true)];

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
            var key = CacheKey(period, s, e, locationId, supplierId, categoryId, sortFilter, appliedSearch, page);

            if (useCache && _cache.Get<ReceivingActivityReport>(key) is { } cached)
            {
                setReport(cached);
            }

            var cts = RequestCancellation.Replace(ctsRef, out var token);
            setLoading(true);
            setError(null);
            var loadRes = await ResultTaskExtensions.TryAsync(async () =>
            {
                var data = await _reportsClient.GetReceivingActivityAsync(
                    period: isCustom ? null : period,
                    start: s,
                    end: e,
                    locationId: locationId,
                    supplierId: supplierId,
                    categoryId: categoryId,
                    search: string.IsNullOrWhiteSpace(appliedSearch) ? null : appliedSearch,
                    sort: sortFilter,
                    page: page,
                    pageSize: PageSize,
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
        }, [period, customStart, customEnd, locationId, supplierId, categoryId, sortFilter, appliedSearch, page]);

        async Task PrintPdfAsync()
        {
            if (report is null || printing) return;
            setPrinting(true);
            try
            {
                var doc = new ReportPrintDocument(
                    Title: "Receiving Activity Report",
                    Subtitle: ReportPageChrome.PeriodLabel(period, customStart, customEnd),
                    FilterStrip: $"Rows: {report.Rows.Count} of {report.Count}",
                    Kpis:
                    [
                        new("Purchases", canViewCost ? UiHelpers.ShortMoney(report.PurchaseValue, currency) : "Restricted"),
                        new("Transfer In", canViewCost ? UiHelpers.ShortMoney(report.TransferInValue, currency) : "—"),
                        new("Supplier Due", canViewCost ? UiHelpers.ShortMoney(report.SupplierUnpaid, currency) : "—")
                    ],
                    Headers: ["ID", "Type", "Date", "Item", "From", "To", "Qty", "Value"],
                    Rows: report.Rows.Select(r => (IReadOnlyList<string>)
                    [
                        $"#{r.Id}", r.IsTransfer ? "Transfer" : "Purchase",
                        r.At.LocalDateTime.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
                        r.Items.Count > 1 ? $"{r.Product} (+{r.Items.Count - 1})" : r.Product,
                        r.Source, r.Destination, $"{r.Quantity:0.##}",
                        canViewCost ? UiHelpers.Money(r.Value, currency) : "—"
                    ]).ToList(),
                    RightAlign: [false, false, false, false, false, false, true, true],
                    Landscape: true);
                await ReportPageChrome.PrintPdfAsync(_printer, _cache, _brand, _toaster, doc, "ReceivingActivity");
            }
            finally { setPrinting(false); }
        }

        printActiveRef.Current = PrintPdfAsync;

        UseEffect(() =>
        {
            mountedRef.Current = true;
            var reg = _printCoordinator.Register(() => printActiveRef.Current(), "Receiving Activity Report");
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
                if (_toaster is not null) await _toaster.InfoAsync("No receiving data loaded yet");
                return;
            }
            var summary = $"{_brand.StoreName} · Receiving Activity ({ReportPageChrome.PeriodLabel(period, customStart, customEnd)})\n" +
                $"Records: {report.Count}\n" +
                (canViewCost ? $"Purchases: {UiHelpers.Money(report.PurchaseValue, currency)}\nPaid: {UiHelpers.Money(report.SupplierPaid, currency)}\nUnpaid: {UiHelpers.Money(report.SupplierUnpaid, currency)}" : string.Empty);
            var shared = await _essentials.ShareTextAsync($"{_brand.StoreName} Receiving Activity", summary);
            if (_toaster is not null) await _toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var (curSortKey, curSortDesc) = ReportPageChrome.ParseSort(sortFilter);
        var activeFilterCount = (locationId.HasValue ? 1 : 0) + (supplierId.HasValue ? 1 : 0) + (categoryId.HasValue ? 1 : 0);
        var label = ReportPageChrome.PeriodLabel(period, customStart, customEnd);
        var pageRows = report?.Rows ?? [];
        var pageQtySum = pageRows.Sum(r => r.Quantity);
        var pageValSum = pageRows.Sum(r => r.Value);

        var body = ScrollView(
            VStack(10,
                ReportPageChrome.Header(
                    "Receiving Activity",
                    $"Purchase receipts & stock transfers · {label}",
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
                    .SearchPlaceholder("Search item, barcode, supplier or location…")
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
                        setSortFilter("date-desc");
                        setPage(1);
                    }),

                filtersOpen
                    ? UiHelpers.Card(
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
                        padding: 12)
                    : null,

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(useCache: false))
                    : null,

                report is not null && canViewCost
                    ? ReportPageChrome.KpiGrid(_tier,
                        UiHelpers.KpiTile("Purchases", UiHelpers.ShortMoney(report.PurchaseValue, currency), $"{report.Count} records", BrandTheme.Info, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Paid", UiHelpers.ShortMoney(report.SupplierPaid, currency), "Supplier settled", BrandTheme.Success, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Unpaid", UiHelpers.ShortMoney(report.SupplierUnpaid, currency), "Added to due", BrandTheme.Warning, _tier == LayoutTier.Phone))
                    : null,

                new ShinyDataGrid<ReceivingActivityRow>()
                    .ItemsSource(pageRows)
                    .Columns($"report:receiving:{_tier}:{BrandTheme.IsDark}:{currency}:{canViewCost}", () =>
                    {
                        var cols = new List<DataGridColumn>
                        {
                            new() { Title = "ID", Width = new GridLength(68, GridUnitType.Absolute), Alignment = DataGridCellAlignment.Center, ValueGetter = x => $"#{((ReceivingActivityRow)x).Id}" },
                            new() { Title = "Type", Width = new GridLength(92, GridUnitType.Absolute), ValueGetter = x => ((ReceivingActivityRow)x).IsTransfer ? "Transfer" : "Purchase" },
                            new()
                            {
                                Title = "Date",
                                Width = new GridLength(116, GridUnitType.Absolute),
                                ValueGetter = x => ((ReceivingActivityRow)x).At,
                                TextFormatter = v => v is DateTimeOffset dt ? dt.LocalDateTime.ToString("dd MMM HH:mm") : "—"
                            },
                            new()
                            {
                                Title = "Product / Items",
                                Width = new GridLength(220, GridUnitType.Absolute),
                                Wrap = true,
                                ValueGetter = x =>
                                {
                                    var r = (ReceivingActivityRow)x;
                                    return r.Items.Count > 1 ? $"{r.Product} (+{r.Items.Count - 1} more)" : r.Product;
                                }
                            },
                            new()
                            {
                                Title = "Details",
                                Width = new GridLength(116, GridUnitType.Absolute),
                                Alignment = DataGridCellAlignment.Center,
                                ValueGetter = x => ((ReceivingActivityRow)x).Items.Count,
                                TextFormatter = v => v is int cnt ? $"View {cnt} item{(cnt == 1 ? "" : "s")}" : "View"
                            },
                            new() { Title = "From", Width = new GridLength(150, GridUnitType.Absolute), Wrap = true, ValueGetter = x => ((ReceivingActivityRow)x).Source },
                            new() { Title = "To", Width = new GridLength(150, GridUnitType.Absolute), Wrap = true, ValueGetter = x => ((ReceivingActivityRow)x).Destination },
                            new()
                            {
                                Title = "Qty",
                                Width = new GridLength(92, GridUnitType.Absolute),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((ReceivingActivityRow)x).Quantity,
                                TextFormatter = v => v is decimal q ? $"{q:0.##}" : "—"
                            }
                        };
                        if (canViewCost)
                        {
                            cols.Add(new()
                            {
                                Title = "Value",
                                Width = new GridLength(118, GridUnitType.Absolute),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((ReceivingActivityRow)x).Value,
                                TextFormatter = v => v is decimal val ? UiHelpers.Money(val, currency) : "—"
                            });
                        }
                        return cols;
                    })
                    .SummaryRows(() =>
                    {
                        var cells = new List<DataGridSummaryCell>
                        {
                            new() { Column = "Product / Items", Text = "Page Total", Bold = true },
                            new() { Column = "Qty", Text = $"{pageQtySum:0.##}", Bold = true, Alignment = DataGridCellAlignment.End }
                        };
                        if (canViewCost)
                        {
                            cells.Add(new() { Column = "Value", Text = UiHelpers.Money(pageValSum, currency), Bold = true, Alignment = DataGridCellAlignment.End });
                        }
                        var summary = new DataGridSummaryRow();
                        foreach (var c in cells) summary.Cells.Add(c);
                        return [summary];
                    })
                    .RowHeight(54)
                    .ServerPaginated()
                    .HorizontalScroll(true)
                    .SelectionMode(DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(_tier == LayoutTier.Phone)
                    .HeightRequest(ReportPageChrome.EstimateDataGridHeight(pageRows.Count, dense: _tier == LayoutTier.Phone, hasSummary: true))
                    .IsLoading(loading)
                    .EmptyText("No receiving activity in this period")
                    .OnItemSelected(row =>
                    {
                        if (row is not null) setExpandedRow(row);
                    }),

                ReportPageChrome.PaginationFooter(page, report?.Count ?? 0, PageSize, setPage, loading)
            )
            .Padding(0, 0, 0, 16)
        );

        if (expandedRow is { } exp)
        {
            var modalItems = exp.Items.Select(it =>
            {
                var meta = $"#{it.ProductId}{(string.IsNullOrWhiteSpace(it.Barcode) ? "" : $" · {it.Barcode}")} · {it.Quantity:0.##} {it.Unit}" + (canViewCost ? $" @ {UiHelpers.Money(it.UnitCost, currency)}" : "");
                return (it.Product, meta, canViewCost ? UiHelpers.Money(it.Value, currency) : $"{it.Quantity:0.##} {it.Unit}", (string?)null);
            }).ToList();

            return Grid("*", "*",
                body,
                ReportPageChrome.RowItemsModal(
                    $"{(exp.IsTransfer ? "Transfer" : "Purchase")} #{exp.Number ?? exp.Id.ToString()} · {exp.Items.Count} item(s)",
                    $"{exp.Source} → {exp.Destination} · {exp.At.LocalDateTime:dd MMM yyyy HH:mm}",
                    modalItems,
                    onClose: () => setExpandedRow(null),
                    primaryActionText: !exp.IsTransfer && exp.Id > 0 ? "Open Full Receipt" : null,
                    onPrimaryAction: !exp.IsTransfer && exp.Id > 0
                        ? () =>
                        {
                            var id = exp.Id;
                            setExpandedRow(null);
                            setViewingReceiptId(id);
                        }
                        : null)
            );
        }

        return body;
    }
}
