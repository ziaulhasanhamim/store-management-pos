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
using DataGridCellStyle = Shiny.Maui.Controls.DataGrid.DataGridCellStyle;
using DataGridColumn = Shiny.Maui.Controls.DataGrid.DataGridColumn;
using DataGridFilterMode = Shiny.Maui.Controls.DataGrid.DataGridFilterMode;
using DataGridSortMode = Shiny.Maui.Controls.DataGrid.DataGridSortMode;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using FlexWrap = Microsoft.Maui.Layouts.FlexWrap;

namespace POSApp.Maui.Components.Reports;

public sealed class InventoryVelocityReportPage : HookComponent
{
    private static readonly int[] ThresholdOptions = [30, 60, 90];

    private static readonly (string Key, string Label)[] TierChips =
    [
        ("all", "All"),
        ("Fast", "Fast"),
        ("Normal", "Normal"),
        ("Slow", "Slow"),
        ("Dead", "Dead")
    ];

    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onBack;

    public InventoryVelocityReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public InventoryVelocityReportPage OnBack(Action onBack)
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
        static string CacheKey(int days, int? loc, string q) => $"reports:velocity:{days}:{loc}:{q}";

        var (daysThreshold, setDaysThreshold) = UseState(60);
        var (locationId, setLocationId) = UseState<int?>(null);
        var (tierFilter, setTierFilter) = UseState("all");
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);

        var (report, setReport) = UseState<InventoryVelocityReportData?>(cache.Get<InventoryVelocityReportData>(CacheKey(60, null, "")));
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
            var key = CacheKey(daysThreshold, locationId, appliedSearch);
            if (useCache && cache.Get<InventoryVelocityReportData>(key) is { } cached)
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
                var data = await reportsClient.GetInventoryVelocityAsync(
                    daysThreshold: daysThreshold,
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
        }, [daysThreshold, locationId, appliedSearch]);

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
                    kind: "inventory-velocity", format: format,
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
                if (toaster is not null) await toaster.InfoAsync("No velocity data loaded yet");
                return;
            }
            var summary = $"{brand.StoreName} · Inventory Velocity ({daysThreshold}d threshold)\n" +
                $"Fast Movers: {report.FastMoversCount}\n" +
                $"Dead Stock Items: {report.DeadStockItemsCount}" +
                (canViewCost ? $"\nDead Stock Capital: {UiHelpers.Money(report.TotalDeadStockCapital, currency)}" : "");
            var shared = await essentials.ShareTextAsync($"{brand.StoreName} Inventory Velocity", summary);
            if (toaster is not null) await toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var filtered = (report?.Items ?? [])
            .Where(item => tierFilter == "all" || item.Tier.ToString().Equals(tierFilter, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var totalTiedCapital = filtered.Sum(i => i.TiedUpCapital);

        return Grid("Auto,*", "*",
            VStack(10,
                ReportPageChrome.Header(
                    "Inventory Velocity & Dead Stock",
                    $"Turnover tiers & tied-up capital · {daysThreshold}-day threshold",
                    () => _onBack?.Invoke(),
                    () => LoadAsync(useCache: false),
                    ShareAsync,
                    loading,
                    onExportCsv: () => ExportAsync("csv"),
                    onExportJson: () => ExportAsync("json"),
                    exporting: exporting,
                    tier: _tier),

                new ShinyFlexLayout([
                    ..ThresholdOptions.Select(d => UiHelpers.Chip($"{d} Days", daysThreshold == d, () => setDaysThreshold(d))),
                    ..TierChips.Select(t => UiHelpers.Chip(t.Label, tierFilter == t.Key, () => setTierFilter(t.Key)))
                ])
                .Wrap(FlexWrap.Wrap)
                .ColumnSpacing(6)
                .RowSpacing(6),

                ReportPageChrome.LocationChips(report?.Locations ?? [], locationId, setLocationId),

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
                        UiHelpers.KpiTile("Fast Movers", $"{report.FastMoversCount}", "High velocity SKUs", BrandTheme.Success, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Dead Stock SKUs", $"{report.DeadStockItemsCount}", $"{daysThreshold}d+ no sale", BrandTheme.Danger, _tier == LayoutTier.Phone),
                        canViewCost
                            ? UiHelpers.KpiTile("Dead Stock Capital", UiHelpers.ShortMoney(report.TotalDeadStockCapital, currency), "Trapped working capital", BrandTheme.Warning, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Tracked SKUs", $"{report.Items.Count}", $"{filtered.Count} shown", BrandTheme.Warning, _tier == LayoutTier.Phone),
                        canViewCost
                            ? UiHelpers.KpiTile("Shown Capital", UiHelpers.ShortMoney(totalTiedCapital, currency), $"{filtered.Count} SKUs filtered", BrandTheme.Info, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Threshold", $"{daysThreshold} days", "Dead-stock cutoff", BrandTheme.Info, _tier == LayoutTier.Phone))
                    : null
            )
            .Margin(0, 0, 0, 10)
            .GridRow(0),

            new ShinyDataGrid<InventoryVelocityRow>()
                .ItemsSource(filtered)
                .Columns($"report:velocity:{_tier}:{BrandTheme.IsDark}:{currency}:{canViewCost}", () =>
                {
                    var cols = new List<DataGridColumn>
                    {
                        new() { Title = "Product", Width = new GridLength(1.65, GridUnitType.Star), ValueGetter = x => ((InventoryVelocityRow)x).ProductName },
                        new()
                        {
                            Title = "Tier",
                            Width = new GridLength(0.85, GridUnitType.Star),
                            ValueGetter = x => ((InventoryVelocityRow)x).Tier.ToString(),
                            CellStyle = x =>
                            {
                                var t = ((InventoryVelocityRow)x).Tier;
                                return new DataGridCellStyle
                                {
                                    TextColor = t switch
                                    {
                                        StockVelocityTier.Fast => BrandTheme.Success,
                                        StockVelocityTier.Normal => BrandTheme.Info,
                                        StockVelocityTier.Slow => BrandTheme.Warning,
                                        StockVelocityTier.Dead => BrandTheme.Danger,
                                        _ => BrandTheme.TextMuted
                                    },
                                    FontAttributes = FontAttributes.Bold
                                };
                            }
                        },
                        new()
                        {
                            Title = "On Hand",
                            Width = new GridLength(0.8, GridUnitType.Star),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x => ((InventoryVelocityRow)x).QuantityOnHand,
                            TextFormatter = v => v is decimal q ? $"{q:0.##}" : "—"
                        },
                        new()
                        {
                            Title = "Idle Days",
                            Width = new GridLength(0.8, GridUnitType.Star),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x => ((InventoryVelocityRow)x).DaysSinceLastSale,
                            TextFormatter = v => v is int d ? $"{d}d" : "—"
                        }
                    };
                    if (_tier != LayoutTier.Phone)
                    {
                        cols.Add(new() { Title = "Sold (Period)", Width = new GridLength(0.85, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((InventoryVelocityRow)x).UnitsSoldPeriod, TextFormatter = v => v is decimal u ? $"{u:0.##}" : "—" });
                        if (canViewCost)
                        {
                            cols.Add(new() { Title = "Tied Capital", Width = new GridLength(1.1, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((InventoryVelocityRow)x).TiedUpCapital, TextFormatter = v => v is decimal c ? UiHelpers.Money(c, currency) : "—" });
                        }
                        cols.Add(new() { Title = "Supplier", Width = new GridLength(1.1, GridUnitType.Star), ValueGetter = x => ((InventoryVelocityRow)x).SupplierName });
                    }
                    return cols;
                })
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Menu)
                .Striped(true)
                .Bordered(true)
                .Dense(_tier == LayoutTier.Phone)
                .IsLoading(loading)
                .EmptyText("No items match this velocity filter")
                .GridRow(1)
        );
    }
}
