using System.Globalization;
using MauiReactor;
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

public sealed class PartyPaymentsViewState
{
    public string Mode { get; set; } = "customer-payments";
    public string SubMode { get; set; } = "record"; // "record" | "adjust"
    public string DateText { get; set; } = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public string PhonePane { get; set; } = "record";
    public MoneyEntryPage? Page { get; set; }
    public PartyPage? AccountsPage { get; set; }
    public bool Loading { get; set; }
    public bool Saving { get; set; }
    public string? Error { get; set; }
    public IReadOnlyList<string> Warnings { get; set; } = [];

    public string PartySearch { get; set; } = string.Empty;
    public IReadOnlyList<CustomerOption> CustomerMatches { get; set; } = [];
    public int? SelectedPartyId { get; set; }
    public string? SelectedPartyName { get; set; }
    public decimal SelectedPartyBalance { get; set; }
    public int? SelectedLocationId { get; set; }
    public string AmountText { get; set; } = string.Empty;
    public PaymentMethod Method { get; set; } = PaymentMethod.Cash;
    public string Receipt { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public MoneyEntryRow? SelectedRow { get; set; }
    public MoneyEntryRow? EditingRow { get; set; }
    internal PartyPaymentsView.PaymentReceiptCardData? LastReceipt { get; set; }

    // Balance adjustment state
    public bool AdjOpening { get; set; }
    public string AdjAmount { get; set; } = string.Empty;
    public string AdjReason { get; set; } = string.Empty;
}

public sealed partial class PartyPaymentsView : Component<PartyPaymentsViewState>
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

    internal sealed record PaymentReceiptCardData(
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
    private bool _mounted;
    private readonly Ref<CancellationTokenSource?> _loadCts = new(null);
    private readonly Ref<CancellationTokenSource?> _searchCts = new(null);
    private (string Kind, int PartyId, string? Name, decimal? Due)? _pendingPrefill;

    public PartyPaymentsView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    private string Currency => _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
    private bool CanManageParties => _session.CurrentSession?.HasPermission("ManageParties") == true;
    private bool Compact => _tier == LayoutTier.Phone;
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);
    private bool IsCustomer => State.Mode == "customer-payments";
    private string AccountKind => IsCustomer ? "customers" : "suppliers";

    private DateOnly ParseDate() =>
        DateOnly.TryParseExact(State.DateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : Today;

    protected override void OnMounted()
    {
        base.OnMounted();
        _mounted = true;

        var cached = _cache.Get<MoneyEntryPage>("money:party:customer-payments");
        var prefill = _navState.ConsumePartyPrefill();

        string initialMode = "customer-payments";
        string initialSubMode = "record";

        if (prefill is { } p)
        {
            _pendingPrefill = p;
            initialMode = p.Kind == "supplier" ? "supplier-payments" : "customer-payments";
            initialSubMode = "record";
            SetState(s =>
            {
                if (cached is not null) s.Page = cached;
                s.Mode = initialMode;
                s.SubMode = initialSubMode;
                s.SelectedPartyId = p.PartyId;
                if (!string.IsNullOrWhiteSpace(p.Name)) s.SelectedPartyName = p.Name;
                if (p.Due.HasValue)
                {
                    s.SelectedPartyBalance = p.Due.Value;
                    s.AmountText = p.Due.Value.ToString("0.00", CultureInfo.InvariantCulture);
                }
                s.PartySearch = string.Empty;
                s.CustomerMatches = [];
                s.SelectedRow = null;
                s.EditingRow = null;
                s.Warnings = [];
            });
            _pendingPrefill = null;
        }
        else if (cached is not null)
        {
            SetState(s => s.Page = cached);
        }

        _ = LoadAsync(overrideMode: initialMode, overrideSubMode: initialSubMode);
    }

    protected override void OnWillUnmount()
    {
        _mounted = false;
        RequestCancellation.CancelSlot(_loadCts);
        RequestCancellation.CancelSlot(_searchCts);
        base.OnWillUnmount();
    }

    private async Task LoadAsync(
        DateOnly? overrideDate = null,
        string? overrideMode = null,
        string? overrideSubMode = null,
        int? overridePartyId = null)
    {
        var cts = RequestCancellation.Replace(_loadCts, out var ct);
        var activeMode = overrideMode ?? State.Mode;
        var activeSubMode = overrideSubMode ?? State.SubMode;
        var activePartyId = overridePartyId ?? State.SelectedPartyId;
        var activeAccountKind = activeMode == "customer-payments" ? "customers" : "suppliers";
        var targetDate = overrideDate ?? ParseDate();
        var today = Today;

        SetState(s =>
        {
            s.Loading = true;
            s.Error = null;
        });

        if (activeSubMode == "adjust" && CanManageParties)
        {
            var res = await _financeClient.GetPartyAccountsAsync(
                activeAccountKind,
                partyId: activePartyId,
                page: 1,
                pageSize: 50,
                ct: CancellationToken.None).ToResultAsync(ct);
            if (_mounted && !ct.IsCancellationRequested)
            {
                SetState(s =>
                {
                    if (res.IsFailure)
                    {
                        if (!res.IsCanceled()) s.Error = res.UserMessage("Unable to load payments.");
                    }
                    else if (res.TryGetOk(out var acct))
                    {
                        s.AccountsPage = acct;
                    }
                    s.Loading = false;
                });
            }
        }
        else
        {
            var res = await _moneyClient.ReadAsync(activeMode, date: targetDate, page: 1, pageSize: 50).ToResultAsync(ct);
            if (_mounted && !ct.IsCancellationRequested)
            {
                SetState(s =>
                {
                    if (res.IsFailure)
                    {
                        if (!res.IsCanceled()) s.Error = res.UserMessage("Unable to load payments.");
                    }
                    else if (res.TryGetOk(out var pageData) && pageData is not null)
                    {
                        if (targetDate == today) _cache.Set($"money:party:{activeMode}", pageData);
                        s.Page = pageData;
                        s.SelectedLocationId = pageData.ResolvedCashLocationId
                            ?? pageData.UserDefaultLocationId
                            ?? pageData.DrawerBalances.FirstOrDefault()?.LocationId;
                    }
                    s.Loading = false;
                });
            }
        }

        RequestCancellation.ReleaseOwned(_loadCts, cts);
    }

    private void ChangeModeOrSubMode(string nextMode, string nextSubMode)
    {
        RequestCancellation.CancelSlot(_searchCts);
        int? nextPartyId = null;
        string? nextPartyName = null;
        decimal nextPartyBalance = 0m;
        string? nextAmountText = null;

        if (_pendingPrefill is { } p
            && ((p.Kind == "supplier" && nextMode == "supplier-payments") || (p.Kind != "supplier" && nextMode == "customer-payments")))
        {
            nextPartyId = p.PartyId;
            nextPartyName = p.Name;
            nextPartyBalance = p.Due ?? 0m;
            if (p.Due.HasValue && p.Due.Value > 0m)
            {
                nextAmountText = p.Due.Value.ToString("0.00", CultureInfo.InvariantCulture);
            }
            _pendingPrefill = null;
        }

        SetState(s =>
        {
            s.Mode = nextMode;
            s.SubMode = nextSubMode;
            s.SelectedPartyId = nextPartyId;
            s.SelectedPartyName = nextPartyName;
            s.SelectedPartyBalance = nextPartyBalance;
            if (nextAmountText is not null) s.AmountText = nextAmountText;
            s.PartySearch = string.Empty;
            s.CustomerMatches = [];
            s.SelectedRow = null;
            s.EditingRow = null;
            s.Warnings = [];
        });

        _ = LoadAsync(overrideMode: nextMode, overrideSubMode: nextSubMode, overridePartyId: nextPartyId);
    }

    private void HandlePartySearchChanged(string value)
    {
        SetState(s => s.PartySearch = value);
        if (!IsCustomer) return;

        var q = value.Trim();
        if (q.Length < 1)
        {
            RequestCancellation.CancelSlot(_searchCts);
            SetState(s => s.CustomerMatches = []);
            return;
        }

        var cts = RequestCancellation.Replace(_searchCts, out var ct);
        _ = Task.Run(async () =>
        {
            var res = await ResultTaskExtensions.TryAsync(async () =>
            {
                if (!await RequestCancellation.DelayAsync(250, ct)) return;
                var found = await _moneyClient.SearchCustomersAsync(q, CancellationToken.None);
                if (_mounted && !ct.IsCancellationRequested)
                {
                    SetState(s => s.CustomerMatches = found);
                }
            }, ct);
            _ = res.IsSuccess;
            RequestCancellation.ReleaseOwned(_searchCts, cts);
        }, CancellationToken.None);
    }

    private async Task SavePaymentAsync()
    {
        var page = State.Page;
        if (State.Saving || page is null) return;
        var isCustomer = IsCustomer;
        if (!State.SelectedPartyId.HasValue)
        {
            SetState(s => s.Error = isCustomer ? "Select a customer first." : "Select a supplier first.");
            return;
        }

        var parsedAmount = decimal.TryParse(State.AmountText, NumberStyles.Any, CultureInfo.InvariantCulture, out var amtVal) && amtVal > 0 ? amtVal : 0m;
        if (parsedAmount <= 0)
        {
            SetState(s => s.Error = "Enter a payment amount greater than 0.");
            return;
        }

        var editingRow = State.EditingRow;
        var selectedPartyId = State.SelectedPartyId.Value;
        var selectedPartyName = State.SelectedPartyName;
        var method = State.Method;
        var selectedLocationId = State.SelectedLocationId;
        var savedRef = string.IsNullOrWhiteSpace(State.Receipt) ? null : State.Receipt.Trim();
        var savedNotes = State.Notes.Trim();
        var prevBal = State.SelectedPartyBalance;
        var afterBalance = prevBal - parsedAmount;
        var activeMode = State.Mode;
        var currency = Currency;

        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
            s.Warnings = [];
        });

        var input = new MoneyEntryInput
        {
            RequestId = Guid.NewGuid(),
            Id = editingRow?.Id,
            Revision = editingRow?.Revision ?? 0,
            PartyId = selectedPartyId,
            StockLocationId = method == PaymentMethod.Cash ? (selectedLocationId ?? page.ResolvedCashLocationId ?? page.UserDefaultLocationId) : null,
            Amount = parsedAmount,
            Method = method,
            Receipt = savedRef,
            Notes = savedNotes
        };
        var workingDate = editingRow is not null ? page.Date : page.WorkingDate;
        var res = await _moneyClient.SaveAsync(activeMode, new MoneyEntryCommand(Guid.NewGuid(), workingDate, [input])).ToResultAsync();
        if (res.IsFailure)
        {
            if (_mounted)
            {
                SetState(s =>
                {
                    if (!res.IsCanceled()) s.Error = res.UserMessage();
                    s.Saving = false;
                });
            }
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

        if (_mounted)
        {
            SetState(s =>
            {
                s.LastReceipt = new PaymentReceiptCardData(
                    PartyKind: isCustomer ? "Customer" : "Supplier",
                    PartyName: selectedPartyName ?? $"#{selectedPartyId}",
                    Amount: parsedAmount,
                    Method: method,
                    PreviousBalance: prevBal,
                    NewBalance: afterBalance,
                    Reference: savedRef,
                    Notes: savedNotes,
                    At: DateTimeOffset.Now);
                s.Warnings = res.TryGetOk(out var savedRes) && savedRes?.Warnings is { } w ? w : [];
                s.EditingRow = null;
                s.AmountText = string.Empty;
                s.Receipt = string.Empty;
                s.Notes = string.Empty;
                s.SelectedPartyBalance = afterBalance;
                s.Saving = false;
            });
            await LoadAsync();
        }
    }

    private async Task SaveAdjustmentAsync()
    {
        if (State.Saving || !CanManageParties) return;
        var isCustomer = IsCustomer;
        if (!State.SelectedPartyId.HasValue)
        {
            SetState(s => s.Error = isCustomer ? "Select a customer first." : "Select a supplier first.");
            return;
        }
        if (!decimal.TryParse(State.AdjAmount, NumberStyles.Any, CultureInfo.InvariantCulture, out var amt) || (!State.AdjOpening && amt == 0))
        {
            SetState(s => s.Error = State.AdjOpening ? "Enter a valid opening balance." : "Enter a non-zero adjustment amount (+ or -).");
            return;
        }
        if (string.IsNullOrWhiteSpace(State.AdjReason))
        {
            SetState(s => s.Error = "Enter a reason for the balance adjustment.");
            return;
        }

        var adjOpening = State.AdjOpening;
        var partyId = State.SelectedPartyId.Value;
        var reason = State.AdjReason.Trim();
        var accountKind = AccountKind;

        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });

        var res = await _financeClient.AdjustPartyAccountAsync(accountKind, new BalanceAdjustmentInput
        {
            RequestId = Guid.NewGuid(),
            PartyId = partyId,
            Amount = amt,
            Opening = adjOpening,
            Reason = reason
        }).ToResultAsync();
        if (res.IsFailure)
        {
            if (_mounted)
            {
                SetState(s =>
                {
                    if (!res.IsCanceled()) s.Error = res.UserMessage();
                    s.Saving = false;
                });
            }
            return;
        }

        _essentials.HapticClick();
        if (_toaster is not null) await _toaster.SuccessAsync(adjOpening ? "Opening balance updated." : "Balance adjustment saved.");
        CacheInvalidator.InvalidateParties(_cache);
        if (_mounted)
        {
            SetState(s =>
            {
                s.AdjAmount = string.Empty;
                s.AdjReason = string.Empty;
                s.Saving = false;
            });
            await LoadAsync();
        }
    }

    private async Task DeleteRowAsync(MoneyEntryRow row)
    {
        if (!row.CanEdit) return;
        var currency = Currency;
        if (_dialogs is not null)
        {
            var ok = await _dialogs.Confirm(
                "Delete Payment",
                $"Delete payment of {UiHelpers.Money(row.Amount, currency)} for {row.Party}?",
                "Delete",
                "Cancel");
            if (!ok) return;
        }

        var activeMode = State.Mode;
        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });

        var res = await _moneyClient.DeleteAsync(activeMode, row.Id).ToResultAsync();
        if (res.IsFailure)
        {
            if (_mounted)
            {
                SetState(s =>
                {
                    if (!res.IsCanceled()) s.Error = res.UserMessage();
                    s.Saving = false;
                });
            }
            return;
        }

        CacheInvalidator.InvalidateParties(_cache);
        _essentials.HapticClick();
        if (_toaster is not null) await _toaster.InfoAsync("Payment deleted.");
        if (_mounted)
        {
            SetState(s =>
            {
                s.SelectedRow = null;
                if (s.EditingRow?.Id == row.Id) s.EditingRow = null;
                s.Saving = false;
            });
            await LoadAsync();
        }
    }

    private void StartEdit(MoneyEntryRow row)
    {
        var compact = Compact;
        SetState(s =>
        {
            s.EditingRow = row;
            s.SelectedPartyId = row.PartyId;
            s.SelectedPartyName = row.Party;
            s.AmountText = row.Amount.ToString("0.##", CultureInfo.InvariantCulture);
            s.Method = row.Method;
            s.Receipt = row.Receipt ?? string.Empty;
            s.Notes = row.Notes;
            if (compact) s.PhonePane = "record";
        });
    }

    private void ShiftDate(int delta)
    {
        var next = ParseDate().AddDays(delta);
        SetState(s =>
        {
            s.DateText = next.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            s.EditingRow = null;
        });
        _ = LoadAsync(next);
    }

    public override VisualNode Render()
    {
        var currency = Currency;
        var canManageParties = CanManageParties;
        var compact = Compact;
        var pad = new Thickness(compact ? 14 : 20);
        var today = Today;
        var isCustomer = IsCustomer;
        var page = State.Page;
        var accountsPage = State.AccountsPage;
        var saving = State.Saving;
        var loading = State.Loading;

        var filteredParties = isCustomer
            ? (string.IsNullOrWhiteSpace(State.PartySearch)
                ? (page?.Parties ?? []).Take(12).Select(p => new EntryParty(p.Id, p.Name, p.Balance) { Phone = p.Phone }).ToList()
                : State.CustomerMatches.Take(12).Select(c => new EntryParty(c.Id, c.Name, c.Balance) { Phone = c.Phone }).ToList())
            : (page?.Parties ?? [])
                .Where(p => string.IsNullOrWhiteSpace(State.PartySearch)
                    || p.Name.Contains(State.PartySearch.Trim(), StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(p.Phone) && p.Phone.Contains(State.PartySearch.Trim(), StringComparison.OrdinalIgnoreCase)))
                .Take(12)
                .ToList();

        var parsedAmount = decimal.TryParse(State.AmountText, NumberStyles.Any, CultureInfo.InvariantCulture, out var amtVal) && amtVal > 0 ? amtVal : 0m;
        var afterBalance = State.SelectedPartyBalance - parsedAmount;

        var modeIndex = isCustomer ? 0 : 1;
        var phonePaneIndex = State.PhonePane == "today" ? 1 : 0;

        VisualNode adjustmentCard = UiHelpers.Card(
            VStack(12,
                Label(isCustomer ? "Customer Opening Balance / Adjustment" : "Supplier Opening Balance / Adjustment")
                    .TextColor(BrandTheme.TextPrimary).FontSize(15).FontAttributes(FontAttributes.Bold),

                new ShinyFlexLayout([
                    UiHelpers.Chip("Direct Adjustment (+ / -)", !State.AdjOpening, () => SetState(s => s.AdjOpening = false)),
                    UiHelpers.Chip("Set Opening Balance", State.AdjOpening, () => SetState(s => s.AdjOpening = true))
                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                new ShinyFlexLayout(
                    (accountsPage?.AllParties ?? accountsPage?.Parties ?? []).Take(24).Select(p => (VisualNode)UiHelpers.Chip(
                        $"{p.Name} ({UiHelpers.ShortMoney(p.Balance, currency)})",
                        State.SelectedPartyId == p.Id,
                        () => SetState(s =>
                        {
                            s.SelectedPartyId = p.Id;
                            s.SelectedPartyName = p.Name;
                            s.SelectedPartyBalance = p.Balance;
                        }))).ToArray()
                ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                new ShinyTextEntry()
                    .Placeholder(State.AdjOpening ? "New opening balance" : "Adjustment amount (+ increase / - decrease)")
                    .Text(State.AdjAmount)
                    .OnTextChanged((_, e) => SetState(s => s.AdjAmount = e.NewTextValue ?? string.Empty))
                    .HeightRequest(42),
                new ShinyTextEntry()
                    .Placeholder("Reason (required)")
                    .Text(State.AdjReason)
                    .OnTextChanged((_, e) => SetState(s => s.AdjReason = e.NewTextValue ?? string.Empty))
                    .HeightRequest(42),
                new ShinyButton()
                    .Text(saving ? "Saving…" : (State.AdjOpening ? "Update Opening Balance" : "Post Adjustment"))
                    .Type(ButtonType.Primary)
                    .Appearance(ButtonAppearance.Filled)
                    .IsBusy(saving)
                    .IsEnabled(State.SelectedPartyId.HasValue && !saving)
                    .HeightRequest(42)
                    .OnClicked(SaveAdjustmentAsync)
            ),
            padding: 16);

        VisualNode recordCard = State.SubMode == "adjust"
            ? adjustmentCard
            : UiHelpers.Card(
                VStack(12,
                    new ShinyFlexLayout([
                        Label(State.EditingRow is not null
                                ? $"Edit Payment (#{State.EditingRow.Id})"
                                : (isCustomer ? "Record Customer Payment" : "Record Supplier Payment"))
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(15)
                            .FontAttributes(FontAttributes.Bold).VCenter(),
                        State.EditingRow is not null
                            ? new ShinyButton()
                                .Text("Cancel Edit")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(30)
                                .OnClicked(() => SetState(s =>
                                {
                                    s.EditingRow = null;
                                    s.AmountText = string.Empty;
                                    s.Receipt = string.Empty;
                                    s.Notes = string.Empty;
                                }))
                            : null
                    ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6),

                    page is not null && !page.CanCreate && State.EditingRow is null
                        ? UiHelpers.EmptyState("Read-only access", "You do not have permission to record payments.")
                        : VStack(10,
                            new ShinyTextEntry()
                                .Placeholder(isCustomer ? "Search customer name or phone…" : "Filter supplier name or phone…")
                                .Text(State.PartySearch)
                                .OnTextChanged((_, e) => HandlePartySearchChanged(e.NewTextValue ?? string.Empty))
                                .HeightRequest(42),

                            filteredParties.Count > 0
                                ? new ShinyFlexLayout(
                                    filteredParties.Select(p => (VisualNode)UiHelpers.Chip(
                                        $"{p.Name} ({UiHelpers.ShortMoney(p.Balance, currency)})",
                                        State.SelectedPartyId == p.Id,
                                        () => SetState(s =>
                                        {
                                            s.SelectedPartyId = p.Id;
                                            s.SelectedPartyName = p.Name;
                                            s.SelectedPartyBalance = p.Balance;
                                        }))).ToArray()
                                ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
                                : Label("No matching parties found.").TextColor(BrandTheme.TextMuted).FontSize(12),

                            State.SelectedPartyId.HasValue
                                ? Border(
                                    VStack(6,
                                        Label(State.SelectedPartyName ?? "Selected party")
                                            .TextColor(BrandTheme.TextPrimary)
                                            .FontSize(13)
                                            .FontAttributes(FontAttributes.Bold),
                                        Grid("Auto", "*,Auto,*",
                                            VStack(1,
                                                Label("Current").TextColor(BrandTheme.TextMuted).FontSize(10),
                                                Label(UiHelpers.Money(State.SelectedPartyBalance, currency))
                                                    .TextColor(State.SelectedPartyBalance > 0 ? BrandTheme.Warning : BrandTheme.Success)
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
                                        State.SelectedPartyBalance > 0 && State.EditingRow is null
                                            ? new ShinyFlexLayout([
                                                UiHelpers.Chip(
                                                    $"Pay Full Balance ({UiHelpers.Money(State.SelectedPartyBalance, currency)})",
                                                    parsedAmount == State.SelectedPartyBalance,
                                                    () => SetState(s => s.AmountText = s.SelectedPartyBalance.ToString("0.00", CultureInfo.InvariantCulture)))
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
                                .Text(State.AmountText)
                                .OnTextChanged((_, e) => SetState(s => s.AmountText = e.NewTextValue ?? string.Empty))
                                .HeightRequest(42),

                            new ShinyFlexLayout([
                                UiHelpers.Chip("Cash", State.Method == PaymentMethod.Cash, () => SetState(s => s.Method = PaymentMethod.Cash)),
                                UiHelpers.Chip("Bank Transfer", State.Method == PaymentMethod.BankTransfer, () => SetState(s => s.Method = PaymentMethod.BankTransfer)),
                                UiHelpers.Chip("Card", State.Method == PaymentMethod.Card, () => SetState(s => s.Method = PaymentMethod.Card)),
                                UiHelpers.Chip("Mobile Wallet", State.Method == PaymentMethod.MobileWallet, () => SetState(s => s.Method = PaymentMethod.MobileWallet))
                            ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                            State.Method == PaymentMethod.Cash && page?.DrawerBalances.Count > 0
                                ? VStack(4,
                                    Label("Cash Drawer").TextColor(BrandTheme.TextSecondary).FontSize(11).FontAttributes(FontAttributes.Bold),
                                    new ShinyFlexLayout(
                                        page.DrawerBalances.Select(db => (VisualNode)UiHelpers.Chip(
                                            $"{db.LocationName}: {UiHelpers.ShortMoney(db.CashBalance, currency)}",
                                            State.SelectedLocationId == db.LocationId,
                                            () => SetState(s => s.SelectedLocationId = db.LocationId))).ToArray()
                                    ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
                                )
                                : null,

                            new ShinyTextEntry()
                                .Placeholder("Receipt / TXN reference (optional)")
                                .Text(State.Receipt)
                                .OnTextChanged((_, e) => SetState(s => s.Receipt = e.NewTextValue ?? string.Empty))
                                .HeightRequest(40),

                            new ShinyTextEntry()
                                .Placeholder("Notes / memo (optional)")
                                .Text(State.Notes)
                                .OnTextChanged((_, e) => SetState(s => s.Notes = e.NewTextValue ?? string.Empty))
                                .HeightRequest(40),

                            new ShinyButton()
                                .Text(saving ? "Saving…" : State.EditingRow is not null ? "Update Payment" : "Save Payment")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(saving)
                                .IsEnabled(State.SelectedPartyId.HasValue && parsedAmount > 0 && !saving)
                                .HeightRequest(44)
                                .OnClicked(SavePaymentAsync)
                        )
                ),
                padding: 16);

        VisualNode rightGrid = State.SubMode == "adjust"
            ? Grid("Auto,*", "*",
                Label($"Recent Account History ({accountsPage?.History.Count ?? 0})")
                    .TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold).GridRow(0),
                new ShinyDataGrid<PartyEntry>()
                    .ItemsSource(accountsPage?.History ?? [])
                    .Columns($"acct:{State.Mode}:{currency}:{BrandTheme.IsDark}", () =>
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
                    Label($"Payments on {page?.Date.ToString("MMM d, yyyy") ?? State.DateText} ({page?.Rows.Count ?? 0})")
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
                    .Columns($"party:{State.Mode}:{_tier}:{currency}:{BrandTheme.IsDark}", () => BuildPaymentColumns(currency, compact))
                    .SummaryRows(() => [BuildPaymentSummary()])
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Menu)
                    .SelectionMode(DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(compact)
                    .IsLoading(loading)
                    .EmptyText("No payments recorded on this date")
                    .OnItemSelected(row => SetState(s => s.SelectedRow = row))
                    .GridRow(1),

                State.SelectedRow is { } selectedRow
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

        var warningBanner = State.Warnings.Count > 0
            ? Border(
                VStack(2,
                    State.Warnings.Select(w => Label(w).TextColor(BrandTheme.WarningSoftFg).FontSize(12).LineBreakMode(LineBreakMode.WordWrap))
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
                    if (next != State.Mode) ChangeModeOrSubMode(next, State.SubMode);
                }),
                canManageParties
                    ? UiHelpers.Chip("Record Payment", State.SubMode == "record", () => ChangeModeOrSubMode(State.Mode, "record"))
                    : null,
                canManageParties
                    ? UiHelpers.Chip("Opening / Adjust", State.SubMode == "adjust", () => ChangeModeOrSubMode(State.Mode, "adjust"))
                    : null
            ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6),

            State.SubMode == "record"
                ? new ShinyFlexLayout([
                    new ShinyButton().Text("‹").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).WidthRequest(38).OnClicked(() => ShiftDate(-1)),
                    new ShinyTextEntry().Placeholder("YYYY-MM-DD").Text(State.DateText).OnTextChanged((_, e) => SetState(s => s.DateText = e.NewTextValue ?? string.Empty)).WidthRequest(126).HeightRequest(40),
                    new ShinyButton().Text("›").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).WidthRequest(38).OnClicked(() => ShiftDate(1)),
                    new ShinyButton().Text("Today").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Tonal).HeightRequest(34).OnClicked(() =>
                    {
                        SetState(s => s.DateText = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                        _ = LoadAsync(today);
                    }),
                    new ShinyButton().Text(loading ? "Loading…" : "Refresh").Type(ButtonType.Primary).Appearance(ButtonAppearance.Outlined).IsBusy(loading).HeightRequest(34).OnClicked(() => _ = LoadAsync())
                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
                : null,

            compact
                ? new ButtonGroup(
                [
                    new ShinyButton().Text(State.SubMode == "adjust" ? "Adjust" : "Record").HeightRequest(34),
                    new ShinyButton().Text("History").HeightRequest(34)
                ])
                .SelectionMode(ButtonGroupSelectionMode.Single)
                .SelectedIndex(phonePaneIndex)
                .OnSelectionChanged((_, e) => SetState(s => s.PhonePane = e.SelectedIndex == 1 ? "today" : "record"))
                : null,

            State.Error is not null ? UiHelpers.ErrorBanner(State.Error) : null,
            warningBanner,
            State.LastReceipt is { } lastReceipt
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
                                    .OnClicked(() => SetState(s => s.LastReceipt = null))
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
                ? (State.PhonePane == "today"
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
