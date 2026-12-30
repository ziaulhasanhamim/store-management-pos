using MauiReactor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Toast;
using DataGridAggregateType = Shiny.Maui.Controls.DataGrid.DataGridAggregateType;
using DataGridCellAlignment = Shiny.Maui.Controls.DataGrid.DataGridCellAlignment;
using DataGridCellStyle = Shiny.Maui.Controls.DataGrid.DataGridCellStyle;
using DataGridColumn = Shiny.Maui.Controls.DataGrid.DataGridColumn;
using DataGridFilterMode = Shiny.Maui.Controls.DataGrid.DataGridFilterMode;
using DataGridSortMode = Shiny.Maui.Controls.DataGrid.DataGridSortMode;
using DataGridSummaryCell = Shiny.Maui.Controls.DataGrid.DataGridSummaryCell;
using DataGridSummaryRow = Shiny.Maui.Controls.DataGrid.DataGridSummaryRow;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;

namespace POSApp.Maui.Components.Reports;

public sealed class PurchaseItemsReportPage : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onBack;

    public PurchaseItemsReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public PurchaseItemsReportPage OnBack(Action onBack)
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
        const int PageSize = ReportPageChrome.DefaultPageSize;

        string CacheKey(string p, DateOnly? s, DateOnly? e, int? loc, string q, int pg) =>
            $"reports:purchase-items:{p}:{s}:{e}:{loc}:{q}:{pg}";

        var (period, setPeriod) = UseState("month");
        var (startInput, setStartInput) = UseState(defaultRange.Start.ToString("yyyy-MM-dd"));
        var (endInput, setEndInput) = UseState(defaultRange.End.ToString("yyyy-MM-dd"));
        var (customStart, setCustomStart) = UseState<DateOnly?>(defaultRange.Start);
        var (customEnd, setCustomEnd) = UseState<DateOnly?>(defaultRange.End);
        var (dateError, setDateError) = UseState<string?>(null);

        var (locationId, setLocationId) = UseState<int?>(null);
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);
        var (page, setPage) = UseState(1);

        var (report, setReport) = UseState<PurchaseItemsReport?>(cache.Get<PurchaseItemsReport>(CacheKey("month", null, null, null, "", 1)));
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
                SafeSet(() =>
                {
                    setPage(1);
                    setAppliedSearch(next.Trim());
                });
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
            var key = CacheKey(period, s, e, locationId, appliedSearch, page);

            if (useCache && cache.Get<PurchaseItemsReport>(key) is { } cached)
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
                var data = await reportsClient.GetPurchaseItemsReportAsync(
                    period: isCustom ? null : period,
                    start: s,
                    end: e,
                    locationId: locationId,
                    search: string.IsNullOrWhiteSpace(appliedSearch) ? null : appliedSearch,
                    page: page,
                    pageSize: PageSize,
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
        }, [period, customStart, customEnd, locationId, appliedSearch, page]);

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
            setPage(1);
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
                    kind: "purchase-items", format: format,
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
                if (toaster is not null) await toaster.InfoAsync("No purchase item data loaded yet");
                return;
            }
            var summary = $"{brand.StoreName} · Purchase Items ({ReportPageChrome.PeriodLabel(period, customStart, customEnd)})\n" +
                $"SKUs: {report.Count}\n" +
                $"Net Units: {report.TotalNetQuantity:0.##}\n" +
                (canViewCost ? $"Net Value: {UiHelpers.Money(report.TotalNetValue, currency)}\n" : string.Empty) +
                $"Suppliers: {report.DistinctSuppliers} · Receipts: {report.TotalReceipts}";
            var shared = await essentials.ShareTextAsync($"{brand.StoreName} Purchase Items", summary);
            if (toaster is not null) await toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var label = ReportPageChrome.PeriodLabel(period, customStart, customEnd);

        return Grid("Auto,*,Auto", "*",
            VStack(10,
                ReportPageChrome.Header(
                    "Purchase Items",
                    $"Per-item quantities, returns & average unit cost · {label}",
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

                ReportPageChrome.SearchBar(searchText, "Search product, barcode or supplier…", val =>
                {
                    setSearchText(val);
                    _ = DebounceSearchAsync(val);
                }),

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(useCache: false))
                    : null,

                report is not null
                    ? ReportPageChrome.KpiGrid(_tier,
                        canViewCost
                            ? UiHelpers.KpiTile("Net Purchase Value", UiHelpers.ShortMoney(report.TotalNetValue, currency), $"{report.Count} SKUs", BrandTheme.Info, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Purchased Units", $"{report.TotalPurchasedQuantity:0.##}", $"{report.Count} SKUs", BrandTheme.Info, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Net Units", $"{report.TotalNetQuantity:0.##}", $"Returned {report.TotalReturnedQuantity:0.##}", BrandTheme.Primary, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Suppliers", $"{report.DistinctSuppliers}", $"{report.TotalReceipts} receipts", BrandTheme.Success, _tier == LayoutTier.Phone))
                    : null
            )
            .Margin(0, 0, 0, 10)
            .GridRow(0),

            new ShinyDataGrid<PurchaseItemRow>()
                .ItemsSource(report?.Rows ?? [])
                .Columns($"report:purchase-items:{_tier}:{BrandTheme.IsDark}:{currency}:{canViewCost}", () =>
                {
                    var cols = new List<DataGridColumn>
                    {
                        new() { Title = "Product", Width = new GridLength(1.8, GridUnitType.Star), ValueGetter = x => ((PurchaseItemRow)x).Name },
                        new() { Title = "Net Qty", Width = new GridLength(0.85, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((PurchaseItemRow)x).NetQuantity, TextFormatter = v => v is decimal q ? $"{q:0.##}" : "—" }
                    };
                    if (_tier != LayoutTier.Phone)
                    {
                        cols.Add(new() { Title = "Supplier", Width = new GridLength(1.2, GridUnitType.Star), ValueGetter = x => ((PurchaseItemRow)x).SupplierSummary });
                        if (canViewCost)
                        {
                            cols.Add(new() { Title = "Avg Cost", Width = new GridLength(1.0, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((PurchaseItemRow)x).AverageUnitCost, TextFormatter = v => v is decimal c ? UiHelpers.Money(c, currency) : "—" });
                        }
                        cols.Add(new() { Title = "Returned", Width = new GridLength(0.8, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((PurchaseItemRow)x).ReturnedQuantity, TextFormatter = v => v is decimal r ? $"{r:0.##}" : "—" });
                    }
                    if (canViewCost)
                    {
                        cols.Add(new()
                        {
                            Title = "Net Value",
                            Width = new GridLength(1.1, GridUnitType.Star),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x => ((PurchaseItemRow)x).NetValue,
                            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                            CellStyle = _ => new DataGridCellStyle { TextColor = BrandTheme.TextPrimary, FontAttributes = FontAttributes.Bold }
                        });
                    }
                    return cols;
                })
                .SummaryRows(() =>
                {
                    var cells = new List<DataGridSummaryCell>
                    {
                        new() { Column = "Product", Text = "Page Total" },
                        new() { Column = "Net Qty", Aggregate = DataGridAggregateType.Sum }
                    };
                    if (canViewCost)
                    {
                        cells.Add(new() { Column = "Net Value", Aggregate = DataGridAggregateType.Sum });
                    }
                    var row = new DataGridSummaryRow();
                    foreach (var c in cells) row.Cells.Add(c);
                    return [row];
                })
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Menu)
                .Striped(true)
                .Bordered(true)
                .Dense(_tier == LayoutTier.Phone)
                .IsLoading(loading)
                .EmptyText("No purchase items in this period")
                .GridRow(1),

            ReportPageChrome.PaginationFooter(page, report?.Count ?? 0, PageSize, setPage, loading)
                .Margin(0, 8, 0, 0)
                .GridRow(2)
        );
    }
}
