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
    public DateOnly? DateFilter { get; set; } = DateOnly.FromDateTime(DateTime.Today);
    public string HistorySearch { get; set; } = string.Empty;
    public string HistorySortKey { get; set; } = "date";
    public bool HistorySortDesc { get; set; } = true;
    public int HistoryPageNum { get; set; } = 1;
    public bool HistoryFiltersOpen { get; set; }
    public string PhonePane { get; set; } = "record";
    public MoneyEntryPage? Page { get; set; }
    public PartyPage? AccountsPage { get; set; }
    public bool Loading { get; set; }
    public bool Saving { get; set; }
    public string? Error { get; set; }
    public IReadOnlyList<string> Warnings { get; set; } = [];

    public int? SelectedPartyId { get; set; }
    public string? SelectedPartyName { get; set; }
    public decimal SelectedPartyBalance { get; set; }
    public int? SelectedLocationId { get; set; }
    public string AmountText { get; set; } = string.Empty;
    public PaymentMethod Method { get; set; } = PaymentMethod.Cash;
    public string Receipt { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
    public bool Backdate { get; set; }
    public DateTime? BackdateDateTime { get; set; } = DateTime.Now;
    public List<PartyPaymentsView.DraftPaymentLine> DraftLines { get; set; } = [];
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

    public sealed record DraftPaymentLine(
        Guid Id,
        int? PartyId,
        string? PartyName,
        decimal PartyBalance,
        int? StockLocationId,
        string AmountText,
        PaymentMethod Method,
        string Receipt,
        string Notes);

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

    private static readonly SortOption[] HistorySortOptions =
    [
        new("id", "ID", DefaultDescending: true),
        new("date", "Date", DefaultDescending: true),
        new("amount", "Amount", DefaultDescending: true),
        new("party", "Party", DefaultDescending: false),
        new("method", "Method", DefaultDescending: false)
    ];

    private LayoutTier _tier = LayoutTier.Desktop;
    private bool _mounted;
    private readonly Ref<CancellationTokenSource?> _loadCts = new(null);
    private string _historySearchLive = string.Empty;
    private (string Kind, int PartyId, string? Name, decimal? Due)? _pendingPrefill;

    public PartyPaymentsView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    private string Currency => _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
    private bool CanManageParties => _session.CurrentSession?.HasPermission("ManageParties") == true;
    private bool IsAdmin => _session.CurrentSession?.HasPermission("ManageUsers") == true;
    private bool Compact => _tier == LayoutTier.Phone;
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);
    private bool IsCustomer => State.Mode == "customer-payments";
    private string AccountKind => IsCustomer ? "customers" : "suppliers";
    private string HistorySortParam => State.HistorySortDesc ? $"{State.HistorySortKey}-desc" : State.HistorySortKey;

    private static DraftPaymentLine NewDraft(int? partyId = null, string? partyName = null, decimal balance = 0m, int? locId = null, string amountText = "", PaymentMethod method = PaymentMethod.Cash) =>
        new(Guid.NewGuid(), partyId, partyName, balance, locId, amountText, method, string.Empty, string.Empty);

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
                s.DraftLines = [NewDraft(
                    p.PartyId,
                    p.Name,
                    p.Due ?? 0m,
                    cached?.ResolvedCashLocationId ?? cached?.UserDefaultLocationId,
                    p.Due.HasValue && p.Due.Value > 0m ? p.Due.Value.ToString("0.00", CultureInfo.InvariantCulture) : string.Empty)];
                s.SelectedRow = null;
                s.EditingRow = null;
                s.Warnings = [];
            });
            _pendingPrefill = null;
        }
        else
        {
            SetState(s =>
            {
                if (cached is not null) s.Page = cached;
                if (s.DraftLines.Count == 0)
                {
                    s.DraftLines = [NewDraft(locId: cached?.ResolvedCashLocationId ?? cached?.UserDefaultLocationId)];
                }
            });
        }

        _ = LoadAsync(overrideMode: initialMode, overrideSubMode: initialSubMode);
    }

    protected override void OnWillUnmount()
    {
        _mounted = false;
        RequestCancellation.CancelSlot(_loadCts);
        base.OnWillUnmount();
    }

    private async Task LoadAsync(
        DateOnly? overrideDate = null,
        bool useExplicitDate = false,
        string? overrideMode = null,
        string? overrideSubMode = null,
        int? overridePartyId = null,
        int? overridePage = null,
        string? overrideSearch = null,
        string? overrideSort = null)
    {
        var cts = RequestCancellation.Replace(_loadCts, out var ct);
        var activeMode = overrideMode ?? State.Mode;
        var activeSubMode = overrideSubMode ?? State.SubMode;
        var activePartyId = overridePartyId ?? State.SelectedPartyId;
        var activeAccountKind = activeMode == "customer-payments" ? "customers" : "suppliers";
        var targetDate = useExplicitDate ? overrideDate : State.DateFilter;
        var targetPage = overridePage ?? State.HistoryPageNum;
        var targetSearch = overrideSearch ?? _historySearchLive;
        var targetSort = overrideSort ?? HistorySortParam;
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
            var res = await _moneyClient.ReadAsync(
                activeMode,
                date: targetDate,
                page: Math.Max(1, targetPage),
                pageSize: 30,
                search: string.IsNullOrWhiteSpace(targetSearch) ? null : targetSearch.Trim(),
                categoryId: null,
                sort: targetSort).ToResultAsync(ct);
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
                        if (targetDate == today && targetPage == 1 && string.IsNullOrWhiteSpace(targetSearch))
                        {
                            _cache.Set($"money:party:{activeMode}", pageData);
                        }
                        s.Page = pageData;
                        var defLoc = pageData.ResolvedCashLocationId
                            ?? pageData.UserDefaultLocationId
                            ?? pageData.DrawerBalances.FirstOrDefault()?.LocationId
                            ?? pageData.Locations.FirstOrDefault()?.Id;
                        if (!s.SelectedLocationId.HasValue)
                        {
                            s.SelectedLocationId = defLoc;
                        }
                        if (s.DraftLines.Count == 0)
                        {
                            s.DraftLines = [NewDraft(locId: defLoc)];
                        }
                        else if (defLoc.HasValue)
                        {
                            s.DraftLines = s.DraftLines.Select(line => line with
                            {
                                StockLocationId = line.StockLocationId ?? defLoc
                            }).ToList();
                        }
                    }
                    s.Loading = false;
                });
            }
        }

        RequestCancellation.ReleaseOwned(_loadCts, cts);
    }

    private void ChangeModeOrSubMode(string nextMode, string nextSubMode)
    {
        int? nextPartyId = null;
        string? nextPartyName = null;
        decimal nextPartyBalance = 0m;
        string nextAmountText = string.Empty;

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

        _historySearchLive = string.Empty;
        SetState(s =>
        {
            s.Mode = nextMode;
            s.SubMode = nextSubMode;
            s.HistorySearch = string.Empty;
            s.HistoryPageNum = 1;
            s.SelectedPartyId = nextPartyId;
            s.SelectedPartyName = nextPartyName;
            s.SelectedPartyBalance = nextPartyBalance;
            s.AmountText = nextAmountText;
            s.DraftLines = [NewDraft(nextPartyId, nextPartyName, nextPartyBalance, s.SelectedLocationId, nextAmountText)];
            s.SelectedRow = null;
            s.EditingRow = null;
            s.Backdate = false;
            s.Warnings = [];
        });

        _ = LoadAsync(overrideMode: nextMode, overrideSubMode: nextSubMode, overridePartyId: nextPartyId, overridePage: 1, overrideSearch: string.Empty);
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

        DateTimeOffset? txTime = null;
        if ((page.CanBackdate || IsAdmin) && State.Backdate)
        {
            if (State.BackdateDateTime is not { } bdt)
            {
                SetState(s => s.Error = "Select a backdate date and time.");
                return;
            }
            txTime = new DateTimeOffset(bdt, TimeZoneInfo.Local.GetUtcOffset(bdt));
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
            Notes = savedNotes,
            TransactionTime = txTime
        };
        var workingDate = editingRow is not null ? page.Date : (txTime.HasValue ? DateOnly.FromDateTime(txTime.Value.ToLocalTime().DateTime) : page.WorkingDate);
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
                s.Backdate = false;
                s.SelectedPartyBalance = afterBalance;
                s.Saving = false;
            });
            await LoadAsync();
        }
    }

    private async Task SaveBatchPaymentsAsync()
    {
        var page = State.Page;
        if (State.Saving || page is null) return;
        var isCustomer = IsCustomer;

        DateTimeOffset? txTime = null;
        if ((page.CanBackdate || IsAdmin) && State.Backdate)
        {
            if (State.BackdateDateTime is not { } bdt)
            {
                SetState(s => s.Error = "Select a backdate date and time.");
                return;
            }
            txTime = new DateTimeOffset(bdt, TimeZoneInfo.Local.GetUtcOffset(bdt));
        }

        var defLoc = State.SelectedLocationId ?? page.ResolvedCashLocationId ?? page.UserDefaultLocationId ?? page.Locations.FirstOrDefault()?.Id;
        var entries = new List<MoneyEntryInput>();
        for (var i = 0; i < State.DraftLines.Count; i++)
        {
            var row = State.DraftLines[i];
            if (!row.PartyId.HasValue || row.PartyId.Value <= 0)
            {
                SetState(s => s.Error = $"Row {i + 1}: select a {(isCustomer ? "customer" : "supplier")}.");
                return;
            }
            if (!decimal.TryParse(row.AmountText, NumberStyles.Any, CultureInfo.InvariantCulture, out var amt) || amt <= 0m)
            {
                SetState(s => s.Error = $"Row {i + 1}: enter an amount greater than 0.");
                return;
            }
            entries.Add(new MoneyEntryInput
            {
                RequestId = Guid.NewGuid(),
                PartyId = row.PartyId.Value,
                StockLocationId = row.Method == PaymentMethod.Cash ? (row.StockLocationId ?? defLoc) : null,
                Amount = amt,
                Method = row.Method,
                Receipt = string.IsNullOrWhiteSpace(row.Receipt) ? null : row.Receipt.Trim(),
                Notes = row.Notes.Trim(),
                TransactionTime = txTime
            });
        }
        if (entries.Count == 0)
        {
            SetState(s => s.Error = "Add at least one payment row.");
            return;
        }

        var activeMode = State.Mode;
        var currency = Currency;
        var totalAmt = entries.Sum(e => e.Amount);
        var lastRow = State.DraftLines.Last();

        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
            s.Warnings = [];
        });

        var workingDate = txTime.HasValue ? DateOnly.FromDateTime(txTime.Value.ToLocalTime().DateTime) : page.WorkingDate;
        var res = await _moneyClient.SaveAsync(activeMode, new MoneyEntryCommand(Guid.NewGuid(), workingDate, entries)).ToResultAsync();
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
            await _toaster.SuccessAsync($"Saved {entries.Count} payment(s) · {UiHelpers.Money(totalAmt, currency)}");
        }

        if (_mounted)
        {
            SetState(s =>
            {
                if (entries.Count == 1)
                {
                    var only = entries[0];
                    s.LastReceipt = new PaymentReceiptCardData(
                        PartyKind: isCustomer ? "Customer" : "Supplier",
                        PartyName: lastRow.PartyName ?? $"#{only.PartyId}",
                        Amount: only.Amount,
                        Method: only.Method,
                        PreviousBalance: lastRow.PartyBalance,
                        NewBalance: lastRow.PartyBalance - only.Amount,
                        Reference: only.Receipt,
                        Notes: only.Notes,
                        At: DateTimeOffset.Now);
                }
                else
                {
                    s.LastReceipt = null;
                }
                s.Warnings = res.TryGetOk(out var savedRes) && savedRes?.Warnings is { } w ? w : [];
                s.Backdate = false;
                s.DraftLines = [NewDraft(
                    lastRow.PartyId,
                    lastRow.PartyName,
                    lastRow.PartyBalance - entries.Where(e => e.PartyId == lastRow.PartyId).Sum(e => e.Amount),
                    lastRow.StockLocationId ?? defLoc,
                    string.Empty,
                    lastRow.Method)];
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
            s.SelectedLocationId = row.StockLocationId ?? s.SelectedLocationId;
            s.AmountText = row.Amount.ToString("0.##", CultureInfo.InvariantCulture);
            s.Method = row.Method;
            s.Receipt = row.Receipt ?? string.Empty;
            s.Notes = row.Notes;
            s.Backdate = false;
            if (compact) s.PhonePane = "record";
        });
    }

    private void ShiftDate(int delta)
    {
        var baseDate = State.DateFilter ?? Today;
        var next = baseDate.AddDays(delta);
        SetState(s =>
        {
            s.DateFilter = next;
            s.HistoryPageNum = 1;
            s.EditingRow = null;
            s.SelectedRow = null;
        });
        _ = LoadAsync(overrideDate: next, useExplicitDate: true, overridePage: 1);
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
        var canBackdate = (page?.CanBackdate == true) || IsAdmin;

        var partyCustomerOptions = (page?.Parties ?? [])
            .Select(p => new CustomerOption(p.Id, p.Name, p.Balance) { Phone = p.Phone })
            .ToList();
        var partySupplierOptions = (page?.Parties ?? [])
            .Select(p => new SupplierOption(p.Id, p.Name, p.Balance))
            .ToList();
        var adjustCustomerOptions = (accountsPage?.AllParties ?? accountsPage?.Parties ?? [])
            .Select(p => new CustomerOption(p.Id, p.Name, p.Balance) { Phone = p.Phone })
            .ToList();
        var adjustSupplierOptions = (accountsPage?.AllParties ?? accountsPage?.Parties ?? [])
            .Select(p => new SupplierOption(p.Id, p.Name, p.Balance))
            .ToList();

        var parsedAmount = decimal.TryParse(State.AmountText, NumberStyles.Any, CultureInfo.InvariantCulture, out var amtVal) && amtVal > 0 ? amtVal : 0m;
        var afterBalance = State.SelectedPartyBalance - parsedAmount;

        var defaultLocId = State.SelectedLocationId
            ?? page?.ResolvedCashLocationId
            ?? page?.UserDefaultLocationId
            ?? page?.Locations.FirstOrDefault()?.Id;
        var locationLookups = (page?.Locations.Count > 0)
            ? page.Locations.Select(l => new Lookup(l.Id, l.Name)).ToList()
            : (page?.DrawerBalances ?? []).Select(db => new Lookup(db.LocationId, $"{db.LocationName} ({UiHelpers.ShortMoney(db.CashBalance, currency)})")).ToList();

        var modeIndex = isCustomer ? 0 : 1;
        var phonePaneIndex = State.PhonePane == "today" ? 1 : 0;
        var draftCount = State.DraftLines.Count;

        var pagination = page?.Pagination;
        var totalPages = pagination is not null && pagination.Size > 0
            ? Math.Max(1, (int)Math.Ceiling(pagination.Total / (double)pagination.Size))
            : 1;
        var safePage = Math.Clamp(pagination?.Number ?? State.HistoryPageNum, 1, totalPages);

        VisualNode adjustmentCard = UiHelpers.Card(
            VStack(12,
                Label(isCustomer ? "Customer Opening Balance / Adjustment" : "Supplier Opening Balance / Adjustment")
                    .TextColor(BrandTheme.TextPrimary).FontSize(15).FontAttributes(FontAttributes.Bold),

                new ShinyFlexLayout([
                    UiHelpers.Chip("Direct Adjustment (+ / -)", !State.AdjOpening, () => SetState(s => s.AdjOpening = false)),
                    UiHelpers.Chip("Set Opening Balance", State.AdjOpening, () => SetState(s => s.AdjOpening = true))
                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                isCustomer
                    ? new CustomerPicker()
                        .Label("Customer")
                        .Items(adjustCustomerOptions)
                        .SelectedId(State.SelectedPartyId)
                        .Currency(currency)
                        .Placeholder("Select customer…")
                        .OnSelectedItem(picked => SetState(s =>
                        {
                            s.SelectedPartyId = picked?.Id;
                            s.SelectedPartyName = picked?.Name;
                            s.SelectedPartyBalance = picked?.Balance ?? 0m;
                        }))
                    : new SupplierPicker()
                        .Label("Supplier")
                        .Items(adjustSupplierOptions)
                        .SelectedId(State.SelectedPartyId)
                        .Currency(currency)
                        .Placeholder("Select supplier…")
                        .OnSelectedItem(picked => SetState(s =>
                        {
                            s.SelectedPartyId = picked?.Id;
                            s.SelectedPartyName = picked?.Name;
                            s.SelectedPartyBalance = picked?.Balance ?? 0m;
                        })),

                new ShinyTextEntry()
                    .Placeholder(State.AdjOpening ? "New opening balance" : "Adjustment amount (+ increase / - decrease)")
                    .Text(State.AdjAmount)
                    .Keyboard(Keyboard.Numeric)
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
                                : (isCustomer ? $"Customer Payments ({draftCount} row{(draftCount == 1 ? "" : "s")})" : $"Supplier Payments ({draftCount} row{(draftCount == 1 ? "" : "s")})"))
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
                                    s.Backdate = false;
                                }))
                            : null
                    ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6),

                    canBackdate && (page?.CanCreate == true || State.EditingRow is not null)
                        ? new ShinyFlexLayout([
                            UiHelpers.Chip(State.Backdate ? "Backdate ON" : "Backdate", State.Backdate, () => SetState(s => s.Backdate = !s.Backdate)),
                            State.Backdate
                                ? new AppDatePicker()
                                    .DateTimeValue(State.BackdateDateTime ?? DateTime.Now)
                                    .IncludeTime(true)
                                    .Compact(true)
                                    .Placeholder("Select date & time…")
                                    .OnDateTimeChanged(dt => SetState(s => s.BackdateDateTime = dt))
                                    .WidthRequest(210)
                                : null
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6)
                        : null,

                    page is not null && !page.CanCreate && State.EditingRow is null
                        ? UiHelpers.EmptyState("Read-only access", "You do not have permission to record payments.")
                        : State.EditingRow is not null
                            ? VStack(10,
                                isCustomer
                                    ? new CustomerPicker()
                                        .Label("Customer")
                                        .Items(partyCustomerOptions)
                                        .SelectedId(State.SelectedPartyId)
                                        .Currency(currency)
                                        .Placeholder("Select customer…")
                                        .OnSelectedItem(picked => SetState(s =>
                                        {
                                            s.SelectedPartyId = picked?.Id;
                                            s.SelectedPartyName = picked?.Name;
                                            s.SelectedPartyBalance = picked?.Balance ?? 0m;
                                        }))
                                    : new SupplierPicker()
                                        .Label("Supplier")
                                        .Items(partySupplierOptions)
                                        .SelectedId(State.SelectedPartyId)
                                        .Currency(currency)
                                        .Placeholder("Select supplier…")
                                        .OnSelectedItem(picked => SetState(s =>
                                        {
                                            s.SelectedPartyId = picked?.Id;
                                            s.SelectedPartyName = picked?.Name;
                                            s.SelectedPartyBalance = picked?.Balance ?? 0m;
                                        })),

                                State.SelectedPartyId.HasValue
                                    ? Border(
                                        Grid("Auto", "*,Auto,*",
                                            VStack(1,
                                                Label("Current").TextColor(BrandTheme.TextMuted).FontSize(10),
                                                Label(UiHelpers.Money(State.SelectedPartyBalance, currency))
                                                    .TextColor(State.SelectedPartyBalance > 0 ? BrandTheme.Warning : BrandTheme.Success)
                                                    .FontSize(13).FontAttributes(FontAttributes.Bold)
                                            ).GridColumn(0),
                                            Label("→").TextColor(BrandTheme.TextMuted).FontSize(16).VCenter().GridColumn(1),
                                            VStack(1,
                                                Label("After Edit").TextColor(BrandTheme.TextMuted).FontSize(10),
                                                Label(UiHelpers.Money(afterBalance, currency))
                                                    .TextColor(afterBalance < 0 ? BrandTheme.Info : afterBalance == 0 ? BrandTheme.Success : BrandTheme.TextPrimary)
                                                    .FontSize(13).FontAttributes(FontAttributes.Bold)
                                            ).GridColumn(2)
                                        ).Padding(10)
                                    )
                                    .BackgroundColor(BrandTheme.CardElevated)
                                    .Stroke(BrandTheme.CardBorder)
                                    .StrokeThickness(1)
                                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius))
                                    : null,

                                new ShinyTextEntry()
                                    .Placeholder("Payment amount")
                                    .Text(State.AmountText)
                                    .Keyboard(Keyboard.Numeric)
                                    .OnTextChanged((_, e) => SetState(s => s.AmountText = e.NewTextValue ?? string.Empty))
                                    .HeightRequest(42),

                                new ShinyFlexLayout([
                                    UiHelpers.Chip("Cash", State.Method == PaymentMethod.Cash, () => SetState(s => s.Method = PaymentMethod.Cash)),
                                    UiHelpers.Chip("Bank Transfer", State.Method == PaymentMethod.BankTransfer, () => SetState(s => s.Method = PaymentMethod.BankTransfer)),
                                    UiHelpers.Chip("Card", State.Method == PaymentMethod.Card, () => SetState(s => s.Method = PaymentMethod.Card)),
                                    UiHelpers.Chip("Mobile Wallet", State.Method == PaymentMethod.MobileWallet, () => SetState(s => s.Method = PaymentMethod.MobileWallet))
                                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                                State.Method == PaymentMethod.Cash && locationLookups.Count > 0
                                    ? new LocationPicker()
                                        .Label("Cash Location")
                                        .Items(locationLookups)
                                        .SelectedId(defaultLocId)
                                        .Placeholder("Select cash location…")
                                        .OnSelectedId(id => SetState(s => s.SelectedLocationId = id))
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
                                    .Text(saving ? "Saving…" : "Update Payment")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Filled)
                                    .IsBusy(saving)
                                    .IsEnabled(State.SelectedPartyId.HasValue && parsedAmount > 0 && !saving)
                                    .HeightRequest(44)
                                    .OnClicked(SavePaymentAsync)
                            )
                            : VStack(10,
                                [
                                    ..State.DraftLines.Select((line, idx) =>
                                    {
                                        var rowNum = idx + 1;
                                        var rowAmt = decimal.TryParse(line.AmountText, NumberStyles.Any, CultureInfo.InvariantCulture, out var rv) && rv > 0 ? rv : 0m;
                                        return Border(
                                            VStack(8,
                                                Grid("Auto", "*,Auto",
                                                    Label($"Payment #{rowNum}{(line.PartyId.HasValue ? $" · Due {UiHelpers.ShortMoney(line.PartyBalance, currency)}" : "")}")
                                                        .TextColor(BrandTheme.TextSecondary)
                                                        .FontSize(11)
                                                        .FontAttributes(FontAttributes.Bold)
                                                        .VCenter()
                                                        .GridColumn(0),
                                                    new ShinyButton()
                                                        .Text("✕")
                                                        .Type(ButtonType.Critical)
                                                        .Appearance(ButtonAppearance.Outlined)
                                                        .HeightRequest(30)
                                                        .WidthRequest(32)
                                                        .OnClicked(() => SetState(s =>
                                                        {
                                                            if (s.DraftLines.Count <= 1)
                                                            {
                                                                s.DraftLines = [NewDraft(locId: defaultLocId)];
                                                            }
                                                            else
                                                            {
                                                                var next = new List<DraftPaymentLine>(s.DraftLines);
                                                                next.RemoveAt(idx);
                                                                s.DraftLines = next;
                                                            }
                                                        }))
                                                        .GridColumn(1)
                                                ),

                                                isCustomer
                                                    ? new CustomerPicker()
                                                        .Items(partyCustomerOptions)
                                                        .SelectedId(line.PartyId)
                                                        .Currency(currency)
                                                        .Placeholder("Select customer…")
                                                        .Compact(true)
                                                        .OnSelectedItem(picked => SetState(s =>
                                                        {
                                                            var next = new List<DraftPaymentLine>(s.DraftLines);
                                                            next[idx] = line with
                                                            {
                                                                PartyId = picked?.Id,
                                                                PartyName = picked?.Name,
                                                                PartyBalance = picked?.Balance ?? 0m
                                                            };
                                                            s.DraftLines = next;
                                                        }))
                                                    : new SupplierPicker()
                                                        .Items(partySupplierOptions)
                                                        .SelectedId(line.PartyId)
                                                        .Currency(currency)
                                                        .Placeholder("Select supplier…")
                                                        .Compact(true)
                                                        .OnSelectedItem(picked => SetState(s =>
                                                        {
                                                            var next = new List<DraftPaymentLine>(s.DraftLines);
                                                            next[idx] = line with
                                                            {
                                                                PartyId = picked?.Id,
                                                                PartyName = picked?.Name,
                                                                PartyBalance = picked?.Balance ?? 0m
                                                            };
                                                            s.DraftLines = next;
                                                        })),

                                                line.PartyId.HasValue && line.PartyBalance > 0
                                                    ? new ShinyFlexLayout([
                                                        UiHelpers.Chip(
                                                            $"Pay Full ({UiHelpers.ShortMoney(line.PartyBalance, currency)})",
                                                            rowAmt == line.PartyBalance,
                                                            () => SetState(s =>
                                                            {
                                                                var next = new List<DraftPaymentLine>(s.DraftLines);
                                                                next[idx] = line with { AmountText = line.PartyBalance.ToString("0.00", CultureInfo.InvariantCulture) };
                                                                s.DraftLines = next;
                                                            }))
                                                    ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(4)
                                                    : null,

                                                Grid("Auto", "*,*",
                                                    new ShinyTextEntry()
                                                        .Placeholder("Amount")
                                                        .Text(line.AmountText)
                                                        .Keyboard(Keyboard.Numeric)
                                                        .OnTextChanged((_, e) => SetState(s =>
                                                        {
                                                            var next = new List<DraftPaymentLine>(s.DraftLines);
                                                            next[idx] = line with { AmountText = e.NewTextValue ?? string.Empty };
                                                            s.DraftLines = next;
                                                        }))
                                                        .HeightRequest(38)
                                                        .GridColumn(0),
                                                    new ShinyTextEntry()
                                                        .Placeholder("Receipt ref (opt)")
                                                        .Text(line.Receipt)
                                                        .OnTextChanged((_, e) => SetState(s =>
                                                        {
                                                            var next = new List<DraftPaymentLine>(s.DraftLines);
                                                            next[idx] = line with { Receipt = e.NewTextValue ?? string.Empty };
                                                            s.DraftLines = next;
                                                        }))
                                                        .HeightRequest(38)
                                                        .GridColumn(1)
                                                ).ColumnSpacing(6),

                                                new ShinyFlexLayout([
                                                    UiHelpers.Chip("Cash", line.Method == PaymentMethod.Cash, () => SetState(s => { var n = new List<DraftPaymentLine>(s.DraftLines); n[idx] = line with { Method = PaymentMethod.Cash }; s.DraftLines = n; })),
                                                    UiHelpers.Chip("Bank", line.Method == PaymentMethod.BankTransfer, () => SetState(s => { var n = new List<DraftPaymentLine>(s.DraftLines); n[idx] = line with { Method = PaymentMethod.BankTransfer }; s.DraftLines = n; })),
                                                    UiHelpers.Chip("Card", line.Method == PaymentMethod.Card, () => SetState(s => { var n = new List<DraftPaymentLine>(s.DraftLines); n[idx] = line with { Method = PaymentMethod.Card }; s.DraftLines = n; })),
                                                    UiHelpers.Chip("Wallet", line.Method == PaymentMethod.MobileWallet, () => SetState(s => { var n = new List<DraftPaymentLine>(s.DraftLines); n[idx] = line with { Method = PaymentMethod.MobileWallet }; s.DraftLines = n; }))
                                                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(4).RowSpacing(4),

                                                line.Method == PaymentMethod.Cash && locationLookups.Count > 0
                                                    ? new LocationPicker()
                                                        .Items(locationLookups)
                                                        .SelectedId(line.StockLocationId ?? defaultLocId)
                                                        .Placeholder("Cash location…")
                                                        .Compact(true)
                                                        .OnSelectedId(lid => SetState(s =>
                                                        {
                                                            var next = new List<DraftPaymentLine>(s.DraftLines);
                                                            next[idx] = line with { StockLocationId = lid };
                                                            s.DraftLines = next;
                                                        }))
                                                    : null,

                                                new ShinyTextEntry()
                                                    .Placeholder("Notes / memo (optional)")
                                                    .Text(line.Notes)
                                                    .OnTextChanged((_, e) => SetState(s =>
                                                    {
                                                        var next = new List<DraftPaymentLine>(s.DraftLines);
                                                        next[idx] = line with { Notes = e.NewTextValue ?? string.Empty };
                                                        s.DraftLines = next;
                                                    }))
                                                    .HeightRequest(38)
                                            ).Padding(10)
                                        )
                                        .BackgroundColor(BrandTheme.CardElevated)
                                        .Stroke(BrandTheme.CardBorder)
                                        .StrokeThickness(1)
                                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                                        .WithKey($"pay-draft:{line.Id}");
                                    }),

                                    new ShinyFlexLayout([
                                        new ShinyButton()
                                            .Text("+ Add another payment")
                                            .Type(ButtonType.Secondary)
                                            .Appearance(ButtonAppearance.Tonal)
                                            .HeightRequest(40)
                                            .IsEnabled(draftCount < 100 && !saving)
                                            .OnClicked(() => SetState(s =>
                                            {
                                                if (s.DraftLines.Count >= 100) return;
                                                var last = s.DraftLines.LastOrDefault();
                                                var next = new List<DraftPaymentLine>(s.DraftLines)
                                                {
                                                    NewDraft(
                                                        last?.PartyId,
                                                        last?.PartyName,
                                                        last?.PartyBalance ?? 0m,
                                                        last?.StockLocationId ?? defaultLocId,
                                                        string.Empty,
                                                        last?.Method ?? PaymentMethod.Cash)
                                                };
                                                s.DraftLines = next;
                                            })),
                                        new ShinyButton()
                                            .Text(saving ? "Saving…" : $"Save {draftCount} payment{(draftCount == 1 ? "" : "s")}")
                                            .Type(ButtonType.Primary)
                                            .Appearance(ButtonAppearance.Filled)
                                            .IsBusy(saving)
                                            .IsEnabled(draftCount > 0 && !saving)
                                            .HeightRequest(40)
                                            .OnClicked(SaveBatchPaymentsAsync)
                                    ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6)
                                ]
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
                    .HorizontalScroll(true)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(compact)
                    .IsLoading(loading)
                    .EmptyText("No account entries")
                    .GridRow(1)
            ).RowSpacing(8)
            : Grid("Auto,Auto,*,Auto,Auto", "*",
                VStack(8,
                    Grid("Auto", "*,Auto",
                        Label(State.DateFilter.HasValue
                                ? $"Payments on {State.DateFilter.Value:MMM d, yyyy} ({pagination?.Total ?? page?.Rows.Count ?? 0})"
                                : $"All Payments ({pagination?.Total ?? page?.Rows.Count ?? 0})")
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
                    ),
                    new ServerTableToolbar()
                        .Tier(_tier)
                        .SearchText(State.HistorySearch)
                        .SearchPlaceholder(isCustomer ? "Search customer, ref, notes…" : "Search supplier, ref, notes…")
                        .OnSearchChanged(val =>
                        {
                            _historySearchLive = val;
                            SetState(s =>
                            {
                                s.HistorySearch = val;
                                s.HistoryPageNum = 1;
                                s.SelectedRow = null;
                            });
                            _ = LoadAsync(overridePage: 1, overrideSearch: val);
                        })
                        .SortOptions(HistorySortOptions)
                        .SortKey(State.HistorySortKey)
                        .SortDescending(State.HistorySortDesc)
                        .OnSortChanged((key, desc) =>
                        {
                            var sortParam = desc ? $"{key}-desc" : key;
                            SetState(s =>
                            {
                                s.HistorySortKey = key;
                                s.HistorySortDesc = desc;
                                s.HistoryPageNum = 1;
                            });
                            _ = LoadAsync(overridePage: 1, overrideSort: sortParam);
                        })
                        .ShowFiltersButton(true)
                        .FiltersOpen(State.HistoryFiltersOpen)
                        .ActiveFilterCount(State.DateFilter.HasValue ? 1 : 0)
                        .OnToggleFilters(() => SetState(s => s.HistoryFiltersOpen = !s.HistoryFiltersOpen))
                        .OnClear(() =>
                        {
                            _historySearchLive = string.Empty;
                            SetState(s =>
                            {
                                s.HistorySearch = string.Empty;
                                s.DateFilter = null;
                                s.HistorySortKey = "date";
                                s.HistorySortDesc = true;
                                s.HistoryPageNum = 1;
                                s.SelectedRow = null;
                            });
                            _ = LoadAsync(overrideDate: null, useExplicitDate: true, overridePage: 1, overrideSearch: string.Empty, overrideSort: "date-desc");
                        })
                ).GridRow(0),

                ((VisualNode)(State.HistoryFiltersOpen
                    ? UiHelpers.Card(
                        new ShinyFlexLayout([
                            Label("Date").TextColor(BrandTheme.TextSecondary).FontSize(11).FontAttributes(FontAttributes.Bold).VCenter(),
                            new ShinyButton().Text("‹").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).WidthRequest(38).OnClicked(() => ShiftDate(-1)),
                            new AppDatePicker()
                                .Value(State.DateFilter)
                                .Placeholder("All dates")
                                .AllowClear(true)
                                .Compact(true)
                                .OnChanged(d =>
                                {
                                    SetState(s =>
                                    {
                                        s.DateFilter = d;
                                        s.HistoryPageNum = 1;
                                        s.SelectedRow = null;
                                    });
                                    _ = LoadAsync(overrideDate: d, useExplicitDate: true, overridePage: 1);
                                })
                                .WidthRequest(175),
                            new ShinyButton().Text("›").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).WidthRequest(38).OnClicked(() => ShiftDate(1)),
                            new ShinyButton().Text("Today").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Tonal).HeightRequest(34).OnClicked(() =>
                            {
                                SetState(s =>
                                {
                                    s.DateFilter = today;
                                    s.HistoryPageNum = 1;
                                    s.SelectedRow = null;
                                });
                                _ = LoadAsync(overrideDate: today, useExplicitDate: true, overridePage: 1);
                            })
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),
                        padding: 10)
                    : BoxView().HeightRequest(0))).GridRow(1),

                new ShinyDataGrid<MoneyEntryRow>()
                    .ItemsSource(page?.Rows ?? [])
                    .Columns($"party:{State.Mode}:{_tier}:{currency}:{BrandTheme.IsDark}", () => BuildPaymentColumns(currency, compact))
                    .SummaryRows(() => [BuildPaymentSummary()])
                    .ServerPaginated()
                    .HorizontalScroll(true)
                    .SelectionMode(DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(compact)
                    .IsLoading(loading)
                    .EmptyText("No payments match the current filters")
                    .OnItemSelected(row => SetState(s => s.SelectedRow = row))
                    .GridRow(2),

                ((VisualNode)(State.SelectedRow is { } selectedRow
                    ? UiHelpers.Card(
                        Grid("Auto", "*,Auto,Auto",
                            VStack(1,
                                Label($"#{selectedRow.Id} · {selectedRow.Party} · {UiHelpers.Money(selectedRow.Amount, currency)}")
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
                    : BoxView().HeightRequest(0))).GridRow(3),

                ((VisualNode)(pagination is not null && totalPages > 1
                    ? HStack(8,
                        new ShinyButton()
                            .Text("← Prev")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(34)
                            .IsEnabled(safePage > 1 && !loading)
                            .OnClicked(() =>
                            {
                                var next = Math.Max(1, safePage - 1);
                                SetState(s => { s.HistoryPageNum = next; s.SelectedRow = null; });
                                _ = LoadAsync(overridePage: next);
                            }),
                        Label($"Page {safePage} of {totalPages} ({pagination.Total} total)").TextColor(BrandTheme.TextSecondary).FontSize(12).VCenter(),
                        new ShinyButton()
                            .Text("Next →")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(34)
                            .IsEnabled(safePage < totalPages && !loading)
                            .OnClicked(() =>
                            {
                                var next = Math.Min(totalPages, safePage + 1);
                                SetState(s => { s.HistoryPageNum = next; s.SelectedRow = null; });
                                _ = LoadAsync(overridePage: next);
                            })
                    ).HCenter()
                    : BoxView().HeightRequest(0))).GridRow(4)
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
                    : null,
                new ShinyButton().Text(loading ? "Loading…" : "Refresh").Type(ButtonType.Primary).Appearance(ButtonAppearance.Outlined).IsBusy(loading).HeightRequest(34).OnClicked(() => _ = LoadAsync())
            ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6),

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
                Title = "#ID",
                PropertyName = nameof(MoneyEntryRow.Id),
                Width = new GridLength(68, GridUnitType.Absolute),
                ValueGetter = x => ((MoneyEntryRow)x).Id,
                TextFormatter = v => v is int id ? $"#{id}" : "—"
            },
            new()
            {
                Title = "Party",
                PropertyName = nameof(MoneyEntryRow.Party),
                Width = new GridLength(1.6, GridUnitType.Star),
                Wrap = true,
                MaxLines = 3,
                ValueGetter = x => ((MoneyEntryRow)x).Party
            },
            new()
            {
                Title = "Method",
                PropertyName = nameof(MoneyEntryRow.Method),
                Width = new GridLength(110, GridUnitType.Absolute),
                ValueGetter = x => ((MoneyEntryRow)x).Method.ToString()
            },
            new()
            {
                Title = "Date / Time",
                PropertyName = nameof(MoneyEntryRow.At),
                Width = new GridLength(compact ? 108 : 126, GridUnitType.Absolute),
                ValueGetter = x => ((MoneyEntryRow)x).At.ToLocalTime().ToString(compact ? "dd MMM HH:mm" : "dd MMM yy HH:mm", CultureInfo.InvariantCulture)
            }
        };

        if (!compact)
        {
            cols.Add(new()
            {
                Title = "Notes",
                PropertyName = nameof(MoneyEntryRow.Notes),
                Width = new GridLength(1.5, GridUnitType.Star),
                Wrap = true,
                MaxLines = 3,
                NullText = "—",
                ValueGetter = x => string.IsNullOrWhiteSpace(((MoneyEntryRow)x).Notes) ? null : ((MoneyEntryRow)x).Notes
            });
        }

        cols.Add(new()
        {
            Title = "Amount",
            PropertyName = nameof(MoneyEntryRow.Amount),
            Width = new GridLength(116, GridUnitType.Absolute),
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
