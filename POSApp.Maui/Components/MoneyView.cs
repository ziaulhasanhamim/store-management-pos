using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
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
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed partial class MoneyView : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] ICashDrawerClient _drawerClient;
    [Inject] IMoneyEntryClient _moneyClient;
    [Inject] AppDataCache _cache;
    [Inject] IDialogService? _dialogs;
    [Inject] IToaster? _toaster;

    private LayoutTier _tier = LayoutTier.Desktop;

    public MoneyView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public override VisualNode Render()
    {

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var compact = _tier == LayoutTier.Phone;
        var today = DateOnly.FromDateTime(DateTime.Today);

        var cachedDrawer = _cache.Get<CashDrawerPage>("money:drawer");
        var cachedExpenses = _cache.Get<MoneyEntryPage>("money:expenses");

        var (tab, setTab) = UseState("drawer");
        var (drawer, setDrawer) = UseState<CashDrawerPage?>(cachedDrawer);
        var (expenses, setExpenses) = UseState<MoneyEntryPage?>(cachedExpenses);
        var (categories, setCategories) = UseState<IReadOnlyList<ExpenseCategoryOption>>(cachedExpenses?.Categories ?? []);
        var (loading, setLoading) = UseState(false);
        var (saving, setSaving) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        // Drawer state
        var (selectedLocationId, setSelectedLocationId) = UseState<int?>(cachedDrawer?.SelectedLocationId ?? cachedDrawer?.Locations.FirstOrDefault()?.Id);
        var (countAmount, setCountAmount) = UseState(string.Empty);
        var (countNotes, setCountNotes) = UseState(string.Empty);

        // Drawer extra ops state (open / transfer / adjust / expected-at)
        var (drawerOp, setDrawerOp) = UseState("count");
        var (openAmount, setOpenAmount) = UseState(string.Empty);
        var (expectedAsOfText, setExpectedAsOfText) = UseState(DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        var (expectedLookupValue, setExpectedLookupValue) = UseState<decimal?>(null);
        var (expectedLookupBusy, setExpectedLookupBusy) = UseState(false);
        var (xferSourceId, setXferSourceId) = UseState<int?>(cachedDrawer?.Locations.FirstOrDefault()?.Id);
        var (xferDestId, setXferDestId) = UseState<int?>(cachedDrawer?.Locations.Skip(1).FirstOrDefault()?.Id);
        var (xferAmount, setXferAmount) = UseState(string.Empty);
        var (xferNotes, setXferNotes) = UseState(string.Empty);
        var (adjIsPayout, setAdjIsPayout) = UseState(false);
        var (adjAmount, setAdjAmount) = UseState(string.Empty);
        var (adjNotes, setAdjNotes) = UseState(string.Empty);

        // Expense state
        var (expenseDateText, setExpenseDateText) = UseState(today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var (editingExpense, setEditingExpense) = UseState<MoneyEntryRow?>(null);
        var (expCategoryId, setExpCategoryId) = UseState<int?>(cachedExpenses?.Categories.FirstOrDefault(c => !c.IsArchived)?.Id);
        var (expAmount, setExpAmount) = UseState(string.Empty);
        var (expMethod, setExpMethod) = UseState(PaymentMethod.Cash);
        var (expNotes, setExpNotes) = UseState(string.Empty);

        // Expense categories manager state
        var (showCatManager, setShowCatManager) = UseState(false);
        var (editCatId, setEditCatId) = UseState<int?>(null);
        var (catNameInput, setCatNameInput) = UseState(string.Empty);

        var mountedRef = UseRef(true);
        var loadCtsRef = UseRef<CancellationTokenSource?>(null);
        var selectedLocationIdRef = UseRef<int?>(null);
        selectedLocationIdRef.Current = selectedLocationId;

        var canRecordExpense = _session.CurrentSession?.HasPermission("RecordExpense") == true;

        DateOnly ParseExpenseDate() =>
            DateOnly.TryParseExact(expenseDateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                ? d
                : today;

        async Task LoadAsync(DateOnly? overrideExpenseDate = null)
        {
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);

            setLoading(true);
            setError(null);
            try
            {
                if (tab == "expenses")
                {
                    var targetDate = overrideExpenseDate ?? ParseExpenseDate();
                    var page = await _moneyClient.ReadAsync("expenses", date: targetDate, page: 1, pageSize: 50);
                    if (!mountedRef.Current || ct.IsCancellationRequested) return;
                    if (targetDate == today) _cache.Set("money:expenses", page);

                    IReadOnlyList<ExpenseCategoryOption> catList = page.Categories;
                    try
                    {
                        var fetchedCats = await _moneyClient.GetCategoriesAsync(ct);
                        if (fetchedCats.Count > 0) catList = fetchedCats;
                    }
                    catch (OperationCanceledException) { return; }
                    catch (ObjectDisposedException) { return; }
                    catch { }

                    if (!mountedRef.Current || ct.IsCancellationRequested) return;
                    setExpenses(page);
                    setCategories(catList);
                    if (!expCategoryId.HasValue && catList.FirstOrDefault(c => !c.IsArchived) is { } firstCat)
                    {
                        setExpCategoryId(firstCat.Id);
                    }
                }
                else
                {
                    var page = await _drawerClient.GetCashDrawerAsync(ct: ct);
                    if (!mountedRef.Current || ct.IsCancellationRequested) return;
                    _cache.Set("money:drawer", page);
                    setDrawer(page);
                    var currentLoc = selectedLocationIdRef.Current;
                    if (!currentLoc.HasValue || !page.Locations.Any(l => l.Id == currentLoc.Value))
                    {
                        var fallbackLoc = page.SelectedLocationId ?? page.Locations.FirstOrDefault()?.Id;
                        selectedLocationIdRef.Current = fallbackLoc;
                        setSelectedLocationId(fallbackLoc);
                    }
                    if (!xferSourceId.HasValue && page.Locations.Count > 0)
                    {
                        setXferSourceId(page.Locations[0].Id);
                    }
                    if (!xferDestId.HasValue && page.Locations.Count > 1)
                    {
                        setXferDestId(page.Locations[1].Id);
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (InventoryRequestException ex)
            {
                if (mountedRef.Current && !ct.IsCancellationRequested) setError(ex.Message);
            }
            catch (Exception ex)
            {
                if (mountedRef.Current && !ct.IsCancellationRequested) setError($"Unable to load money data. {ex.Message}");
            }
            finally
            {
                if (mountedRef.Current && !ct.IsCancellationRequested) setLoading(false);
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
            };
        }, []);

        UseEffect(() =>
        {
            _ = LoadAsync();
        }, [tab]);

        var canManageDrawer = _session.CurrentSession?.HasPermission("ManageDrawer") == true;
        var selectedLoc = drawer?.Locations.FirstOrDefault(l => l.Id == selectedLocationId)
            ?? drawer?.Locations.FirstOrDefault();
        var bookCash = selectedLoc is not null && selectedLoc.Id != drawer?.SelectedLocationId
            ? selectedLoc.Balance
            : drawer?.CurrentCash ?? selectedLoc?.Balance ?? 0m;

        async Task LookupExpectedAtAsync()
        {
            if (expectedLookupBusy || drawer is null) return;
            var locId = selectedLoc?.Id ?? drawer.SelectedLocationId ?? drawer.Locations.FirstOrDefault()?.Id ?? 0;
            if (locId <= 0)
            {
                setError("Select a location first.");
                return;
            }
            if (!DateTime.TryParseExact(expectedAsOfText.Trim(), ["yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var localDt))
            {
                setError("Enter a valid timestamp in YYYY-MM-DD HH:mm format.");
                return;
            }
            setExpectedLookupBusy(true); setError(null);
            try
            {
                var asOf = new DateTimeOffset(localDt, TimeZoneInfo.Local.GetUtcOffset(localDt));
                var val = await _drawerClient.GetExpectedAtAsync(locId, asOf, CancellationToken.None);
                setExpectedLookupValue(val);
            }
            catch (Exception ex) { setError($"Unable to look up expected cash. {ex.Message}"); }
            finally { setExpectedLookupBusy(false); }
        }

        async Task OpenDrawerAsync()
        {
            if (saving || drawer is null) return;
            if (!decimal.TryParse(openAmount, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount < 0)
            {
                setError("Enter a valid opening cash amount (0 or greater).");
                return;
            }
            var locId = selectedLoc?.Id ?? drawer.SelectedLocationId ?? drawer.Locations.FirstOrDefault()?.Id;
            setSaving(true); setError(null);
            try
            {
                await _drawerClient.OpenAsync(new OpenCashInput
                {
                    RequestId = Guid.NewGuid(),
                    StockLocationId = locId,
                    OpeningCash = amount
                });
                setOpenAmount(string.Empty);
                if (_toaster is not null) await _toaster.SuccessAsync($"Drawer opened · {UiHelpers.Money(amount, currency)}");
                await LoadAsync();
            }
            catch (Exception ex) { setError(ex.Message); }
            finally { setSaving(false); }
        }

        async Task TransferCashAsync()
        {
            if (saving || drawer is null) return;
            if (!xferSourceId.HasValue || !xferDestId.HasValue || xferSourceId == xferDestId)
            {
                setError("Select two different locations for the transfer.");
                return;
            }
            if (!decimal.TryParse(xferAmount, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
            {
                setError("Enter a transfer amount greater than 0.");
                return;
            }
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
            setSaving(true); setError(null);
            try
            {
                await _drawerClient.TransferAsync(new CashTransferInput
                {
                    RequestId = Guid.NewGuid(),
                    SourceLocationId = xferSourceId.Value,
                    DestinationLocationId = xferDestId.Value,
                    Amount = amount,
                    Notes = xferNotes.Trim()
                });
                CacheInvalidator.InvalidateMoney(_cache);
                setXferAmount(string.Empty); setXferNotes(string.Empty);
                if (_toaster is not null) await _toaster.SuccessAsync($"Cash transferred · {UiHelpers.Money(amount, currency)}");
                await LoadAsync();
            }
            catch (Exception ex) { setError(ex.Message); }
            finally { setSaving(false); }
        }

        async Task AdjustCashAsync()
        {
            if (saving || drawer is null) return;
            if (!decimal.TryParse(adjAmount, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
            {
                setError("Enter an adjustment amount greater than 0.");
                return;
            }
            if (string.IsNullOrWhiteSpace(adjNotes))
            {
                setError("Enter a reason note for this manual cash adjustment.");
                return;
            }
            var locId = selectedLoc?.Id ?? drawer.SelectedLocationId ?? drawer.Locations.FirstOrDefault()?.Id;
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
            setSaving(true); setError(null);
            try
            {
                await _drawerClient.AdjustAsync(new CashAdjustmentInput
                {
                    RequestId = Guid.NewGuid(),
                    SessionId = selectedLoc?.SessionId ?? drawer.Current?.Id,
                    LocationId = locId,
                    Payout = adjIsPayout,
                    Amount = amount,
                    Notes = adjNotes.Trim()
                });
                CacheInvalidator.InvalidateMoney(_cache);
                setAdjAmount(string.Empty); setAdjNotes(string.Empty);
                if (_toaster is not null) await _toaster.SuccessAsync($"{(adjIsPayout ? "Cash payout" : "Cash added")} · {UiHelpers.Money(amount, currency)}");
                await LoadAsync();
            }
            catch (Exception ex) { setError(ex.Message); }
            finally { setSaving(false); }
        }

        async Task AcceptVarianceAsync(CashCountRow pending)
        {
            if (saving) return;
            if (_dialogs is not null)
            {
                var ok = await _dialogs.Confirm(
                    "Accept Cash Variance",
                    $"Accept variance of {UiHelpers.Money(pending.Variance, currency)} counted by {pending.CountedBy}?",
                    "Accept",
                    "Cancel");
                if (!ok) return;
            }
            setSaving(true); setError(null);
            try
            {
                await _drawerClient.AcceptVarianceAsync(new AcceptVarianceInput
                {
                    CountId = pending.Id,
                    Confirmed = true,
                    Notes = pending.Notes
                });
                if (_toaster is not null) await _toaster.SuccessAsync("Cash variance accepted.");
                await LoadAsync();
            }
            catch (Exception ex) { setError(ex.Message); }
            finally { setSaving(false); }
        }

        async Task DeleteCountAsync(CashCountRow pending)
        {
            if (saving) return;
            if (_dialogs is not null)
            {
                var ok = await _dialogs.Confirm(
                    "Delete Pending Count",
                    $"Delete the pending cash count of {UiHelpers.Money(pending.CountedCash, currency)}?",
                    "Delete",
                    "Cancel");
                if (!ok) return;
            }
            setSaving(true); setError(null);
            try
            {
                await _drawerClient.DeleteCountAsync(pending.Id);
                if (_toaster is not null) await _toaster.InfoAsync("Pending cash count deleted.");
                await LoadAsync();
            }
            catch (Exception ex) { setError(ex.Message); }
            finally { setSaving(false); }
        }

        async Task SubmitCountAsync()
        {
            if (saving || drawer is null) return;
            if (!decimal.TryParse(countAmount, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount < 0)
            {
                setError("Enter a valid counted cash amount.");
                return;
            }
            var variance = decimal.Round(amount - bookCash, 2, MidpointRounding.AwayFromZero);
            if (variance != 0m && string.IsNullOrWhiteSpace(countNotes))
            {
                setError("Add a note explaining the cash shortage or overage.");
                return;
            }
            var locId = selectedLoc?.Id ?? drawer.SelectedLocationId ?? drawer.Locations.FirstOrDefault()?.Id ?? 0;
            if (locId <= 0)
            {
                setError("No selling location selected for cash count.");
                return;
            }

            // Resolve CashDrawerId matching the selected location instead of blindly using Current?.DrawerId.
            var resolvedDrawerId = drawer.Current?.LocationId == locId && drawer.Current.DrawerId > 0
                ? drawer.Current.DrawerId
                : drawer.Viewed?.LocationId == locId && drawer.Viewed.DrawerId > 0
                    ? drawer.Viewed.DrawerId
                    : drawer.Recent.FirstOrDefault(r => r.LocationId == locId && r.DrawerId > 0)?.DrawerId ?? 0;

            setSaving(true); setError(null);
            try
            {
                await _drawerClient.SubmitCountAsync(new CashCountInput
                {
                    RequestId = Guid.NewGuid(),
                    LocationId = locId,
                    CashDrawerId = resolvedDrawerId,
                    CountedCash = amount,
                    ExpectedCash = bookCash,
                    Notes = string.IsNullOrWhiteSpace(countNotes) ? null : countNotes.Trim()
                });
                CacheInvalidator.InvalidateMoney(_cache);
                setCountAmount(string.Empty); setCountNotes(string.Empty);
                if (_toaster is not null) await _toaster.SuccessAsync("Cash count submitted.");
                await LoadAsync();
            }
            catch (Exception ex) { setError(ex.Message); }
            finally { setSaving(false); }
        }

        async Task SaveExpenseAsync()
        {
            if (saving || expenses is null) return;
            if (!canRecordExpense)
            {
                setError("You do not have permission to record expenses.");
                return;
            }
            if (!expCategoryId.HasValue)
            {
                setError("Select an expense category.");
                return;
            }
            if (!decimal.TryParse(expAmount, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
            {
                setError("Enter a valid expense amount greater than 0.");
                return;
            }

            setSaving(true); setError(null);
            try
            {
                var input = new MoneyEntryInput
                {
                    RequestId = Guid.NewGuid(),
                    Id = editingExpense?.Id,
                    Revision = editingExpense?.Revision ?? 0,
                    CategoryId = expCategoryId.Value,
                    PartyId = editingExpense?.PartyId ?? expenses.Parties.FirstOrDefault()?.Id ?? 0,
                    StockLocationId = editingExpense?.StockLocationId ?? expenses.ResolvedCashLocationId ?? expenses.UserDefaultLocationId,
                    Amount = amount,
                    Method = expMethod,
                    Notes = expNotes.Trim()
                };
                var workingDate = editingExpense is not null ? expenses.Date : expenses.WorkingDate;
                await _moneyClient.SaveAsync("expenses", new MoneyEntryCommand(Guid.NewGuid(), workingDate, [input]));
                CacheInvalidator.InvalidateMoney(_cache);
                setEditingExpense(null);
                setExpAmount(string.Empty);
                setExpNotes(string.Empty);
                if (_toaster is not null)
                {
                    await _toaster.SuccessAsync(editingExpense is not null
                        ? $"Expense updated · {UiHelpers.Money(amount, currency)}"
                        : $"Expense logged · {UiHelpers.Money(amount, currency)}");
                }
                await LoadAsync();
            }
            catch (Exception ex) { setError(ex.Message); }
            finally { setSaving(false); }
        }

        async Task SaveCategoryAsync(int? id, string name, bool isArchived)
        {
            if (saving || expenses is null || !expenses.CanManageCategories) return;
            var trimmed = name.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                setError("Enter a category name.");
                return;
            }

            setSaving(true); setError(null);
            try
            {
                var savedId = await _moneyClient.SaveCategoryAsync(new ExpenseCategoryInput(id, trimmed, isArchived));
                setCatNameInput(string.Empty);
                setEditCatId(null);
                if (!isArchived) setExpCategoryId(savedId);
                if (_toaster is not null) await _toaster.SuccessAsync(id.HasValue ? $"Category \"{trimmed}\" updated." : $"Category \"{trimmed}\" added.");
                await LoadAsync();
            }
            catch (Exception ex) { setError(ex.Message); }
            finally { setSaving(false); }
        }

        async Task DeleteExpenseAsync(MoneyEntryRow row)
        {
            if (saving || !row.CanEdit) return;
            if (_dialogs is not null)
            {
                var ok = await _dialogs.Confirm(
                    "Delete Expense",
                    $"Delete {row.Category} expense of {UiHelpers.Money(row.Amount, currency)}?",
                    "Delete",
                    "Cancel");
                if (!ok) return;
            }

            setSaving(true); setError(null);
            try
            {
                await _moneyClient.DeleteAsync("expenses", row.Id);
                CacheInvalidator.InvalidateMoney(_cache);
                if (_toaster is not null) await _toaster.InfoAsync("Expense deleted.");
                if (editingExpense?.Id == row.Id)
                {
                    setEditingExpense(null); setExpAmount(string.Empty); setExpNotes(string.Empty);
                }
                await LoadAsync();
            }
            catch (Exception ex) { setError(ex.Message); }
            finally { setSaving(false); }
        }

        void ShiftExpenseDate(int deltaDays)
        {
            var next = ParseExpenseDate().AddDays(deltaDays);
            setExpenseDateText(next.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            setEditingExpense(null);
            _ = LoadAsync(next);
        }

        return ScrollView(
            VStack(16,
                Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "*,Auto",
                    UiHelpers.SegmentedTabs(
                        [("drawer", "Cash Drawer"), ("expenses", "Expenses")],
                        tab,
                        setTab)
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
                        expenses,
                        categories,
                        currency,
                        expenseDateText,
                        setExpenseDateText,
                        ShiftExpenseDate,
                        () =>
                        {
                            setExpenseDateText(today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                            setEditingExpense(null);
                            _ = LoadAsync(today);
                        },
                        () => _ = LoadAsync(ParseExpenseDate()),
                        editingExpense,
                        row =>
                        {
                            setEditingExpense(row);
                            setExpCategoryId(row.CategoryId);
                            setExpAmount(row.Amount.ToString("0.##", CultureInfo.InvariantCulture));
                            setExpMethod(row.Method);
                            setExpNotes(row.Notes);
                            setError(null);
                        },
                        () =>
                        {
                            setEditingExpense(null);
                            setExpAmount(string.Empty);
                            setExpNotes(string.Empty);
                        },
                        expCategoryId,
                        setExpCategoryId,
                        expAmount,
                        setExpAmount,
                        expMethod,
                        setExpMethod,
                        expNotes,
                        setExpNotes,
                        showCatManager,
                        setShowCatManager,
                        editCatId,
                        setEditCatId,
                        catNameInput,
                        setCatNameInput,
                        saving,
                        SaveExpenseAsync,
                        SaveCategoryAsync,
                        DeleteExpenseAsync).WithKey("money:expenses-tab")
                    : RenderDrawerTab(
                        drawer,
                        currency,
                        canManageDrawer,
                        selectedLoc,
                        bookCash,
                        id =>
                        {
                            setSelectedLocationId(id);
                            setError(null);
                        },
                        drawerOp,
                        setDrawerOp,
                        countAmount,
                        setCountAmount,
                        countNotes,
                        setCountNotes,
                        openAmount,
                        setOpenAmount,
                        xferSourceId,
                        setXferSourceId,
                        xferDestId,
                        setXferDestId,
                        xferAmount,
                        setXferAmount,
                        xferNotes,
                        setXferNotes,
                        adjIsPayout,
                        setAdjIsPayout,
                        adjAmount,
                        setAdjAmount,
                        adjNotes,
                        setAdjNotes,
                        saving,
                        SubmitCountAsync,
                        OpenDrawerAsync,
                        TransferCashAsync,
                        AdjustCashAsync,
                        AcceptVarianceAsync,
                        DeleteCountAsync,
                        expectedAsOfText,
                        setExpectedAsOfText,
                        expectedLookupValue,
                        expectedLookupBusy,
                        LookupExpectedAtAsync)).WithKey("money:drawer-tab")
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
        string openAmount,
        Action<string> setOpenAmount,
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
        Func<Task> onOpen,
        Func<Task> onTransfer,
        Func<Task> onAdjust,
        Func<CashCountRow, Task> onAcceptVariance,
        Func<CashCountRow, Task> onDeleteCount,
        string expectedAsOfText,
        Action<string> setExpectedAsOfText,
        decimal? expectedLookupValue,
        bool expectedLookupBusy,
        Func<Task> onLookupExpectedAt)
    {
        if (drawer is null)
        {
            return UiHelpers.EmptyState("Loading cash drawer…", "Checking continuous cash balance and recent counts.");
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

            Grid("Auto", "*,*",
                UiHelpers.KpiTile(
                    "Book Cash Balance",
                    UiHelpers.ShortMoney(bookCash, currency),
                    selectedLoc is not null ? $"{selectedLoc.Name} · {freshLabel}" : $"Continuous drawer · {freshLabel}",
                    freshFg).GridColumn(0),
                UiHelpers.KpiTile(
                    "Last Physically Counted",
                    lastCountedCash.HasValue ? UiHelpers.ShortMoney(lastCountedCash.Value, currency) : "—",
                    lastCountedAt.HasValue
                        ? $"{lastCountedAt.Value.ToLocalTime():MMM d, HH:mm}{(string.IsNullOrWhiteSpace(lastCountedBy) ? "" : $" · {lastCountedBy}")}"
                        : "No physical count recorded yet",
                    BrandTheme.Primary).GridColumn(1)
            )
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
                            UiHelpers.Chip("Open Drawer", drawerOp == "open", () => setDrawerOp("open")),
                            UiHelpers.Chip("Manual Adjust", drawerOp == "adjust", () => setDrawerOp("adjust")),
                            canTransfer ? UiHelpers.Chip("Transfer Cash", drawerOp == "transfer", () => setDrawerOp("transfer")) : null,
                            UiHelpers.Chip("Expected At Time", drawerOp == "expected", () => setDrawerOp("expected"))
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                        drawerOp switch
                        {
                            "open" => VStack(8,
                                Label($"Open drawer for {selectedLoc?.Name ?? "selected location"}")
                                    .TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                                new ShinyTextEntry()
                                    .Placeholder("Opening cash amount")
                                    .Text(openAmount)
                                    .OnTextChanged((_, e) => setOpenAmount(e.NewTextValue ?? string.Empty))
                                    .HeightRequest(42),
                                new ShinyButton()
                                    .Text(saving ? "Opening…" : "Open Drawer")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Filled)
                                    .IsBusy(saving)
                                    .HeightRequest(42)
                                    .OnClicked(onOpen)),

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
                                Label("Check the book cash balance at any past date and time (YYYY-MM-DD HH:mm).")
                                    .TextColor(BrandTheme.TextMuted).FontSize(12),
                                Grid("Auto", "*,Auto",
                                    new ShinyTextEntry()
                                        .Placeholder("YYYY-MM-DD HH:mm")
                                        .Text(expectedAsOfText)
                                        .OnTextChanged((_, e) => setExpectedAsOfText(e.NewTextValue ?? string.Empty))
                                        .HeightRequest(42)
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
                                expectedLookupValue.HasValue
                                    ? Border(
                                        HStack(10,
                                            new PillView().Text("EXPECTED").Type(PillType.Info).FontSize(10).VCenter(),
                                            Label($"{UiHelpers.Money(expectedLookupValue.Value, currency)} as of {expectedAsOfText}")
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
        MoneyEntryPage? expenses,
        IReadOnlyList<ExpenseCategoryOption> categories,
        string currency,
        string expenseDateText,
        Action<string> setExpenseDateText,
        Action<int> shiftDate,
        Action onToday,
        Action onLoadDate,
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
        bool showCatManager,
        Action<bool> setShowCatManager,
        int? editCatId,
        Action<int?> setEditCatId,
        string catNameInput,
        Action<string> setCatNameInput,
        bool saving,
        Func<Task> onSave,
        Func<int?, string, bool, Task> onSaveCategory,
        Func<MoneyEntryRow, Task> onDeleteExpense)
    {
        if (expenses is null)
        {
            return UiHelpers.EmptyState("Loading expenses…", "Fetching expense entries.");
        }

        return VStack(14,
            // Date picker toolbar for historical browsing
            UiHelpers.Card(
                new ShinyFlexLayout([
                    Label("Date").TextColor(BrandTheme.TextSecondary).FontSize(12).FontAttributes(FontAttributes.Bold).VCenter(),
                    new ShinyButton().Text("‹").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).WidthRequest(38).OnClicked(() => shiftDate(-1)),
                    new ShinyTextEntry().Placeholder("YYYY-MM-DD").Text(expenseDateText).OnTextChanged((_, e) => setExpenseDateText(e.NewTextValue ?? string.Empty)).WidthRequest(126).HeightRequest(34),
                    new ShinyButton().Text("›").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).WidthRequest(38).OnClicked(() => shiftDate(1)),
                    new ShinyButton().Text("Today").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Tonal).HeightRequest(34).OnClicked(onToday),
                    new ShinyButton().Text("Go").Type(ButtonType.Primary).Appearance(ButtonAppearance.Tonal).HeightRequest(34).OnClicked(onLoadDate)
                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),
                padding: 10),

            Grid("Auto", "*,*",
                UiHelpers.KpiTile($"Expenses ({expenses.Date:MMM d})", UiHelpers.ShortMoney(expenses.Total, currency), $"{expenses.Count} entries logged", BrandTheme.Danger).GridColumn(0),
                UiHelpers.KpiTile("Working Date", expenses.Date.ToString("MMM d, yyyy"), expenses.CanCreate ? "Quick entry ready" : "Read-only access", BrandTheme.Info).GridColumn(1)
            )
            .ColumnSpacing(12),

            expenses.CanCreate || editingExpense is not null
                ? UiHelpers.Card(
                    VStack(10,
                        new ShinyFlexLayout([
                            Label(editingExpense is not null ? $"Edit Expense (#{editingExpense.Id})" : "Quick Log Expense")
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
                                            .HeightRequest(38)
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

                        new ShinyFlexLayout(
                            categories.Where(c => !c.IsArchived).Select(cat => (VisualNode)UiHelpers.Chip(
                                cat.Name,
                                categoryId == cat.Id,
                                () => setCategoryId(cat.Id))).ToArray()
                        ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                        new ShinyTextEntry()
                            .Placeholder("Amount")
                            .Text(amount)
                            .OnTextChanged((_, e) => setAmount(e.NewTextValue ?? string.Empty))
                            .HeightRequest(42),

                        new ShinyFlexLayout([
                            UiHelpers.Chip("Cash", method == PaymentMethod.Cash, () => setMethod(PaymentMethod.Cash)),
                            UiHelpers.Chip("Bank", method == PaymentMethod.BankTransfer, () => setMethod(PaymentMethod.BankTransfer)),
                            UiHelpers.Chip("Wallet", method == PaymentMethod.MobileWallet, () => setMethod(PaymentMethod.MobileWallet))
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                        new ShinyTextEntry()
                            .Placeholder("Notes / memo")
                            .Text(notes)
                            .OnTextChanged((_, e) => setNotes(e.NewTextValue ?? string.Empty))
                            .HeightRequest(42),

                        new ShinyButton()
                            .Text(saving ? "Saving…" : editingExpense is not null ? "Update Expense" : "Log Expense")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .IsBusy(saving)
                            .HeightRequest(42)
                            .OnClicked(onSave)
                    ),
                    padding: 16)
                : null,

            UiHelpers.Card(
                VStack(8,
                    Label($"Entries ({expenses.Rows.Count})")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(14)
                        .FontAttributes(FontAttributes.Bold),

                    expenses.Rows.Count == 0
                        ? UiHelpers.EmptyState("No expenses on this date", "Logged expenses will appear here immediately.")
                        : VStack(6,
                            expenses.Rows.Take(50).Select(row =>
                                Border(
                                    Grid("Auto", "*,Auto,Auto,Auto",
                                        VStack(2,
                                            HStack(6,
                                                Label(row.Category).TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                                                new PillView().Text(row.Method.ToString()).Type(PillType.Info).FontSize(10)
                                            ),
                                            Label($"{row.At.ToLocalTime():HH:mm} · {(string.IsNullOrWhiteSpace(row.Notes) ? row.Party : row.Notes)}")
                                                .TextColor(BrandTheme.TextMuted)
                                                .FontSize(11)
                                                .LineBreakMode(LineBreakMode.TailTruncation)
                                        ).GridColumn(0),
                                        Label(UiHelpers.Money(row.Amount, currency))
                                            .TextColor(row.IsVoided ? BrandTheme.TextMuted : BrandTheme.Danger)
                                            .FontSize(13)
                                            .FontAttributes(FontAttributes.Bold)
                                            .VCenter()
                                            .Margin(8, 0)
                                            .GridColumn(1),
                                        row.CanEdit && !row.IsVoided
                                            ? new ShinyButton()
                                                .Text("Edit")
                                                .Type(ButtonType.Secondary)
                                                .Appearance(ButtonAppearance.Tonal)
                                                .HeightRequest(30)
                                                .IsEnabled(!saving)
                                                .Margin(0, 0, 6, 0)
                                                .VCenter()
                                                .OnClicked(() => onStartEdit(row))
                                                .GridColumn(2)
                                            : null,
                                        row.CanEdit && !row.IsVoided
                                            ? new ShinyButton()
                                                .Text("Delete")
                                                .Type(ButtonType.Critical)
                                                .Appearance(ButtonAppearance.Outlined)
                                                .HeightRequest(30)
                                                .IsEnabled(!saving)
                                                .VCenter()
                                                .OnClicked(() => onDeleteExpense(row))
                                                .GridColumn(3)
                                            : null
                                    )
                                    .Padding(10, 8)
                                )
                                .BackgroundColor(editingExpense?.Id == row.Id ? BrandTheme.PrimarySoft : BrandTheme.CardElevated)
                                .Stroke(editingExpense?.Id == row.Id ? BrandTheme.Primary : BrandTheme.CardBorder)
                                .StrokeThickness(editingExpense?.Id == row.Id ? 1.5 : 1)
                                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                        )
                ),
                padding: 16)
        );
    }
}
