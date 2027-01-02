using System.Globalization;
using MauiReactor;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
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
using ButtonType = Shiny.Maui.Controls.ButtonType;
using DataGridCellAlignment = Shiny.Maui.Controls.DataGrid.DataGridCellAlignment;
using DataGridCellStyle = Shiny.Maui.Controls.DataGrid.DataGridCellStyle;
using DataGridColumn = Shiny.Maui.Controls.DataGrid.DataGridColumn;
using DataGridSelectionMode = Shiny.Maui.Controls.DataGrid.DataGridSelectionMode;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed class MoneyViewState
{
    public string Tab { get; set; } = "drawer";
    public CashDrawerPage? Drawer { get; set; }
    public MoneyEntryPage? Expenses { get; set; }
    public IReadOnlyList<ExpenseCategoryOption> Categories { get; set; } = [];
    public bool Loading { get; set; }
    public bool Saving { get; set; }
    public string? Error { get; set; }

    // Drawer state
    public int? SelectedLocationId { get; set; }
    public string CountAmount { get; set; } = string.Empty;
    public string CountNotes { get; set; } = string.Empty;
    public bool CountBackdate { get; set; }
    public DateTime? CountAtDateTime { get; set; } = DateTime.Now;
    public bool ShowDenomGrid { get; set; }
    public Dictionary<int, int> DenomCounts { get; set; } = [];
    public bool PrintingShift { get; set; }
    public Dictionary<int, int> AssignLocByDrawer { get; set; } = [];
    public int CountsPage { get; set; } = 1;
    public DateOnly? CountsFromDate { get; set; }
    public DateOnly? CountsToDate { get; set; }

    // Drawer extra ops state (transfer / adjust / expected-at)
    public string DrawerOp { get; set; } = "count";
    public DateTime? ExpectedAsOfDateTime { get; set; } = DateTime.Now;
    public decimal? ExpectedLookupValue { get; set; }
    public bool ExpectedLookupBusy { get; set; }
    public int? XferSourceId { get; set; }
    public int? XferDestId { get; set; }
    public string XferAmount { get; set; } = string.Empty;
    public string XferNotes { get; set; } = string.Empty;
    public bool AdjIsPayout { get; set; }
    public string AdjAmount { get; set; } = string.Empty;
    public string AdjNotes { get; set; } = string.Empty;

    // Expense state
    public DateOnly? ExpenseDateFilter { get; set; } = DateOnly.FromDateTime(DateTime.Today);
    public int? ExpenseCategoryFilterId { get; set; }
    public string ExpenseSearch { get; set; } = string.Empty;
    public string ExpenseSortKey { get; set; } = "date";
    public bool ExpenseSortDesc { get; set; } = true;
    public int ExpensePageNum { get; set; } = 1;
    public bool ExpenseFiltersOpen { get; set; }
    public MoneyEntryRow? SelectedExpenseRow { get; set; }
    public MoneyEntryRow? EditingExpense { get; set; }
    public int? ExpCategoryId { get; set; }
    public string ExpAmount { get; set; } = string.Empty;
    public PaymentMethod ExpMethod { get; set; } = PaymentMethod.Cash;
    public string ExpNotes { get; set; } = string.Empty;
    public int? ExpLocationId { get; set; }
    public bool ExpBackdate { get; set; }
    public DateTime? ExpBackdateDateTime { get; set; } = DateTime.Now;
    public List<MoneyView.BatchExpenseLine> BatchLines { get; set; } = [];

    // Expense categories manager state
    public bool ShowCatManager { get; set; }
    public int? EditCatId { get; set; }
    public string CatNameInput { get; set; } = string.Empty;
}

public sealed partial class MoneyView : Component<MoneyViewState>
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] ICashDrawerClient _drawerClient;
    [Inject] IMoneyEntryClient _moneyClient;
    [Inject] AppDataCache _cache;
    [Inject] AppNavigationState _navState;
    [Inject] NativePrintService _printer;
    [Inject] IDialogService? _dialogs;
    [Inject] IToaster? _toaster;

    private static readonly int[] BdtDenominations = [1000, 500, 200, 100, 50, 20, 10, 5, 2, 1];
    private static readonly string[] AdjustReasonPresets =
    [
        "Float Added",
        "Bank Deposit",
        "Owner Draw",
        "Petty Cash",
        "Change Return",
        "Courier Cash"
    ];
    private static readonly string[] ExpenseTemplates =
    [
        "Tea & Snacks",
        "Electricity",
        "Internet",
        "Rent",
        "Staff Meal",
        "Packaging",
        "Transport",
        "Cleaning"
    ];

    private static readonly SortOption[] ExpenseSortOptions =
    [
        new("id", "ID", DefaultDescending: true),
        new("date", "Date", DefaultDescending: true),
        new("amount", "Amount", DefaultDescending: true),
        new("category", "Category", DefaultDescending: false),
        new("method", "Method", DefaultDescending: false)
    ];

    public sealed record BatchExpenseLine(
        Guid Id,
        int? CategoryId,
        int? StockLocationId,
        string AmountText,
        PaymentMethod Method,
        string Notes);

    private LayoutTier _tier = LayoutTier.Desktop;
    private string? _initialTab;
    private bool _lockTab;
    private bool _mounted;
    private readonly Ref<CancellationTokenSource?> _loadCts = new(null);
    private int? _selectedLocationId;
    private string _expSearchLive = string.Empty;

    private string ExpenseSortParam =>
        State.ExpenseSortDesc ? $"{State.ExpenseSortKey}-desc" : State.ExpenseSortKey;

    public MoneyView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public MoneyView InitialTab(string tab)
    {
        _initialTab = tab;
        return this;
    }

    public MoneyView LockTab(bool lockTab = true)
    {
        _lockTab = lockTab;
        return this;
    }

    private string Currency => _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
    private bool Compact => _tier == LayoutTier.Phone;
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Today);
    private bool CanRecordExpense => _session.CurrentSession?.HasPermission("RecordExpense") == true;
    private bool CanManageDrawer => _session.CurrentSession?.HasPermission("ManageDrawer") == true;
    private bool IsAdmin => _session.CurrentSession?.HasPermission("ManageUsers") == true;

    private CashLocationRow? SelectedLoc =>
        State.Drawer?.Locations.FirstOrDefault(l => l.Id == State.SelectedLocationId)
        ?? State.Drawer?.Locations.FirstOrDefault();

    private decimal BookCash =>
        SelectedLoc is not null && SelectedLoc.Id != State.Drawer?.SelectedLocationId
            ? SelectedLoc.Balance
            : State.Drawer?.CurrentCash ?? SelectedLoc?.Balance ?? 0m;

    private static List<BatchExpenseLine> EnsureSeededDraft(List<BatchExpenseLine> current, int? defaultCategoryId, int? defaultLocationId)
    {
        if (current.Count > 0) return current;
        return [new BatchExpenseLine(Guid.NewGuid(), defaultCategoryId, defaultLocationId, string.Empty, PaymentMethod.Cash, string.Empty)];
    }

    protected override void OnMounted()
    {
        base.OnMounted();
        _mounted = true;

        var startTab = !string.IsNullOrEmpty(_initialTab) ? _initialTab : State.Tab;
        if (!string.Equals(startTab, State.Tab, StringComparison.Ordinal))
        {
            State.Tab = startTab;
        }

        var cachedDrawer = _cache.Get<CashDrawerPage>("money:drawer");
        var cachedExpenses = _cache.Get<MoneyEntryPage>("money:expenses");
        if (cachedDrawer is not null || cachedExpenses is not null)
        {
            SetState(s =>
            {
                if (cachedDrawer is not null)
                {
                    s.Drawer = cachedDrawer;
                    var fallbackLoc = cachedDrawer.SelectedLocationId ?? cachedDrawer.Locations.FirstOrDefault()?.Id;
                    s.SelectedLocationId = fallbackLoc;
                    _selectedLocationId = fallbackLoc;
                    s.XferSourceId = cachedDrawer.Locations.FirstOrDefault()?.Id;
                    s.XferDestId = cachedDrawer.Locations.Skip(1).FirstOrDefault()?.Id;
                }
                if (cachedExpenses is not null)
                {
                    s.Expenses = cachedExpenses;
                    s.Categories = cachedExpenses.Categories;
                    var defCat = cachedExpenses.Categories.FirstOrDefault(c => !c.IsArchived)?.Id;
                    var defLoc = cachedExpenses.ResolvedCashLocationId ?? cachedExpenses.UserDefaultLocationId ?? cachedExpenses.Locations.FirstOrDefault()?.Id;
                    s.ExpCategoryId = defCat;
                    s.ExpLocationId = defLoc;
                    s.BatchLines = EnsureSeededDraft(s.BatchLines, defCat, defLoc);
                }
            });
        }

        _ = LoadAsync();
    }

    protected override void OnWillUnmount()
    {
        _mounted = false;
        RequestCancellation.CancelSlot(_loadCts);
        base.OnWillUnmount();
    }

    private async Task LoadAsync(
        DateOnly? overrideExpenseDate = null,
        bool useExplicitExpenseDate = false,
        int? overrideExpensePage = null,
        string? overrideExpenseSearch = null,
        int? overrideCategoryFilterId = null,
        bool useExplicitCategoryFilter = false,
        string? overrideSort = null)
    {
        var cts = RequestCancellation.Replace(_loadCts, out var ct);
        var activeTab = State.Tab;
        var today = Today;

        SetState(s =>
        {
            s.Loading = true;
            s.Error = null;
        });

        if (activeTab == "expenses")
        {
            var targetDate = useExplicitExpenseDate ? overrideExpenseDate : State.ExpenseDateFilter;
            var targetPage = overrideExpensePage ?? State.ExpensePageNum;
            var targetSearch = overrideExpenseSearch ?? _expSearchLive;
            var targetCatId = useExplicitCategoryFilter ? overrideCategoryFilterId : State.ExpenseCategoryFilterId;
            var targetSort = overrideSort ?? ExpenseSortParam;

            var pageRes = await _moneyClient.ReadAsync(
                "expenses",
                date: targetDate,
                page: Math.Max(1, targetPage),
                pageSize: 30,
                search: string.IsNullOrWhiteSpace(targetSearch) ? null : targetSearch.Trim(),
                categoryId: targetCatId,
                sort: targetSort).ToResultAsync(ct);
            if (_mounted && !ct.IsCancellationRequested)
            {
                if (pageRes.IsFailure)
                {
                    SetState(s =>
                    {
                        if (!pageRes.IsCanceled()) s.Error = pageRes.UserMessage("Unable to load money data.");
                        s.Loading = false;
                    });
                }
                else if (pageRes.TryGetOk(out var page) && page is not null)
                {
                    if (targetDate == today && targetPage == 1 && string.IsNullOrWhiteSpace(targetSearch) && !targetCatId.HasValue)
                    {
                        _cache.Set("money:expenses", page);
                    }

                    IReadOnlyList<ExpenseCategoryOption> catList = page.Categories;
                    var catRes = await _moneyClient.GetCategoriesAsync(ct).ToResultAsync(ct);
                    if (!_mounted || ct.IsCancellationRequested || catRes.IsCanceled())
                    {
                        RequestCancellation.ReleaseOwned(_loadCts, cts);
                        return;
                    }
                    if (catRes.TryGetOk(out var fetchedCats) && fetchedCats is { Count: > 0 })
                    {
                        catList = fetchedCats;
                    }

                    SetState(s =>
                    {
                        s.Expenses = page;
                        s.Categories = catList;
                        var defLoc = page.ResolvedCashLocationId ?? page.UserDefaultLocationId ?? page.Locations.FirstOrDefault()?.Id;
                        var defCat = catList.FirstOrDefault(c => !c.IsArchived)?.Id;
                        if (!s.ExpLocationId.HasValue)
                        {
                            s.ExpLocationId = defLoc;
                        }
                        if (!s.ExpCategoryId.HasValue && defCat.HasValue)
                        {
                            s.ExpCategoryId = defCat.Value;
                        }
                        if (s.BatchLines.Count == 0)
                        {
                            s.BatchLines = [new BatchExpenseLine(Guid.NewGuid(), s.ExpCategoryId ?? defCat, s.ExpLocationId ?? defLoc, string.Empty, PaymentMethod.Cash, string.Empty)];
                        }
                        else if (defCat.HasValue || defLoc.HasValue)
                        {
                            s.BatchLines = s.BatchLines.Select(line => line with
                            {
                                CategoryId = line.CategoryId ?? s.ExpCategoryId ?? defCat,
                                StockLocationId = line.StockLocationId ?? s.ExpLocationId ?? defLoc
                            }).ToList();
                        }
                        s.Loading = false;
                    });
                }
                else
                {
                    SetState(s => s.Loading = false);
                }
            }
        }
        else
        {
            var pageRes = await _drawerClient.GetCashDrawerAsync(sessionPage: 1, pageSize: 30, ct: ct).ToResultAsync(ct);
            if (_mounted && !ct.IsCancellationRequested)
            {
                if (pageRes.IsFailure)
                {
                    SetState(s =>
                    {
                        if (!pageRes.IsCanceled()) s.Error = pageRes.UserMessage("Unable to load money data.");
                        s.Loading = false;
                    });
                }
                else if (pageRes.TryGetOk(out var page) && page is not null)
                {
                    _cache.Set("money:drawer", page);
                    SetState(s =>
                    {
                        s.Drawer = page;
                        var currentLoc = _selectedLocationId;
                        if (!currentLoc.HasValue || !page.Locations.Any(l => l.Id == currentLoc.Value))
                        {
                            var fallbackLoc = page.SelectedLocationId ?? page.Locations.FirstOrDefault()?.Id;
                            _selectedLocationId = fallbackLoc;
                            s.SelectedLocationId = fallbackLoc;
                        }
                        if (!s.XferSourceId.HasValue && page.Locations.Count > 0)
                        {
                            s.XferSourceId = page.Locations[0].Id;
                        }
                        if (!s.XferDestId.HasValue && page.Locations.Count > 1)
                        {
                            s.XferDestId = page.Locations[1].Id;
                        }
                        s.Loading = false;
                    });
                }
                else
                {
                    SetState(s => s.Loading = false);
                }
            }
        }
        RequestCancellation.ReleaseOwned(_loadCts, cts);
    }

    private async Task LookupExpectedAtAsync()
    {
        var drawer = State.Drawer;
        if (State.ExpectedLookupBusy || drawer is null) return;
        var locId = SelectedLoc?.Id ?? drawer.SelectedLocationId ?? drawer.Locations.FirstOrDefault()?.Id ?? 0;
        if (locId <= 0)
        {
            SetState(s => s.Error = "Select a location first.");
            return;
        }
        if (State.ExpectedAsOfDateTime is not { } localDt)
        {
            SetState(s => s.Error = "Select a date and time for the expected cash lookup.");
            return;
        }
        SetState(s =>
        {
            s.ExpectedLookupBusy = true;
            s.Error = null;
        });
        var asOf = new DateTimeOffset(localDt, TimeZoneInfo.Local.GetUtcOffset(localDt));
        var res = await _drawerClient.GetExpectedAtAsync(locId, asOf, CancellationToken.None).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.ExpectedLookupBusy = false;
                if (!res.IsCanceled()) s.Error = $"Unable to look up expected cash. {res.UserMessage()}";
            });
            return;
        }
        SetState(s =>
        {
            s.ExpectedLookupBusy = false;
            if (res.TryGetOk(out var val)) s.ExpectedLookupValue = val;
        });
    }

    private async Task TransferCashAsync()
    {
        var drawer = State.Drawer;
        if (State.Saving || drawer is null) return;
        var xferSourceId = State.XferSourceId;
        var xferDestId = State.XferDestId;
        var xferAmount = State.XferAmount;
        var xferNotes = State.XferNotes;
        if (!xferSourceId.HasValue || !xferDestId.HasValue || xferSourceId == xferDestId)
        {
            SetState(s => s.Error = "Select two different locations for the transfer.");
            return;
        }
        if (!decimal.TryParse(xferAmount, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
        {
            SetState(s => s.Error = "Enter a transfer amount greater than 0.");
            return;
        }
        var currency = Currency;
        var srcName = drawer.Locations.FirstOrDefault(l => l.Id == xferSourceId.Value)?.Name ?? "Source";
        var dstName = drawer.Locations.FirstOrDefault(l => l.Id == xferDestId.Value)?.Name ?? "Destination";
        if (_dialogs is not null)
        {
            var ok = await _dialogs.Confirm(
                "Confirm Cash Transfer",
                $"Transfer {UiHelpers.Money(amount, currency)} from {srcName} to {dstName}?",
                "Transfer",
                "Cancel");
            if (!ok) return;
        }
        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });
        var res = await _drawerClient.TransferAsync(new CashTransferInput
        {
            RequestId = Guid.NewGuid(),
            SourceLocationId = xferSourceId.Value,
            DestinationLocationId = xferDestId.Value,
            Amount = amount,
            Notes = xferNotes.Trim()
        }).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.Saving = false;
                if (!res.IsCanceled()) s.Error = res.UserMessage();
            });
            return;
        }
        CacheInvalidator.InvalidateMoney(_cache);
        SetState(s =>
        {
            s.Saving = false;
            s.XferAmount = string.Empty;
            s.XferNotes = string.Empty;
        });
        if (_toaster is not null) await _toaster.SuccessAsync($"Cash transferred · {UiHelpers.Money(amount, currency)}");
        await LoadAsync();
    }

    private async Task AdjustCashAsync()
    {
        var drawer = State.Drawer;
        if (State.Saving || drawer is null) return;
        var adjAmount = State.AdjAmount;
        var adjNotes = State.AdjNotes;
        var adjIsPayout = State.AdjIsPayout;
        if (!decimal.TryParse(adjAmount, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
        {
            SetState(s => s.Error = "Enter an adjustment amount greater than 0.");
            return;
        }
        if (string.IsNullOrWhiteSpace(adjNotes))
        {
            SetState(s => s.Error = "Enter a reason note for this manual cash adjustment.");
            return;
        }
        var selectedLoc = SelectedLoc;
        var locId = selectedLoc?.Id ?? drawer.SelectedLocationId ?? drawer.Locations.FirstOrDefault()?.Id;
        var currency = Currency;
        if (_dialogs is not null)
        {
            var action = adjIsPayout ? "Cash Payout" : "Cash Addition";
            var ok = await _dialogs.Confirm(
                $"Confirm {action}",
                $"Record manual {action.ToLowerInvariant()} of {UiHelpers.Money(amount, currency)}?\nReason: {adjNotes.Trim()}",
                "Confirm",
                "Cancel");
            if (!ok) return;
        }
        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });
        var res = await _drawerClient.AdjustAsync(new CashAdjustmentInput
        {
            RequestId = Guid.NewGuid(),
            LocationId = locId,
            Payout = adjIsPayout,
            Amount = amount,
            Notes = adjNotes.Trim()
        }).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.Saving = false;
                if (!res.IsCanceled()) s.Error = res.UserMessage();
            });
            return;
        }
        CacheInvalidator.InvalidateMoney(_cache);
        SetState(s =>
        {
            s.Saving = false;
            s.AdjAmount = string.Empty;
            s.AdjNotes = string.Empty;
        });
        if (_toaster is not null) await _toaster.SuccessAsync($"{(adjIsPayout ? "Cash payout" : "Cash added")} · {UiHelpers.Money(amount, currency)}");
        await LoadAsync();
    }

    private async Task AcceptVarianceAsync(CashCountRow pending)
    {
        if (State.Saving) return;
        var currency = Currency;
        if (_dialogs is not null)
        {
            var ok = await _dialogs.Confirm(
                "Accept Cash Variance",
                $"Accept variance of {UiHelpers.Money(pending.Variance, currency)} counted by {pending.CountedBy}?",
                "Accept",
                "Cancel");
            if (!ok) return;
        }
        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });
        var res = await _drawerClient.AcceptVarianceAsync(new AcceptVarianceInput
        {
            CountId = pending.Id,
            Confirmed = true,
            Notes = pending.Notes
        }).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.Saving = false;
                if (!res.IsCanceled()) s.Error = res.UserMessage();
            });
            return;
        }
        SetState(s => s.Saving = false);
        if (_toaster is not null) await _toaster.SuccessAsync("Cash variance accepted.");
        await LoadAsync();
    }

    private async Task DeleteCountAsync(CashCountRow pending)
    {
        if (State.Saving) return;
        var currency = Currency;
        if (_dialogs is not null)
        {
            var ok = await _dialogs.Confirm(
                "Delete Pending Count",
                $"Delete the pending cash count of {UiHelpers.Money(pending.CountedCash, currency)}?",
                "Delete",
                "Cancel");
            if (!ok) return;
        }
        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });
        var res = await _drawerClient.DeleteCountAsync(pending.Id).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.Saving = false;
                if (!res.IsCanceled()) s.Error = res.UserMessage();
            });
            return;
        }
        SetState(s => s.Saving = false);
        if (_toaster is not null) await _toaster.InfoAsync("Pending cash count deleted.");
        await LoadAsync();
    }

    private async Task SubmitCountAsync()
    {
        var drawer = State.Drawer;
        if (State.Saving || drawer is null) return;
        var countAmount = State.CountAmount;
        var countNotes = State.CountNotes;
        var countBackdate = State.CountBackdate;
        var countAtDateTime = State.CountAtDateTime;
        var bookCash = BookCash;
        var selectedLoc = SelectedLoc;

        if (!decimal.TryParse(countAmount, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount < 0)
        {
            SetState(s => s.Error = "Enter a valid counted cash amount.");
            return;
        }
        var variance = decimal.Round(amount - bookCash, 2, MidpointRounding.AwayFromZero);
        if (variance != 0m && string.IsNullOrWhiteSpace(countNotes))
        {
            SetState(s => s.Error = "Add a note explaining the cash shortage or overage.");
            return;
        }
        var locId = selectedLoc?.Id ?? drawer.SelectedLocationId ?? drawer.Locations.FirstOrDefault()?.Id ?? 0;
        if (locId <= 0)
        {
            SetState(s => s.Error = "No selling location selected for cash count.");
            return;
        }

        // Resolve CashDrawerId matching the selected location instead of blindly using Current?.DrawerId.
        var resolvedDrawerId = drawer.Current?.LocationId == locId && drawer.Current.DrawerId > 0
            ? drawer.Current.DrawerId
            : drawer.Viewed?.LocationId == locId && drawer.Viewed.DrawerId > 0
                ? drawer.Viewed.DrawerId
                : drawer.Recent.FirstOrDefault(r => r.LocationId == locId && r.DrawerId > 0)?.DrawerId ?? 0;

        DateTimeOffset? countedAt = null;
        if (countBackdate)
        {
            if (countAtDateTime is not { } localDt)
            {
                SetState(s => s.Error = "Select a backdated count date and time.");
                return;
            }
            countedAt = new DateTimeOffset(localDt, TimeZoneInfo.Local.GetUtcOffset(localDt));
        }

        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });
        var res = await _drawerClient.SubmitCountAsync(new CashCountInput
        {
            RequestId = Guid.NewGuid(),
            LocationId = locId,
            CashDrawerId = resolvedDrawerId,
            CountedCash = amount,
            ExpectedCash = bookCash,
            Notes = string.IsNullOrWhiteSpace(countNotes) ? null : countNotes.Trim(),
            IsBackdate = countBackdate,
            CountedAt = countedAt
        }).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.Saving = false;
                if (!res.IsCanceled()) s.Error = res.UserMessage();
            });
            return;
        }
        CacheInvalidator.InvalidateMoney(_cache);
        SetState(s =>
        {
            s.Saving = false;
            s.CountAmount = string.Empty;
            s.CountNotes = string.Empty;
            s.CountBackdate = false;
        });
        if (_toaster is not null) await _toaster.SuccessAsync("Cash count submitted.");
        await LoadAsync();
    }

    private async Task AssignLegacyDrawerAsync(int drawerId, int locationId)
    {
        if (State.Saving || locationId <= 0) return;
        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });
        var res = await _drawerClient.AssignAsync(new AssignCashDrawerInput
        {
            DrawerId = drawerId,
            LocationId = locationId
        }).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.Saving = false;
                s.Error = res.UserMessage("Unable to assign drawer.");
            });
            return;
        }
        SetState(s => s.Saving = false);
        if (_toaster is not null) await _toaster.SuccessAsync($"Assigned drawer #{drawerId}.");
        await LoadAsync();
    }

    private async Task SaveExpenseAsync()
    {
        var expenses = State.Expenses;
        if (State.Saving || expenses is null) return;
        if (!CanRecordExpense)
        {
            SetState(s => s.Error = "You do not have permission to record expenses.");
            return;
        }
        var expCategoryId = State.ExpCategoryId;
        var expAmount = State.ExpAmount;
        var expMethod = State.ExpMethod;
        var expNotes = State.ExpNotes;
        var expLocationId = State.ExpLocationId;
        var editingExpense = State.EditingExpense;
        if (!expCategoryId.HasValue)
        {
            SetState(s => s.Error = "Select an expense category.");
            return;
        }
        if (!decimal.TryParse(expAmount, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
        {
            SetState(s => s.Error = "Enter a valid expense amount greater than 0.");
            return;
        }

        DateTimeOffset? txTime = null;
        if ((expenses.CanBackdate || IsAdmin) && State.ExpBackdate)
        {
            if (State.ExpBackdateDateTime is not { } bdt)
            {
                SetState(s => s.Error = "Select a backdate date and time.");
                return;
            }
            txTime = new DateTimeOffset(bdt, TimeZoneInfo.Local.GetUtcOffset(bdt));
        }

        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });
        var input = new MoneyEntryInput
        {
            RequestId = Guid.NewGuid(),
            Id = editingExpense?.Id,
            Revision = editingExpense?.Revision ?? 0,
            CategoryId = expCategoryId.Value,
            PartyId = editingExpense?.PartyId ?? expenses.Parties.FirstOrDefault()?.Id ?? 0,
            StockLocationId = expMethod == PaymentMethod.Cash
                ? (expLocationId ?? editingExpense?.StockLocationId ?? expenses.ResolvedCashLocationId ?? expenses.UserDefaultLocationId)
                : null,
            Amount = amount,
            Method = expMethod,
            Notes = expNotes.Trim(),
            TransactionTime = txTime
        };
        var workingDate = editingExpense is not null ? expenses.Date : (txTime.HasValue ? DateOnly.FromDateTime(txTime.Value.ToLocalTime().DateTime) : expenses.WorkingDate);
        var res = await _moneyClient.SaveAsync("expenses", new MoneyEntryCommand(Guid.NewGuid(), workingDate, [input])).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.Saving = false;
                if (!res.IsCanceled()) s.Error = res.UserMessage();
            });
            return;
        }
        CacheInvalidator.InvalidateMoney(_cache);
        var wasEdit = editingExpense is not null;
        SetState(s =>
        {
            s.Saving = false;
            s.EditingExpense = null;
            s.ExpAmount = string.Empty;
            s.ExpNotes = string.Empty;
            s.ExpBackdate = false;
        });
        if (_toaster is not null)
        {
            await _toaster.SuccessAsync(wasEdit
                ? $"Expense updated · {UiHelpers.Money(amount, Currency)}"
                : $"Expense logged · {UiHelpers.Money(amount, Currency)}");
        }
        await LoadAsync();
    }

    private async Task SaveBatchExpensesAsync()
    {
        var expenses = State.Expenses;
        if (State.Saving || expenses is null || !CanRecordExpense) return;

        DateTimeOffset? txTime = null;
        if ((expenses.CanBackdate || IsAdmin) && State.ExpBackdate)
        {
            if (State.ExpBackdateDateTime is not { } bdt)
            {
                SetState(s => s.Error = "Select a backdate date and time.");
                return;
            }
            txTime = new DateTimeOffset(bdt, TimeZoneInfo.Local.GetUtcOffset(bdt));
        }

        var entries = new List<MoneyEntryInput>();
        var partyFallback = expenses.Parties.FirstOrDefault()?.Id ?? 0;
        var locFallback = State.ExpLocationId ?? expenses.ResolvedCashLocationId ?? expenses.UserDefaultLocationId ?? expenses.Locations.FirstOrDefault()?.Id;
        for (var i = 0; i < State.BatchLines.Count; i++)
        {
            var row = State.BatchLines[i];
            if (!decimal.TryParse(row.AmountText, NumberStyles.Any, CultureInfo.InvariantCulture, out var amt) || amt <= 0m)
            {
                SetState(s => s.Error = $"Row {i + 1}: enter an amount greater than 0.");
                return;
            }
            if (!row.CategoryId.HasValue || row.CategoryId.Value <= 0)
            {
                SetState(s => s.Error = $"Row {i + 1}: select an expense category.");
                return;
            }
            var rowLoc = row.Method == PaymentMethod.Cash ? (row.StockLocationId ?? locFallback) : null;
            entries.Add(new MoneyEntryInput
            {
                RequestId = Guid.NewGuid(),
                CategoryId = row.CategoryId.Value,
                PartyId = partyFallback,
                StockLocationId = rowLoc,
                Amount = amt,
                Method = row.Method,
                Notes = row.Notes.Trim(),
                TransactionTime = txTime
            });
        }
        if (entries.Count == 0)
        {
            SetState(s => s.Error = "Add at least one expense row.");
            return;
        }
        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });
        var workingDate = txTime.HasValue ? DateOnly.FromDateTime(txTime.Value.ToLocalTime().DateTime) : expenses.WorkingDate;
        var res = await _moneyClient.SaveAsync("expenses", new MoneyEntryCommand(Guid.NewGuid(), workingDate, entries)).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.Saving = false;
                s.Error = res.UserMessage("Batch expense save failed.");
            });
            return;
        }
        CacheInvalidator.InvalidateMoney(_cache);
        var lastRow = State.BatchLines.LastOrDefault();
        var nextCat = State.Categories.FirstOrDefault(c => !c.IsArchived)?.Id;
        var nextLoc = lastRow?.StockLocationId ?? locFallback;
        var nextMethod = lastRow?.Method ?? PaymentMethod.Cash;
        SetState(s =>
        {
            s.Saving = false;
            s.ExpBackdate = false;
            s.BatchLines = [new BatchExpenseLine(Guid.NewGuid(), nextCat, nextLoc, string.Empty, nextMethod, string.Empty)];
        });
        if (_toaster is not null) await _toaster.SuccessAsync($"Saved {entries.Count} expense(s).");
        await LoadAsync();
    }

    private async Task SaveCategoryAsync(int? id, string name, bool isArchived)
    {
        var expenses = State.Expenses;
        if (State.Saving || expenses is null || !expenses.CanManageCategories) return;
        var trimmed = name.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            SetState(s => s.Error = "Enter a category name.");
            return;
        }

        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });
        var res = await _moneyClient.SaveCategoryAsync(new ExpenseCategoryInput(id, trimmed, isArchived)).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.Saving = false;
                if (!res.IsCanceled()) s.Error = res.UserMessage();
            });
            return;
        }
        SetState(s =>
        {
            s.Saving = false;
            if (!isArchived && res.TryGetOk(out var savedId)) s.ExpCategoryId = savedId;
            s.CatNameInput = string.Empty;
            s.EditCatId = null;
        });
        if (_toaster is not null) await _toaster.SuccessAsync(id.HasValue ? $"Category \"{trimmed}\" updated." : $"Category \"{trimmed}\" added.");
        await LoadAsync();
    }

    private async Task DeleteExpenseAsync(MoneyEntryRow row)
    {
        if (State.Saving || !row.CanEdit) return;
        if (_dialogs is not null)
        {
            var ok = await _dialogs.Confirm(
                "Delete Expense",
                $"Delete {row.Category} expense of {UiHelpers.Money(row.Amount, Currency)}?",
                "Delete",
                "Cancel");
            if (!ok) return;
        }

        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });
        var res = await _moneyClient.DeleteAsync("expenses", row.Id).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.Saving = false;
                if (!res.IsCanceled()) s.Error = res.UserMessage();
            });
            return;
        }
        CacheInvalidator.InvalidateMoney(_cache);
        if (_toaster is not null) await _toaster.InfoAsync("Expense deleted.");
        SetState(s =>
        {
            s.Saving = false;
            if (s.EditingExpense?.Id == row.Id)
            {
                s.EditingExpense = null;
                s.ExpAmount = string.Empty;
                s.ExpNotes = string.Empty;
            }
        });
        await LoadAsync();
    }

    private void ShiftExpenseDate(int deltaDays)
    {
        var baseDate = State.ExpenseDateFilter ?? Today;
        var next = baseDate.AddDays(deltaDays);
        SetState(s =>
        {
            s.ExpenseDateFilter = next;
            s.ExpensePageNum = 1;
            s.EditingExpense = null;
            s.SelectedExpenseRow = null;
        });
        _ = LoadAsync(overrideExpenseDate: next, useExplicitExpenseDate: true, overrideExpensePage: 1);
    }

    private async Task PrintShiftReportAsync(string reportType, bool thermal)
    {
        var drawer = State.Drawer;
        if (drawer is null || State.PrintingShift) return;
        var selectedLoc = SelectedLoc;
        var bookCash = BookCash;
        var countAmount = State.CountAmount;
        var expensesTotal = State.Expenses?.Total ?? 0m;
        var currency = Currency;
        SetState(s => s.PrintingShift = true);
        var res = await ResultTaskExtensions.TryAsync(async () =>
        {
            var locName = selectedLoc?.Name ?? "All Drawers";
            var openAmt = drawer.Current?.Opening ?? 0m;
            var counted = decimal.TryParse(countAmount, NumberStyles.Any, CultureInfo.InvariantCulture, out var cv) ? (decimal?)cv : null;
            var cashIn = Math.Max(0m, bookCash - openAmt);
            var cashOut = expensesTotal;
            var breakdown = new List<(string Label, decimal Amount)>
            {
                ("Expenses Today", expensesTotal),
                ("Current Drawer Book", bookCash)
            };
            var pdf = InvoicePdfRenderer.RenderShiftReportPdf(
                reportType,
                _brand.StoreName,
                locName,
                _session.CurrentSession?.Username ?? "Cashier",
                DateTimeOffset.Now,
                openAmt,
                cashIn,
                cashOut,
                bookCash,
                counted,
                counted.HasValue ? counted.Value - bookCash : null,
                breakdown,
                currency,
                thermal80mm: thermal);
            var fn = $"{(reportType ?? "Shift_Report").Replace(" ", "_")}_{(thermal ? "80mm" : "A4")}_{DateTime.Now:yyyyMMdd_HHmm}.pdf";
            return await _printer.PrintPdfAsync(pdf, fn, reportType ?? "Shift Report");
        });
        if (_mounted) SetState(s => s.PrintingShift = false);
        if (res.IsFailure && _toaster is not null)
        {
            await _toaster.DangerAsync($"Print failed: {res.UserMessage()}");
        }
    }

    public override VisualNode Render()
    {
        var currency = Currency;
        var compact = Compact;
        var today = Today;
        var tab = State.Tab;
        var loading = State.Loading;
        var saving = State.Saving;
        var error = State.Error;
        var drawer = State.Drawer;
        var expenses = State.Expenses;
        var categories = State.Categories;
        var selectedLoc = SelectedLoc;
        var bookCash = BookCash;
        var canManageDrawer = CanManageDrawer;

        return ScrollView(
            VStack(16,
                _lockTab
                    ? HStack(8,
                        new ShinyButton()
                            .Text(loading ? "Refreshing…" : "Refresh")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .IsBusy(loading)
                            .HeightRequest(38)
                            .OnClicked(() => _ = LoadAsync())
                    ).HEnd()
                    : Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "*,Auto",
                        UiHelpers.SegmentedTabs(
                            [("drawer", "Cash Drawer"), ("expenses", "Expenses")],
                            tab,
                            next =>
                            {
                                if (next != State.Tab)
                                {
                                    SetState(s => s.Tab = next);
                                    _ = LoadAsync();
                                }
                            })
                        .GridColumn(0),

                        new ShinyButton()
                            .Text(loading ? "Refreshing…" : "Refresh")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .IsBusy(loading)
                            .HeightRequest(38)
                            .Margin(0, compact ? 10 : 0, 0, 0)
                            .OnClicked(() => _ = LoadAsync())
                            .GridRow(compact ? 1 : 0)
                            .GridColumn(compact ? 0 : 1)
                    ),

                error is not null ? UiHelpers.ErrorBanner(error) : null,

                (tab == "expenses"
                    ? RenderExpensesTab(
                        _tier,
                        IsAdmin,
                        expenses,
                        categories,
                        currency,
                        State.ExpenseDateFilter,
                        date =>
                        {
                            SetState(s =>
                            {
                                s.ExpenseDateFilter = date;
                                s.ExpensePageNum = 1;
                                s.EditingExpense = null;
                                s.SelectedExpenseRow = null;
                            });
                            _ = LoadAsync(overrideExpenseDate: date, useExplicitExpenseDate: true, overrideExpensePage: 1);
                        },
                        ShiftExpenseDate,
                        () =>
                        {
                            SetState(s =>
                            {
                                s.ExpenseDateFilter = today;
                                s.ExpensePageNum = 1;
                                s.EditingExpense = null;
                                s.SelectedExpenseRow = null;
                            });
                            _ = LoadAsync(overrideExpenseDate: today, useExplicitExpenseDate: true, overrideExpensePage: 1);
                        },
                        State.ExpenseCategoryFilterId,
                        cid =>
                        {
                            SetState(s =>
                            {
                                s.ExpenseCategoryFilterId = cid;
                                s.ExpensePageNum = 1;
                                s.SelectedExpenseRow = null;
                            });
                            _ = LoadAsync(overrideExpensePage: 1, overrideCategoryFilterId: cid, useExplicitCategoryFilter: true);
                        },
                        State.ExpenseSearch,
                        q =>
                        {
                            _expSearchLive = q;
                            SetState(s =>
                            {
                                s.ExpenseSearch = q;
                                s.ExpensePageNum = 1;
                                s.SelectedExpenseRow = null;
                            });
                            _ = LoadAsync(overrideExpensePage: 1, overrideExpenseSearch: q);
                        },
                        State.ExpenseSortKey,
                        State.ExpenseSortDesc,
                        (key, desc) =>
                        {
                            var sortParam = desc ? $"{key}-desc" : key;
                            SetState(s =>
                            {
                                s.ExpenseSortKey = key;
                                s.ExpenseSortDesc = desc;
                                s.ExpensePageNum = 1;
                            });
                            _ = LoadAsync(overrideExpensePage: 1, overrideSort: sortParam);
                        },
                        State.ExpenseFiltersOpen,
                        open => SetState(s => s.ExpenseFiltersOpen = open),
                        () =>
                        {
                            _expSearchLive = string.Empty;
                            SetState(s =>
                            {
                                s.ExpenseSearch = string.Empty;
                                s.ExpenseCategoryFilterId = null;
                                s.ExpenseDateFilter = null;
                                s.ExpenseSortKey = "date";
                                s.ExpenseSortDesc = true;
                                s.ExpensePageNum = 1;
                                s.SelectedExpenseRow = null;
                            });
                            _ = LoadAsync(
                                overrideExpenseDate: null,
                                useExplicitExpenseDate: true,
                                overrideExpensePage: 1,
                                overrideExpenseSearch: string.Empty,
                                overrideCategoryFilterId: null,
                                useExplicitCategoryFilter: true,
                                overrideSort: "date-desc");
                        },
                        State.ExpensePageNum,
                        nextPage =>
                        {
                            SetState(s =>
                            {
                                s.ExpensePageNum = nextPage;
                                s.SelectedExpenseRow = null;
                            });
                            _ = LoadAsync(overrideExpensePage: nextPage);
                        },
                        State.SelectedExpenseRow,
                        row => SetState(s => s.SelectedExpenseRow = row),
                        State.EditingExpense,
                        row => SetState(s =>
                        {
                            s.EditingExpense = row;
                            s.ExpCategoryId = row.CategoryId;
                            s.ExpLocationId = row.StockLocationId ?? s.ExpLocationId;
                            s.ExpAmount = row.Amount.ToString("0.##", CultureInfo.InvariantCulture);
                            s.ExpMethod = row.Method;
                            s.ExpNotes = row.Notes;
                            s.Error = null;
                        }),
                        () => SetState(s =>
                        {
                            s.EditingExpense = null;
                            s.ExpAmount = string.Empty;
                            s.ExpNotes = string.Empty;
                            s.ExpBackdate = false;
                        }),
                        State.ExpCategoryId,
                        val => SetState(s => s.ExpCategoryId = val),
                        State.ExpAmount,
                        val => SetState(s => s.ExpAmount = val),
                        State.ExpMethod,
                        val => SetState(s => s.ExpMethod = val),
                        State.ExpNotes,
                        val => SetState(s => s.ExpNotes = val),
                        State.ExpLocationId,
                        val => SetState(s => s.ExpLocationId = val),
                        State.ExpBackdate,
                        val => SetState(s => s.ExpBackdate = val),
                        State.ExpBackdateDateTime,
                        val => SetState(s => s.ExpBackdateDateTime = val),
                        State.BatchLines,
                        val => SetState(s => s.BatchLines = val),
                        SaveBatchExpensesAsync,
                        State.ShowCatManager,
                        val => SetState(s => s.ShowCatManager = val),
                        State.EditCatId,
                        val => SetState(s => s.EditCatId = val),
                        State.CatNameInput,
                        val => SetState(s => s.CatNameInput = val),
                        saving,
                        loading,
                        SaveExpenseAsync,
                        SaveCategoryAsync,
                        DeleteExpenseAsync).WithKey("money:expenses-tab")
                    : RenderDrawerTab(
                        compact,
                        drawer,
                        currency,
                        canManageDrawer,
                        selectedLoc,
                        bookCash,
                        id =>
                        {
                            _selectedLocationId = id;
                            SetState(s =>
                            {
                                s.SelectedLocationId = id;
                                s.Error = null;
                            });
                        },
                        State.DrawerOp,
                        val => SetState(s => s.DrawerOp = val),
                        State.CountAmount,
                        val => SetState(s => s.CountAmount = val),
                        State.CountNotes,
                        val => SetState(s => s.CountNotes = val),
                        State.XferSourceId,
                        val => SetState(s => s.XferSourceId = val),
                        State.XferDestId,
                        val => SetState(s => s.XferDestId = val),
                        State.XferAmount,
                        val => SetState(s => s.XferAmount = val),
                        State.XferNotes,
                        val => SetState(s => s.XferNotes = val),
                        State.AdjIsPayout,
                        val => SetState(s => s.AdjIsPayout = val),
                        State.AdjAmount,
                        val => SetState(s => s.AdjAmount = val),
                        State.AdjNotes,
                        val => SetState(s => s.AdjNotes = val),
                        saving,
                        SubmitCountAsync,
                        TransferCashAsync,
                        AdjustCashAsync,
                        AcceptVarianceAsync,
                        DeleteCountAsync,
                        State.ExpectedAsOfDateTime,
                        val => SetState(s => s.ExpectedAsOfDateTime = val),
                        State.ExpectedLookupValue,
                        State.ExpectedLookupBusy,
                        LookupExpectedAtAsync,
                        State.CountBackdate,
                        val => SetState(s => s.CountBackdate = val),
                        State.CountAtDateTime,
                        val => SetState(s => s.CountAtDateTime = val),
                        State.AssignLocByDrawer,
                        val => SetState(s => s.AssignLocByDrawer = val),
                        AssignLegacyDrawerAsync,
                        State.CountsPage,
                        val => SetState(s => s.CountsPage = val),
                        State.CountsFromDate,
                        val => SetState(s => s.CountsFromDate = val),
                        State.CountsToDate,
                        val => SetState(s => s.CountsToDate = val),
                        State.ShowDenomGrid,
                        val => SetState(s => s.ShowDenomGrid = val),
                        State.DenomCounts,
                        val => SetState(s => s.DenomCounts = val),
                        State.PrintingShift,
                        PrintShiftReportAsync)).WithKey("money:drawer-tab")
            )
            .Padding(compact ? 14 : 20)
        );
    }

    private static (string Label, Color Fg, Color Bg) CountFreshness(DateTimeOffset? countedAt)
    {
        if (countedAt is null) return ("Never counted", BrandTheme.DangerSoftFg, BrandTheme.DangerSoft);
        var hours = (DateTimeOffset.UtcNow - countedAt.Value).TotalHours;
        if (hours < 24) return ("Counted today", BrandTheme.SuccessSoftFg, BrandTheme.SuccessSoft);
        if (hours < 48) return ("Counted yesterday", BrandTheme.WarningSoftFg, BrandTheme.WarningSoft);
        return ("Count overdue", BrandTheme.DangerSoftFg, BrandTheme.DangerSoft);
    }

    private static VisualNode RenderDrawerTab(
        bool compact,
        CashDrawerPage? drawer,
        string currency,
        bool canManageDrawer,
        CashLocationRow? selectedLoc,
        decimal bookCash,
        Action<int> selectLocation,
        string drawerOp,
        Action<string> setDrawerOp,
        string countAmount,
        Action<string> setCountAmount,
        string countNotes,
        Action<string> setCountNotes,
        int? xferSourceId,
        Action<int?> setXferSourceId,
        int? xferDestId,
        Action<int?> setXferDestId,
        string xferAmount,
        Action<string> setXferAmount,
        string xferNotes,
        Action<string> setXferNotes,
        bool adjIsPayout,
        Action<bool> setAdjIsPayout,
        string adjAmount,
        Action<string> setAdjAmount,
        string adjNotes,
        Action<string> setAdjNotes,
        bool saving,
        Func<Task> onCount,
        Func<Task> onTransfer,
        Func<Task> onAdjust,
        Func<CashCountRow, Task> onAcceptVariance,
        Func<CashCountRow, Task> onDeleteCount,
        DateTime? expectedAsOfDateTime,
        Action<DateTime?> setExpectedAsOfDateTime,
        decimal? expectedLookupValue,
        bool expectedLookupBusy,
        Func<Task> onLookupExpectedAt,
        bool countBackdate,
        Action<bool> setCountBackdate,
        DateTime? countAtDateTime,
        Action<DateTime?> setCountAtDateTime,
        Dictionary<int, int> assignLocByDrawer,
        Action<Dictionary<int, int>> setAssignLocByDrawer,
        Func<int, int, Task> onAssignDrawer,
        int countsPage,
        Action<int> setCountsPage,
        DateOnly? countsFromDate,
        Action<DateOnly?> setCountsFromDate,
        DateOnly? countsToDate,
        Action<DateOnly?> setCountsToDate,
        bool showDenomGrid,
        Action<bool> setShowDenomGrid,
        Dictionary<int, int> denomCounts,
        Action<Dictionary<int, int>> setDenomCounts,
        bool printingShift,
        Func<string, bool, Task> onPrintShiftReport)
    {
        if (drawer is null)
        {
            return new SkeletonView(
            [
                VStack(12,
                    BoxView().HeightRequest(88).Color(BrandTheme.SurfaceSubtle),
                    BoxView().HeightRequest(160).Color(BrandTheme.SurfaceSubtle),
                    BoxView().HeightRequest(120).Color(BrandTheme.SurfaceSubtle)
                )
            ])
            .IsBusy(true)
            .ItemCount(4)
            .BaseColor(BrandTheme.SurfaceSubtle)
            .MinimumHeightRequest(320);
        }

        var isDefaultLoc = selectedLoc is null || selectedLoc.Id == drawer.SelectedLocationId;
        var lastCountedAt = selectedLoc?.LastCountedAt ?? (isDefaultLoc ? drawer.LastCount?.CountedAt : null);
        var lastCountedCash = selectedLoc?.LastCountedCash ?? (isDefaultLoc ? drawer.LastCount?.CountedCash : null);
        var lastCountedBy = selectedLoc?.LastCountedBy ?? (isDefaultLoc ? drawer.LastCount?.CountedBy : null);
        var (freshLabel, freshFg, _) = CountFreshness(lastCountedAt);

        var pending = drawer.PendingCount is { } p && (selectedLoc is null || p.LocationId == selectedLoc.Id)
            ? p
            : null;

        var hasCountInput = decimal.TryParse(countAmount, NumberStyles.Any, CultureInfo.InvariantCulture, out var parsedCount) && parsedCount >= 0m;
        var liveVariance = hasCountInput ? decimal.Round(parsedCount - bookCash, 2, MidpointRounding.AwayFromZero) : 0m;
        var varianceColor = liveVariance < 0m ? BrandTheme.DangerSoftFg : liveVariance > 0m ? BrandTheme.SkySoftFg : BrandTheme.SuccessSoftFg;
        var varianceBg = liveVariance < 0m ? BrandTheme.DangerSoft : liveVariance > 0m ? BrandTheme.SkySoft : BrandTheme.SuccessSoft;
        var varianceBorder = liveVariance < 0m ? BrandTheme.DangerSoftBorder : liveVariance > 0m ? BrandTheme.SkySoftBorder : BrandTheme.SuccessSoftBorder;
        var varianceTitle = liveVariance < 0m
            ? $"Shortage of {UiHelpers.Money(Math.Abs(liveVariance), currency)} — note required"
            : liveVariance > 0m
                ? $"Over by {UiHelpers.Money(liveVariance, currency)} — note required"
                : "Balanced with book cash";

        var canTransfer = drawer.Locations.Count > 1 || drawer.CanManageCashTransfers;

        return VStack(14,
            drawer.Locations.Count > 1
                ? new ShinyFlexLayout(
                    drawer.Locations.Select(loc => (VisualNode)UiHelpers.Chip(
                        $"{loc.Name} · {UiHelpers.ShortMoney(loc.Balance, currency)}",
                        selectedLoc?.Id == loc.Id,
                        () => selectLocation(loc.Id))).ToArray()
                ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
                : null,

            Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "*,*",
                UiHelpers.KpiTile(
                    "Book Cash Balance",
                    UiHelpers.ShortMoney(bookCash, currency),
                    selectedLoc is not null ? $"{selectedLoc.Name} · {freshLabel}" : $"Continuous drawer · {freshLabel}",
                    freshFg, compact).GridRow(0).GridColumn(0),
                UiHelpers.KpiTile(
                    "Last Physically Counted",
                    lastCountedCash.HasValue ? UiHelpers.ShortMoney(lastCountedCash.Value, currency) : "—",
                    lastCountedAt.HasValue
                        ? $"{lastCountedAt.Value.ToLocalTime():MMM d, HH:mm}{(string.IsNullOrWhiteSpace(lastCountedBy) ? "" : $" · {lastCountedBy}")}"
                        : "No physical count recorded yet",
                    BrandTheme.Primary, compact).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1)
            )
            .RowSpacing(10)
            .ColumnSpacing(12),

            pending is not null
                ? Border(
                    VStack(8,
                        new ShinyFlexLayout([
                            new PillView().Text("PENDING REVIEW").Type(PillType.Warning).FontSize(10),
                            Label(pending.Variance < 0m
                                    ? $"Cash Shortage: {UiHelpers.Money(Math.Abs(pending.Variance), currency)}"
                                    : pending.Variance > 0m
                                        ? $"Cash Over: {UiHelpers.Money(pending.Variance, currency)}"
                                        : "Cash Count Balanced")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(13)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(4),
                        Label($"Counted by {pending.CountedBy} · {pending.CountedAt.ToLocalTime():MMM d, HH:mm} · Expected {UiHelpers.Money(pending.ExpectedCash, currency)} · Counted {UiHelpers.Money(pending.CountedCash, currency)}")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(11)
                            .LineBreakMode(LineBreakMode.WordWrap),
                        !string.IsNullOrWhiteSpace(pending.Notes)
                            ? Label($"Note: {pending.Notes}")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                                .LineBreakMode(LineBreakMode.WordWrap)
                            : null,
                        canManageDrawer
                            ? new ShinyFlexLayout([
                                new ShinyButton()
                                    .Text("Accept Variance")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Filled)
                                    .HeightRequest(34)
                                    .IsEnabled(!saving)
                                    .OnClicked(() => onAcceptVariance(pending)),
                                new ShinyButton()
                                    .Text("Delete Count")
                                    .Type(ButtonType.Critical)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .HeightRequest(34)
                                    .IsEnabled(!saving)
                                    .OnClicked(() => onDeleteCount(pending))
                            ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6)
                            : null
                    )
                    .Padding(14)
                )
                .BackgroundColor(BrandTheme.WarningSoft)
                .Stroke(BrandTheme.WarningSoftBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius))
                : null,

            canManageDrawer
                ? UiHelpers.Card(
                    VStack(10,
                        new ShinyFlexLayout([
                            UiHelpers.Chip("Physical Count", drawerOp == "count", () => setDrawerOp("count")),
                            UiHelpers.Chip("Manual Adjust", drawerOp == "adjust", () => setDrawerOp("adjust")),
                            canTransfer ? UiHelpers.Chip("Transfer Cash", drawerOp == "transfer", () => setDrawerOp("transfer")) : null,
                            UiHelpers.Chip("Expected At Time", drawerOp == "expected", () => setDrawerOp("expected"))
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                        drawerOp switch
                        {
                            "transfer" => VStack(8,
                                Label("Inter-location Cash Transfer")
                                    .TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                                Label("From location").TextColor(BrandTheme.TextSecondary).FontSize(11).FontAttributes(FontAttributes.Bold),
                                new ShinyFlexLayout(
                                    drawer.Locations.Select(l => (VisualNode)UiHelpers.Chip(
                                        $"{l.Name} ({UiHelpers.ShortMoney(l.Balance, currency)})",
                                        xferSourceId == l.Id,
                                        () => setXferSourceId(l.Id))).ToArray()
                                ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),
                                Label("To location").TextColor(BrandTheme.TextSecondary).FontSize(11).FontAttributes(FontAttributes.Bold),
                                new ShinyFlexLayout(
                                    drawer.Locations.Select(l => (VisualNode)UiHelpers.Chip(
                                        l.Name,
                                        xferDestId == l.Id,
                                        () => setXferDestId(l.Id))).ToArray()
                                ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),
                                new ShinyTextEntry()
                                    .Placeholder("Transfer amount")
                                    .Text(xferAmount)
                                    .OnTextChanged((_, e) => setXferAmount(e.NewTextValue ?? string.Empty))
                                    .HeightRequest(42),
                                new ShinyTextEntry()
                                    .Placeholder("Notes (optional)")
                                    .Text(xferNotes)
                                    .OnTextChanged((_, e) => setXferNotes(e.NewTextValue ?? string.Empty))
                                    .HeightRequest(42),
                                new ShinyButton()
                                    .Text(saving ? "Transferring…" : "Transfer Cash")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Filled)
                                    .IsBusy(saving)
                                    .HeightRequest(42)
                                    .OnClicked(onTransfer)),

                            "adjust" => VStack(8,
                                Label($"Manual Cash Adjustment · {selectedLoc?.Name ?? "Drawer"}")
                                    .TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                                new ShinyFlexLayout([
                                    UiHelpers.Chip("Cash In (+)", !adjIsPayout, () => setAdjIsPayout(false)),
                                    UiHelpers.Chip("Payout (-)", adjIsPayout, () => setAdjIsPayout(true))
                                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),
                                new ShinyTextEntry()
                                    .Placeholder("Amount")
                                    .Text(adjAmount)
                                    .OnTextChanged((_, e) => setAdjAmount(e.NewTextValue ?? string.Empty))
                                    .HeightRequest(42),
                                new ShinyTextEntry()
                                    .Placeholder("Reason (required)")
                                    .Text(adjNotes)
                                    .OnTextChanged((_, e) => setAdjNotes(e.NewTextValue ?? string.Empty))
                                    .HeightRequest(42),
                                new ShinyFlexLayout(
                                    AdjustReasonPresets.Select(r => (VisualNode)UiHelpers.Chip(
                                        r,
                                        string.Equals(adjNotes.Trim(), r, StringComparison.OrdinalIgnoreCase),
                                        () => setAdjNotes(r))).ToArray()
                                ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(4),
                                new ShinyButton()
                                    .Text(saving ? "Posting…" : (adjIsPayout ? "Post Payout" : "Add Cash"))
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Filled)
                                    .IsBusy(saving)
                                    .HeightRequest(42)
                                    .OnClicked(onAdjust)),

                            "expected" => VStack(8,
                                Label($"Historical Expected Cash · {selectedLoc?.Name ?? "Drawer"}")
                                    .TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                                Label("Check the book cash balance at any past date and time.")
                                    .TextColor(BrandTheme.TextMuted).FontSize(12),
                                Grid("Auto", "*,Auto",
                                    new AppDatePicker()
                                        .DateTimeValue(expectedAsOfDateTime)
                                        .IncludeTime(true)
                                        .Placeholder("Select date & time…")
                                        .OnDateTimeChanged(setExpectedAsOfDateTime)
                                        .GridColumn(0),
                                    new ShinyButton()
                                        .Text(expectedLookupBusy ? "Checking…" : "Lookup")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Filled)
                                        .IsBusy(expectedLookupBusy)
                                        .HeightRequest(42)
                                        .Margin(8, 0, 0, 0)
                                        .OnClicked(onLookupExpectedAt)
                                        .GridColumn(1)
                                ),
                                expectedLookupValue.HasValue && expectedAsOfDateTime.HasValue
                                    ? Border(
                                        HStack(10,
                                            new PillView().Text("EXPECTED").Type(PillType.Info).FontSize(10).VCenter(),
                                            Label($"{UiHelpers.Money(expectedLookupValue.Value, currency)} as of {expectedAsOfDateTime.Value:dd MMM yyyy HH:mm}")
                                                .TextColor(BrandTheme.TextPrimary)
                                                .FontSize(14)
                                                .FontAttributes(FontAttributes.Bold)
                                                .VCenter()
                                        ).Padding(12, 10)
                                    )
                                    .BackgroundColor(BrandTheme.PrimarySoft)
                                    .Stroke(BrandTheme.PrimarySoftBorder)
                                    .StrokeThickness(1)
                                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                                    : null),

                            _ => VStack(8,
                                VStack(2,
                                    Label("Submit Physical Cash Count")
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(14)
                                        .FontAttributes(FontAttributes.Bold),
                                    Label($"Verify physical cash in {selectedLoc?.Name ?? "this drawer"} at any time.")
                                        .TextColor(BrandTheme.TextMuted)
                                        .FontSize(12)
                                ),
                                new ShinyTextEntry()
                                    .Placeholder($"Counted cash (book {bookCash:0.##})")
                                    .Text(countAmount)
                                    .OnTextChanged((_, e) => setCountAmount(e.NewTextValue ?? string.Empty))
                                    .HeightRequest(42),
                                new ShinyFlexLayout([
                                    UiHelpers.Chip(showDenomGrid ? "Hide BDT Denominations" : "BDT Denomination Counter", showDenomGrid, () => setShowDenomGrid(!showDenomGrid)),
                                    UiHelpers.Chip("Cash Report (80mm)", false, () => { if (!printingShift) _ = onPrintShiftReport("Cash Summary Report", true); }),
                                    UiHelpers.Chip("Cash Report (A4)", false, () => { if (!printingShift) _ = onPrintShiftReport("Cash Summary Report", false); })
                                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(4),
                                showDenomGrid
                                    ? Border(
                                        VStack(6,
                                            Grid("Auto", "*,Auto",
                                                Label("BDT Note / Coin Counter")
                                                    .TextColor(BrandTheme.TextSecondary)
                                                    .FontSize(11)
                                                    .FontAttributes(FontAttributes.Bold)
                                                    .VCenter()
                                                    .GridColumn(0),
                                                UiHelpers.Chip("Reset", false, () =>
                                                {
                                                    setDenomCounts([]);
                                                    setCountAmount("0");
                                                }).GridColumn(1)
                                            ),
                                            new ShinyFlexLayout(
                                                BdtDenominations.Select(d =>
                                                {
                                                    var qty = denomCounts.TryGetValue(d, out var q) ? q : 0;
                                                    return (VisualNode)Border(
                                                        Grid("Auto", "48,64,Auto",
                                                            Label($"৳{d}")
                                                                .TextColor(BrandTheme.TextPrimary)
                                                                .FontSize(12)
                                                                .FontAttributes(FontAttributes.Bold)
                                                                .VCenter()
                                                                .GridColumn(0),
                                                            new ShinyTextEntry()
                                                                .Placeholder("0")
                                                                .Text(qty > 0 ? qty.ToString(CultureInfo.InvariantCulture) : string.Empty)
                                                                .Keyboard(Keyboard.Numeric)
                                                                .OnTextChanged((_, e) =>
                                                                {
                                                                    var parsed = int.TryParse(e.NewTextValue?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 0 ? n : 0;
                                                                    var next = new Dictionary<int, int>(denomCounts);
                                                                    if (parsed > 0) next[d] = parsed;
                                                                    else next.Remove(d);
                                                                    setDenomCounts(next);
                                                                    var total = next.Sum(kv => (decimal)kv.Key * kv.Value);
                                                                    setCountAmount(total.ToString("0.##", CultureInfo.InvariantCulture));
                                                                })
                                                                .HeightRequest(36)
                                                                .GridColumn(1),
                                                            Label($"= ৳{d * qty:N0}")
                                                                .TextColor(BrandTheme.TextMuted)
                                                                .FontSize(10)
                                                                .Margin(6, 0, 0, 0)
                                                                .VCenter()
                                                                .GridColumn(2)
                                                        ).Padding(6, 4)
                                                    )
                                                    .BackgroundColor(BrandTheme.CardSurface)
                                                    .Stroke(BrandTheme.CardBorder)
                                                    .StrokeThickness(1)
                                                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius));
                                                }).ToArray()
                                            ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
                                        ).Padding(10)
                                    )
                                    .BackgroundColor(BrandTheme.CardElevated)
                                    .Stroke(BrandTheme.CardBorder)
                                    .StrokeThickness(1)
                                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                                    : null,
                                hasCountInput
                                    ? Border(
                                        Label(varianceTitle)
                                            .TextColor(varianceColor)
                                            .FontSize(12)
                                            .FontAttributes(FontAttributes.Bold)
                                            .Padding(12, 8)
                                    )
                                    .BackgroundColor(varianceBg)
                                    .Stroke(varianceBorder)
                                    .StrokeThickness(1)
                                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                                    : null,
                                new ShinyTextEntry()
                                    .Placeholder(hasCountInput && liveVariance != 0m ? "Reason for shortage/overage (required)" : "Notes (optional)")
                                    .Text(countNotes)
                                    .OnTextChanged((_, e) => setCountNotes(e.NewTextValue ?? string.Empty))
                                    .HeightRequest(42),
                                new ShinyFlexLayout([
                                    UiHelpers.Chip(countBackdate ? "Backdate Count ON" : "Backdate Count", countBackdate, () => setCountBackdate(!countBackdate)),
                                    countBackdate
                                        ? new AppDatePicker()
                                            .DateTimeValue(countAtDateTime ?? DateTime.Now)
                                            .IncludeTime(true)
                                            .Compact(true)
                                            .Placeholder("Select date & time…")
                                            .OnDateTimeChanged(setCountAtDateTime)
                                            .WidthRequest(210)
                                        : null
                                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6),
                                new ShinyButton()
                                    .Text(saving ? "Submitting…" : "Submit Count")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Filled)
                                    .IsBusy(saving)
                                    .HeightRequest(42)
                                    .OnClicked(onCount))
                        }
                    ),
                    padding: 16)
                : null,

            drawer.Locations.Count > 0
                ? UiHelpers.Card(
                    VStack(8,
                        [
                            Label("Drawers by Location")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(14)
                                .FontAttributes(FontAttributes.Bold),
                            ..drawer.Locations.Select(loc =>
                            {
                                var (locFreshLabel, locFg, locBg) = CountFreshness(loc.LastCountedAt);
                                var isSelected = selectedLoc?.Id == loc.Id;
                                return Border(
                                    Grid("Auto", "*,Auto,Auto",
                                        VStack(2,
                                            Label(loc.Name).TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                                            Label(loc.LastCountedAt.HasValue
                                                    ? $"Last counted {loc.LastCountedAt.Value.ToLocalTime():MMM d, HH:mm}{(string.IsNullOrWhiteSpace(loc.LastCountedBy) ? "" : $" · {loc.LastCountedBy}")}"
                                                    : "Continuous · Never counted")
                                                .TextColor(BrandTheme.TextMuted)
                                                .FontSize(11)
                                                .LineBreakMode(LineBreakMode.TailTruncation)
                                        ).GridColumn(0),
                                        Border(
                                            Label(locFreshLabel)
                                                .TextColor(locFg)
                                                .FontSize(10)
                                                .FontAttributes(FontAttributes.Bold)
                                                .Padding(8, 3)
                                        )
                                        .BackgroundColor(locBg)
                                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                                        .StrokeThickness(0)
                                        .VCenter()
                                        .Margin(8, 0)
                                        .GridColumn(1),
                                        Label(UiHelpers.Money(loc.Balance, currency))
                                            .TextColor(BrandTheme.Success)
                                            .FontSize(13)
                                            .FontAttributes(FontAttributes.Bold)
                                            .VCenter()
                                            .GridColumn(2)
                                    )
                                    .Padding(10, 8)
                                )
                                .BackgroundColor(isSelected ? BrandTheme.PrimarySoft : BrandTheme.CardElevated)
                                .Stroke(isSelected ? BrandTheme.Primary : BrandTheme.CardBorder)
                                .StrokeThickness(isSelected ? 1.5 : 1)
                                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                                .OnTapped(() => selectLocation(loc.Id));
                            })
                        ]
                    ),
                    padding: 16)
                : null,

            canManageDrawer && drawer.Unassigned.Count > 0
                ? UiHelpers.Card(
                    VStack(8,
                        [
                            Label($"Unassigned Legacy Drawers ({drawer.Unassigned.Count})")
                                .TextColor(BrandTheme.WarningSoftFg).FontSize(14).FontAttributes(FontAttributes.Bold),
                            ..drawer.Unassigned.Select(u =>
                            {
                                var targetLocId = assignLocByDrawer.TryGetValue(u.Id, out var lid)
                                    ? lid
                                    : drawer.Locations.FirstOrDefault()?.Id ?? 0;
                                return Border(
                                    VStack(6,
                                        Grid("Auto", "*,Auto",
                                            Label($"Legacy Drawer #{u.Id}").TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold).GridColumn(0),
                                            Label(UiHelpers.Money(u.Balance, currency)).TextColor(BrandTheme.TextSecondary).FontSize(12).FontAttributes(FontAttributes.Bold).GridColumn(1)
                                        ),
                                        Grid("Auto", "*,Auto",
                                            new SearchablePicker<CashLocationRow>()
                                                .Placeholder("Select target location…")
                                                .Items(drawer.Locations)
                                                .IdSelector(l => l.Id)
                                                .LabelSelector(l => l.Name)
                                                .SelectedId(targetLocId > 0 ? targetLocId : null)
                                                .OnSelectedId(id =>
                                                {
                                                    if (id.HasValue)
                                                    {
                                                        var next = new Dictionary<int, int>(assignLocByDrawer) { [u.Id] = id.Value };
                                                        setAssignLocByDrawer(next);
                                                    }
                                                })
                                                .GridColumn(0),
                                            new ShinyButton()
                                                .Text("Assign")
                                                .Type(ButtonType.Primary)
                                                .Appearance(ButtonAppearance.Filled)
                                                .HeightRequest(38)
                                                .Margin(8, 0, 0, 0)
                                                .IsEnabled(!saving && targetLocId > 0)
                                                .OnClicked(() => onAssignDrawer(u.Id, targetLocId))
                                                .GridColumn(1)
                                        )
                                    ).Padding(10, 8)
                                ).BackgroundColor(BrandTheme.WarningSoft).Stroke(BrandTheme.WarningSoftBorder).StrokeThickness(1).StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius));
                            })
                        ]
                    ),
                    padding: 16)
                : null,

            drawer.CountHistory.Count > 0 || countsFromDate.HasValue || countsToDate.HasValue
                ? UiHelpers.Card(
                    VStack(8,
                        Label($"Count Checkpoints ({drawer.CountHistory.Count})")
                            .TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                        new ShinyFlexLayout([
                            new AppDatePicker()
                                .Value(countsFromDate)
                                .Placeholder("From date…")
                                .AllowClear(true)
                                .Compact(true)
                                .OnChanged(d => { setCountsFromDate(d); setCountsPage(1); })
                                .WidthRequest(168),
                            new AppDatePicker()
                                .Value(countsToDate)
                                .Placeholder("To date…")
                                .AllowClear(true)
                                .Compact(true)
                                .OnChanged(d => { setCountsToDate(d); setCountsPage(1); })
                                .WidthRequest(168),
                            (countsFromDate.HasValue || countsToDate.HasValue)
                                ? new ShinyButton().Text("Clear").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).OnClicked(() => { setCountsFromDate(null); setCountsToDate(null); setCountsPage(1); })
                                : null
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),
                        BuildFilteredCountsView(drawer.CountHistory, countsFromDate, countsToDate, countsPage, setCountsPage, currency)
                    ),
                    padding: 16)
                : null,

            UiHelpers.Card(
                VStack(10,
                    Label($"Recent Movements ({drawer.Movements.Count})")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(14)
                        .FontAttributes(FontAttributes.Bold),
                    drawer.Movements.Count == 0
                        ? UiHelpers.EmptyState("No movements yet", "Cash sales, payouts, and expenses will appear here.")
                        : VStack(6,
                            drawer.Movements.Take(20).Select(m =>
                                Border(
                                    Grid("Auto", "*,Auto",
                                        VStack(1,
                                            Label(m.Kind.ToString())
                                                .TextColor(BrandTheme.TextPrimary)
                                                .FontSize(13)
                                                .FontAttributes(FontAttributes.Bold),
                                            Label($"{m.At.ToLocalTime():MMM d, HH:mm} · {(string.IsNullOrWhiteSpace(m.Notes) ? "—" : m.Notes)}")
                                                .TextColor(BrandTheme.TextMuted)
                                                .FontSize(11)
                                                .LineBreakMode(LineBreakMode.TailTruncation)
                                        ).GridColumn(0),
                                        Label(UiHelpers.Money(m.Amount, currency))
                                            .TextColor(m.Amount >= 0 ? BrandTheme.Success : BrandTheme.Danger)
                                            .FontSize(13)
                                            .FontAttributes(FontAttributes.Bold)
                                            .VCenter()
                                            .GridColumn(1)
                                    )
                                    .Padding(10, 8)
                                )
                                .BackgroundColor(BrandTheme.CardElevated)
                                .Stroke(BrandTheme.CardBorder)
                                .StrokeThickness(1)
                                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                        )
                ),
                padding: 16)
        );
    }

    private static VisualNode RenderExpensesTab(
        LayoutTier tier,
        bool isAdmin,
        MoneyEntryPage? expenses,
        IReadOnlyList<ExpenseCategoryOption> categories,
        string currency,
        DateOnly? expenseDateFilter,
        Action<DateOnly?> setExpenseDateFilter,
        Action<int> shiftDate,
        Action onToday,
        int? categoryFilterId,
        Action<int?> setCategoryFilterId,
        string searchText,
        Action<string> setSearchText,
        string sortKey,
        bool sortDesc,
        Action<string, bool> onSortChanged,
        bool filtersOpen,
        Action<bool> setFiltersOpen,
        Action onClearFilters,
        int pageNum,
        Action<int> setPageNum,
        MoneyEntryRow? selectedRow,
        Action<MoneyEntryRow?> setSelectedRow,
        MoneyEntryRow? editingExpense,
        Action<MoneyEntryRow> onStartEdit,
        Action onCancelEdit,
        int? categoryId,
        Action<int?> setCategoryId,
        string amount,
        Action<string> setAmount,
        PaymentMethod method,
        Action<PaymentMethod> setMethod,
        string notes,
        Action<string> setNotes,
        int? expLocationId,
        Action<int?> setExpLocationId,
        bool expBackdate,
        Action<bool> setExpBackdate,
        DateTime? expBackdateDateTime,
        Action<DateTime?> setExpBackdateDateTime,
        List<BatchExpenseLine> batchLines,
        Action<List<BatchExpenseLine>> setBatchLines,
        Func<Task> onSaveBatch,
        bool showCatManager,
        Action<bool> setShowCatManager,
        int? editCatId,
        Action<int?> setEditCatId,
        string catNameInput,
        Action<string> setCatNameInput,
        bool saving,
        bool loading,
        Func<Task> onSave,
        Func<int?, string, bool, Task> onSaveCategory,
        Func<MoneyEntryRow, Task> onDeleteExpense)
    {
        if (expenses is null)
        {
            return new SkeletonView(
            [
                VStack(12,
                    BoxView().HeightRequest(88).Color(BrandTheme.SurfaceSubtle),
                    BoxView().HeightRequest(160).Color(BrandTheme.SurfaceSubtle)
                )
            ])
            .IsBusy(true)
            .ItemCount(4)
            .BaseColor(BrandTheme.SurfaceSubtle)
            .MinimumHeightRequest(260);
        }

        var compact = tier == LayoutTier.Phone;
        var activeCategories = categories.Where(c => !c.IsArchived).ToList();
        var canBackdate = expenses.CanBackdate || isAdmin;
        var activeFilterCount = (expenseDateFilter.HasValue ? 1 : 0) + (categoryFilterId.HasValue ? 1 : 0);
        var defaultLocId = expLocationId ?? expenses.ResolvedCashLocationId ?? expenses.UserDefaultLocationId ?? expenses.Locations.FirstOrDefault()?.Id;
        var pagination = expenses.Pagination;
        var totalPages = pagination is not null && pagination.Size > 0
            ? Math.Max(1, (int)Math.Ceiling(pagination.Total / (double)pagination.Size))
            : 1;
        var safePage = Math.Clamp(pagination?.Number ?? pageNum, 1, totalPages);

        var draftCount = batchLines.Count;
        var gridHeight = Math.Clamp(expenses.Rows.Count * 56 + 96, 260, 520);

        IReadOnlyList<DataGridColumn> BuildExpenseColumns() =>
        [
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
                Title = "Date / Time",
                PropertyName = nameof(MoneyEntryRow.At),
                Width = new GridLength(128, GridUnitType.Absolute),
                ValueGetter = x => ((MoneyEntryRow)x).At,
                TextFormatter = v => v is DateTimeOffset dt ? dt.ToLocalTime().ToString("dd MMM HH:mm", CultureInfo.InvariantCulture) : "—"
            },
            new()
            {
                Title = "Category",
                PropertyName = nameof(MoneyEntryRow.Category),
                Width = new GridLength(1.4, GridUnitType.Star),
                Wrap = true,
                MaxLines = 3,
                ValueGetter = x => ((MoneyEntryRow)x).Category,
                CellStyle = x => x is MoneyEntryRow r && r.IsVoided
                    ? new DataGridCellStyle { TextColor = BrandTheme.TextMuted }
                    : new DataGridCellStyle { TextColor = BrandTheme.TextPrimary, FontAttributes = FontAttributes.Bold }
            },
            new()
            {
                Title = "Method",
                PropertyName = nameof(MoneyEntryRow.Method),
                Width = new GridLength(108, GridUnitType.Absolute),
                ValueGetter = x => ((MoneyEntryRow)x).Method.ToString()
            },
            new()
            {
                Title = "Notes",
                PropertyName = nameof(MoneyEntryRow.Notes),
                Width = new GridLength(1.8, GridUnitType.Star),
                Wrap = true,
                MaxLines = 3,
                NullText = "—",
                ValueGetter = x =>
                {
                    var r = (MoneyEntryRow)x;
                    if (!string.IsNullOrWhiteSpace(r.Notes)) return r.Notes;
                    return string.IsNullOrWhiteSpace(r.Party) ? null : r.Party;
                }
            },
            new()
            {
                Title = "Location",
                PropertyName = nameof(MoneyEntryRow.StockLocationName),
                Width = new GridLength(120, GridUnitType.Absolute),
                NullText = "—",
                ValueGetter = x => ((MoneyEntryRow)x).StockLocationName
            },
            new()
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
                        TextColor = r.IsVoided ? BrandTheme.TextMuted : BrandTheme.Danger,
                        FontAttributes = FontAttributes.Bold
                    }
                    : null
            }
        ];

        return VStack(14,
            // KPI summary strip
            Grid("Auto", "*,*",
                UiHelpers.KpiTile(
                    expenseDateFilter.HasValue ? $"Expenses ({expenseDateFilter.Value:MMM d})" : "Expenses (All Dates)",
                    UiHelpers.ShortMoney(expenses.Total, currency),
                    $"{(pagination?.Total ?? expenses.Count)} entries matching",
                    BrandTheme.Danger,
                    compact).GridColumn(0),
                UiHelpers.KpiTile(
                    "Working Date",
                    expenses.WorkingDate.ToString("MMM d, yyyy"),
                    expenses.CanCreate ? $"Bulk draft ready ({draftCount}/100)" : "Read-only access",
                    BrandTheme.Info,
                    compact).GridColumn(1)
            )
            .ColumnSpacing(12),

            // Bulk expense entry card (or single edit form when editing an existing row)
            expenses.CanCreate || editingExpense is not null
                ? UiHelpers.Card(
                    VStack(10,
                        new ShinyFlexLayout([
                            Label(editingExpense is not null ? $"Edit Expense (#{editingExpense.Id})" : $"Log Expenses ({draftCount} row{(draftCount == 1 ? "" : "s")})")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(15)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter(),
                            editingExpense is not null
                                ? new ShinyButton()
                                    .Text("Cancel Edit")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .HeightRequest(32)
                                    .OnClicked(onCancelEdit)
                                : null,
                            expenses.CanManageCategories
                                ? new ShinyButton()
                                    .Text(showCatManager ? "Hide Categories" : "Manage Categories")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(32)
                                    .OnClicked(() => setShowCatManager(!showCatManager))
                                : null
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6),

                        expenses.CanManageCategories && showCatManager
                            ? Border(
                                VStack(8,
                                    Label(editCatId.HasValue ? "Rename Category" : "Add Expense Category")
                                        .TextColor(BrandTheme.TextSecondary).FontSize(12).FontAttributes(FontAttributes.Bold),
                                    Grid("Auto", "*,Auto,Auto",
                                        new ShinyTextEntry()
                                            .Placeholder("Category name")
                                            .Text(catNameInput)
                                            .OnTextChanged((_, e) => setCatNameInput(e.NewTextValue ?? string.Empty))
                                            .HeightRequest(40)
                                            .GridColumn(0),
                                        new ShinyButton()
                                            .Text(editCatId.HasValue ? "Update" : "Add")
                                            .Type(ButtonType.Primary)
                                            .Appearance(ButtonAppearance.Filled)
                                            .IsBusy(saving)
                                            .HeightRequest(38)
                                            .Margin(8, 0, 0, 0)
                                            .OnClicked(() => onSaveCategory(editCatId, catNameInput, false))
                                            .GridColumn(1),
                                        editCatId.HasValue
                                            ? new ShinyButton()
                                                .Text("Cancel")
                                                .Type(ButtonType.Secondary)
                                                .Appearance(ButtonAppearance.Outlined)
                                                .HeightRequest(38)
                                                .Margin(6, 0, 0, 0)
                                                .OnClicked(() => { setEditCatId(null); setCatNameInput(string.Empty); })
                                                .GridColumn(2)
                                            : null
                                    ),
                                    categories.Count > 0
                                        ? VStack(4,
                                            categories.Select(c =>
                                                Grid("Auto", "*,Auto,Auto",
                                                    Label(c.IsArchived ? $"{c.Name} (archived)" : c.Name)
                                                        .TextColor(c.IsArchived ? BrandTheme.TextMuted : BrandTheme.TextPrimary)
                                                        .FontSize(12).VCenter().GridColumn(0),
                                                    new ShinyButton()
                                                        .Text("Rename")
                                                        .Type(ButtonType.Secondary)
                                                        .Appearance(ButtonAppearance.Outlined)
                                                        .HeightRequest(28)
                                                        .Margin(6, 0)
                                                        .OnClicked(() => { setEditCatId(c.Id); setCatNameInput(c.Name); })
                                                        .GridColumn(1),
                                                    new ShinyButton()
                                                        .Text(c.IsArchived ? "Restore" : "Archive")
                                                        .Type(c.IsArchived ? ButtonType.Primary : ButtonType.Critical)
                                                        .Appearance(ButtonAppearance.Outlined)
                                                        .HeightRequest(28)
                                                        .OnClicked(() => onSaveCategory(c.Id, c.Name, !c.IsArchived))
                                                        .GridColumn(2)
                                                ))
                                        )
                                        : null
                                ).Padding(10)
                            )
                            .BackgroundColor(BrandTheme.CardElevated)
                            .Stroke(BrandTheme.CardBorder)
                            .StrokeThickness(1)
                            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                            : null,

                        // Admin-only Backdate toggle
                        canBackdate
                            ? new ShinyFlexLayout([
                                UiHelpers.Chip(expBackdate ? "Backdate ON" : "Backdate", expBackdate, () => setExpBackdate(!expBackdate)),
                                expBackdate
                                    ? new AppDatePicker()
                                        .DateTimeValue(expBackdateDateTime ?? DateTime.Now)
                                        .IncludeTime(true)
                                        .Compact(true)
                                        .Placeholder("Select date & time…")
                                        .OnDateTimeChanged(setExpBackdateDateTime)
                                        .WidthRequest(210)
                                    : null
                            ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6)
                            : null,

                        editingExpense is not null
                            ? VStack(8,
                                new ExpenseCategoryPicker()
                                    .Label("Category")
                                    .Items(activeCategories)
                                    .SelectedId(categoryId)
                                    .Placeholder("Select expense category…")
                                    .OnSelectedId(setCategoryId),

                                new ShinyTextEntry()
                                    .Placeholder("Amount")
                                    .Text(amount)
                                    .Keyboard(Keyboard.Numeric)
                                    .OnTextChanged((_, e) => setAmount(e.NewTextValue ?? string.Empty))
                                    .HeightRequest(42),

                                new ShinyFlexLayout([
                                    UiHelpers.Chip("Cash", method == PaymentMethod.Cash, () => setMethod(PaymentMethod.Cash)),
                                    UiHelpers.Chip("Bank", method == PaymentMethod.BankTransfer, () => setMethod(PaymentMethod.BankTransfer)),
                                    UiHelpers.Chip("Card", method == PaymentMethod.Card, () => setMethod(PaymentMethod.Card)),
                                    UiHelpers.Chip("Wallet", method == PaymentMethod.MobileWallet, () => setMethod(PaymentMethod.MobileWallet))
                                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                                method == PaymentMethod.Cash && expenses.Locations.Count > 0
                                    ? new LocationPicker()
                                        .Label("Cash Location")
                                        .StockLocations(expenses.Locations)
                                        .SelectedId(defaultLocId)
                                        .Placeholder("Select cash location…")
                                        .OnSelectedId(setExpLocationId)
                                    : null,

                                new ShinyTextEntry()
                                    .Placeholder("Notes / memo")
                                    .Text(notes)
                                    .OnTextChanged((_, e) => setNotes(e.NewTextValue ?? string.Empty))
                                    .HeightRequest(42),

                                new ShinyButton()
                                    .Text(saving ? "Saving…" : "Update Expense")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Filled)
                                    .IsBusy(saving)
                                    .HeightRequest(42)
                                    .OnClicked(onSave))
                            : VStack(8,
                                [
                                    ..batchLines.Select((bl, bidx) =>
                                    {
                                        var rowNum = bidx + 1;
                                        return Border(
                                            VStack(8,
                                                Grid("Auto", "*,Auto",
                                                    Label($"Expense #{rowNum}")
                                                        .TextColor(BrandTheme.TextSecondary)
                                                        .FontSize(11)
                                                        .FontAttributes(FontAttributes.Bold)
                                                        .VCenter()
                                                        .GridColumn(0),
                                                    new ShinyButton()
                                                        .Text("✕")
                                                        .Type(ButtonType.Critical)
                                                        .Appearance(ButtonAppearance.Outlined)
                                                        .HeightRequest(32)
                                                        .WidthRequest(34)
                                                        .OnClicked(() =>
                                                        {
                                                            if (batchLines.Count <= 1)
                                                            {
                                                                setBatchLines([bl with { AmountText = string.Empty, Notes = string.Empty }]);
                                                            }
                                                            else
                                                            {
                                                                var next = new List<BatchExpenseLine>(batchLines);
                                                                next.RemoveAt(bidx);
                                                                setBatchLines(next);
                                                            }
                                                        })
                                                        .GridColumn(1)
                                                ),

                                                Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "1.4*,1*",
                                                    new ExpenseCategoryPicker()
                                                        .Items(activeCategories)
                                                        .SelectedId(bl.CategoryId)
                                                        .Placeholder("Category…")
                                                        .Compact(true)
                                                        .OnSelectedId(cid =>
                                                        {
                                                            var next = new List<BatchExpenseLine>(batchLines);
                                                            next[bidx] = bl with { CategoryId = cid };
                                                            setBatchLines(next);
                                                        })
                                                        .GridRow(0)
                                                        .GridColumn(0),
                                                    new ShinyTextEntry()
                                                        .Placeholder("Amount")
                                                        .Text(bl.AmountText)
                                                        .Keyboard(Keyboard.Numeric)
                                                        .OnTextChanged((_, e) =>
                                                        {
                                                            var next = new List<BatchExpenseLine>(batchLines);
                                                            next[bidx] = bl with { AmountText = e.NewTextValue ?? string.Empty };
                                                            setBatchLines(next);
                                                        })
                                                        .HeightRequest(38)
                                                        .GridRow(compact ? 1 : 0)
                                                        .GridColumn(compact ? 0 : 1)
                                                ).ColumnSpacing(8).RowSpacing(6),

                                                new ShinyFlexLayout([
                                                    UiHelpers.Chip("Cash", bl.Method == PaymentMethod.Cash, () => { var n = new List<BatchExpenseLine>(batchLines); n[bidx] = bl with { Method = PaymentMethod.Cash }; setBatchLines(n); }),
                                                    UiHelpers.Chip("Bank", bl.Method == PaymentMethod.BankTransfer, () => { var n = new List<BatchExpenseLine>(batchLines); n[bidx] = bl with { Method = PaymentMethod.BankTransfer }; setBatchLines(n); }),
                                                    UiHelpers.Chip("Card", bl.Method == PaymentMethod.Card, () => { var n = new List<BatchExpenseLine>(batchLines); n[bidx] = bl with { Method = PaymentMethod.Card }; setBatchLines(n); }),
                                                    UiHelpers.Chip("Wallet", bl.Method == PaymentMethod.MobileWallet, () => { var n = new List<BatchExpenseLine>(batchLines); n[bidx] = bl with { Method = PaymentMethod.MobileWallet }; setBatchLines(n); })
                                                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(4),

                                                bl.Method == PaymentMethod.Cash && expenses.Locations.Count > 0
                                                    ? new LocationPicker()
                                                        .StockLocations(expenses.Locations)
                                                        .SelectedId(bl.StockLocationId ?? defaultLocId)
                                                        .Placeholder("Cash location…")
                                                        .Compact(true)
                                                        .OnSelectedId(lid =>
                                                        {
                                                            var next = new List<BatchExpenseLine>(batchLines);
                                                            next[bidx] = bl with { StockLocationId = lid };
                                                            setBatchLines(next);
                                                        })
                                                    : null,

                                                new ShinyTextEntry()
                                                    .Placeholder("Notes / memo (optional)")
                                                    .Text(bl.Notes)
                                                    .OnTextChanged((_, e) =>
                                                    {
                                                        var next = new List<BatchExpenseLine>(batchLines);
                                                        next[bidx] = bl with { Notes = e.NewTextValue ?? string.Empty };
                                                        setBatchLines(next);
                                                    })
                                                    .HeightRequest(38),

                                                bidx == 0 && ExpenseTemplates.Length > 0
                                                    ? new ShinyFlexLayout(
                                                        ExpenseTemplates.Select(tpl => (VisualNode)UiHelpers.Chip(
                                                            tpl,
                                                            string.Equals(bl.Notes.Trim(), tpl, StringComparison.OrdinalIgnoreCase),
                                                            () =>
                                                            {
                                                                var next = new List<BatchExpenseLine>(batchLines);
                                                                var matchedCat = activeCategories.FirstOrDefault(c =>
                                                                    c.Name.Contains(tpl.Split(' ')[0], StringComparison.OrdinalIgnoreCase));
                                                                next[bidx] = bl with { Notes = tpl, CategoryId = matchedCat?.Id ?? bl.CategoryId };
                                                                setBatchLines(next);
                                                            })).ToArray()
                                                    ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(4)
                                                    : null
                                            ).Padding(10)
                                        )
                                        .BackgroundColor(BrandTheme.CardElevated)
                                        .Stroke(BrandTheme.CardBorder)
                                        .StrokeThickness(1)
                                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                                        .WithKey($"exp-draft:{bl.Id}");
                                    }),

                                    new ShinyFlexLayout([
                                        new ShinyButton()
                                            .Text("+ Add another expense")
                                            .Type(ButtonType.Secondary)
                                            .Appearance(ButtonAppearance.Tonal)
                                            .HeightRequest(40)
                                            .IsEnabled(batchLines.Count < 100 && !saving)
                                            .OnClicked(() =>
                                            {
                                                if (batchLines.Count >= 100) return;
                                                var last = batchLines.LastOrDefault();
                                                var nextLoc = last?.StockLocationId ?? defaultLocId;
                                                var nextMethod = last?.Method ?? PaymentMethod.Cash;
                                                var nextCat = last?.CategoryId ?? categoryId ?? activeCategories.FirstOrDefault()?.Id;
                                                var next = new List<BatchExpenseLine>(batchLines)
                                                {
                                                    new(Guid.NewGuid(), nextCat, nextLoc, string.Empty, nextMethod, string.Empty)
                                                };
                                                setBatchLines(next);
                                            }),
                                        new ShinyButton()
                                            .Text(saving ? "Saving…" : $"Save {draftCount} expense{(draftCount == 1 ? "" : "s")}")
                                            .Type(ButtonType.Primary)
                                            .Appearance(ButtonAppearance.Filled)
                                            .IsBusy(saving)
                                            .IsEnabled(draftCount > 0 && !saving)
                                            .HeightRequest(40)
                                            .OnClicked(onSaveBatch)
                                    ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6)
                                ]
                            )
                    ),
                    padding: 16)
                : null,

            // Server table toolbar + collapsible filter drawer
            new ServerTableToolbar()
                .Tier(tier)
                .SearchText(searchText)
                .SearchPlaceholder("Search expenses, category, notes…")
                .OnSearchChanged(setSearchText)
                .SortOptions(ExpenseSortOptions)
                .SortKey(sortKey)
                .SortDescending(sortDesc)
                .OnSortChanged(onSortChanged)
                .ShowFiltersButton(true)
                .FiltersOpen(filtersOpen)
                .ActiveFilterCount(activeFilterCount)
                .OnToggleFilters(() => setFiltersOpen(!filtersOpen))
                .OnClear(onClearFilters),

            filtersOpen
                ? UiHelpers.Card(
                    VStack(8,
                        new ShinyFlexLayout([
                            Label("Date").TextColor(BrandTheme.TextSecondary).FontSize(11).FontAttributes(FontAttributes.Bold).VCenter(),
                            new ShinyButton().Text("‹").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).WidthRequest(38).OnClicked(() => shiftDate(-1)),
                            new AppDatePicker()
                                .Value(expenseDateFilter)
                                .Placeholder("All dates")
                                .AllowClear(true)
                                .Compact(true)
                                .OnChanged(setExpenseDateFilter)
                                .WidthRequest(175),
                            new ShinyButton().Text("›").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).WidthRequest(38).OnClicked(() => shiftDate(1)),
                            new ShinyButton().Text("Today").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Tonal).HeightRequest(34).OnClicked(onToday)
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),
                        new ExpenseCategoryPicker()
                            .Label("Category Filter")
                            .Items(categories)
                            .SelectedId(categoryFilterId)
                            .AllLabel("All categories")
                            .Placeholder("All categories")
                            .AllowClear(true)
                            .Compact(true)
                            .OnSelectedId(setCategoryFilterId)
                    ),
                    padding: 12)
                : null,

            // Selected row action bar
            selectedRow is { } sr
                ? UiHelpers.Card(
                    Grid("Auto", "*,Auto,Auto",
                        VStack(1,
                            Label($"#{sr.Id} · {sr.Category} · {UiHelpers.Money(sr.Amount, currency)}")
                                .TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                            Label(sr.CanEdit && !sr.IsVoided
                                ? $"{sr.Method} · {(string.IsNullOrWhiteSpace(sr.Notes) ? "Select Edit or Delete" : sr.Notes)}"
                                : sr.LockedReason ?? (sr.IsVoided ? "Voided entry" : "Locked entry"))
                                .TextColor(BrandTheme.TextMuted).FontSize(11)
                        ).VCenter().GridColumn(0),
                        sr.CanEdit && !sr.IsVoided
                            ? new ShinyButton()
                                .Text("Edit")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Tonal)
                                .HeightRequest(34)
                                .Margin(0, 0, 6, 0)
                                .IsEnabled(!saving)
                                .OnClicked(() => onStartEdit(sr))
                                .GridColumn(1)
                            : null,
                        sr.CanEdit && !sr.IsVoided
                            ? new ShinyButton()
                                .Text("Delete")
                                .Type(ButtonType.Critical)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(34)
                                .IsEnabled(!saving)
                                .OnClicked(() => onDeleteExpense(sr))
                                .GridColumn(2)
                            : null
                    ),
                    padding: 10)
                : null,

            // Server-paginated expenses grid
            new ShinyDataGrid<MoneyEntryRow>()
                .ItemsSource(expenses.Rows)
                .Columns($"expenses:{currency}:{BrandTheme.IsDark}:{compact}", BuildExpenseColumns)
                .ServerPaginated()
                .HorizontalScroll(true)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(compact)
                .HeightRequest(gridHeight)
                .IsLoading(loading)
                .EmptyText("No expenses match the current filters")
                .OnItemSelected(setSelectedRow),

            pagination is not null && totalPages > 1
                ? HStack(8,
                    new ShinyButton()
                        .Text("← Prev")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .HeightRequest(34)
                        .IsEnabled(safePage > 1 && !loading)
                        .OnClicked(() => setPageNum(Math.Max(1, safePage - 1))),
                    Label($"Page {safePage} of {totalPages} ({pagination.Total} total)")
                        .TextColor(BrandTheme.TextSecondary)
                        .FontSize(12)
                        .VCenter(),
                    new ShinyButton()
                        .Text("Next →")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .HeightRequest(34)
                        .IsEnabled(safePage < totalPages && !loading)
                        .OnClicked(() => setPageNum(Math.Min(totalPages, safePage + 1)))
                ).HCenter()
                : BoxView().HeightRequest(0)
        );
    }

    private static VisualNode BuildFilteredCountsView(
        IReadOnlyList<CashCountRow> allCounts,
        DateOnly? fromDate,
        DateOnly? toDate,
        int page,
        Action<int> setPage,
        string currency)
    {
        const int pageSize = 15;
        var filtered = allCounts.Where(c =>
        {
            var cd = DateOnly.FromDateTime(c.CountedAt.ToLocalTime().DateTime);
            if (fromDate.HasValue && cd < fromDate.Value) return false;
            if (toDate.HasValue && cd > toDate.Value) return false;
            return true;
        }).ToList();

        if (filtered.Count == 0)
        {
            return Label("No count checkpoints match the selected dates.")
                .TextColor(BrandTheme.TextMuted).FontSize(12);
        }

        var totalPages = Math.Max(1, (int)Math.Ceiling(filtered.Count / (double)pageSize));
        var safePage = Math.Clamp(page, 1, totalPages);
        var slice = filtered.Skip((safePage - 1) * pageSize).Take(pageSize).ToList();

        return VStack(6,
            [
                ..slice.Select(c =>
                    Border(
                        Grid("Auto", "*,Auto",
                            VStack(1,
                                Label($"{c.Location} · {c.Status} · {c.CountedBy}")
                                    .TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold),
                                Label($"{c.CountedAt.ToLocalTime():MMM d, yyyy HH:mm} · Exp {UiHelpers.ShortMoney(c.ExpectedCash, currency)} · Cnt {UiHelpers.ShortMoney(c.CountedCash, currency)}")
                                    .TextColor(BrandTheme.TextMuted).FontSize(11)
                            ).GridColumn(0),
                            Label(UiHelpers.Money(c.Variance, currency))
                                .TextColor(c.Variance < 0 ? BrandTheme.Danger : c.Variance > 0 ? BrandTheme.SkySoftFg : BrandTheme.Success)
                                .FontSize(12).FontAttributes(FontAttributes.Bold).VCenter().GridColumn(1)
                        ).Padding(10, 7)
                    ).BackgroundColor(BrandTheme.CardElevated).Stroke(BrandTheme.CardBorder).StrokeThickness(1).StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))),
                totalPages > 1
                    ? Grid("Auto", "Auto,*,Auto",
                        new ShinyButton().Text("← Prev").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(32).IsEnabled(safePage > 1).OnClicked(() => setPage(safePage - 1)).GridColumn(0),
                        Label($"Page {safePage} of {totalPages} ({filtered.Count})").TextColor(BrandTheme.TextMuted).FontSize(11).HorizontalTextAlignment(TextAlignment.Center).VCenter().GridColumn(1),
                        new ShinyButton().Text("Next →").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(32).IsEnabled(safePage < totalPages).OnClicked(() => setPage(safePage + 1)).GridColumn(2)
                    )
                    : null
            ]
        );
    }
}
