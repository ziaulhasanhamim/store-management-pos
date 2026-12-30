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

public sealed class InventoryValuationReportPage : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onBack;

    public InventoryValuationReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public InventoryValuationReportPage OnBack(Action onBack)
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
        const int PageSize = ReportPageChrome.DefaultPageSize;

        string CacheKey(int? loc, string q, int pg) => $"reports:inventory:{loc}:{q}:{pg}";

        var (locationId, setLocationId) = UseState<int?>(null);
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);
        var (page, setPage) = UseState(1);

        var (report, setReport) = UseState<InventoryValueReport?>(cache.Get<InventoryValueReport>(CacheKey(null, "", 1)));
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
            var key = CacheKey(locationId, appliedSearch, page);
            if (useCache && cache.Get<InventoryValueReport>(key) is { } cached)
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
                var data = await reportsClient.GetInventoryValuationAsync(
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
        }, [locationId, appliedSearch, page]);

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

        async Task ExportAsync(string format)
        {
            SafeSet(() => setExporting(true));
            try
            {
                await ReportPageChrome.ExportAsync(
                    reportsClient, essentials, toaster,
                    kind: "inventory", format: format,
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
                if (toaster is not null) await toaster.InfoAsync("No inventory valuation loaded yet");
                return;
            }
            var summary = $"{brand.StoreName} · Inventory Valuation\n" +
                $"Active SKUs: {report.Count}";
            if (canViewCost)
            {
                summary += $"\nTotal Valuation: {UiHelpers.Money(report.TotalValue, currency)}";
                if (report.SupplierDue.HasValue)
                {
                    summary += $"\nSupplier Due: {UiHelpers.Money(report.SupplierDue.Value, currency)}";
                }
            }
            var shared = await essentials.ShareTextAsync($"{brand.StoreName} Inventory Valuation", summary);
            if (toaster is not null) await toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        return Grid("Auto,*,Auto", "*",
            VStack(10,
                ReportPageChrome.Header(
                    "Inventory Valuation",
                    "Current stock on hand valuation by location & supplier",
                    () => _onBack?.Invoke(),
                    () => LoadAsync(useCache: false),
                    ShareAsync,
                    loading,
                    onExportCsv: () => ExportAsync("csv"),
                    onExportJson: () => ExportAsync("json"),
                    exporting: exporting,
                    tier: _tier),

                ReportPageChrome.LocationChips(report?.Locations ?? [], locationId, loc =>
                {
                    setPage(1);
                    setLocationId(loc);
                }),

                ReportPageChrome.SearchBar(searchText, "Search product, barcode, category or supplier…", val =>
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
                            ? UiHelpers.KpiTile("Total Stock Value", UiHelpers.ShortMoney(report.TotalValue, currency), $"{report.Count} SKUs", BrandTheme.Success, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Stocked SKUs", $"{report.Count}", "Across selected location", BrandTheme.Success, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Locations", $"{report.Locations.Count}", locationId.HasValue ? "Filtered" : "All locations", BrandTheme.Info, _tier == LayoutTier.Phone),
                        canViewCost && report.SupplierDue.HasValue
                            ? UiHelpers.KpiTile("Supplier Due", UiHelpers.ShortMoney(report.SupplierDue.Value, currency), "Current payable", BrandTheme.Warning, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Suppliers", $"{report.Suppliers.Count}", "Active suppliers", BrandTheme.Primary, _tier == LayoutTier.Phone))
                    : null
            )
            .Margin(0, 0, 0, 10)
            .GridRow(0),

            new ShinyDataGrid<InventoryValueRow>()
                .ItemsSource(report?.Rows ?? [])
                .Columns($"report:inventory:{_tier}:{BrandTheme.IsDark}:{currency}:{canViewCost}", () =>
                {
                    var cols = new List<DataGridColumn>
                    {
                        new() { Title = "Product", Width = new GridLength(1.8, GridUnitType.Star), ValueGetter = x => ((InventoryValueRow)x).Name },
                        new() { Title = "Qty", Width = new GridLength(0.8, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((InventoryValueRow)x).Quantity, TextFormatter = v => v is decimal q ? $"{q:0.##}" : "—" }
                    };
                    if (_tier != LayoutTier.Phone)
                    {
                        cols.Add(new() { Title = "Supplier", Width = new GridLength(1.2, GridUnitType.Star), ValueGetter = x => ((InventoryValueRow)x).Supplier });
                        cols.Add(new() { Title = "Category", Width = new GridLength(1.0, GridUnitType.Star), ValueGetter = x => ((InventoryValueRow)x).Category ?? "—" });
                        if (canViewCost)
                        {
                            cols.Add(new() { Title = "Unit Cost", Width = new GridLength(1.0, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((InventoryValueRow)x).UnitCost, TextFormatter = v => v is decimal c ? UiHelpers.Money(c, currency) : "—" });
                        }
                    }
                    if (canViewCost)
                    {
                        cols.Add(new()
                        {
                            Title = "Stock Value",
                            Width = new GridLength(1.15, GridUnitType.Star),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x => ((InventoryValueRow)x).Value,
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
                        new() { Column = "Qty", Aggregate = DataGridAggregateType.Sum }
                    };
                    if (canViewCost)
                    {
                        cells.Add(new() { Column = "Stock Value", Aggregate = DataGridAggregateType.Sum });
                    }
                    var summary = new DataGridSummaryRow();
                    foreach (var c in cells) summary.Cells.Add(c);
                    return [summary];
                })
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Menu)
                .Striped(true)
                .Bordered(true)
                .Dense(_tier == LayoutTier.Phone)
                .IsLoading(loading)
                .EmptyText("No inventory items found")
                .GridRow(1),

            ReportPageChrome.PaginationFooter(page, report?.Count ?? 0, PageSize, setPage, loading)
                .Margin(0, 8, 0, 0)
                .GridRow(2)
        );
    }
}
