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

public sealed class PartyPaymentsView : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;

    public PartyPaymentsView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var moneyClient = Component.Services.GetRequiredService<IMoneyEntryClient>();
        var cache = Component.Services.GetRequiredService<AppDataCache>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var dialogs = Component.Services.GetService<IDialogService>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var compact = _tier == LayoutTier.Phone;
        var pad = new Thickness(compact ? 14 : 20);

        var (mode, setMode) = UseState("customer-payments");
        var (phonePane, setPhonePane) = UseState("record");
        var (page, setPage) = UseState<MoneyEntryPage?>(cache.Get<MoneyEntryPage>("money:party:customer-payments"));
        var (loading, setLoading) = UseState(false);
        var (saving, setSaving) = UseState(false);
        var (error, setError) = UseState<string?>(null);
        var (warnings, setWarnings) = UseState<IReadOnlyList<string>>([]);

        var (partySearch, setPartySearch) = UseState(string.Empty);
        var (customerMatches, setCustomerMatches) = UseState<IReadOnlyList<CustomerOption>>([]);
        var (selectedPartyId, setSelectedPartyId) = UseState<int?>(null);
        var (selectedPartyName, setSelectedPartyName) = UseState<string?>(null);
        var (selectedPartyBalance, setSelectedPartyBalance) = UseState(0m);
        var (selectedLocationId, setSelectedLocationId) = UseState<int?>(null);
        var (amountText, setAmountText) = UseState(string.Empty);
        var (method, setMethod) = UseState(PaymentMethod.Cash);
        var (receipt, setReceipt) = UseState(string.Empty);
        var (notes, setNotes) = UseState(string.Empty);
        var (selectedRow, setSelectedRow) = UseState<MoneyEntryRow?>(null);

        var mountedRef = UseRef(true);
        var loadCtsRef = UseRef<CancellationTokenSource?>(null);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);

        void SafeSet(Action update)
        {
            if (!mountedRef.Current) return;
            UiHelpers.OnMainThread(() =>
            {
                if (mountedRef.Current) update();
            });
        }

        async Task LoadAsync()
        {
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);

            SafeSet(() =>
            {
                setLoading(true);
                setError(null);
            });
            try
            {
                var res = await moneyClient.ReadAsync(mode, page: 1, pageSize: 50);
                if (ct.IsCancellationRequested) return;
                cache.Set($"money:party:{mode}", res);
                SafeSet(() =>
                {
                    setPage(res);
                    setSelectedLocationId(res.ResolvedCashLocationId ?? res.UserDefaultLocationId ?? res.DrawerBalances.FirstOrDefault()?.LocationId);
                });
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (InventoryRequestException ex)
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setError(ex.Message));
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setError($"Unable to load payments. {ex.Message}"));
            }
            finally
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setLoading(false));
                RequestCancellation.ReleaseOwned(loadCtsRef, cts);
            }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(loadCtsRef);
                RequestCancellation.CancelSlot(searchCtsRef);
            };
        }, []);

        UseEffect(() =>
        {
            setSelectedPartyId(null);
            setSelectedPartyName(null);
            setSelectedPartyBalance(0m);
            setPartySearch(string.Empty);
            setCustomerMatches([]);
            setSelectedRow(null);
            setWarnings([]);
            _ = LoadAsync();
        }, [mode]);

        // Live customer search when typing in customer mode
        UseEffect(() =>
        {
            if (mode != "customer-payments") return;
            var q = partySearch.Trim();
            if (q.Length < 1)
            {
                RequestCancellation.CancelSlot(searchCtsRef);
                setCustomerMatches([]);
                return;
            }
            var cts = RequestCancellation.Replace(searchCtsRef, out var ct);

            _ = Task.Run(async () =>
            {
                try
                {
                    if (!await RequestCancellation.DelayAsync(220, ct)) return;
                    var found = await moneyClient.SearchCustomersAsync(q, CancellationToken.None);
                    if (!ct.IsCancellationRequested)
                    {
                        SafeSet(() => setCustomerMatches(found));
                    }
                }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { }
                catch { }
                finally
                {
                    RequestCancellation.ReleaseOwned(searchCtsRef, cts);
                }
            }, CancellationToken.None);
        }, [partySearch, mode]);

        var isCustomer = mode == "customer-payments";
        var filteredParties = isCustomer
            ? (string.IsNullOrWhiteSpace(partySearch)
                ? (page?.Parties ?? []).Take(12).Select(p => new EntryParty(p.Id, p.Name, p.Balance) { Phone = p.Phone }).ToList()
                : customerMatches.Take(12).Select(c => new EntryParty(c.Id, c.Name, c.Balance) { Phone = c.Phone }).ToList())
            : (page?.Parties ?? [])
                .Where(p => string.IsNullOrWhiteSpace(partySearch)
                    || p.Name.Contains(partySearch.Trim(), StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(p.Phone) && p.Phone.Contains(partySearch.Trim(), StringComparison.OrdinalIgnoreCase)))
                .Take(12)
                .ToList();

        var parsedAmount = decimal.TryParse(amountText, NumberStyles.Any, CultureInfo.InvariantCulture, out var amtVal) && amtVal > 0 ? amtVal : 0m;
        var afterBalance = selectedPartyBalance - parsedAmount;

        async Task SavePaymentAsync()
        {
            if (saving || page is null) return;
            if (!selectedPartyId.HasValue)
            {
                SafeSet(() => setError(isCustomer ? "Select a customer first." : "Select a supplier first."));
                return;
            }
            if (parsedAmount <= 0)
            {
                SafeSet(() => setError("Enter a payment amount greater than 0."));
                return;
            }

            SafeSet(() =>
            {
                setSaving(true);
                setError(null);
                setWarnings([]);
            });
            try
            {
                var input = new MoneyEntryInput
                {
                    PartyId = selectedPartyId.Value,
                    StockLocationId = method == PaymentMethod.Cash ? (selectedLocationId ?? page.ResolvedCashLocationId ?? page.UserDefaultLocationId) : null,
                    Amount = parsedAmount,
                    Method = method,
                    Receipt = string.IsNullOrWhiteSpace(receipt) ? null : receipt.Trim(),
                    Notes = notes.Trim()
                };
                var res = await moneyClient.SaveAsync(mode, new MoneyEntryCommand(Guid.NewGuid(), page.WorkingDate, [input]));
                essentials.HapticClick();
                if (toaster is not null) await toaster.SuccessAsync($"Payment saved · {UiHelpers.Money(parsedAmount, currency)}");
                SafeSet(() =>
                {
                    setWarnings(res.Warnings ?? []);
                    setAmountText(string.Empty);
                    setReceipt(string.Empty);
                    setNotes(string.Empty);
                    setSelectedPartyBalance(afterBalance);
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

        async Task DeleteRowAsync(MoneyEntryRow row)
        {
            if (!row.CanEdit) return;
            if (dialogs is not null)
            {
                var ok = await dialogs.Confirm(
                    "Delete Payment",
                    $"Delete payment of {UiHelpers.Money(row.Amount, currency)} for {row.Party}?",
                    "Delete",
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
                await moneyClient.DeleteAsync(mode, row.Id);
                essentials.HapticClick();
                if (toaster is not null) await toaster.InfoAsync("Payment deleted.");
                SafeSet(() => setSelectedRow(null));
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

        var modeIndex = isCustomer ? 0 : 1;
        var phonePaneIndex = phonePane == "today" ? 1 : 0;

        VisualNode recordCard = UiHelpers.Card(
            VStack(12,
                Label(isCustomer ? "Record Customer Payment" : "Record Supplier Payment")
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(15)
                    .FontAttributes(FontAttributes.Bold),

                page is not null && !page.CanCreate
                    ? UiHelpers.EmptyState("Read-only access", "You do not have permission to record payments.")
                    : VStack(10,
                        new ShinyTextEntry()
                            .Placeholder(isCustomer ? "Search customer name or phone…" : "Filter supplier name or phone…")
                            .Text(partySearch)
                            .OnTextChanged((_, e) => setPartySearch(e.NewTextValue ?? string.Empty))
                            .HeightRequest(42),

                        filteredParties.Count > 0
                            ? HScrollView(
                                HStack(6,
                                    filteredParties.Select(p =>
                                        UiHelpers.Chip(
                                            $"{p.Name} ({UiHelpers.ShortMoney(p.Balance, currency)})",
                                            selectedPartyId == p.Id,
                                            () =>
                                            {
                                                setSelectedPartyId(p.Id);
                                                setSelectedPartyName(p.Name);
                                                setSelectedPartyBalance(p.Balance);
                                            }))
                                )
                            )
                            : Label("No matching parties found.").TextColor(BrandTheme.TextMuted).FontSize(12),

                        // Live Balance Impact Inset
                        selectedPartyId.HasValue
                            ? Border(
                                VStack(6,
                                    Label(selectedPartyName ?? "Selected party")
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(13)
                                        .FontAttributes(FontAttributes.Bold),
                                    Grid("Auto", "*,Auto,*",
                                        VStack(1,
                                            Label("Current").TextColor(BrandTheme.TextMuted).FontSize(10),
                                            Label(UiHelpers.Money(selectedPartyBalance, currency))
                                                .TextColor(selectedPartyBalance > 0 ? BrandTheme.Warning : BrandTheme.Success)
                                                .FontSize(13)
                                                .FontAttributes(FontAttributes.Bold)
                                        ).GridColumn(0),
                                        Label("→").TextColor(BrandTheme.TextMuted).FontSize(16).VCenter().GridColumn(1),
                                        VStack(1,
                                            Label("After Payment").TextColor(BrandTheme.TextMuted).FontSize(10),
                                            Label(UiHelpers.Money(afterBalance, currency))
                                                .TextColor(afterBalance < 0 ? BrandTheme.Info : afterBalance == 0 ? BrandTheme.Success : BrandTheme.TextPrimary)
                                                .FontSize(13)
                                                .FontAttributes(FontAttributes.Bold)
                                        ).GridColumn(2)
                                    ),
                                    selectedPartyBalance > 0
                                        ? HStack(6,
                                            UiHelpers.Chip(
                                                $"Pay Full Balance ({UiHelpers.Money(selectedPartyBalance, currency)})",
                                                parsedAmount == selectedPartyBalance,
                                                () => setAmountText(selectedPartyBalance.ToString("0.00", CultureInfo.InvariantCulture)))
                                        )
                                        : null
                                ).Padding(12)
                            )
                            .BackgroundColor(BrandTheme.CardElevated)
                            .Stroke(BrandTheme.CardBorder)
                            .StrokeThickness(1)
                            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius))
                            : null,

                        new ShinyTextEntry()
                            .Placeholder("Payment amount")
                            .Text(amountText)
                            .OnTextChanged((_, e) => setAmountText(e.NewTextValue ?? string.Empty))
                            .HeightRequest(42),

                        HScrollView(
                            HStack(6,
                                UiHelpers.Chip("Cash", method == PaymentMethod.Cash, () => setMethod(PaymentMethod.Cash)),
                                UiHelpers.Chip("Bank Transfer", method == PaymentMethod.BankTransfer, () => setMethod(PaymentMethod.BankTransfer)),
                                UiHelpers.Chip("Card", method == PaymentMethod.Card, () => setMethod(PaymentMethod.Card)),
                                UiHelpers.Chip("Mobile Wallet", method == PaymentMethod.MobileWallet, () => setMethod(PaymentMethod.MobileWallet))
                            )
                        ),

                        method == PaymentMethod.Cash && page?.DrawerBalances.Count > 0
                            ? VStack(4,
                                Label("Cash Drawer").TextColor(BrandTheme.TextSecondary).FontSize(11).FontAttributes(FontAttributes.Bold),
                                HScrollView(
                                    HStack(6,
                                        page.DrawerBalances.Select(db =>
                                            UiHelpers.Chip(
                                                $"{db.LocationName}: {UiHelpers.ShortMoney(db.CashBalance, currency)}",
                                                selectedLocationId == db.LocationId,
                                                () => setSelectedLocationId(db.LocationId)))
                                    )
                                )
                            )
                            : null,

                        new ShinyTextEntry()
                            .Placeholder("Receipt / TXN reference (optional)")
                            .Text(receipt)
                            .OnTextChanged((_, e) => setReceipt(e.NewTextValue ?? string.Empty))
                            .HeightRequest(40),

                        new ShinyTextEntry()
                            .Placeholder("Notes / memo (optional)")
                            .Text(notes)
                            .OnTextChanged((_, e) => setNotes(e.NewTextValue ?? string.Empty))
                            .HeightRequest(40),

                        new ShinyButton()
                            .Text(saving ? "Saving…" : "Save Payment")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .IsBusy(saving)
                            .IsEnabled(selectedPartyId.HasValue && parsedAmount > 0 && !saving)
                            .HeightRequest(44)
                            .OnClicked(SavePaymentAsync)
                    )
            ),
            padding: 16);

        VisualNode todayGrid = Grid("Auto,*,Auto", "*",
            Grid("Auto", "*,Auto",
                Label($"Today's Payments ({page?.Rows.Count ?? 0})")
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(14)
                    .FontAttributes(FontAttributes.Bold)
                    .VCenter()
                    .GridColumn(0),
                Label(UiHelpers.Money(page?.Total ?? 0m, currency))
                    .TextColor(BrandTheme.Success)
                    .FontSize(14)
                    .FontAttributes(FontAttributes.Bold)
                    .VCenter()
                    .GridColumn(1)
            ).GridRow(0),

            new ShinyDataGrid<MoneyEntryRow>()
                .ItemsSource(page?.Rows ?? [])
                .Columns($"party:{mode}:{_tier}:{currency}:{BrandTheme.IsDark}", () => BuildPaymentColumns(currency, compact))
                .SummaryRows(() => [BuildPaymentSummary()])
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Toolbar)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(compact)
                .IsLoading(loading)
                .EmptyText("No payments recorded today")
                .OnItemSelected(setSelectedRow)
                .GridRow(1),

            selectedRow is not null
                ? UiHelpers.Card(
                    Grid("Auto", "*,Auto",
                        VStack(1,
                            Label($"{selectedRow.Party} · {UiHelpers.Money(selectedRow.Amount, currency)}")
                                .TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                            Label(selectedRow.CanEdit
                                ? $"{selectedRow.Method} · {(string.IsNullOrWhiteSpace(selectedRow.Notes) ? "Ready to delete if entered in error" : selectedRow.Notes)}"
                                : selectedRow.LockedReason ?? "Locked entry")
                                .TextColor(BrandTheme.TextMuted).FontSize(11)
                        ).VCenter().GridColumn(0),
                        selectedRow.CanEdit
                            ? new ShinyButton()
                                .Text("Delete")
                                .Type(ButtonType.Critical)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(34)
                                .IsEnabled(!saving)
                                .OnClicked(() => DeleteRowAsync(selectedRow))
                                .GridColumn(1)
                            : null
                    ),
                    padding: 10)
                    .GridRow(2)
                : null
        ).RowSpacing(8);

        var warningBanner = warnings.Count > 0
            ? Border(
                VStack(2,
                    warnings.Select(w => Label(w).TextColor(BrandTheme.WarningSoftFg).FontSize(12).LineBreakMode(LineBreakMode.WordWrap))
                ).Padding(10, 8)
            )
            .BackgroundColor(BrandTheme.WarningSoft)
            .Stroke(BrandTheme.WarningSoftBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
            : null;

        VisualNode headerControls = VStack(8,
            Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "*,Auto",
                new ButtonGroup(
                [
                    new ShinyButton().Text("Customer Payments").HeightRequest(36),
                    new ShinyButton().Text("Supplier Payments").HeightRequest(36)
                ])
                .SelectionMode(ButtonGroupSelectionMode.Single)
                .SelectedIndex(modeIndex)
                .OnSelectionChanged((_, e) =>
                {
                    var next = e.SelectedIndex == 1 ? "supplier-payments" : "customer-payments";
                    if (next != mode) setMode(next);
                })
                .GridRow(0)
                .GridColumn(0),

                compact
                    ? new ButtonGroup(
                    [
                        new ShinyButton().Text("Record").HeightRequest(34),
                        new ShinyButton().Text("Today").HeightRequest(34)
                    ])
                    .SelectionMode(ButtonGroupSelectionMode.Single)
                    .SelectedIndex(phonePaneIndex)
                    .OnSelectionChanged((_, e) => setPhonePane(e.SelectedIndex == 1 ? "today" : "record"))
                    .GridRow(1)
                    .GridColumn(0)
                    : new ShinyButton()
                        .Text(loading ? "Refreshing…" : "Refresh")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .IsBusy(loading)
                        .HeightRequest(36)
                        .OnClicked(LoadAsync)
                        .GridRow(0)
                        .GridColumn(1)
            ).RowSpacing(8).ColumnSpacing(10),

            error is not null ? UiHelpers.ErrorBanner(error) : null,
            warningBanner
        );

        return Grid("Auto,*", "*",
            headerControls.GridRow(0),
            compact
                ? (phonePane == "today"
                    ? todayGrid.GridRow(1)
                    : ScrollView(recordCard).GridRow(1))
                : Grid("*", "1*,1.35*",
                    ScrollView(recordCard).GridColumn(0),
                    todayGrid.GridColumn(1)
                ).ColumnSpacing(12).GridRow(1)
        )
        .RowSpacing(10)
        .Padding(pad);
    }

    private static IReadOnlyList<DataGridColumn> BuildPaymentColumns(string currency, bool compact)
    {
        var cols = new List<DataGridColumn>
        {
            new()
            {
                Title = "Party",
                PropertyName = nameof(MoneyEntryRow.Party),
                Width = new GridLength(1.6, GridUnitType.Star),
                ValueGetter = x => ((MoneyEntryRow)x).Party
            },
            new()
            {
                Title = "Method",
                PropertyName = nameof(MoneyEntryRow.Method),
                Width = new GridLength(1.0, GridUnitType.Star),
                ValueGetter = x => ((MoneyEntryRow)x).Method.ToString()
            }
        };

        if (!compact)
        {
            cols.Add(new()
            {
                Title = "Time",
                PropertyName = nameof(MoneyEntryRow.At),
                Width = new GridLength(0.8, GridUnitType.Star),
                ValueGetter = x => ((MoneyEntryRow)x).At.ToLocalTime().ToString("HH:mm")
            });
            cols.Add(new()
            {
                Title = "Notes",
                PropertyName = nameof(MoneyEntryRow.Notes),
                Width = new GridLength(1.2, GridUnitType.Star),
                NullText = "—",
                ValueGetter = x => string.IsNullOrWhiteSpace(((MoneyEntryRow)x).Notes) ? null : ((MoneyEntryRow)x).Notes
            });
        }

        cols.Add(new()
        {
            Title = "Amount",
            PropertyName = nameof(MoneyEntryRow.Amount),
            Width = new GridLength(1.1, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((MoneyEntryRow)x).Amount,
            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
            CellStyle = x => x is MoneyEntryRow r
                ? new DataGridCellStyle
                {
                    TextColor = r.IsVoided ? BrandTheme.TextMuted : BrandTheme.Success,
                    FontAttributes = FontAttributes.Bold
                }
                : null
        });

        return cols;
    }

    private static DataGridSummaryRow BuildPaymentSummary()
    {
        var row = new DataGridSummaryRow { Scope = DataGridSummaryScope.Grid };
        row.Cells.Add(new DataGridSummaryCell { Column = nameof(MoneyEntryRow.Party), Text = "Total", Bold = true });
        row.Cells.Add(new DataGridSummaryCell
        {
            Column = nameof(MoneyEntryRow.Amount),
            Aggregate = DataGridAggregateType.Sum,
            StringFormat = "N2",
            Bold = true,
            Alignment = DataGridCellAlignment.End
        });
        return row;
    }
}
