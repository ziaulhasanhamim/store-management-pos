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

        var (openAmount, setOpenAmount) = UseState(string.Empty);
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
                    SafeSet(() => setDrawer(page));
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

        async Task OpenDrawerAsync()
        {
            if (saving) return;
            if (!decimal.TryParse(openAmount, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount < 0)
            {
                SafeSet(() => setError("Enter a valid opening cash amount."));
                return;
            }

            SafeSet(() =>
            {
                setSaving(true);
                setError(null);
            });
            try
            {
                await drawerClient.OpenAsync(new OpenCashInput
                {
                    StockLocationId = drawer?.SelectedLocationId ?? drawer?.Locations.FirstOrDefault()?.Id,
                    OpeningCash = amount
                });
                SafeSet(() => setOpenAmount(string.Empty));
                if (toaster is not null) await toaster.SuccessAsync("Cash drawer opened.");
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

        async Task SubmitCountAsync()
        {
            if (saving || drawer?.Current is null) return;
            if (!decimal.TryParse(countAmount, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount < 0)
            {
                SafeSet(() => setError("Enter a valid counted cash amount."));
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
                    LocationId = drawer.Current.LocationId ?? drawer.SelectedLocationId ?? 0,
                    CashDrawerId = drawer.Current.DrawerId,
                    CountedCash = amount,
                    ExpectedCash = drawer.Current.Expected,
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
                : RenderDrawerTab(drawer, currency, openAmount, setOpenAmount, countAmount, setCountAmount, countNotes, setCountNotes, saving, OpenDrawerAsync, SubmitCountAsync)
        )
        .Padding(compact ? 14 : 20)
        );
    }

    private static VisualNode RenderDrawerTab(
        CashDrawerPage? drawer,
        string currency,
        string openAmount,
        Action<string> setOpenAmount,
        string countAmount,
        Action<string> setCountAmount,
        string countNotes,
        Action<string> setCountNotes,
        bool saving,
        Func<Task> onOpen,
        Func<Task> onCount)
    {
        if (drawer is null)
        {
            return UiHelpers.EmptyState("Loading cash drawer…", "Checking drawer session and live movements.");
        }

        var current = drawer.Current;

        return VStack(14,
            Grid("Auto", "*,*",
                UiHelpers.KpiTile("Current Cash", UiHelpers.ShortMoney(drawer.CurrentCash, currency),
                    current is not null ? $"Expected {UiHelpers.ShortMoney(current.Expected, currency)}" : "No open session",
                    BrandTheme.Success).GridColumn(0),
                UiHelpers.KpiTile("Drawer Status", current is not null ? "OPEN" : "CLOSED",
                    current is not null ? $"Opened {current.OpenedAt.ToLocalTime():HH:mm} by {current.Cashier}" : "Open a drawer to start",
                    current is not null ? BrandTheme.Primary : BrandTheme.Warning).GridColumn(1)
            )
            .ColumnSpacing(12),

            // Open or Count action card
            current is null
                ? UiHelpers.Card(
                    VStack(10,
                        Label("Open Cash Drawer")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(15)
                            .FontAttributes(FontAttributes.Bold),
                        new TextEntry()
                            .Placeholder("Opening float amount")
                            .Text(openAmount)
                            .OnTextChanged((_, e) => setOpenAmount(e.NewTextValue ?? string.Empty))
                            .HeightRequest(44),
                        new ShinyButton()
                            .Text(saving ? "Opening…" : "Open Drawer")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .IsBusy(saving)
                            .HeightRequest(44)
                            .OnClicked(onOpen)
                    ),
                    padding: 16)
                : UiHelpers.Card(
                    VStack(10,
                        Label("Submit Cash Count")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(15)
                            .FontAttributes(FontAttributes.Bold),
                        new TextEntry()
                            .Placeholder($"Counted cash (expected {current.Expected:0.##})")
                            .Text(countAmount)
                            .OnTextChanged((_, e) => setCountAmount(e.NewTextValue ?? string.Empty))
                            .HeightRequest(44),
                        new TextEntry()
                            .Placeholder("Notes (optional)")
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
                    padding: 16),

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
                                Border(
                                    Grid("Auto", "*,Auto",
                                        VStack(2,
                                            Label(loc.Name).TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                                            Label(loc.SessionId.HasValue ? $"Session #{loc.SessionId}" : (loc.ClosedToday ? "Closed today" : "Standby"))
                                                .TextColor(BrandTheme.TextMuted).FontSize(11)
                                        ).GridColumn(0),
                                        Label(UiHelpers.Money(loc.Balance, currency))
                                            .TextColor(BrandTheme.Success)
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
