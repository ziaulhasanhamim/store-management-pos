using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Enums;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Dialogs;
using Shiny.Maui.Controls.Toast;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonGroupSelectionMode = Shiny.Maui.Controls.ButtonGroupSelectionMode;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using DataGridAggregateType = Shiny.Maui.Controls.DataGrid.DataGridAggregateType;
using DataGridCellAlignment = Shiny.Maui.Controls.DataGrid.DataGridCellAlignment;
using DataGridCellStyle = Shiny.Maui.Controls.DataGrid.DataGridCellStyle;
using DataGridColumn = Shiny.Maui.Controls.DataGrid.DataGridColumn;
using DataGridFilterMode = Shiny.Maui.Controls.DataGrid.DataGridFilterMode;
using DataGridSelectionMode = Shiny.Maui.Controls.DataGrid.DataGridSelectionMode;
using DataGridSortMode = Shiny.Maui.Controls.DataGrid.DataGridSortMode;
using DataGridSummaryCell = Shiny.Maui.Controls.DataGrid.DataGridSummaryCell;
using DataGridSummaryRow = Shiny.Maui.Controls.DataGrid.DataGridSummaryRow;
using DataGridSummaryScope = Shiny.Maui.Controls.DataGrid.DataGridSummaryScope;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;

namespace POSApp.Maui.Components;

public sealed class CodDeliveryView : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;

    public CodDeliveryView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var client = Component.Services.GetRequiredService<IDeliveryClearingClient>();
        var cache = Component.Services.GetRequiredService<AppDataCache>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var dialogs = Component.Services.GetService<IDialogService>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var compact = _tier == LayoutTier.Phone;
        var isDesktop = _tier == LayoutTier.Desktop;
        var pad = new Thickness(compact ? 14 : 20);

        var (data, setData) = UseState<DeliveryClearingPageData?>(cache.Get<DeliveryClearingPageData>("money:cod"));
        var (marginReport, setMarginReport) = UseState<DeliveryMarginReportDto?>(cache.Get<DeliveryMarginReportDto>("money:cod:margin"));
        var (locationFilter, setLocationFilter) = UseState<int?>(null);
        var (subView, setSubView) = UseState("transit");
        var (loading, setLoading) = UseState(false);
        var (saving, setSaving) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        // In-Transit order action state
        var (selectedOrder, setSelectedOrder) = UseState<PendingDeliveryOrderDto?>(null);
        var (settleCodNow, setSettleCodNow) = UseState(false);
        var (deliverRef, setDeliverRef) = UseState(string.Empty);
        var (deliverNotes, setDeliverNotes) = UseState(string.Empty);
        var (showReturnForm, setShowReturnForm) = UseState(false);
        var (refundText, setRefundText) = UseState("0");
        var (courierCostText, setCourierCostText) = UseState("0");
        var (fineText, setFineText) = UseState("0");
        var (returnNotes, setReturnNotes) = UseState(string.Empty);

        // Unsettled COD batch payout state
        var (selectedCod, setSelectedCod) = UseState<IReadOnlyList<ClearingSaleItemDto>>([]);
        var (codNetInput, setCodNetInput) = UseState(string.Empty);
        var (codReference, setCodReference) = UseState(string.Empty);
        var (codNotes, setCodNotes) = UseState(string.Empty);

        var mountedRef = UseRef(true);
        var loadCtsRef = UseRef<CancellationTokenSource?>(null);
        var codNetDirtyRef = UseRef(false);

        void SafeSet(Action update)
        {
            if (!mountedRef.Current) return;
            UiHelpers.OnMainThread(() =>
            {
                if (mountedRef.Current) update();
            });
        }

        void CancelLoad()
        {
            var prev = loadCtsRef.Current;
            loadCtsRef.Current = null;
            if (prev is not null)
            {
                prev.Cancel();
                prev.Dispose();
            }
        }

        async Task LoadAsync()
        {
            CancelLoad();
            var cts = new CancellationTokenSource();
            loadCtsRef.Current = cts;
            var ct = cts.Token;

            SafeSet(() =>
            {
                setLoading(true);
                setError(null);
            });
            try
            {
                var res = await client.ReadAsync(locationFilter, ct);
                if (ct.IsCancellationRequested) return;
                if (!locationFilter.HasValue) cache.Set("money:cod", res);
                SafeSet(() =>
                {
                    setData(res);
                    setSelectedCod([]);
                    codNetDirtyRef.Current = false;
                    setCodNetInput(string.Empty);
                    if (selectedOrder is not null)
                    {
                        var refreshed = res.PendingDeliveries.FirstOrDefault(o => o.SaleId == selectedOrder.SaleId);
                        setSelectedOrder(refreshed);
                    }
                });

                if (subView == "margin")
                {
                    var m = await client.GetDeliveryMarginReportAsync(locationId: locationFilter, ct: ct);
                    if (ct.IsCancellationRequested) return;
                    if (!locationFilter.HasValue) cache.Set("money:cod:margin", m);
                    SafeSet(() => setMarginReport(m));
                }
            }
            catch (OperationCanceledException) { }
            catch (InventoryRequestException ex)
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setError(ex.Message));
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setError($"Unable to load COD delivery data. {ex.Message}"));
            }
            finally
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setLoading(false));
            }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            return () =>
            {
                mountedRef.Current = false;
                CancelLoad();
            };
        }, []);

        UseEffect(() =>
        {
            _ = LoadAsync();
        }, [locationFilter, subView]);

        async Task MarkDeliveredAsync()
        {
            if (saving || selectedOrder is null || data is null) return;
            if (dialogs is not null)
            {
                var msg = settleCodNow
                    ? $"Mark {selectedOrder.SaleNumber} delivered and settle {UiHelpers.Money(selectedOrder.PendingCodAmount, currency)} COD immediately?"
                    : $"Mark {selectedOrder.SaleNumber} as delivered?";
                var ok = await dialogs.Confirm("Mark Delivered", msg, "Confirm", "Cancel");
                if (!ok) return;
            }

            SafeSet(() =>
            {
                setSaving(true);
                setError(null);
            });
            try
            {
                await client.MarkDeliveredAsync(new MarkDeliveredInput
                {
                    SaleId = selectedOrder.SaleId,
                    DeliveryDate = data.WorkingDate,
                    SettleCodNow = settleCodNow,
                    CodNetAmount = settleCodNow ? selectedOrder.PendingCodAmount : null,
                    Reference = string.IsNullOrWhiteSpace(deliverRef) ? null : deliverRef.Trim(),
                    Notes = string.IsNullOrWhiteSpace(deliverNotes) ? null : deliverNotes.Trim()
                });
                essentials.HapticClick();
                if (toaster is not null) await toaster.SuccessAsync($"{selectedOrder.SaleNumber} marked delivered.");
                SafeSet(() =>
                {
                    setSelectedOrder(null);
                    setSettleCodNow(false);
                    setDeliverRef(string.Empty);
                    setDeliverNotes(string.Empty);
                    setShowReturnForm(false);
                });
                await LoadAsync();
            }
            catch (Exception ex)
            {
                SafeSet(() => setError(ex.Message));
            }
            finally
            {
                SafeSet(() => setSaving(false));
            }
        }

        async Task RecordReturnAsync()
        {
            if (saving || selectedOrder is null || data is null) return;
            if (!decimal.TryParse(refundText, NumberStyles.Any, CultureInfo.InvariantCulture, out var refund) || refund < 0)
            {
                SafeSet(() => setError("Enter a valid refund amount."));
                return;
            }
            if (!decimal.TryParse(courierCostText, NumberStyles.Any, CultureInfo.InvariantCulture, out var courierCost) || courierCost < 0)
            {
                SafeSet(() => setError("Enter a valid courier charge expense."));
                return;
            }
            if (!decimal.TryParse(fineText, NumberStyles.Any, CultureInfo.InvariantCulture, out var fine) || fine < 0)
            {
                SafeSet(() => setError("Enter a valid customer fine amount."));
                return;
            }

            if (dialogs is not null)
            {
                var ok = await dialogs.Confirm(
                    "Record Delivery Return",
                    $"Return {selectedOrder.SaleNumber}?\nRefund: {UiHelpers.Money(refund, currency)}\nCourier Cost: {UiHelpers.Money(courierCost, currency)}\nFine: {UiHelpers.Money(fine, currency)}",
                    "Record Return",
                    "Cancel");
                if (!ok) return;
            }

            SafeSet(() =>
            {
                setSaving(true);
                setError(null);
            });
            try
            {
                await client.ReturnDeliveryAsync(new ReturnDeliveryInput
                {
                    SaleId = selectedOrder.SaleId,
                    ReturnDate = data.WorkingDate,
                    RefundAmount = refund,
                    CourierChargeExpense = courierCost,
                    CustomerFineAmount = fine,
                    Notes = returnNotes.Trim()
                });
                essentials.HapticClick();
                if (toaster is not null) await toaster.SuccessAsync($"{selectedOrder.SaleNumber} returned.");
                SafeSet(() =>
                {
                    setSelectedOrder(null);
                    setShowReturnForm(false);
                    setRefundText("0");
                    setCourierCostText("0");
                    setFineText("0");
                    setReturnNotes(string.Empty);
                });
                await LoadAsync();
            }
            catch (Exception ex)
            {
                SafeSet(() => setError(ex.Message));
            }
            finally
            {
                SafeSet(() => setSaving(false));
            }
        }

        void HandleCodSelectionChanged(IReadOnlyList<ClearingSaleItemDto> items)
        {
            setSelectedCod(items);
            var gross = items.Sum(x => x.GrossAmount);
            if (!codNetDirtyRef.Current || items.Count == 0)
            {
                codNetDirtyRef.Current = false;
                setCodNetInput(items.Count == 0 ? string.Empty : gross.ToString("0.00", CultureInfo.InvariantCulture));
            }
        }

        var (codGross, codMixedLocation) = UseMemo(() =>
            (selectedCod.Sum(x => x.GrossAmount), selectedCod.Select(x => x.StockLocationId).Distinct().Count() > 1),
            selectedCod);
        var codHasValidNet = decimal.TryParse(codNetInput, NumberStyles.Any, CultureInfo.InvariantCulture, out var codNet) && codNet >= 0 && codNet <= codGross;
        var codFee = codHasValidNet ? Math.Max(0, codGross - codNet) : 0m;
        var codFeePct = codGross > 0 && codHasValidNet ? Math.Round(codFee / codGross * 100m, 2) : 0m;

        async Task SettleCodPayoutAsync()
        {
            if (saving || data is null || !data.CanManagePayouts) return;
            if (selectedCod.Count == 0 || codMixedLocation || !codHasValidNet)
            {
                SafeSet(() => setError("Select COD rows from a single location and enter a valid net received amount."));
                return;
            }

            var first = selectedCod[0];
            if (dialogs is not null)
            {
                var ok = await dialogs.Confirm(
                    "Settle COD Payout",
                    $"Settle {selectedCod.Count} COD entries at {first.StockLocationName}?\nGross: {UiHelpers.Money(codGross, currency)}\nNet: {UiHelpers.Money(codNet, currency)}\nFee: {UiHelpers.Money(codFee, currency)}",
                    "Settle COD",
                    "Cancel");
                if (!ok) return;
            }

            SafeSet(() =>
            {
                setSaving(true);
                setError(null);
            });
            try
            {
                await client.RecordCodPayoutAsync(new RecordPayoutInput
                {
                    StockLocationId = first.StockLocationId,
                    Method = PaymentMethod.CashOnDelivery,
                    ClearingEntryIds = selectedCod.Select(x => x.Id).ToList(),
                    GrossAmount = codGross,
                    NetAmount = codNet,
                    BankAccountId = 0,
                    BusinessDate = data.WorkingDate,
                    Reference = string.IsNullOrWhiteSpace(codReference) ? null : codReference.Trim(),
                    Notes = codNotes.Trim()
                });
                essentials.HapticClick();
                if (toaster is not null) await toaster.SuccessAsync($"COD payout settled · {UiHelpers.Money(codNet, currency)}");
                SafeSet(() =>
                {
                    setSelectedCod([]);
                    setCodNetInput(string.Empty);
                    setCodReference(string.Empty);
                    setCodNotes(string.Empty);
                    codNetDirtyRef.Current = false;
                });
                await LoadAsync();
            }
            catch (Exception ex)
            {
                SafeSet(() => setError(ex.Message));
            }
            finally
            {
                SafeSet(() => setSaving(false));
            }
        }

        var subViewIndex = subView switch
        {
            "unsettled" => 1,
            "returns" => 2,
            "margin" => 3,
            _ => 0
        };

        var summary = data?.Summary;
        VisualNode kpiSection = summary is null
            ? UiHelpers.EmptyState(loading ? "Loading COD delivery…" : "No delivery data", "In-transit parcels and COD clearing appear here.")
            : isDesktop
                ? Grid("Auto", "*,*,*,*",
                    UiHelpers.KpiTile("In Transit", summary.PendingDeliveryCount.ToString(), UiHelpers.ShortMoney(summary.PendingDeliveryCodTotal, currency) + " COD", BrandTheme.Primary).GridColumn(0),
                    UiHelpers.KpiTile("Unsettled COD", UiHelpers.ShortMoney(summary.UnsettledCodAmount, currency), $"{summary.UnsettledCodCount} delivered", BrandTheme.Warning).GridColumn(1),
                    UiHelpers.KpiTile("Overdue >7d", UiHelpers.ShortMoney(summary.OverdueAmount, currency), $"{summary.OverdueCount} overdue", BrandTheme.Danger).GridColumn(2),
                    UiHelpers.KpiTile("Returns & Fines", summary.ReturnedCount.ToString(), $"{UiHelpers.ShortMoney(summary.TotalFinesCollected, currency)} fines", BrandTheme.Info).GridColumn(3)
                ).ColumnSpacing(10)
                : Grid("Auto,Auto", "*,*",
                    UiHelpers.KpiTile("In Transit", summary.PendingDeliveryCount.ToString(), UiHelpers.ShortMoney(summary.PendingDeliveryCodTotal, currency), BrandTheme.Primary, compact).GridRow(0).GridColumn(0),
                    UiHelpers.KpiTile("Unsettled COD", UiHelpers.ShortMoney(summary.UnsettledCodAmount, currency), $"{summary.UnsettledCodCount} items", BrandTheme.Warning, compact).GridRow(0).GridColumn(1),
                    UiHelpers.KpiTile("Overdue >7d", UiHelpers.ShortMoney(summary.OverdueAmount, currency), $"{summary.OverdueCount} overdue", BrandTheme.Danger, compact).GridRow(1).GridColumn(0),
                    UiHelpers.KpiTile("Returns & Fines", summary.ReturnedCount.ToString(), UiHelpers.ShortMoney(summary.TotalFinesCollected, currency), BrandTheme.Info, compact).GridRow(1).GridColumn(1)
                ).RowSpacing(8).ColumnSpacing(8);

        var filterRow = VStack(8,
            HScrollView(
                HStack(6,
                    [
                        UiHelpers.Chip("All Locations", !locationFilter.HasValue, () => setLocationFilter(null)),
                        ..(data?.Locations ?? []).Select(loc =>
                            UiHelpers.Chip(loc.Name, locationFilter == loc.Id, () => setLocationFilter(loc.Id)))
                    ]
                )
            ),
            Grid(compact ? "Auto" : "Auto", compact ? "*" : "*,Auto",
                HScrollView(
                    new ButtonGroup(
                    [
                        new ShinyButton().Text("In Transit").HeightRequest(34),
                        new ShinyButton().Text("Unsettled COD").HeightRequest(34),
                        new ShinyButton().Text("Returns").HeightRequest(34),
                        new ShinyButton().Text("Margin").HeightRequest(34)
                    ])
                    .SelectionMode(ButtonGroupSelectionMode.Single)
                    .SelectedIndex(subViewIndex)
                    .OnSelectionChanged((_, e) =>
                    {
                        var next = e.SelectedIndex switch
                        {
                            1 => "unsettled",
                            2 => "returns",
                            3 => "margin",
                            _ => "transit"
                        };
                        if (next != subView) setSubView(next);
                    })
                ).GridColumn(0),
                compact
                    ? null
                    : new ShinyButton()
                        .Text(loading ? "Refreshing…" : "Refresh")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .IsBusy(loading)
                        .HeightRequest(34)
                        .OnClicked(LoadAsync)
                        .GridColumn(1)
            )
        );

        VisualNode transitView = new ShinyDataGrid<PendingDeliveryOrderDto>()
            .ItemsSource(data?.PendingDeliveries ?? [])
            .Columns($"cod:transit:{_tier}:{currency}:{BrandTheme.IsDark}", () => BuildTransitColumns(currency, compact))
            .SortMode(DataGridSortMode.Single)
            .FilterMode(DataGridFilterMode.Toolbar)
            .SelectionMode(DataGridSelectionMode.Single)
            .Striped(true)
            .Bordered(true)
            .Dense(compact)
            .IsLoading(loading)
            .EmptyText("No orders in transit")
            .OnItemSelected(order =>
            {
                setSelectedOrder(order);
                setShowReturnForm(false);
                setSettleCodNow(false);
                if (order is not null)
                {
                    setRefundText(order.AdvancePaid.ToString("0.00", CultureInfo.InvariantCulture));
                }
            });

        VisualNode orderActionCard = RenderOrderActionCard(
            selectedOrder,
            currency,
            settleCodNow,
            setSettleCodNow,
            deliverRef,
            setDeliverRef,
            deliverNotes,
            setDeliverNotes,
            showReturnForm,
            setShowReturnForm,
            refundText,
            setRefundText,
            courierCostText,
            setCourierCostText,
            fineText,
            setFineText,
            returnNotes,
            setReturnNotes,
            saving,
            MarkDeliveredAsync,
            RecordReturnAsync,
            essentials,
            toaster);

        VisualNode unsettledCodGrid = new ShinyDataGrid<ClearingSaleItemDto>()
            .ItemsSource(data?.UnsettledCodEntries ?? [])
            .Columns($"cod:unsettled:{_tier}:{currency}:{BrandTheme.IsDark}", () => BuildUnsettledCodColumns(currency, compact))
            .SortMode(DataGridSortMode.Single)
            .FilterMode(DataGridFilterMode.Toolbar)
            .SelectionMode(DataGridSelectionMode.Multiple)
            .Striped(true)
            .Bordered(true)
            .Dense(compact)
            .IsLoading(loading)
            .EmptyText("No unsettled COD entries")
            .OnSelectionChanged(HandleCodSelectionChanged);

        VisualNode codPayoutCard = RenderCodPayoutCard(
            data?.CanManagePayouts == true,
            selectedCod.Count,
            codMixedLocation,
            codGross,
            codNetInput,
            v =>
            {
                codNetDirtyRef.Current = true;
                setCodNetInput(v);
            },
            codHasValidNet,
            codFee,
            codFeePct,
            codReference,
            setCodReference,
            codNotes,
            setCodNotes,
            currency,
            saving,
            SettleCodPayoutAsync);

        VisualNode bodyContent = subView switch
        {
            "unsettled" => compact
                ? Grid("*,Auto", "*",
                    unsettledCodGrid.GridRow(0),
                    selectedCod.Count > 0 ? ScrollView(codPayoutCard).MaximumHeightRequest(290).GridRow(1) : null
                ).RowSpacing(10)
                : Grid("*", "1.6*,1*",
                    unsettledCodGrid.GridColumn(0),
                    ScrollView(codPayoutCard).GridColumn(1)
                ).ColumnSpacing(12),

            "returns" => new ShinyDataGrid<ReturnedDeliveryRowDto>()
                .ItemsSource(data?.ReturnedDeliveries ?? [])
                .Columns($"cod:returns:{_tier}:{currency}:{BrandTheme.IsDark}", () => BuildReturnsColumns(currency, compact))
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Toolbar)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(compact)
                .IsLoading(loading)
                .EmptyText("No returned deliveries"),

            "margin" => Grid("Auto,*", "*",
                marginReport is not null
                    ? Grid("Auto", "*,*,*",
                        UiHelpers.KpiTile("Delivery Charged", UiHelpers.ShortMoney(marginReport.TotalDeliveryChargedAllOrders, currency), $"{marginReport.Orders.Count} orders", BrandTheme.Primary, compact).GridColumn(0),
                        UiHelpers.KpiTile("Actual Cost", UiHelpers.ShortMoney(marginReport.TotalActualDeliveryCostOnOrders, currency), $"{marginReport.ReturnedOrderCount} returns", BrandTheme.Warning, compact).GridColumn(1),
                        UiHelpers.KpiTile("Order Margin", UiHelpers.ShortMoney(marginReport.TotalOrderMargin, currency), "Charged minus cost", marginReport.TotalOrderMargin >= 0 ? BrandTheme.Success : BrandTheme.Danger, compact).GridColumn(2)
                    ).ColumnSpacing(8).GridRow(0)
                    : UiHelpers.EmptyState(loading ? "Loading margin report…" : "No margin data", "Delivery cost vs charged totals.").GridRow(0),

                new ShinyDataGrid<DeliveryMarginCourierSummaryDto>()
                    .ItemsSource(marginReport?.ByCourier ?? [])
                    .Columns($"cod:margin:{_tier}:{currency}:{BrandTheme.IsDark}", () => BuildMarginColumns(currency))
                    .SummaryRows(() => [BuildMarginSummary()])
                    .SortMode(DataGridSortMode.Single)
                    .SelectionMode(DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(compact)
                    .IsLoading(loading)
                    .EmptyText("No courier margin rows")
                    .GridRow(1)
            ).RowSpacing(10),

            _ => compact
                ? Grid("*,Auto", "*",
                    transitView.GridRow(0),
                    selectedOrder is not null ? ScrollView(orderActionCard).MaximumHeightRequest(320).GridRow(1) : null
                ).RowSpacing(10)
                : Grid("*", "1.55*,1*",
                    transitView.GridColumn(0),
                    ScrollView(orderActionCard).GridColumn(1)
                ).ColumnSpacing(12)
        };

        return Grid("Auto,Auto,Auto,*", "*",
            kpiSection.GridRow(0),
            filterRow.GridRow(1),
            error is not null ? UiHelpers.ErrorBanner(error).GridRow(2) : BoxView().HeightRequest(0).GridRow(2),
            bodyContent.GridRow(3)
        )
        .RowSpacing(10)
        .Padding(pad);
    }

    private static VisualNode RenderOrderActionCard(
        PendingDeliveryOrderDto? order,
        string currency,
        bool settleCodNow,
        Action<bool> setSettleCodNow,
        string deliverRef,
        Action<string> setDeliverRef,
        string deliverNotes,
        Action<string> setDeliverNotes,
        bool showReturnForm,
        Action<bool> setShowReturnForm,
        string refundText,
        Action<string> setRefundText,
        string courierCostText,
        Action<string> setCourierCostText,
        string fineText,
        Action<string> setFineText,
        string returnNotes,
        Action<string> setReturnNotes,
        bool saving,
        Func<Task> onMarkDelivered,
        Func<Task> onRecordReturn,
        DeviceEssentials essentials,
        IToaster? toaster)
    {
        if (order is null)
        {
            return UiHelpers.Card(
                UiHelpers.EmptyState("Select an order", "Tap any in-transit order to call the customer, mark delivered, or record a return."),
                padding: 16);
        }

        return UiHelpers.Card(
            VStack(10,
                VStack(2,
                    Label(order.SaleNumber).TextColor(BrandTheme.TextPrimary).FontSize(16).FontAttributes(FontAttributes.Bold),
                    Label($"{order.CustomerName ?? "Walk-in"} · {order.StockLocationName} · {order.DaysPending}d pending")
                        .TextColor(BrandTheme.TextSecondary).FontSize(12)
                ),

                !string.IsNullOrWhiteSpace(order.CustomerPhone)
                    ? HStack(8,
                        Label(order.CustomerPhone).TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold).VCenter(),
                        new ShinyButton()
                            .Text("Call")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(32)
                            .OnClicked(async () =>
                            {
                                if (!essentials.DialPhone(order.CustomerPhone!))
                                {
                                    await essentials.CopyTextAsync(order.CustomerPhone!);
                                    if (toaster is not null) await toaster.InfoAsync("Dialer unavailable — phone copied");
                                }
                            }),
                        new ShinyButton()
                            .Text("Copy")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Tonal)
                            .HeightRequest(32)
                            .OnClicked(async () =>
                            {
                                await essentials.CopyTextAsync(order.CustomerPhone!);
                                if (toaster is not null) await toaster.InfoAsync($"Copied {order.CustomerPhone}");
                            })
                    )
                    : null,

                Border(
                    VStack(5,
                        UiHelpers.InfoRow("Courier", string.IsNullOrWhiteSpace(order.DeliveryCourier) ? "—" : order.DeliveryCourier!),
                        UiHelpers.InfoRow("Tracking", string.IsNullOrWhiteSpace(order.TrackingNumber) ? "—" : order.TrackingNumber!),
                        UiHelpers.InfoRow("Order Total", UiHelpers.Money(order.OrderTotal, currency)),
                        UiHelpers.InfoRow("Pending COD", UiHelpers.Money(order.PendingCodAmount, currency), BrandTheme.Warning)
                    ).Padding(10)
                )
                .BackgroundColor(BrandTheme.CardElevated)
                .Stroke(BrandTheme.CardBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius)),

                !showReturnForm
                    ? VStack(8,
                        HStack(6,
                            UiHelpers.Chip(settleCodNow ? "✓ Settle COD Immediately" : "Settle COD Immediately", settleCodNow, () => setSettleCodNow(!settleCodNow))
                        ),
                        new TextEntry()
                            .Placeholder("Reference (optional)")
                            .Text(deliverRef)
                            .OnTextChanged((_, e) => setDeliverRef(e.NewTextValue ?? string.Empty))
                            .HeightRequest(40),
                        new TextEntry()
                            .Placeholder("Delivery notes (optional)")
                            .Text(deliverNotes)
                            .OnTextChanged((_, e) => setDeliverNotes(e.NewTextValue ?? string.Empty))
                            .HeightRequest(40),
                        Grid("Auto", "*,*",
                            new ShinyButton()
                                .Text(saving ? "Saving…" : "Mark Delivered")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(saving)
                                .HeightRequest(42)
                                .OnClicked(onMarkDelivered)
                                .GridColumn(0),
                            new ShinyButton()
                                .Text("Record Return")
                                .Type(ButtonType.Critical)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(42)
                                .OnClicked(() => setShowReturnForm(true))
                                .GridColumn(1)
                        ).ColumnSpacing(8)
                    )
                    : VStack(8,
                        Label("Record Return")
                            .TextColor(BrandTheme.Danger)
                            .FontSize(14)
                            .FontAttributes(FontAttributes.Bold),
                        new TextEntry()
                            .Placeholder("Refund amount")
                            .Text(refundText)
                            .OnTextChanged((_, e) => setRefundText(e.NewTextValue ?? string.Empty))
                            .HeightRequest(40),
                        new TextEntry()
                            .Placeholder("Courier charge expense")
                            .Text(courierCostText)
                            .OnTextChanged((_, e) => setCourierCostText(e.NewTextValue ?? string.Empty))
                            .HeightRequest(40),
                        new TextEntry()
                            .Placeholder("Customer fine amount")
                            .Text(fineText)
                            .OnTextChanged((_, e) => setFineText(e.NewTextValue ?? string.Empty))
                            .HeightRequest(40),
                        new TextEntry()
                            .Placeholder("Return reason / notes")
                            .Text(returnNotes)
                            .OnTextChanged((_, e) => setReturnNotes(e.NewTextValue ?? string.Empty))
                            .HeightRequest(40),
                        Grid("Auto", "*,*",
                            new ShinyButton()
                                .Text(saving ? "Saving…" : "Confirm Return")
                                .Type(ButtonType.Critical)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(saving)
                                .HeightRequest(42)
                                .OnClicked(onRecordReturn)
                                .GridColumn(0),
                            new ShinyButton()
                                .Text("Cancel")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(42)
                                .OnClicked(() => setShowReturnForm(false))
                                .GridColumn(1)
                        ).ColumnSpacing(8)
                    )
            ),
            padding: 14);
    }

    private static VisualNode RenderCodPayoutCard(
        bool canManage,
        int selectedCount,
        bool mixedLocation,
        decimal grossTotal,
        string netInput,
        Action<string> setNetInput,
        bool hasValidNet,
        decimal feeAmount,
        decimal feePercent,
        string reference,
        Action<string> setReference,
        string notes,
        Action<string> setNotes,
        string currency,
        bool saving,
        Func<Task> onSettle)
    {
        if (!canManage)
        {
            return UiHelpers.Card(
                UiHelpers.EmptyState("View-only COD queue", "You do not have permission to record COD payouts."),
                padding: 16);
        }

        return UiHelpers.Card(
            VStack(10,
                Label("Batch COD Payout")
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(15)
                    .FontAttributes(FontAttributes.Bold),

                mixedLocation
                    ? Border(
                        Label("All selected COD entries must belong to the same location.")
                            .TextColor(BrandTheme.WarningSoftFg).FontSize(12).Padding(10, 8)
                    )
                    .BackgroundColor(BrandTheme.WarningSoft)
                    .Stroke(BrandTheme.WarningSoftBorder)
                    .StrokeThickness(1)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                    : null,

                Border(
                    VStack(5,
                        UiHelpers.InfoRow("Selected", selectedCount.ToString()),
                        UiHelpers.InfoRow("Gross COD", UiHelpers.Money(grossTotal, currency)),
                        UiHelpers.InfoRow("Courier Fee", hasValidNet ? UiHelpers.Money(feeAmount, currency) : "—", BrandTheme.Warning),
                        UiHelpers.InfoRow("Effective %", hasValidNet ? $"{feePercent:0.00}%" : "—", BrandTheme.Warning)
                    ).Padding(10)
                )
                .BackgroundColor(BrandTheme.CardElevated)
                .Stroke(BrandTheme.CardBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius)),

                new TextEntry()
                    .Placeholder("Net received from courier")
                    .Text(netInput)
                    .OnTextChanged((_, e) => setNetInput(e.NewTextValue ?? string.Empty))
                    .HeightRequest(40),
                new TextEntry()
                    .Placeholder("Bank / payout reference (optional)")
                    .Text(reference)
                    .OnTextChanged((_, e) => setReference(e.NewTextValue ?? string.Empty))
                    .HeightRequest(40),
                new TextEntry()
                    .Placeholder("Notes (optional)")
                    .Text(notes)
                    .OnTextChanged((_, e) => setNotes(e.NewTextValue ?? string.Empty))
                    .HeightRequest(40),

                new ShinyButton()
                    .Text(saving ? "Settling…" : "Settle COD Payout")
                    .Type(ButtonType.Primary)
                    .Appearance(ButtonAppearance.Filled)
                    .IsBusy(saving)
                    .IsEnabled(selectedCount > 0 && !mixedLocation && hasValidNet && !saving)
                    .HeightRequest(42)
                    .OnClicked(onSettle)
            ),
            padding: 14);
    }

    private static IReadOnlyList<DataGridColumn> BuildTransitColumns(string currency, bool compact)
    {
        var cols = new List<DataGridColumn>
        {
            new()
            {
                Title = "Sale #",
                PropertyName = nameof(PendingDeliveryOrderDto.SaleNumber),
                Width = new GridLength(1.05, GridUnitType.Star),
                ValueGetter = x => ((PendingDeliveryOrderDto)x).SaleNumber
            },
            new()
            {
                Title = "Customer",
                PropertyName = nameof(PendingDeliveryOrderDto.CustomerName),
                Width = new GridLength(1.3, GridUnitType.Star),
                NullText = "Walk-in",
                ValueGetter = x => ((PendingDeliveryOrderDto)x).CustomerName
            }
        };

        if (!compact)
        {
            cols.Add(new()
            {
                Title = "Courier",
                PropertyName = nameof(PendingDeliveryOrderDto.DeliveryCourier),
                Width = new GridLength(1.0, GridUnitType.Star),
                NullText = "—",
                ValueGetter = x => ((PendingDeliveryOrderDto)x).DeliveryCourier
            });
        }

        cols.Add(new()
        {
            Title = "Age",
            PropertyName = nameof(PendingDeliveryOrderDto.DaysPending),
            Width = new GridLength(0.6, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((PendingDeliveryOrderDto)x).DaysPending,
            TextFormatter = v => v is int d ? $"{d}d" : "—",
            CellStyle = x => x is PendingDeliveryOrderDto o
                ? new DataGridCellStyle
                {
                    TextColor = o.DaysPending > 7 ? BrandTheme.Danger : o.DaysPending >= 3 ? BrandTheme.Warning : BrandTheme.TextSecondary,
                    FontAttributes = o.DaysPending > 7 ? FontAttributes.Bold : FontAttributes.None
                }
                : null
        });

        cols.Add(new()
        {
            Title = "COD Due",
            PropertyName = nameof(PendingDeliveryOrderDto.PendingCodAmount),
            Width = new GridLength(1.1, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((PendingDeliveryOrderDto)x).PendingCodAmount,
            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
        });

        return cols;
    }

    private static IReadOnlyList<DataGridColumn> BuildUnsettledCodColumns(string currency, bool compact)
    {
        var cols = new List<DataGridColumn>
        {
            new()
            {
                Title = "Sale #",
                PropertyName = nameof(ClearingSaleItemDto.SaleNumber),
                Width = new GridLength(1.05, GridUnitType.Star),
                ValueGetter = x => ((ClearingSaleItemDto)x).SaleNumber ?? $"#{((ClearingSaleItemDto)x).Id}"
            },
            new()
            {
                Title = "Customer",
                PropertyName = nameof(ClearingSaleItemDto.CustomerName),
                Width = new GridLength(1.2, GridUnitType.Star),
                NullText = "—",
                ValueGetter = x => ((ClearingSaleItemDto)x).CustomerName
            }
        };

        if (!compact)
        {
            cols.Add(new()
            {
                Title = "Courier",
                PropertyName = nameof(ClearingSaleItemDto.DeliveryCourier),
                Width = new GridLength(0.95, GridUnitType.Star),
                NullText = "—",
                ValueGetter = x => ((ClearingSaleItemDto)x).DeliveryCourier
            });
            cols.Add(new()
            {
                Title = "Location",
                PropertyName = nameof(ClearingSaleItemDto.StockLocationName),
                Width = new GridLength(1.0, GridUnitType.Star),
                ValueGetter = x => ((ClearingSaleItemDto)x).StockLocationName
            });
        }

        cols.Add(new()
        {
            Title = "Wait",
            PropertyName = nameof(ClearingSaleItemDto.DaysWaiting),
            Width = new GridLength(0.6, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((ClearingSaleItemDto)x).DaysWaiting,
            TextFormatter = v => v is int d ? $"{d}d" : "—"
        });

        cols.Add(new()
        {
            Title = "COD",
            PropertyName = nameof(ClearingSaleItemDto.GrossAmount),
            Width = new GridLength(1.05, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((ClearingSaleItemDto)x).GrossAmount,
            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
        });

        return cols;
    }

    private static IReadOnlyList<DataGridColumn> BuildReturnsColumns(string currency, bool compact)
    {
        var cols = new List<DataGridColumn>
        {
            new()
            {
                Title = "Sale #",
                PropertyName = nameof(ReturnedDeliveryRowDto.SaleNumber),
                Width = new GridLength(1.0, GridUnitType.Star),
                ValueGetter = x => ((ReturnedDeliveryRowDto)x).SaleNumber
            },
            new()
            {
                Title = "Customer",
                PropertyName = nameof(ReturnedDeliveryRowDto.CustomerName),
                Width = new GridLength(1.2, GridUnitType.Star),
                NullText = "—",
                ValueGetter = x => ((ReturnedDeliveryRowDto)x).CustomerName
            }
        };

        if (!compact)
        {
            cols.Add(new()
            {
                Title = "Courier",
                PropertyName = nameof(ReturnedDeliveryRowDto.DeliveryCourier),
                Width = new GridLength(0.9, GridUnitType.Star),
                NullText = "—",
                ValueGetter = x => ((ReturnedDeliveryRowDto)x).DeliveryCourier
            });
            cols.Add(new()
            {
                Title = "Returned",
                PropertyName = nameof(ReturnedDeliveryRowDto.ReturnedAt),
                Width = new GridLength(0.9, GridUnitType.Star),
                ValueGetter = x => ((ReturnedDeliveryRowDto)x).ReturnedAt.ToLocalTime().ToString("MMM d")
            });
        }

        cols.Add(new()
        {
            Title = "Refund",
            PropertyName = nameof(ReturnedDeliveryRowDto.RefundedAmount),
            Width = new GridLength(0.95, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((ReturnedDeliveryRowDto)x).RefundedAmount,
            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
        });
        cols.Add(new()
        {
            Title = "Courier Cost",
            PropertyName = nameof(ReturnedDeliveryRowDto.CourierChargeExpense),
            Width = new GridLength(0.95, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((ReturnedDeliveryRowDto)x).CourierChargeExpense,
            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
        });
        cols.Add(new()
        {
            Title = "Fine",
            PropertyName = nameof(ReturnedDeliveryRowDto.CustomerFineAmount),
            Width = new GridLength(0.9, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((ReturnedDeliveryRowDto)x).CustomerFineAmount,
            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
            CellStyle = x => x is ReturnedDeliveryRowDto r && r.CustomerFineAmount > 0
                ? new DataGridCellStyle { TextColor = BrandTheme.Success, FontAttributes = FontAttributes.Bold }
                : null
        });

        return cols;
    }

    private static IReadOnlyList<DataGridColumn> BuildMarginColumns(string currency) =>
    [
        new()
        {
            Title = "Courier",
            PropertyName = nameof(DeliveryMarginCourierSummaryDto.Courier),
            Width = new GridLength(1.4, GridUnitType.Star),
            ValueGetter = x => ((DeliveryMarginCourierSummaryDto)x).Courier
        },
        new()
        {
            Title = "Orders",
            PropertyName = nameof(DeliveryMarginCourierSummaryDto.OrderCount),
            Width = new GridLength(0.7, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((DeliveryMarginCourierSummaryDto)x).OrderCount
        },
        new()
        {
            Title = "COD Total",
            PropertyName = nameof(DeliveryMarginCourierSummaryDto.TotalCodAmount),
            Width = new GridLength(1.1, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((DeliveryMarginCourierSummaryDto)x).TotalCodAmount,
            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
        },
        new()
        {
            Title = "Charged",
            PropertyName = nameof(DeliveryMarginCourierSummaryDto.TotalDeliveryCharged),
            Width = new GridLength(1.0, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((DeliveryMarginCourierSummaryDto)x).TotalDeliveryCharged,
            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
        },
        new()
        {
            Title = "Actual Cost",
            PropertyName = nameof(DeliveryMarginCourierSummaryDto.TotalActualCost),
            Width = new GridLength(1.0, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((DeliveryMarginCourierSummaryDto)x).TotalActualCost,
            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
        },
        new()
        {
            Title = "Margin",
            PropertyName = nameof(DeliveryMarginCourierSummaryDto.TotalMargin),
            Width = new GridLength(1.0, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((DeliveryMarginCourierSummaryDto)x).TotalMargin,
            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
            CellStyle = x => x is DeliveryMarginCourierSummaryDto m
                ? new DataGridCellStyle
                {
                    TextColor = m.TotalMargin >= 0 ? BrandTheme.Success : BrandTheme.Danger,
                    FontAttributes = FontAttributes.Bold
                }
                : null
        }
    ];

    private static DataGridSummaryRow BuildMarginSummary()
    {
        var row = new DataGridSummaryRow { Scope = DataGridSummaryScope.Grid };
        row.Cells.Add(new DataGridSummaryCell { Column = nameof(DeliveryMarginCourierSummaryDto.Courier), Text = "Total", Bold = true });
        row.Cells.Add(new DataGridSummaryCell { Column = nameof(DeliveryMarginCourierSummaryDto.OrderCount), Aggregate = DataGridAggregateType.Sum, StringFormat = "0", Bold = true, Alignment = DataGridCellAlignment.End });
        foreach (var col in new[]
        {
            nameof(DeliveryMarginCourierSummaryDto.TotalCodAmount),
            nameof(DeliveryMarginCourierSummaryDto.TotalDeliveryCharged),
            nameof(DeliveryMarginCourierSummaryDto.TotalActualCost),
            nameof(DeliveryMarginCourierSummaryDto.TotalMargin)
        })
        {
            row.Cells.Add(new DataGridSummaryCell
            {
                Column = col,
                Aggregate = DataGridAggregateType.Sum,
                StringFormat = "N2",
                Bold = true,
                Alignment = DataGridCellAlignment.End
            });
        }
        return row;
    }
}
