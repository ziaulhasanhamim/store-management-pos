using MauiReactor;
using MauiReactor.Shapes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Toast;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using DataGridCellAlignment = Shiny.Maui.Controls.DataGrid.DataGridCellAlignment;
using DataGridCellStyle = Shiny.Maui.Controls.DataGrid.DataGridCellStyle;
using DataGridColumn = Shiny.Maui.Controls.DataGrid.DataGridColumn;
using DataGridFilterMode = Shiny.Maui.Controls.DataGrid.DataGridFilterMode;
using DataGridSortMode = Shiny.Maui.Controls.DataGrid.DataGridSortMode;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using FlexWrap = Microsoft.Maui.Layouts.FlexWrap;

namespace POSApp.Maui.Components.Reports;

public sealed class OrderIntelligenceReportPage : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onBack;

    public OrderIntelligenceReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public OrderIntelligenceReportPage OnBack(Action onBack)
    {
        _onBack = onBack;
        return this;
    }

    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var reportsClient = Component.Services.GetRequiredService<IReportsClient>();
        var receivingClient = Component.Services.GetRequiredService<IReceivingClient>();
        var navState = Component.Services.GetRequiredService<AppNavigationState>();
        var cache = Component.Services.GetRequiredService<AppDataCache>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var canViewCostPerm = session.CurrentSession?.HasPermission("ViewCostPrice") == true;
        static string CacheKey(int? sup, int? loc, bool all) => $"reports:order-intel:{sup}:{loc}:{all}";

        var (suppliers, setSuppliers) = UseState<IReadOnlyList<Lookup>>([]);
        var (supplierId, setSupplierId) = UseState<int?>(null);
        var (locationId, setLocationId) = UseState<int?>(null);
        var (includeAll, setIncludeAll) = UseState(false);

        var (report, setReport) = UseState<SupplierOrderIntelligenceData?>(cache.Get<SupplierOrderIntelligenceData>(CacheKey(null, null, false)));
        var (loading, setLoading) = UseState(false);
        var (exporting, setExporting) = UseState(false);
        var (openingReceiving, setOpeningReceiving) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var mountedRef = UseRef(true);
        var ctsRef = UseRef<CancellationTokenSource?>(null);

        void SafeSet(Action update)
        {
            if (!mountedRef.Current) return;
            UiHelpers.OnMainThread(() =>
            {
                if (mountedRef.Current) update();
            });
        }

        UseEffect(() =>
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var opts = await receivingClient.OptionsAsync();
                    if (mountedRef.Current && opts.Suppliers.Count > 0)
                    {
                        var list = opts.Suppliers
                            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                            .Select(s => new Lookup(s.Id, s.Name))
                            .ToList();
                        SafeSet(() => setSuppliers(list));
                    }
                }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { }
                catch
                {
                    // Fallback to AvailableSuppliers from report payload
                }
            });
        }, []);

        async Task LoadAsync(bool forceRefresh = false)
        {
            var key = CacheKey(supplierId, locationId, includeAll);
            if (!forceRefresh && cache.Get<SupplierOrderIntelligenceData>(key) is { } cached)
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
                var data = await reportsClient.GetOrderIntelligenceAsync(
                    supplierId: supplierId,
                    locationId: locationId,
                    includeAllPurchased: includeAll,
                    forceRefresh: forceRefresh,
                    ct: CancellationToken.None);
                if (mountedRef.Current && !token.IsCancellationRequested)
                {
                    cache.Set(key, data);
                    SafeSet(() =>
                    {
                        setReport(data);
                        if (suppliers.Count == 0 && data.AvailableSuppliers.Count > 0)
                        {
                            setSuppliers(data.AvailableSuppliers
                                .OrderBy(s => s.SupplierName, StringComparer.OrdinalIgnoreCase)
                                .Select(s => new Lookup(s.SupplierId, s.SupplierName))
                                .ToList());
                        }
                    });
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
            _ = LoadAsync(forceRefresh: false);
        }, [supplierId, locationId, includeAll]);

        UseEffect(() =>
        {
            mountedRef.Current = true;
            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(ctsRef);
            };
        }, []);

        async Task OpenInReceivingAsync()
        {
            var targetSupplierId = supplierId ?? report?.SupplierId;
            if (!targetSupplierId.HasValue || targetSupplierId.Value <= 0)
            {
                if (toaster is not null) await toaster.InfoAsync("Select a supplier first.");
                return;
            }

            SafeSet(() => setOpeningReceiving(true));
            try
            {
                var prefill = await reportsClient.GetOrderIntelligencePrefillAsync(
                    targetSupplierId.Value,
                    locationId,
                    CancellationToken.None);

                if (prefill is null)
                {
                    if (toaster is not null) await toaster.InfoAsync("No recommended reorder lines to prefill for this supplier.");
                    return;
                }

                navState.PendingReceivingPrefill = prefill;
                navState.NavigateHandler?.Invoke("receiving");
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (toaster is not null) await toaster.DangerAsync($"Could not open Receiving: {ex.Message}");
            }
            finally
            {
                SafeSet(() => setOpeningReceiving(false));
            }
        }

        async Task ExportAsync(string format)
        {
            SafeSet(() => setExporting(true));
            try
            {
                await ReportPageChrome.ExportAsync(
                    reportsClient, essentials, toaster,
                    kind: "order-intelligence", format: format,
                    locationId: locationId,
                    supplierId: supplierId ?? report?.SupplierId);
            }
            finally
            {
                SafeSet(() => setExporting(false));
            }
        }

        var showCost = canViewCostPerm && (report?.CanSeeCost ?? false);

        async Task ShareAsync()
        {
            if (report is null)
            {
                if (toaster is not null) await toaster.InfoAsync("No order intelligence loaded yet");
                return;
            }
            var summary = $"{brand.StoreName} · Order Intelligence\n" +
                $"Supplier: {report.SupplierName ?? "Select supplier"}\n" +
                $"Recommended SKUs: {report.RecommendedSkuCount} ({report.UrgentSkuCount} urgent)\n" +
                $"Coverage: {report.CoverageDays}d · Cadence: {report.InferredCadenceDays}d";
            if (showCost)
            {
                summary += $"\nEst. Order Total: {UiHelpers.Money(report.EstimatedOrderTotal, currency)}" +
                    $"\nExpected Profit: {UiHelpers.Money(report.ExpectedProfitTotal, currency)}";
            }
            var shared = await essentials.ShareTextAsync($"{brand.StoreName} Order Intelligence", summary);
            if (toaster is not null) await toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var effectiveSupplierList = suppliers.Count > 0
            ? suppliers
            : (report?.AvailableSuppliers ?? [])
                .OrderBy(s => s.SupplierName, StringComparer.OrdinalIgnoreCase)
                .Select(s => new Lookup(s.SupplierId, s.SupplierName))
                .ToList();

        var cheaperAlternates = (report?.Items ?? []).Count(i => !string.IsNullOrWhiteSpace(i.CheaperAlternateSupplierName));
        var activeSupplierId = supplierId ?? report?.SupplierId;

        return Grid("Auto,*", "*",
            VStack(10,
                ReportPageChrome.Header(
                    "Order Intelligence",
                    report?.SupplierName is not null
                        ? $"{report.SupplierName} · {report.CoverageDays}d target cover · {report.InferredCadenceDays}d cadence"
                        : "Smart supplier reorder suggestions & receiving prefill",
                    () => _onBack?.Invoke(),
                    () => LoadAsync(forceRefresh: true),
                    ShareAsync,
                    loading,
                    refreshLabel: "Refresh / Retrain",
                    onExportCsv: () => ExportAsync("csv"),
                    onExportJson: () => ExportAsync("json"),
                    exporting: exporting,
                    tier: _tier),

                _tier == LayoutTier.Phone
                    ? VStack(8,
                        new SearchablePicker<Lookup>()
                            .Items(effectiveSupplierList)
                            .IdSelector(s => s.Id)
                            .LabelSelector(s => s.Name)
                            .SelectedId(activeSupplierId)
                            .Placeholder("Select supplier…")
                            .SearchPlaceholder("Search all suppliers…")
                            .AllowClear(true)
                            .OnSelectedId(setSupplierId),
                        new ShinyFlexLayout([
                            UiHelpers.Chip(includeAll ? "Show All: ON" : "Show All", includeAll, () => setIncludeAll(!includeAll)),
                            new ShinyButton()
                                .Text("Open in Receiving")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .HeightRequest(36)
                                .IsBusy(openingReceiving)
                                .IsEnabled(activeSupplierId.HasValue && (report?.RecommendedSkuCount ?? 0) > 0)
                                .OnClicked(() => _ = OpenInReceivingAsync())
                        ])
                        .Wrap(FlexWrap.Wrap)
                        .ColumnSpacing(6)
                        .RowSpacing(6))
                    : Grid("Auto", "*,Auto,Auto",
                        new SearchablePicker<Lookup>()
                            .Items(effectiveSupplierList)
                            .IdSelector(s => s.Id)
                            .LabelSelector(s => s.Name)
                            .SelectedId(activeSupplierId)
                            .Placeholder("Select supplier…")
                            .SearchPlaceholder("Search all suppliers…")
                            .AllowClear(true)
                            .OnSelectedId(setSupplierId)
                            .GridColumn(0),
                        UiHelpers.Chip(includeAll ? "Show All: ON" : "Show All", includeAll, () => setIncludeAll(!includeAll))
                            .VCenter()
                            .GridColumn(1),
                        new ShinyButton()
                            .Text("Open in Receiving")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .HeightRequest(38)
                            .IsBusy(openingReceiving)
                            .IsEnabled(activeSupplierId.HasValue && (report?.RecommendedSkuCount ?? 0) > 0)
                            .OnClicked(() => _ = OpenInReceivingAsync())
                            .VCenter()
                            .GridColumn(2)
                    ).ColumnSpacing(10),

                ReportPageChrome.LocationChips(report?.Locations ?? [], locationId, setLocationId),

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(forceRefresh: false))
                    : null,

                cheaperAlternates > 0 && showCost
                    ? Border(
                        Label($"💡 {cheaperAlternates} item(s) have a cheaper alternate supplier recorded in purchase history.")
                            .TextColor(BrandTheme.WarningSoftFg)
                            .FontSize(12)
                            .Padding(12, 8)
                    )
                    .BackgroundColor(BrandTheme.WarningSoft)
                    .Stroke(BrandTheme.WarningSoftBorder)
                    .StrokeThickness(1)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                    : null,

                report is not null
                    ? ReportPageChrome.KpiGrid(_tier,
                        UiHelpers.KpiTile("Recommended", $"{report.RecommendedSkuCount} SKUs", $"{report.UrgentSkuCount} must order", BrandTheme.Danger, _tier == LayoutTier.Phone),
                        showCost
                            ? UiHelpers.KpiTile("Est. Order Total", UiHelpers.ShortMoney(report.EstimatedOrderTotal, currency), $"Exp. profit {UiHelpers.ShortMoney(report.ExpectedProfitTotal, currency)}", BrandTheme.Primary, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Historical SKUs", $"{report.TotalHistoricalSkus}", $"{report.TotalReceiptsWithSupplier} receipts", BrandTheme.Primary, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Payable Due", showCost ? UiHelpers.ShortMoney(report.CurrentPayable, currency) : "Restricted", report.LastOrderDate.HasValue ? $"Last order {report.LastOrderDate:MMM d}" : "No orders", BrandTheme.Warning, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Cadence", $"{report.InferredCadenceDays}d", $"Target cover {report.CoverageDays}d", BrandTheme.Info, _tier == LayoutTier.Phone))
                    : null
            )
            .Margin(0, 0, 0, 10)
            .GridRow(0),

            new ShinyDataGrid<SupplierOrderItemRow>()
                .ItemsSource(report?.Items ?? [])
                .Columns($"report:order-intel:{_tier}:{BrandTheme.IsDark}:{currency}:{showCost}", () =>
                {
                    var cols = new List<DataGridColumn>
                    {
                        new() { Title = "Product", Width = new GridLength(1.6, GridUnitType.Star), ValueGetter = x => ((SupplierOrderItemRow)x).ProductName },
                        new()
                        {
                            Title = "Priority",
                            Width = new GridLength(0.95, GridUnitType.Star),
                            ValueGetter = x => ((SupplierOrderItemRow)x).Priority.ToString(),
                            CellStyle = x =>
                            {
                                var p = ((SupplierOrderItemRow)x).Priority;
                                return new DataGridCellStyle
                                {
                                    TextColor = p switch
                                    {
                                        SupplierOrderPriority.MustOrder => BrandTheme.Danger,
                                        SupplierOrderPriority.Recommended => BrandTheme.Warning,
                                        SupplierOrderPriority.AvoidDeadStock => BrandTheme.DangerSoftFg,
                                        SupplierOrderPriority.Healthy => BrandTheme.Success,
                                        _ => BrandTheme.TextSecondary
                                    },
                                    FontAttributes = p is SupplierOrderPriority.MustOrder or SupplierOrderPriority.Recommended ? FontAttributes.Bold : FontAttributes.None
                                };
                            }
                        },
                        new()
                        {
                            Title = "Order Qty",
                            Width = new GridLength(0.8, GridUnitType.Star),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x => ((SupplierOrderItemRow)x).RecommendedOrderQty,
                            TextFormatter = v => v is decimal q ? $"{q:0.##}" : "—"
                        },
                        new()
                        {
                            Title = "Pred. Cover",
                            Width = new GridLength(0.8, GridUnitType.Star),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x =>
                            {
                                var row = (SupplierOrderItemRow)x;
                                return row.PredictedCoverDays > 0 ? row.PredictedCoverDays : (int)Math.Round(row.DaysOfSupply);
                            },
                            TextFormatter = v => v is int d ? $"{d}d" : "—"
                        }
                    };
                    if (_tier != LayoutTier.Phone)
                    {
                        cols.Add(new() { Title = "Stock", Width = new GridLength(0.7, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((SupplierOrderItemRow)x).CurrentStock, TextFormatter = v => v is decimal s ? $"{s:0.##}" : "—" });
                        if (showCost)
                        {
                            cols.Add(new() { Title = "Est. Cost", Width = new GridLength(1.0, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((SupplierOrderItemRow)x).EstimatedLineCost, TextFormatter = v => v is decimal c ? UiHelpers.Money(c, currency) : "—" });
                            cols.Add(new()
                            {
                                Title = "Cheaper Alt",
                                Width = new GridLength(1.25, GridUnitType.Star),
                                ValueGetter = x =>
                                {
                                    var r = (SupplierOrderItemRow)x;
                                    return !string.IsNullOrWhiteSpace(r.CheaperAlternateSupplierName) && r.CheaperAlternateUnitCost.HasValue
                                        ? $"↓ {r.CheaperAlternateSupplierName} ({r.CheaperAlternateUnitCost.Value:N2})"
                                        : "—";
                                },
                                CellStyle = x =>
                                {
                                    var hasAlt = !string.IsNullOrWhiteSpace(((SupplierOrderItemRow)x).CheaperAlternateSupplierName);
                                    return new DataGridCellStyle
                                    {
                                        TextColor = hasAlt ? BrandTheme.WarningSoftFg : BrandTheme.TextMuted,
                                        FontAttributes = hasAlt ? FontAttributes.Bold : FontAttributes.None
                                    };
                                }
                            });
                        }
                    }
                    return cols;
                })
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Menu)
                .Striped(true)
                .Bordered(true)
                .Dense(_tier == LayoutTier.Phone)
                .IsLoading(loading)
                .EmptyText(activeSupplierId.HasValue ? "No order suggestions for this supplier" : "Choose a supplier to view reorder recommendations")
                .GridRow(1)
        );
    }
}
