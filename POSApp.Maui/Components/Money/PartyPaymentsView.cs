using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Layouts;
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

public sealed partial class PartyPaymentsView : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IMoneyEntryClient _moneyClient;
    [Inject] IFinanceBookClient _financeClient;
    [Inject] AppNavigationState _navState;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] WhatsAppShareService _whatsApp;
    [Inject] IDialogService? _dialogs;
    [Inject] IToaster? _toaster;

    private sealed record PaymentReceiptCardData(
        string PartyKind,
        string PartyName,
        decimal Amount,
        PaymentMethod Method,
        decimal PreviousBalance,
        decimal NewBalance,
        string? Reference,
        string Notes,
        DateTimeOffset At);

    private LayoutTier _tier = LayoutTier.Desktop;

    public PartyPaymentsView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public override VisualNode Render()
    {

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var canManageParties = _session.CurrentSession?.HasPermission("ManageParties") == true;
        var compact = _tier == LayoutTier.Phone;
        var pad = new Thickness(compact ? 14 : 20);
        var today = DateOnly.FromDateTime(DateTime.Today);

        var (mode, setMode) = UseState("customer-payments");
        var (subMode, setSubMode) = UseState("record"); // "record" | "adjust"
        var (dateText, setDateText) = UseState(today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var (phonePane, setPhonePane) = UseState("record");
        var (page, setPage) = UseState<MoneyEntryPage?>(_cache.Get<MoneyEntryPage>("money:party:customer-payments"));
        var (accountsPage, setAccountsPage) = UseState<PartyPage?>(null);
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
        var (editingRow, setEditingRow) = UseState<MoneyEntryRow?>(null);
        var (lastReceipt, setLastReceipt) = UseState<PaymentReceiptCardData?>(null);

        // Balance adjustment state
        var (adjOpening, setAdjOpening) = UseState(false);
        var (adjAmount, setAdjAmount) = UseState(string.Empty);
        var (adjReason, setAdjReason) = UseState(string.Empty);

        var loadCtsRef = UseRef<CancellationTokenSource?>(null);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);
        var pendingPrefillRef = UseRef<(string Kind, int PartyId, string? Name, decimal? Due)?>(null);

        DateOnly ParseDate() =>
            DateOnly.TryParseExact(dateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                ? d
                : today;

        var isCustomer = mode == "customer-payments";
        var accountKind = isCustomer ? "customers" : "suppliers";

        async Task LoadAsync(DateOnly? overrideDate = null)
        {
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);
            var targetDate = overrideDate ?? ParseDate();

            setLoading(true);
            setError(null);
            if (subMode == "adjust" && canManageParties)
            {
                var res = await _financeClient.GetPartyAccountsAsync(
                    accountKind,
                    partyId: selectedPartyId,
                    page: 1,
                    pageSize: 50,
                    ct: CancellationToken.None).ToResultAsync(ct);
                if (!ct.IsCancellationRequested)
                {
                    if (res.IsFailure)
                    {
                        if (!res.IsCanceled()) setError(res.UserMessage("Unable to load payments."));
                    }
                    else if (res.TryGetOk(out var acct))
                    {
                        setAccountsPage(acct);
                    }
                    setLoading(false);
                }
            }
            else
            {
                var res = await _moneyClient.ReadAsync(mode, date: targetDate, page: 1, pageSize: 50).ToResultAsync(ct);
                if (!ct.IsCancellationRequested)
                {
                    if (res.IsFailure)
                    {
                        if (!res.IsCanceled()) setError(res.UserMessage("Unable to load payments."));
                    }
                    else if (res.TryGetOk(out var pageData) && pageData is not null)
                    {
                        if (targetDate == today) _cache.Set($"money:party:{mode}", pageData);
                        setPage(pageData);
                        setSelectedLocationId(pageData.ResolvedCashLocationId ?? pageData.UserDefaultLocationId ?? pageData.DrawerBalances.FirstOrDefault()?.LocationId);
                    }
                    setLoading(false);
                }
            }
            RequestCancellation.ReleaseOwned(loadCtsRef, cts);
        }

        UseEffect(() =>
        {
            if (_navState.ConsumePartyPrefill() is { } prefill)
            {
                pendingPrefillRef.Current = prefill;
                var targetMode = prefill.Kind == "supplier" ? "supplier-payments" : "customer-payments";
                setSubMode("record");
                if (targetMode != mode)
                {
                    setMode(targetMode);
                }
                else
                {
                    setSelectedPartyId(prefill.PartyId);
                    if (!string.IsNullOrWhiteSpace(prefill.Name)) setSelectedPartyName(prefill.Name);
                    if (prefill.Due.HasValue)
                    {
                        setSelectedPartyBalance(prefill.Due.Value);
                        setAmountText(prefill.Due.Value.ToString("0.00", CultureInfo.InvariantCulture));
                    }
                    pendingPrefillRef.Current = null;
                }
            }
            return () =>
            {
                RequestCancellation.CancelSlot(loadCtsRef);
                RequestCancellation.CancelSlot(searchCtsRef);
            };
        }, []);

        UseEffect(() =>
        {
            if (pendingPrefillRef.Current is { } p
                && ((p.Kind == "supplier" && mode == "supplier-payments") || (p.Kind != "supplier" && mode == "customer-payments")))
            {
                setSelectedPartyId(p.PartyId);
                setSelectedPartyName(p.Name);
                setSelectedPartyBalance(p.Due ?? 0m);
                if (p.Due.HasValue && p.Due.Value > 0m)
                {
                    setAmountText(p.Due.Value.ToString("0.00", CultureInfo.InvariantCulture));
                }
                pendingPrefillRef.Current = null;
            }
            else
            {
                setSelectedPartyId(null);
                setSelectedPartyName(null);
                setSelectedPartyBalance(0m);
            }
            setPartySearch(string.Empty);
            setCustomerMatches([]);
            setSelectedRow(null);
            setEditingRow(null);
            setWarnings([]);
            _ = LoadAsync();
        }, [mode, subMode]);

        UseEffect(() =>
        {
            if (!isCustomer) return;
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
                var res = await ResultTaskExtensions.TryAsync(async () =>
                {
                    if (!await RequestCancellation.DelayAsync(250, ct)) return;
                    var found = await _moneyClient.SearchCustomersAsync(q, CancellationToken.None);
                    if (!ct.IsCancellationRequested)
                    {
                        setCustomerMatches(found);
                    }
                }, ct);
                _ = res.IsSuccess;
                RequestCancellation.ReleaseOwned(searchCtsRef, cts);
            }, CancellationToken.None);
        }, [partySearch, mode]);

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
                setError(isCustomer ? "Select a customer first." : "Select a supplier first.");
                return;
            }
            if (parsedAmount <= 0)
            {
                setError("Enter a payment amount greater than 0.");
                return;
            }

            setSaving(true);
            setError(null);
            setWarnings([]);
            var input = new MoneyEntryInput
            {
                RequestId = Guid.NewGuid(),
                Id = editingRow?.Id,
                Revision = editingRow?.Revision ?? 0,
                PartyId = selectedPartyId.Value,
                StockLocationId = method == PaymentMethod.Cash ? (selectedLocationId ?? page.ResolvedCashLocationId ?? page.UserDefaultLocationId) : null,
                Amount = parsedAmount,
                Method = method,
                Receipt = string.IsNullOrWhiteSpace(receipt) ? null : receipt.Trim(),
                Notes = notes.Trim()
            };
            var workingDate = editingRow is not null ? page.Date : page.WorkingDate;
            var res = await _moneyClient.SaveAsync(mode, new MoneyEntryCommand(Guid.NewGuid(), workingDate, [input])).ToResultAsync();
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError(res.UserMessage());
                setSaving(false);
                return;
            }
            CacheInvalidator.InvalidateParties(_cache);
            _essentials.HapticClick();
            if (_toaster is not null)
            {
                await _toaster.SuccessAsync(editingRow is not null
                    ? $"Payment updated · {UiHelpers.Money(parsedAmount, currency)}"
                    : $"Payment saved · {UiHelpers.Money(parsedAmount, currency)}");
            }
            var savedRef = string.IsNullOrWhiteSpace(receipt) ? null : receipt.Trim();
            var savedNotes = notes.Trim();
            var prevBal = selectedPartyBalance;
            setLastReceipt(new PaymentReceiptCardData(
                PartyKind: isCustomer ? "Customer" : "Supplier",
                PartyName: selectedPartyName ?? $"#{selectedPartyId.Value}",
                Amount: parsedAmount,
                Method: method,
                PreviousBalance: prevBal,
                NewBalance: afterBalance,
                Reference: savedRef,
                Notes: savedNotes,
                At: DateTimeOffset.Now));
            setWarnings(res.TryGetOk(out var savedRes) && savedRes?.Warnings is { } w ? w : []);
            setEditingRow(null);
            setAmountText(string.Empty);
            setReceipt(string.Empty);
            setNotes(string.Empty);
            setSelectedPartyBalance(afterBalance);
            setSaving(false);
            await LoadAsync();
        }

        async Task SaveAdjustmentAsync()
        {
            if (saving || !canManageParties) return;
            if (!selectedPartyId.HasValue)
            {
                setError(isCustomer ? "Select a customer first." : "Select a supplier first.");
                return;
            }
            if (!decimal.TryParse(adjAmount, NumberStyles.Any, CultureInfo.InvariantCulture, out var amt) || (!adjOpening && amt == 0))
            {
                setError(adjOpening ? "Enter a valid opening balance." : "Enter a non-zero adjustment amount (+ or -).");
                return;
            }
            if (string.IsNullOrWhiteSpace(adjReason))
            {
                setError("Enter a reason for the balance adjustment.");
                return;
            }
            setSaving(true); setError(null);
            var res = await _financeClient.AdjustPartyAccountAsync(accountKind, new BalanceAdjustmentInput
            {
                RequestId = Guid.NewGuid(),
                PartyId = selectedPartyId.Value,
                Amount = amt,
                Opening = adjOpening,
                Reason = adjReason.Trim()
            }).ToResultAsync();
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError(res.UserMessage());
                setSaving(false);
                return;
            }
            _essentials.HapticClick();
            if (_toaster is not null) await _toaster.SuccessAsync(adjOpening ? "Opening balance updated." : "Balance adjustment saved.");
            CacheInvalidator.InvalidateParties(_cache);
            setAdjAmount(string.Empty); setAdjReason(string.Empty);
            setSaving(false);
            await LoadAsync();
        }

        async Task DeleteRowAsync(MoneyEntryRow row)
        {
            if (!row.CanEdit) return;
            if (_dialogs is not null)
            {
                var ok = await _dialogs.Confirm(
                    "Delete Payment",
                    $"Delete payment of {UiHelpers.Money(row.Amount, currency)} for {row.Party}?",
                    "Delete",
                    "Cancel");
                if (!ok) return;
            }

            setSaving(true); setError(null);
            var res = await _moneyClient.DeleteAsync(mode, row.Id).ToResultAsync();
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError(res.UserMessage());
                setSaving(false);
                return;
            }
            CacheInvalidator.InvalidateParties(_cache);
            _essentials.HapticClick();
            if (_toaster is not null) await _toaster.InfoAsync("Payment deleted.");
            setSelectedRow(null);
            if (editingRow?.Id == row.Id) setEditingRow(null);
            setSaving(false);
            await LoadAsync();
        }

        void StartEdit(MoneyEntryRow row)
        {
            setEditingRow(row);
            setSelectedPartyId(row.PartyId);
            setSelectedPartyName(row.Party);
            setAmountText(row.Amount.ToString("0.##", CultureInfo.InvariantCulture));
            setMethod(row.Method);
            setReceipt(row.Receipt ?? string.Empty);
            setNotes(row.Notes);
            if (compact) setPhonePane("record");
        }

        void ShiftDate(int delta)
        {
            var next = ParseDate().AddDays(delta);
            setDateText(next.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            setEditingRow(null);
            _ = LoadAsync(next);
        }

        var modeIndex = isCustomer ? 0 : 1;
        var phonePaneIndex = phonePane == "today" ? 1 : 0;

        VisualNode adjustmentCard = UiHelpers.Card(
            VStack(12,
                Label(isCustomer ? "Customer Opening Balance / Adjustment" : "Supplier Opening Balance / Adjustment")
                    .TextColor(BrandTheme.TextPrimary).FontSize(15).FontAttributes(FontAttributes.Bold),

                new ShinyFlexLayout([
                    UiHelpers.Chip("Direct Adjustment (+ / -)", !adjOpening, () => setAdjOpening(false)),
                    UiHelpers.Chip("Set Opening Balance", adjOpening, () => setAdjOpening(true))
                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                new ShinyFlexLayout(
                    (accountsPage?.AllParties ?? accountsPage?.Parties ?? []).Take(24).Select(p => (VisualNode)UiHelpers.Chip(
                        $"{p.Name} ({UiHelpers.ShortMoney(p.Balance, currency)})",
                        selectedPartyId == p.Id,
                        () => { setSelectedPartyId(p.Id); setSelectedPartyName(p.Name); setSelectedPartyBalance(p.Balance); })).ToArray()
                ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                new ShinyTextEntry()
                    .Placeholder(adjOpening ? "New opening balance" : "Adjustment amount (+ increase / - decrease)")
                    .Text(adjAmount)
                    .OnTextChanged((_, e) => setAdjAmount(e.NewTextValue ?? string.Empty))
                    .HeightRequest(42),
                new ShinyTextEntry()
                    .Placeholder("Reason (required)")
                    .Text(adjReason)
                    .OnTextChanged((_, e) => setAdjReason(e.NewTextValue ?? string.Empty))
                    .HeightRequest(42),
                new ShinyButton()
                    .Text(saving ? "Saving…" : (adjOpening ? "Update Opening Balance" : "Post Adjustment"))
                    .Type(ButtonType.Primary)
                    .Appearance(ButtonAppearance.Filled)
                    .IsBusy(saving)
                    .IsEnabled(selectedPartyId.HasValue && !saving)
                    .HeightRequest(42)
                    .OnClicked(SaveAdjustmentAsync)
            ),
            padding: 16);

        VisualNode recordCard = subMode == "adjust"
            ? adjustmentCard
            : UiHelpers.Card(
                VStack(12,
                    new ShinyFlexLayout([
                        Label(editingRow is not null
                                ? $"Edit Payment (#{editingRow.Id})"
                                : (isCustomer ? "Record Customer Payment" : "Record Supplier Payment"))
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(15)
                            .FontAttributes(FontAttributes.Bold).VCenter(),
                        editingRow is not null
                            ? new ShinyButton()
                                .Text("Cancel Edit")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(30)
                                .OnClicked(() =>
                                {
                                    setEditingRow(null);
                                    setAmountText(string.Empty);
                                    setReceipt(string.Empty);
                                    setNotes(string.Empty);
                                })
                            : null
                    ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6),

                    page is not null && !page.CanCreate && editingRow is null
                        ? UiHelpers.EmptyState("Read-only access", "You do not have permission to record payments.")
                        : VStack(10,
                            new ShinyTextEntry()
                                .Placeholder(isCustomer ? "Search customer name or phone…" : "Filter supplier name or phone…")
                                .Text(partySearch)
                                .OnTextChanged((_, e) => setPartySearch(e.NewTextValue ?? string.Empty))
                                .HeightRequest(42),

                            filteredParties.Count > 0
                                ? new ShinyFlexLayout(
                                    filteredParties.Select(p => (VisualNode)UiHelpers.Chip(
                                        $"{p.Name} ({UiHelpers.ShortMoney(p.Balance, currency)})",
                                        selectedPartyId == p.Id,
                                        () =>
                                        {
                                            setSelectedPartyId(p.Id);
                                            setSelectedPartyName(p.Name);
                                            setSelectedPartyBalance(p.Balance);
                                        })).ToArray()
                                ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
                                : Label("No matching parties found.").TextColor(BrandTheme.TextMuted).FontSize(12),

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
                                        selectedPartyBalance > 0 && editingRow is null
                                            ? new ShinyFlexLayout([
                                                UiHelpers.Chip(
                                                    $"Pay Full Balance ({UiHelpers.Money(selectedPartyBalance, currency)})",
                                                    parsedAmount == selectedPartyBalance,
                                                    () => setAmountText(selectedPartyBalance.ToString("0.00", CultureInfo.InvariantCulture)))
                                            ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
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

                            new ShinyFlexLayout([
                                UiHelpers.Chip("Cash", method == PaymentMethod.Cash, () => setMethod(PaymentMethod.Cash)),
                                UiHelpers.Chip("Bank Transfer", method == PaymentMethod.BankTransfer, () => setMethod(PaymentMethod.BankTransfer)),
                                UiHelpers.Chip("Card", method == PaymentMethod.Card, () => setMethod(PaymentMethod.Card)),
                                UiHelpers.Chip("Mobile Wallet", method == PaymentMethod.MobileWallet, () => setMethod(PaymentMethod.MobileWallet))
                            ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                            method == PaymentMethod.Cash && page?.DrawerBalances.Count > 0
                                ? VStack(4,
                                    Label("Cash Drawer").TextColor(BrandTheme.TextSecondary).FontSize(11).FontAttributes(FontAttributes.Bold),
                                    new ShinyFlexLayout(
                                        page.DrawerBalances.Select(db => (VisualNode)UiHelpers.Chip(
                                            $"{db.LocationName}: {UiHelpers.ShortMoney(db.CashBalance, currency)}",
                                            selectedLocationId == db.LocationId,
                                            () => setSelectedLocationId(db.LocationId))).ToArray()
                                    ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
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
                                .Text(saving ? "Saving…" : editingRow is not null ? "Update Payment" : "Save Payment")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(saving)
                                .IsEnabled(selectedPartyId.HasValue && parsedAmount > 0 && !saving)
                                .HeightRequest(44)
                                .OnClicked(SavePaymentAsync)
                        )
                ),
                padding: 16);

        VisualNode rightGrid = subMode == "adjust"
            ? Grid("Auto,*", "*",
                Label($"Recent Account History ({accountsPage?.History.Count ?? 0})")
                    .TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold).GridRow(0),
                new ShinyDataGrid<PartyEntry>()
                    .ItemsSource(accountsPage?.History ?? [])
                    .Columns($"acct:{mode}:{currency}:{BrandTheme.IsDark}", () =>
                    [
                        new DataGridColumn { Title = "Date", PropertyName = nameof(PartyEntry.At), Width = new GridLength(1.0, GridUnitType.Star), ValueGetter = x => ((PartyEntry)x).At.ToLocalTime().ToString("MMM d, HH:mm") },
                        new DataGridColumn { Title = "Kind", PropertyName = nameof(PartyEntry.Kind), Width = new GridLength(1.1, GridUnitType.Star), ValueGetter = x => ((PartyEntry)x).Kind },
                        new DataGridColumn { Title = "Amount", PropertyName = nameof(PartyEntry.Amount), Width = new GridLength(1.0, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((PartyEntry)x).Amount, TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—" },
                        new DataGridColumn { Title = "Balance", PropertyName = nameof(PartyEntry.BalanceAfter), Width = new GridLength(1.0, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((PartyEntry)x).BalanceAfter, TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—" }
                    ])
                    .SortMode(DataGridSortMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(compact)
                    .IsLoading(loading)
                    .EmptyText("No account entries")
                    .GridRow(1)
            ).RowSpacing(8)
            : Grid("Auto,*,Auto", "*",
                Grid("Auto", "*,Auto",
                    Label($"Payments on {page?.Date.ToString("MMM d, yyyy") ?? dateText} ({page?.Rows.Count ?? 0})")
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
                    .FilterMode(DataGridFilterMode.Menu)
                    .SelectionMode(DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(compact)
                    .IsLoading(loading)
                    .EmptyText("No payments recorded on this date")
                    .OnItemSelected(setSelectedRow)
                    .GridRow(1),

                selectedRow is not null
                    ? UiHelpers.Card(
                        Grid("Auto", "*,Auto,Auto",
                            VStack(1,
                                Label($"{selectedRow.Party} · {UiHelpers.Money(selectedRow.Amount, currency)}")
                                    .TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                                Label(selectedRow.CanEdit
                                    ? $"{selectedRow.Method} · {(string.IsNullOrWhiteSpace(selectedRow.Notes) ? "Select Edit or Delete" : selectedRow.Notes)}"
                                    : selectedRow.LockedReason ?? "Locked entry")
                                    .TextColor(BrandTheme.TextMuted).FontSize(11)
                            ).VCenter().GridColumn(0),
                            selectedRow.CanEdit
                                ? new ShinyButton()
                                    .Text("Edit")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(34)
                                    .Margin(0, 0, 6, 0)
                                    .IsEnabled(!saving)
                                    .OnClicked(() => StartEdit(selectedRow))
                                    .GridColumn(1)
                                : null,
                            selectedRow.CanEdit
                                ? new ShinyButton()
                                    .Text("Delete")
                                    .Type(ButtonType.Critical)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .HeightRequest(34)
                                    .IsEnabled(!saving)
                                    .OnClicked(() => DeleteRowAsync(selectedRow))
                                    .GridColumn(2)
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
            new ShinyFlexLayout([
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
                }),
                canManageParties
                    ? UiHelpers.Chip("Record Payment", subMode == "record", () => setSubMode("record"))
                    : null,
                canManageParties
                    ? UiHelpers.Chip("Opening / Adjust", subMode == "adjust", () => setSubMode("adjust"))
                    : null
            ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6),

            subMode == "record"
                ? new ShinyFlexLayout([
                    new ShinyButton().Text("‹").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).WidthRequest(38).OnClicked(() => ShiftDate(-1)),
                    new ShinyTextEntry().Placeholder("YYYY-MM-DD").Text(dateText).OnTextChanged((_, e) => setDateText(e.NewTextValue ?? string.Empty)).WidthRequest(126).HeightRequest(40),
                    new ShinyButton().Text("›").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).WidthRequest(38).OnClicked(() => ShiftDate(1)),
                    new ShinyButton().Text("Today").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Tonal).HeightRequest(34).OnClicked(() =>
                    {
                        setDateText(today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                        _ = LoadAsync(today);
                    }),
                    new ShinyButton().Text(loading ? "Loading…" : "Refresh").Type(ButtonType.Primary).Appearance(ButtonAppearance.Outlined).IsBusy(loading).HeightRequest(34).OnClicked(() => _ = LoadAsync())
                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
                : null,

            compact
                ? new ButtonGroup(
                [
                    new ShinyButton().Text(subMode == "adjust" ? "Adjust" : "Record").HeightRequest(34),
                    new ShinyButton().Text("History").HeightRequest(34)
                ])
                .SelectionMode(ButtonGroupSelectionMode.Single)
                .SelectedIndex(phonePaneIndex)
                .OnSelectionChanged((_, e) => setPhonePane(e.SelectedIndex == 1 ? "today" : "record"))
                : null,

            error is not null ? UiHelpers.ErrorBanner(error) : null,
            warningBanner,
            lastReceipt is not null
                ? Border(
                    VStack(8,
                        Grid("Auto", "*,Auto",
                            VStack(2,
                                Label($"Payment Receipt · {lastReceipt.PartyKind}")
                                    .TextColor(BrandTheme.SuccessSoftFg).FontSize(13).FontAttributes(FontAttributes.Bold),
                                Label($"{lastReceipt.PartyName} · {UiHelpers.Money(lastReceipt.Amount, currency)} ({lastReceipt.Method}) · {lastReceipt.At:MMM d, HH:mm}")
                                    .TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold),
                                Label($"Prev {UiHelpers.Money(lastReceipt.PreviousBalance, currency)} → New {UiHelpers.Money(lastReceipt.NewBalance, currency)}{(string.IsNullOrWhiteSpace(lastReceipt.Reference) ? "" : $" · Ref {lastReceipt.Reference}")}")
                                    .TextColor(BrandTheme.TextSecondary).FontSize(11)
                            ).GridColumn(0),
                            new ShinyFlexLayout([
                                new ShinyButton()
                                    .Text("Share / Print")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Filled)
                                    .HeightRequest(32)
                                    .OnClicked(async () =>
                                    {
                                        var txt = $"{_brand.StoreName} — {lastReceipt.PartyKind} Payment Receipt\nDate: {lastReceipt.At:yyyy-MM-dd HH:mm}\nParty: {lastReceipt.PartyName}\nAmount: {UiHelpers.Money(lastReceipt.Amount, currency)}\nMethod: {lastReceipt.Method}\nPrevious Balance: {UiHelpers.Money(lastReceipt.PreviousBalance, currency)}\nNew Balance: {UiHelpers.Money(lastReceipt.NewBalance, currency)}{(string.IsNullOrWhiteSpace(lastReceipt.Reference) ? "" : $"\nRef: {lastReceipt.Reference}")}{(string.IsNullOrWhiteSpace(lastReceipt.Notes) ? "" : $"\nNotes: {lastReceipt.Notes}")}";
                                        var shared = await _essentials.ShareTextAsync("Payment Receipt", txt);
                                        if (_toaster is not null) await _toaster.InfoAsync(shared ? "Payment receipt shared" : "Receipt copied to clipboard");
                                    }),
                                new ShinyButton()
                                    .Text("WhatsApp")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(32)
                                    .OnClicked(async () =>
                                    {
                                        var txt = $"{_brand.StoreName} — {lastReceipt.PartyKind} Payment Receipt\nDate: {lastReceipt.At:yyyy-MM-dd HH:mm}\nParty: {lastReceipt.PartyName}\nAmount: {UiHelpers.Money(lastReceipt.Amount, currency)}\nMethod: {lastReceipt.Method}\nPrevious Balance: {UiHelpers.Money(lastReceipt.PreviousBalance, currency)}\nNew Balance: {UiHelpers.Money(lastReceipt.NewBalance, currency)}{(string.IsNullOrWhiteSpace(lastReceipt.Reference) ? "" : $"\nRef: {lastReceipt.Reference}")}";
                                        var res = await _whatsApp.OpenWhatsAppAsync(null, txt);
                                        if (res.IsFailure && _toaster is not null)
                                        {
                                            await _toaster.DangerAsync($"WhatsApp failed: {res.UserMessage()}");
                                        }
                                    }),
                                new ShinyButton()
                                    .Text("Dismiss")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Text)
                                    .HeightRequest(32)
                                    .OnClicked(() => setLastReceipt(null))
                            ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(4).VCenter().GridColumn(1)
                        )
                    ).Padding(12, 10)
                )
                .BackgroundColor(BrandTheme.SuccessSoft)
                .Stroke(BrandTheme.SuccessSoftBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                : null
        );

        return Grid("Auto,*", "*",
            headerControls.GridRow(0),
            compact
                ? (phonePane == "today"
                    ? rightGrid.GridRow(1)
                    : ScrollView(recordCard).GridRow(1))
                : Grid("*", "1*,1.35*",
                    ScrollView(recordCard).GridColumn(0),
                    rightGrid.GridColumn(1)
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
