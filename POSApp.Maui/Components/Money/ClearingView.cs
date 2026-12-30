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

public sealed class ClearingView : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;

    public ClearingView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var client = Component.Services.GetRequiredService<IPaymentClearingClient>();
        var cache = Component.Services.GetRequiredService<AppDataCache>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var dialogs = Component.Services.GetService<IDialogService>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var compact = _tier == LayoutTier.Phone;
        var isDesktop = _tier == LayoutTier.Desktop;
        var pad = new Thickness(compact ? 14 : 20);

        var (data, setData) = UseState<PaymentClearingPageData?>(cache.Get<PaymentClearingPageData>("money:clearing"));
        var (locationFilter, setLocationFilter) = UseState<int?>(null);
        var (methodFilter, setMethodFilter) = UseState<PaymentMethod?>(null);
        var (subView, setSubView) = UseState("pending");
        var (loading, setLoading) = UseState(false);
        var (saving, setSaving) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var (selectedItems, setSelectedItems) = UseState<IReadOnlyList<ClearingSaleItemDto>>([]);
        var (netInput, setNetInput) = UseState(string.Empty);
        var (reference, setReference) = UseState(string.Empty);
        var (notes, setNotes) = UseState(string.Empty);

        var mountedRef = UseRef(true);
        var loadCtsRef = UseRef<CancellationTokenSource?>(null);
        var netDirtyRef = UseRef(false);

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
                var res = await client.ReadAsync(locationFilter, methodFilter, ct);
                if (ct.IsCancellationRequested) return;
                if (!locationFilter.HasValue && !methodFilter.HasValue)
                {
                    cache.Set("money:clearing", res);
                }
                SafeSet(() =>
                {
                    setData(res);
                    setSelectedItems([]);
                    netDirtyRef.Current = false;
                    setNetInput(string.Empty);
                });
            }
            catch (OperationCanceledException) { }
            catch (InventoryRequestException ex)
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setError(ex.Message));
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setError($"Unable to load clearing queue. {ex.Message}"));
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
        }, [locationFilter, methodFilter]);

        void HandleSelectionChanged(IReadOnlyList<ClearingSaleItemDto> items)
        {
            setSelectedItems(items);
            var gross = items.Sum(x => x.GrossAmount);
            if (!netDirtyRef.Current || items.Count == 0)
            {
                netDirtyRef.Current = false;
                setNetInput(items.Count == 0 ? string.Empty : gross.ToString("0.00", CultureInfo.InvariantCulture));
            }
        }

        var (grossTotal, isMixed, distinctLocations, distinctMethods) = UseMemo(() =>
        {
            var locs = selectedItems.Select(x => x.StockLocationId).Distinct().Count();
            var methods = selectedItems.Select(x => x.Method).Distinct().Count();
            return (selectedItems.Sum(x => x.GrossAmount), locs > 1 || methods > 1, locs, methods);
        }, selectedItems);
        var hasValidNet = decimal.TryParse(netInput, NumberStyles.Any, CultureInfo.InvariantCulture, out var netAmount) && netAmount >= 0 && netAmount <= grossTotal;
        var feeAmount = hasValidNet ? Math.Max(0, grossTotal - netAmount) : 0m;
        var feePercent = grossTotal > 0 && hasValidNet ? Math.Round(feeAmount / grossTotal * 100m, 2) : 0m;

        async Task SettlePayoutAsync()
        {
            if (saving || data is null || !data.CanManagePayouts) return;
            if (selectedItems.Count == 0)
            {
                SafeSet(() => setError("Select at least one unsettled payment to settle."));
                return;
            }
            if (isMixed)
            {
                SafeSet(() => setError("All selected entries must share the same location and payment method."));
                return;
            }
            if (!hasValidNet)
            {
                SafeSet(() => setError("Enter a valid net received amount (between 0 and gross total)."));
                return;
            }

            var first = selectedItems[0];
            if (dialogs is not null)
            {
                var ok = await dialogs.Confirm(
                    "Settle Payout",
                    $"Settle {selectedItems.Count} {FormatMethod(first.Method)} entries at {first.StockLocationName}?\nGross: {UiHelpers.Money(grossTotal, currency)}\nNet: {UiHelpers.Money(netAmount, currency)}\nFee: {UiHelpers.Money(feeAmount, currency)} ({feePercent:0.00}%)",
                    "Settle Payout",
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
                var input = new RecordPayoutInput
                {
                    StockLocationId = first.StockLocationId,
                    Method = first.Method,
                    ClearingEntryIds = selectedItems.Select(x => x.Id).ToList(),
                    GrossAmount = grossTotal,
                    NetAmount = netAmount,
                    BankAccountId = 0,
                    BusinessDate = data.WorkingDate,
                    Reference = string.IsNullOrWhiteSpace(reference) ? null : reference.Trim(),
                    Notes = notes.Trim()
                };
                await client.RecordPayoutAsync(input);
                essentials.HapticClick();
                if (toaster is not null) await toaster.SuccessAsync($"Payout settled · {UiHelpers.Money(netAmount, currency)}");
                SafeSet(() =>
                {
                    setSelectedItems([]);
                    setNetInput(string.Empty);
                    setReference(string.Empty);
                    setNotes(string.Empty);
                    netDirtyRef.Current = false;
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

        var methodIndex = methodFilter switch
        {
            PaymentMethod.Card => 1,
            PaymentMethod.MobileWallet => 2,
            _ => 0
        };
        var subViewIndex = subView switch
        {
            "ageing" => 1,
            "history" => 2,
            _ => 0
        };

        var summary = data?.Summary;
        VisualNode kpiSection = summary is null
            ? UiHelpers.EmptyState(loading ? "Loading clearing summary…" : "No clearing data", "Card & wallet settlements appear here.")
            : isDesktop
                ? Grid("Auto", "*,*,*,*",
                    UiHelpers.KpiTile("Card Awaiting", UiHelpers.ShortMoney(summary.CardAwaiting, currency), "Unsettled card sales", BrandTheme.Primary).GridColumn(0),
                    UiHelpers.KpiTile("Mobile Wallet Awaiting", UiHelpers.ShortMoney(summary.MobileWalletAwaiting, currency), "Unsettled wallet sales", BrandTheme.Info).GridColumn(1),
                    UiHelpers.KpiTile("Total Pending", UiHelpers.ShortMoney(summary.TotalAwaiting, currency), $"{summary.UnsettledCount} entries", BrandTheme.Warning).GridColumn(2),
                    UiHelpers.KpiTile("Overdue >7d", UiHelpers.ShortMoney(summary.OverdueAmount, currency), $"{summary.OverdueCount} overdue", BrandTheme.Danger).GridColumn(3)
                ).ColumnSpacing(10)
                : Grid("Auto,Auto", "*,*",
                    UiHelpers.KpiTile("Card Awaiting", UiHelpers.ShortMoney(summary.CardAwaiting, currency), "Unsettled card", BrandTheme.Primary, compact).GridRow(0).GridColumn(0),
                    UiHelpers.KpiTile("Wallet Awaiting", UiHelpers.ShortMoney(summary.MobileWalletAwaiting, currency), "Unsettled wallet", BrandTheme.Info, compact).GridRow(0).GridColumn(1),
                    UiHelpers.KpiTile("Total Pending", UiHelpers.ShortMoney(summary.TotalAwaiting, currency), $"{summary.UnsettledCount} entries", BrandTheme.Warning, compact).GridRow(1).GridColumn(0),
                    UiHelpers.KpiTile("Overdue >7d", UiHelpers.ShortMoney(summary.OverdueAmount, currency), $"{summary.OverdueCount} overdue", BrandTheme.Danger, compact).GridRow(1).GridColumn(1)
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
            Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "Auto,*,Auto",
                new ButtonGroup(
                [
                    new ShinyButton().Text("All").HeightRequest(34),
                    new ShinyButton().Text("Card").HeightRequest(34),
                    new ShinyButton().Text("Mobile Wallet").HeightRequest(34)
                ])
                .SelectionMode(ButtonGroupSelectionMode.Single)
                .SelectedIndex(methodIndex)
                .OnSelectionChanged((_, e) =>
                {
                    PaymentMethod? next = e.SelectedIndex switch
                    {
                        1 => PaymentMethod.Card,
                        2 => PaymentMethod.MobileWallet,
                        _ => null
                    };
                    if (next != methodFilter) setMethodFilter(next);
                })
                .GridRow(0)
                .GridColumn(0),

                HScrollView(
                    new ButtonGroup(
                    [
                        new ShinyButton().Text("Pending").HeightRequest(34),
                        new ShinyButton().Text("Ageing").HeightRequest(34),
                        new ShinyButton().Text("History").HeightRequest(34)
                    ])
                    .SelectionMode(ButtonGroupSelectionMode.Single)
                    .SelectedIndex(subViewIndex)
                    .OnSelectionChanged((_, e) =>
                    {
                        var next = e.SelectedIndex switch
                        {
                            1 => "ageing",
                            2 => "history",
                            _ => "pending"
                        };
                        if (next != subView) setSubView(next);
                    })
                )
                .GridRow(compact ? 1 : 0)
                .GridColumn(compact ? 0 : 1)
                .HStart(),

                compact
                    ? null
                    : new ShinyButton()
                        .Text(loading ? "Refreshing…" : "Refresh")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .IsBusy(loading)
                        .HeightRequest(34)
                        .OnClicked(LoadAsync)
                        .GridRow(0)
                        .GridColumn(2)
            )
            .ColumnSpacing(10)
            .RowSpacing(8)
        );

        VisualNode pendingGrid = new ShinyDataGrid<ClearingSaleItemDto>()
            .ItemsSource(data?.PendingSales ?? [])
            .Columns($"clearing:pending:{_tier}:{currency}:{BrandTheme.IsDark}", () => BuildPendingColumns(currency, compact))
            .SortMode(DataGridSortMode.Single)
            .FilterMode(DataGridFilterMode.Toolbar)
            .SelectionMode(DataGridSelectionMode.Multiple)
            .Striped(true)
            .Bordered(true)
            .Dense(compact)
            .IsLoading(loading)
            .EmptyText("No unsettled card or wallet payments")
            .OnSelectionChanged(HandleSelectionChanged);

        VisualNode settleCard = RenderSettleCard(
            data?.CanManagePayouts == true,
            selectedItems.Count,
            isMixed,
            distinctLocations > 1,
            distinctMethods > 1,
            grossTotal,
            netInput,
            v =>
            {
                netDirtyRef.Current = true;
                setNetInput(v);
            },
            hasValidNet,
            feeAmount,
            feePercent,
            reference,
            setReference,
            notes,
            setNotes,
            currency,
            saving,
            SettlePayoutAsync);

        VisualNode mainContent = subView switch
        {
            "ageing" => new ShinyDataGrid<ClearingAgeingDto>()
                .ItemsSource(data?.AgeingRows ?? [])
                .Columns($"clearing:ageing:{_tier}:{currency}:{BrandTheme.IsDark}", () => BuildAgeingColumns(currency))
                .SummaryRows(() => [BuildAgeingSummary()])
                .SortMode(DataGridSortMode.Single)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(compact)
                .IsLoading(loading)
                .EmptyText("No ageing balances"),

            "history" => new ShinyDataGrid<PayoutHistoryRowDto>()
                .ItemsSource(data?.PayoutHistory ?? [])
                .Columns($"clearing:history:{_tier}:{currency}:{BrandTheme.IsDark}", () => BuildHistoryColumns(currency, compact))
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Toolbar)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(compact)
                .IsLoading(loading)
                .EmptyText("No payouts recorded yet"),

            _ => compact
                ? Grid("*,Auto", "*",
                    pendingGrid.GridRow(0),
                    selectedItems.Count > 0
                        ? RenderStickySettleBar(
                            data?.CanManagePayouts == true,
                            selectedItems.Count,
                            isMixed,
                            grossTotal,
                            netInput,
                            v =>
                            {
                                netDirtyRef.Current = true;
                                setNetInput(v);
                            },
                            hasValidNet,
                            feeAmount,
                            currency,
                            saving,
                            SettlePayoutAsync)
                            .GridRow(1)
                        : null
                ).RowSpacing(10)
                : Grid("*", "1.6*,1*",
                    pendingGrid.GridColumn(0),
                    ScrollView(settleCard).GridColumn(1)
                ).ColumnSpacing(12)
        };

        return Grid("Auto,Auto,Auto,*", "*",
            kpiSection.GridRow(0),
            filterRow.GridRow(1),
            error is not null ? UiHelpers.ErrorBanner(error).GridRow(2) : BoxView().HeightRequest(0).GridRow(2),
            mainContent.GridRow(3)
        )
        .RowSpacing(10)
        .Padding(pad);
    }

    private static VisualNode RenderSettleCard(
        bool canManage,
        int selectedCount,
        bool isMixed,
        bool mixedLocation,
        bool mixedMethod,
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
                UiHelpers.EmptyState("View-only clearing queue", "You do not have permission to settle payouts."),
                padding: 16);
        }

        return UiHelpers.Card(
            VStack(12,
                Label("Batch Settle Payout")
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(15)
                    .FontAttributes(FontAttributes.Bold),

                Label("Select one or more rows from the same location and payment method to record a bank payout.")
                    .TextColor(BrandTheme.TextMuted)
                    .FontSize(12),

                isMixed
                    ? WarningBanner(mixedLocation && mixedMethod
                        ? "Mixed locations and payment methods selected. Choose rows from one location and one method."
                        : mixedLocation
                            ? "Mixed locations selected. All rows in a payout must belong to the same location."
                            : "Mixed payment methods selected. All rows in a payout must use the same method.")
                    : null,

                Border(
                    VStack(6,
                        UiHelpers.InfoRow("Selected Count", selectedCount.ToString()),
                        UiHelpers.InfoRow("Gross Total", UiHelpers.Money(grossTotal, currency)),
                        UiHelpers.InfoRow("Processing Fee", hasValidNet ? UiHelpers.Money(feeAmount, currency) : "—", BrandTheme.Warning),
                        UiHelpers.InfoRow("Effective %", hasValidNet ? $"{feePercent:0.00}%" : "—", BrandTheme.Warning)
                    )
                    .Padding(12)
                )
                .BackgroundColor(BrandTheme.CardElevated)
                .Stroke(BrandTheme.CardBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius)),

                VStack(4,
                    Label("Net Received").TextColor(BrandTheme.TextSecondary).FontSize(12).FontAttributes(FontAttributes.Bold),
                    new TextEntry()
                        .Placeholder("Amount deposited to bank")
                        .Text(netInput)
                        .OnTextChanged((_, e) => setNetInput(e.NewTextValue ?? string.Empty))
                        .HeightRequest(42)
                ),

                VStack(4,
                    Label("Bank Reference").TextColor(BrandTheme.TextSecondary).FontSize(12).FontAttributes(FontAttributes.Bold),
                    new TextEntry()
                        .Placeholder("Slip / TXN reference (optional)")
                        .Text(reference)
                        .OnTextChanged((_, e) => setReference(e.NewTextValue ?? string.Empty))
                        .HeightRequest(42)
                ),

                VStack(4,
                    Label("Notes").TextColor(BrandTheme.TextSecondary).FontSize(12).FontAttributes(FontAttributes.Bold),
                    new TextEntry()
                        .Placeholder("Settlement memo (optional)")
                        .Text(notes)
                        .OnTextChanged((_, e) => setNotes(e.NewTextValue ?? string.Empty))
                        .HeightRequest(42)
                ),

                new ShinyButton()
                    .Text(saving ? "Settling…" : "Settle Payout")
                    .Type(ButtonType.Primary)
                    .Appearance(ButtonAppearance.Filled)
                    .IsBusy(saving)
                    .IsEnabled(selectedCount > 0 && !isMixed && hasValidNet && !saving)
                    .HeightRequest(44)
                    .OnClicked(onSettle)
            ),
            padding: 16);
    }

    private static VisualNode RenderStickySettleBar(
        bool canManage,
        int selectedCount,
        bool isMixed,
        decimal grossTotal,
        string netInput,
        Action<string> setNetInput,
        bool hasValidNet,
        decimal feeAmount,
        string currency,
        bool saving,
        Func<Task> onSettle)
    {
        return UiHelpers.Card(
            VStack(8,
                isMixed ? WarningBanner("Select entries with matching location & method.") : null,
                Grid("Auto", "*,Auto",
                    VStack(1,
                        Label($"{selectedCount} selected · Gross {UiHelpers.ShortMoney(grossTotal, currency)}")
                            .TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold),
                        Label(hasValidNet ? $"Fee {UiHelpers.ShortMoney(feeAmount, currency)}" : "Enter valid net")
                            .TextColor(BrandTheme.Warning).FontSize(11)
                    ).VCenter().GridColumn(0),
                    canManage
                        ? new ShinyButton()
                            .Text(saving ? "Settling…" : "Settle")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .IsBusy(saving)
                            .IsEnabled(!isMixed && hasValidNet && !saving)
                            .HeightRequest(38)
                            .OnClicked(onSettle)
                            .GridColumn(1)
                        : null
                ),
                canManage
                    ? new TextEntry()
                        .Placeholder("Net received amount")
                        .Text(netInput)
                        .OnTextChanged((_, e) => setNetInput(e.NewTextValue ?? string.Empty))
                        .HeightRequest(40)
                    : null
            ),
            padding: 12);
    }

    private static Border WarningBanner(string message) =>
        Border(
            HStack(8,
                BoxView().WidthRequest(4).CornerRadius(2).Color(BrandTheme.WarningSoftFg).VFill(),
                Label(message)
                    .TextColor(BrandTheme.WarningSoftFg)
                    .FontSize(12)
                    .LineBreakMode(LineBreakMode.WordWrap)
                    .VCenter()
            )
            .Padding(10, 8)
        )
        .BackgroundColor(BrandTheme.WarningSoft)
        .Stroke(BrandTheme.WarningSoftBorder)
        .StrokeThickness(1)
        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));

    private static IReadOnlyList<DataGridColumn> BuildPendingColumns(string currency, bool compact)
    {
        var cols = new List<DataGridColumn>
        {
            new()
            {
                Title = "Sale #",
                PropertyName = nameof(ClearingSaleItemDto.SaleNumber),
                Width = new GridLength(1.1, GridUnitType.Star),
                ValueGetter = x => ((ClearingSaleItemDto)x).SaleNumber ?? $"#{((ClearingSaleItemDto)x).SaleId ?? ((ClearingSaleItemDto)x).Id}"
            },
            new()
            {
                Title = "Method",
                PropertyName = nameof(ClearingSaleItemDto.Method),
                Width = new GridLength(1.0, GridUnitType.Star),
                ValueGetter = x => FormatMethod(((ClearingSaleItemDto)x).Method)
            }
        };

        if (!compact)
        {
            cols.Add(new()
            {
                Title = "Location",
                PropertyName = nameof(ClearingSaleItemDto.StockLocationName),
                Width = new GridLength(1.1, GridUnitType.Star),
                ValueGetter = x => ((ClearingSaleItemDto)x).StockLocationName
            });
            cols.Add(new()
            {
                Title = "Date",
                PropertyName = nameof(ClearingSaleItemDto.BusinessDate),
                Width = new GridLength(0.95, GridUnitType.Star),
                ValueGetter = x => ((ClearingSaleItemDto)x).BusinessDate.ToString("MMM d")
            });
        }

        cols.Add(new()
        {
            Title = "Wait",
            PropertyName = nameof(ClearingSaleItemDto.DaysWaiting),
            Width = new GridLength(90, GridUnitType.Absolute),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((ClearingSaleItemDto)x).DaysWaiting,
            TextFormatter = v => v is int d ? $"{d}d" : "—",
            CellStyle = x => x is ClearingSaleItemDto item
                ? new DataGridCellStyle
                {
                    TextColor = item.DaysWaiting > 7 ? BrandTheme.Danger : item.DaysWaiting >= 3 ? BrandTheme.Warning : BrandTheme.TextSecondary,
                    FontAttributes = item.DaysWaiting > 7 ? FontAttributes.Bold : FontAttributes.None
                }
                : null
        });

        cols.Add(new()
        {
            Title = "Gross",
            PropertyName = nameof(ClearingSaleItemDto.GrossAmount),
            Width = new GridLength(1.1, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((ClearingSaleItemDto)x).GrossAmount,
            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
        });

        return cols;
    }

    private static IReadOnlyList<DataGridColumn> BuildAgeingColumns(string currency) =>
    [
        new()
        {
            Title = "Location",
            PropertyName = nameof(ClearingAgeingDto.LocationName),
            Width = new GridLength(1.4, GridUnitType.Star),
            ValueGetter = x => ((ClearingAgeingDto)x).LocationName
        },
        new()
        {
            Title = "Method",
            PropertyName = nameof(ClearingAgeingDto.Method),
            Width = new GridLength(1.0, GridUnitType.Star),
            ValueGetter = x => FormatMethod(((ClearingAgeingDto)x).Method)
        },
        new()
        {
            Title = "<3d",
            PropertyName = nameof(ClearingAgeingDto.Under3Days),
            Width = new GridLength(1.0, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((ClearingAgeingDto)x).Under3Days,
            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
        },
        new()
        {
            Title = "3–7d",
            PropertyName = nameof(ClearingAgeingDto.From3To7Days),
            Width = new GridLength(1.0, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((ClearingAgeingDto)x).From3To7Days,
            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
        },
        new()
        {
            Title = ">7d",
            PropertyName = nameof(ClearingAgeingDto.Over7Days),
            Width = new GridLength(1.0, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((ClearingAgeingDto)x).Over7Days,
            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
            CellStyle = x => x is ClearingAgeingDto a && a.Over7Days > 0
                ? new DataGridCellStyle { TextColor = BrandTheme.Danger, FontAttributes = FontAttributes.Bold }
                : null
        },
        new()
        {
            Title = "Total",
            PropertyName = nameof(ClearingAgeingDto.Total),
            Width = new GridLength(1.1, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((ClearingAgeingDto)x).Total,
            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
        }
    ];

    private static DataGridSummaryRow BuildAgeingSummary()
    {
        var row = new DataGridSummaryRow { Scope = DataGridSummaryScope.Grid };
        row.Cells.Add(new DataGridSummaryCell { Column = nameof(ClearingAgeingDto.LocationName), Text = "Total", Bold = true });
        foreach (var col in new[]
        {
            nameof(ClearingAgeingDto.Under3Days),
            nameof(ClearingAgeingDto.From3To7Days),
            nameof(ClearingAgeingDto.Over7Days),
            nameof(ClearingAgeingDto.Total)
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

    private static IReadOnlyList<DataGridColumn> BuildHistoryColumns(string currency, bool compact)
    {
        var cols = new List<DataGridColumn>
        {
            new()
            {
                Title = "Date",
                PropertyName = nameof(PayoutHistoryRowDto.BusinessDate),
                Width = new GridLength(0.95, GridUnitType.Star),
                ValueGetter = x => ((PayoutHistoryRowDto)x).BusinessDate.ToString("MMM d")
            },
            new()
            {
                Title = "Method",
                PropertyName = nameof(PayoutHistoryRowDto.Method),
                Width = new GridLength(0.95, GridUnitType.Star),
                ValueGetter = x => FormatMethod(((PayoutHistoryRowDto)x).Method)
            }
        };

        if (!compact)
        {
            cols.Add(new()
            {
                Title = "Location",
                PropertyName = nameof(PayoutHistoryRowDto.StockLocationName),
                Width = new GridLength(1.1, GridUnitType.Star),
                ValueGetter = x => ((PayoutHistoryRowDto)x).StockLocationName
            });
            cols.Add(new()
            {
                Title = "Reference",
                PropertyName = nameof(PayoutHistoryRowDto.Reference),
                Width = new GridLength(1.0, GridUnitType.Star),
                NullText = "—",
                ValueGetter = x => ((PayoutHistoryRowDto)x).Reference
            });
        }

        cols.Add(new()
        {
            Title = "Gross",
            PropertyName = nameof(PayoutHistoryRowDto.GrossAmount),
            Width = new GridLength(1.0, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((PayoutHistoryRowDto)x).GrossAmount,
            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
        });
        cols.Add(new()
        {
            Title = "Fee",
            PropertyName = nameof(PayoutHistoryRowDto.FeeAmount),
            Width = new GridLength(0.9, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((PayoutHistoryRowDto)x).FeeAmount,
            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
        });
        cols.Add(new()
        {
            Title = "Net",
            PropertyName = nameof(PayoutHistoryRowDto.NetAmount),
            Width = new GridLength(1.0, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((PayoutHistoryRowDto)x).NetAmount,
            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
            CellStyle = _ => new DataGridCellStyle { TextColor = BrandTheme.Success, FontAttributes = FontAttributes.Bold }
        });

        return cols;
    }

    private static string FormatMethod(PaymentMethod method) => method switch
    {
        PaymentMethod.MobileWallet => "Mobile Wallet",
        PaymentMethod.BankTransfer => "Bank Transfer",
        PaymentMethod.CashOnDelivery => "COD",
        _ => method.ToString()
    };
}
