using System.Globalization;
using MauiReactor;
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
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed class MoneyView : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;

    public MoneyView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var drawerClient = Component.Services.GetRequiredService<ICashDrawerClient>();
        var moneyClient = Component.Services.GetRequiredService<IMoneyEntryClient>();
        var cache = Component.Services.GetRequiredService<AppDataCache>();
        var dialogs = Component.Services.GetService<IDialogService>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var compact = _tier == LayoutTier.Phone;

        var cachedDrawer = cache.Get<CashDrawerPage>("money:drawer");
        var cachedExpenses = cache.Get<MoneyEntryPage>("money:expenses");

        var (tab, setTab) = UseState("drawer");
        var (drawer, setDrawer) = UseState<CashDrawerPage?>(cachedDrawer);
        var (expenses, setExpenses) = UseState<MoneyEntryPage?>(cachedExpenses);
        var (loading, setLoading) = UseState(false);
        var (saving, setSaving) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var (selectedLocationId, setSelectedLocationId) = UseState<int?>(cachedDrawer?.SelectedLocationId ?? cachedDrawer?.Locations.FirstOrDefault()?.Id);
        var (countAmount, setCountAmount) = UseState(string.Empty);
        var (countNotes, setCountNotes) = UseState(string.Empty);

        var (expCategoryId, setExpCategoryId) = UseState<int?>(cachedExpenses?.Categories.FirstOrDefault(c => !c.IsArchived)?.Id);
        var (expAmount, setExpAmount) = UseState(string.Empty);
        var (expMethod, setExpMethod) = UseState(PaymentMethod.Cash);
        var (expNotes, setExpNotes) = UseState(string.Empty);
        var (showNewCategory, setShowNewCategory) = UseState(false);
        var (newCategoryName, setNewCategoryName) = UseState(string.Empty);

        var mountedRef = UseRef(true);
        var loadCtsRef = UseRef<CancellationTokenSource?>(null);
        var selectedLocationIdRef = UseRef<int?>(null);
        selectedLocationIdRef.Current = selectedLocationId;

        void SafeSet(Action update)
        {
            if (!mountedRef.Current) return;
            UiHelpers.OnMainThread(() =>
            {
                if (mountedRef.Current)
                {
                    update();
                }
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
                if (tab == "expenses")
                {
                    var page = await moneyClient.ReadAsync("expenses", page: 1, pageSize: 25);
                    if (ct.IsCancellationRequested) return;
                    cache.Set("money:expenses", page);
                    SafeSet(() =>
                    {
                        setExpenses(page);
                        if (!expCategoryId.HasValue && page.Categories.FirstOrDefault(c => !c.IsArchived) is { } firstCat)
                        {
                            setExpCategoryId(firstCat.Id);
                        }
                    });
                }
                else
                {
                    var page = await drawerClient.GetCashDrawerAsync(ct: ct);
                    if (ct.IsCancellationRequested) return;
                    cache.Set("money:drawer", page);
                    SafeSet(() =>
                    {
                        setDrawer(page);
                        var currentLoc = selectedLocationIdRef.Current;
                        if (!currentLoc.HasValue || !page.Locations.Any(l => l.Id == currentLoc.Value))
                        {
                            var fallbackLoc = page.SelectedLocationId ?? page.Locations.FirstOrDefault()?.Id;
                            selectedLocationIdRef.Current = fallbackLoc;
                            setSelectedLocationId(fallbackLoc);
                        }
                    });
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (InventoryRequestException ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setError(ex.Message));
                }
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setError($"Unable to load money data. {ex.Message}"));
                }
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setLoading(false));
                }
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
        }, [tab]);

        var canManageDrawer = session.CurrentSession?.HasPermission("ManageDrawer") == true;
        var selectedLoc = drawer?.Locations.FirstOrDefault(l => l.Id == selectedLocationId)
            ?? drawer?.Locations.FirstOrDefault();
        var bookCash = selectedLoc is not null && selectedLoc.Id != drawer?.SelectedLocationId
            ? selectedLoc.Balance
            : drawer?.CurrentCash ?? selectedLoc?.Balance ?? 0m;

        async Task SubmitCountAsync()
        {
            if (saving || drawer is null) return;
            if (!decimal.TryParse(countAmount, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount < 0)
            {
                SafeSet(() => setError("Enter a valid counted cash amount."));
                return;
            }
            var variance = decimal.Round(amount - bookCash, 2, MidpointRounding.AwayFromZero);
            if (variance != 0m && string.IsNullOrWhiteSpace(countNotes))
            {
                SafeSet(() => setError("Add a note explaining the cash shortage or overage."));
                return;
            }
            var locId = selectedLoc?.Id ?? drawer.SelectedLocationId ?? drawer.Locations.FirstOrDefault()?.Id ?? 0;
            if (locId <= 0)
            {
                SafeSet(() => setError("No selling location selected for cash count."));
                return;
            }

            SafeSet(() =>
            {
                setSaving(true);
                setError(null);
            });
            try
            {
                await drawerClient.SubmitCountAsync(new CashCountInput
                {
                    RequestId = Guid.NewGuid(),
                    LocationId = locId,
                    CashDrawerId = drawer.Current?.DrawerId ?? 0,
                    CountedCash = amount,
                    ExpectedCash = bookCash,
                    Notes = string.IsNullOrWhiteSpace(countNotes) ? null : countNotes.Trim()
                });
                SafeSet(() =>
                {
                    setCountAmount(string.Empty);
                    setCountNotes(string.Empty);
                });
                if (toaster is not null) await toaster.SuccessAsync("Cash count submitted.");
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

        async Task LogExpenseAsync()
        {
            if (saving || expenses is null) return;
            if (!expCategoryId.HasValue)
            {
                SafeSet(() => setError("Select an expense category."));
                return;
            }
            if (!decimal.TryParse(expAmount, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
            {
                SafeSet(() => setError("Enter a valid expense amount greater than 0."));
                return;
            }

            SafeSet(() =>
            {
                setSaving(true);
                setError(null);
            });
            try
            {
                var input = new MoneyEntryInput
                {
                    CategoryId = expCategoryId.Value,
                    PartyId = expenses.Parties.FirstOrDefault()?.Id ?? 0,
                    StockLocationId = expenses.ResolvedCashLocationId ?? expenses.UserDefaultLocationId,
                    Amount = amount,
                    Method = expMethod,
                    Notes = expNotes.Trim()
                };
                await moneyClient.SaveAsync("expenses", new MoneyEntryCommand(Guid.NewGuid(), expenses.WorkingDate, [input]));
                SafeSet(() =>
                {
                    setExpAmount(string.Empty);
                    setExpNotes(string.Empty);
                });
                if (toaster is not null) await toaster.SuccessAsync($"Expense logged · {UiHelpers.Money(amount, currency)}");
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

        async Task SaveCategoryAsync()
        {
            if (saving || expenses is null || !expenses.CanManageCategories) return;
            var trimmed = newCategoryName.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                SafeSet(() => setError("Enter a category name."));
                return;
            }

            SafeSet(() =>
            {
                setSaving(true);
                setError(null);
            });
            try
            {
                var id = await moneyClient.SaveCategoryAsync(new ExpenseCategoryInput(null, trimmed));
                SafeSet(() =>
                {
                    setNewCategoryName(string.Empty);
                    setShowNewCategory(false);
                    setExpCategoryId(id);
                });
                if (toaster is not null) await toaster.SuccessAsync($"Category \"{trimmed}\" added.");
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

        async Task DeleteExpenseAsync(MoneyEntryRow row)
        {
            if (saving || !row.CanEdit) return;
            if (dialogs is not null)
            {
                var ok = await dialogs.Confirm(
                    "Delete Expense",
                    $"Delete {row.Category} expense of {UiHelpers.Money(row.Amount, currency)}?",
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
                await moneyClient.DeleteAsync("expenses", row.Id);
                if (toaster is not null) await toaster.InfoAsync("Expense deleted.");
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
                    .OnClicked(LoadAsync)
                    .GridRow(compact ? 1 : 0)
                    .GridColumn(compact ? 0 : 1)
            ),

            error is not null ? UiHelpers.ErrorBanner(error) : null,

            tab == "expenses"
                ? RenderExpensesTab(
                    expenses,
                    currency,
                    expCategoryId,
                    setExpCategoryId,
                    expAmount,
                    setExpAmount,
                    expMethod,
                    setExpMethod,
                    expNotes,
                    setExpNotes,
                    showNewCategory,
                    setShowNewCategory,
                    newCategoryName,
                    setNewCategoryName,
                    saving,
                    LogExpenseAsync,
                    SaveCategoryAsync,
                    DeleteExpenseAsync)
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
                    countAmount,
                    setCountAmount,
                    countNotes,
                    setCountNotes,
                    saving,
                    SubmitCountAsync)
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
        string countAmount,
        Action<string> setCountAmount,
        string countNotes,
        Action<string> setCountNotes,
        bool saving,
        Func<Task> onCount)
    {
        if (drawer is null)
        {
            return UiHelpers.EmptyState("Loading cash drawer…", "Checking continuous cash balance and recent counts.");
        }

        var isDefaultLoc = selectedLoc is null || selectedLoc.Id == drawer.SelectedLocationId;
        var lastCountedAt = selectedLoc?.LastCountedAt ?? (isDefaultLoc ? drawer.LastCount?.CountedAt : null);
        var lastCountedCash = selectedLoc?.LastCountedCash ?? (isDefaultLoc ? drawer.LastCount?.CountedCash : null);
        var lastCountedBy = selectedLoc?.LastCountedBy ?? (isDefaultLoc ? drawer.LastCount?.CountedBy : null);
        var (freshLabel, freshFg, freshBg) = CountFreshness(lastCountedAt);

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

        return VStack(14,
            // Location selector chips when multiple selling locations exist
            drawer.Locations.Count > 1
                ? HScrollView(
                    HStack(8,
                        drawer.Locations.Select(loc =>
                            UiHelpers.Chip(
                                $"{loc.Name} · {UiHelpers.ShortMoney(loc.Balance, currency)}",
                                selectedLoc?.Id == loc.Id,
                                () => selectLocation(loc.Id)))
                    )
                )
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

            // Pending variance review banner
            pending is not null
                ? Border(
                    VStack(6,
                        HStack(8,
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
                        ),
                        Label($"Counted by {pending.CountedBy} · {pending.CountedAt.ToLocalTime():MMM d, HH:mm} · Expected {UiHelpers.Money(pending.ExpectedCash, currency)} · Counted {UiHelpers.Money(pending.CountedCash, currency)}")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(11)
                            .LineBreakMode(LineBreakMode.WordWrap),
                        !string.IsNullOrWhiteSpace(pending.Notes)
                            ? Label($"Note: {pending.Notes}")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                                .LineBreakMode(LineBreakMode.WordWrap)
                            : null
                    )
                    .Padding(14)
                )
                .BackgroundColor(BrandTheme.WarningSoft)
                .Stroke(BrandTheme.WarningSoftBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius))
                : null,

            // Physical Cash Count (always available for continuous drawers)
            canManageDrawer
                ? UiHelpers.Card(
                    VStack(10,
                        VStack(2,
                            Label("Submit Physical Cash Count")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(15)
                                .FontAttributes(FontAttributes.Bold),
                            Label($"Verify physical cash in {selectedLoc?.Name ?? "this drawer"} at any time.")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(12)
                        ),
                        new TextEntry()
                            .Placeholder($"Counted cash (book {bookCash:0.##})")
                            .Text(countAmount)
                            .OnTextChanged((_, e) => setCountAmount(e.NewTextValue ?? string.Empty))
                            .HeightRequest(44),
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
                        new TextEntry()
                            .Placeholder(hasCountInput && liveVariance != 0m ? "Reason for shortage/overage (required)" : "Notes (optional)")
                            .Text(countNotes)
                            .OnTextChanged((_, e) => setCountNotes(e.NewTextValue ?? string.Empty))
                            .HeightRequest(44),
                        new ShinyButton()
                            .Text(saving ? "Submitting…" : "Submit Count")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .IsBusy(saving)
                            .HeightRequest(44)
                            .OnClicked(onCount)
                    ),
                    padding: 16)
                : null,

            // Locations summary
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

            // Movements feed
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
        string currency,
        int? categoryId,
        Action<int?> setCategoryId,
        string amount,
        Action<string> setAmount,
        PaymentMethod method,
        Action<PaymentMethod> setMethod,
        string notes,
        Action<string> setNotes,
        bool showNewCategory,
        Action<bool> setShowNewCategory,
        string newCategoryName,
        Action<string> setNewCategoryName,
        bool saving,
        Func<Task> onSave,
        Func<Task> onSaveCategory,
        Func<MoneyEntryRow, Task> onDeleteExpense)
    {
        if (expenses is null)
        {
            return UiHelpers.EmptyState("Loading expenses…", "Fetching today's expense entries.");
        }

        return VStack(14,
            Grid("Auto", "*,*",
                UiHelpers.KpiTile("Today's Expenses", UiHelpers.ShortMoney(expenses.Total, currency), $"{expenses.Count} entries logged", BrandTheme.Danger).GridColumn(0),
                UiHelpers.KpiTile("Working Date", expenses.Date.ToString("MMM d, yyyy"), expenses.CanCreate ? "Quick entry ready" : "Read-only access", BrandTheme.Info).GridColumn(1)
            )
            .ColumnSpacing(12),

            expenses.CanCreate
                ? UiHelpers.Card(
                    VStack(10,
                        Grid("Auto", "*,Auto",
                            Label("Quick Log Expense")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(15)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(0),
                            expenses.CanManageCategories
                                ? new ShinyButton()
                                    .Text(showNewCategory ? "Cancel" : "+ New Category")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(32)
                                    .OnClicked(() => setShowNewCategory(!showNewCategory))
                                    .GridColumn(1)
                                : null
                        ),

                        expenses.CanManageCategories && showNewCategory
                            ? Border(
                                Grid("Auto", "*,Auto",
                                    new TextEntry()
                                        .Placeholder("New expense category name")
                                        .Text(newCategoryName)
                                        .OnTextChanged((_, e) => setNewCategoryName(e.NewTextValue ?? string.Empty))
                                        .HeightRequest(40)
                                        .GridColumn(0),
                                    new ShinyButton()
                                        .Text(saving ? "Adding…" : "Add")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Filled)
                                        .IsBusy(saving)
                                        .HeightRequest(40)
                                        .Margin(8, 0, 0, 0)
                                        .OnClicked(onSaveCategory)
                                        .GridColumn(1)
                                )
                                .Padding(10)
                            )
                            .BackgroundColor(BrandTheme.CardElevated)
                            .Stroke(BrandTheme.CardBorder)
                            .StrokeThickness(1)
                            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                            : null,

                        HScrollView(
                            HStack(6,
                                expenses.Categories.Where(c => !c.IsArchived).Select(cat =>
                                    UiHelpers.Chip(cat.Name, categoryId == cat.Id, () => setCategoryId(cat.Id)))
                            )
                        ),

                        new TextEntry()
                            .Placeholder("Amount")
                            .Text(amount)
                            .OnTextChanged((_, e) => setAmount(e.NewTextValue ?? string.Empty))
                            .HeightRequest(44),

                        HStack(6,
                            UiHelpers.Chip("Cash", method == PaymentMethod.Cash, () => setMethod(PaymentMethod.Cash)),
                            UiHelpers.Chip("Bank", method == PaymentMethod.BankTransfer, () => setMethod(PaymentMethod.BankTransfer)),
                            UiHelpers.Chip("Wallet", method == PaymentMethod.MobileWallet, () => setMethod(PaymentMethod.MobileWallet))
                        ),

                        new TextEntry()
                            .Placeholder("Notes / memo")
                            .Text(notes)
                            .OnTextChanged((_, e) => setNotes(e.NewTextValue ?? string.Empty))
                            .HeightRequest(44),

                        new ShinyButton()
                            .Text(saving ? "Logging…" : "Log Expense")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .IsBusy(saving)
                            .HeightRequest(44)
                            .OnClicked(onSave)
                    ),
                    padding: 16)
                : null,

            UiHelpers.Card(
                VStack(8,
                    Label($"Today's Entries ({expenses.Rows.Count})")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(14)
                        .FontAttributes(FontAttributes.Bold),

                    expenses.Rows.Count == 0
                        ? UiHelpers.EmptyState("No expenses today", "Logged expenses will appear here immediately.")
                        : VStack(6,
                            expenses.Rows.Take(25).Select(row =>
                                Border(
                                    Grid("Auto", "*,Auto,Auto",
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
                                                .Text("Delete")
                                                .Type(ButtonType.Critical)
                                                .Appearance(ButtonAppearance.Outlined)
                                                .HeightRequest(30)
                                                .IsEnabled(!saving)
                                                .VCenter()
                                                .OnClicked(() => onDeleteExpense(row))
                                                .GridColumn(2)
                                            : null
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
}
