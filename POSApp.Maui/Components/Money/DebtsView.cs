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
using Shiny.Maui.Controls.Toast;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using DataGridCellAlignment = Shiny.Maui.Controls.DataGrid.DataGridCellAlignment;
using DataGridCellStyle = Shiny.Maui.Controls.DataGrid.DataGridCellStyle;
using DataGridColumn = Shiny.Maui.Controls.DataGrid.DataGridColumn;
using DataGridSelectionMode = Shiny.Maui.Controls.DataGrid.DataGridSelectionMode;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed partial class DebtsView : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IFinanceBookClient _financeClient;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] IToaster? _toaster;

    private LayoutTier _tier = LayoutTier.Desktop;

    public DebtsView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public override VisualNode Render()
    {
        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var compact = _tier == LayoutTier.Phone;
        var pad = new Thickness(compact ? 14 : 20);
        var today = DateOnly.FromDateTime(DateTime.Today);

        var (debtPage, setDebtPage) = UseState<DebtPage?>(_cache.Get<DebtPage>("money:debts"));
        var (lenderPage, setLenderPage) = UseState(1);
        var (historyPage, setHistoryPage) = UseState(1);
        var (selectedLenderId, setSelectedLenderId) = UseState<int?>(null);
        var (allHistoryMode, setAllHistoryMode) = UseState(false);
        var (filterDate, setFilterDate) = UseState<DateOnly?>(null);
        var (selectedHistoryRow, setSelectedHistoryRow) = UseState<DebtHistoryRow?>(null);
        var (loading, setLoading) = UseState(false);
        var (saving, setSaving) = UseState(false);
        var (editingDebtId, setEditingDebtId) = UseState<int?>(null);
        var (error, setError) = UseState<string?>(null);
        var isAdmin = _session.CurrentSession?.HasPermission("ManageUsers") == true;

        var (showAddLender, setShowAddLender) = UseState(false);
        var (newLenderName, setNewLenderName) = UseState(string.Empty);
        var (newLenderPhone, setNewLenderPhone) = UseState(string.Empty);
        var (newLenderOpening, setNewLenderOpening) = UseState("0");

        var (entryKind, setEntryKind) = UseState(DebtEntryKind.Borrowing);
        var (amountText, setAmountText) = UseState(string.Empty);
        var (method, setMethod) = UseState(PaymentMethod.Cash);
        var (cashLocationId, setCashLocationId) = UseState<int?>(null);
        var (notes, setNotes) = UseState(string.Empty);
        var (backdate, setBackdate) = UseState(false);
        var (backdateDateTime, setBackdateDateTime) = UseState<DateTime?>(DateTime.Now);

        var loadCtsRef = UseRef<CancellationTokenSource?>(null);

        async Task LoadAsync(DateOnly? overrideDate = null, bool useExplicitDate = false, bool? overrideAllHistory = null)
        {
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);
            var effectiveAll = overrideAllHistory ?? allHistoryMode;
            var targetDate = effectiveAll
                ? null
                : (useExplicitDate ? overrideDate : filterDate);

            setLoading(true);
            setError(null);
            var res = await _financeClient.GetDebtsAsync(
                lenderId: selectedLenderId,
                page: lenderPage,
                pageSize: 25,
                historyPage: historyPage,
                date: targetDate,
                ct: CancellationToken.None).ToResultAsync(ct);
            if (!ct.IsCancellationRequested)
            {
                if (res.IsFailure)
                {
                    if (!res.IsCanceled()) setError(res.UserMessage("Unable to load debts & loans."));
                }
                else if (res.TryGetOk(out var data) && data is not null)
                {
                    if (!effectiveAll && !targetDate.HasValue && lenderPage == 1 && historyPage == 1)
                    {
                        _cache.Set("money:debts", data);
                    }
                    setDebtPage(data);
                    if (!filterDate.HasValue && !effectiveAll)
                    {
                        setFilterDate(data.ViewDate != default ? data.ViewDate : data.WorkingDate);
                    }
                    if (!cashLocationId.HasValue && data.Locations.FirstOrDefault() is { } loc)
                    {
                        setCashLocationId(loc.Id);
                    }
                    if (!selectedLenderId.HasValue && data.Lenders.FirstOrDefault() is { } firstLender)
                    {
                        setSelectedLenderId(firstLender.Id);
                    }
                }
                setLoading(false);
            }
            RequestCancellation.ReleaseOwned(loadCtsRef, cts);
        }

        UseEffect(() =>
        {
            return () =>
            {
                RequestCancellation.CancelSlot(loadCtsRef);
            };
        }, []);

        UseEffect(() =>
        {
            _ = LoadAsync();
        }, [lenderPage, historyPage, selectedLenderId, allHistoryMode]);

        async Task AddLenderAsync()
        {
            if (saving || debtPage is null) return;
            var name = newLenderName.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                setError("Enter a lender name.");
                return;
            }
            if (!decimal.TryParse(newLenderOpening, NumberStyles.Any, CultureInfo.InvariantCulture, out var opening) || opening < 0)
            {
                setError("Enter a valid opening balance (0 or greater).");
                return;
            }
            setSaving(true);
            setError(null);
            var res = await _financeClient.AddLenderAsync(new LenderInput
            {
                RequestId = Guid.NewGuid(),
                WorkingDate = debtPage.WorkingDate,
                Name = name,
                Phone = string.IsNullOrWhiteSpace(newLenderPhone) ? null : newLenderPhone.Trim(),
                OpeningBalance = opening
            }).ToResultAsync();
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError(res.UserMessage());
                setSaving(false);
                return;
            }
            var id = res.TryGetOk(out var newId) ? newId : 0;
            _essentials.HapticClick();
            if (_toaster is not null) await _toaster.SuccessAsync($"Lender \"{name}\" added.");
            CacheInvalidator.InvalidateMoney(_cache);
            setNewLenderName(string.Empty);
            setNewLenderPhone(string.Empty);
            setNewLenderOpening("0");
            setShowAddLender(false);
            if (id > 0) setSelectedLenderId(id);
            setSaving(false);
            await LoadAsync();
        }

        async Task PostEntryAsync()
        {
            if (saving || debtPage is null) return;
            if (!selectedLenderId.HasValue)
            {
                setError("Select a lender first.");
                return;
            }
            if (!decimal.TryParse(amountText, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
            {
                setError("Enter an amount greater than 0.");
                return;
            }
            DateTimeOffset? txTime = null;
            if (isAdmin && backdate)
            {
                if (backdateDateTime is not { } bdt)
                {
                    setError("Select a backdate date and time.");
                    return;
                }
                txTime = new DateTimeOffset(bdt, TimeZoneInfo.Local.GetUtcOffset(bdt));
            }
            setSaving(true);
            setError(null);
            var workingDate = txTime.HasValue
                ? DateOnly.FromDateTime(txTime.Value.ToLocalTime().DateTime)
                : debtPage.WorkingDate;
            var res = await _financeClient.PostDebtPaymentAsync(new DebtPaymentInput
            {
                RequestId = Guid.NewGuid(),
                WorkingDate = workingDate,
                LenderId = selectedLenderId.Value,
                Kind = entryKind,
                Amount = amount,
                Method = method,
                CashLocationId = method == PaymentMethod.Cash ? cashLocationId : null,
                Notes = notes.Trim(),
                IsBackdate = txTime.HasValue,
                TransactionTime = txTime
            }).ToResultAsync();
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError(res.UserMessage());
                setSaving(false);
                return;
            }
            _essentials.HapticClick();
            if (_toaster is not null)
            {
                await _toaster.SuccessAsync($"{entryKind} recorded · {UiHelpers.Money(amount, currency)}");
            }
            CacheInvalidator.InvalidateMoney(_cache);
            setAmountText(string.Empty);
            setNotes(string.Empty);
            setBackdate(false);
            setSaving(false);
            await LoadAsync();
        }

        IReadOnlyList<DataGridColumn> BuildLenderColumns() =>
        [
            new()
            {
                Title = "#ID",
                PropertyName = nameof(LenderRow.Id),
                Width = new GridLength(66, GridUnitType.Absolute),
                ValueGetter = x => ((LenderRow)x).Id,
                TextFormatter = v => v is int id ? $"#{id}" : "—"
            },
            new()
            {
                Title = "Lender",
                PropertyName = nameof(LenderRow.Name),
                Width = new GridLength(1.6, GridUnitType.Star),
                Wrap = true,
                MaxLines = 3,
                ValueGetter = x => ((LenderRow)x).Name,
                CellStyle = x => x is LenderRow r && selectedLenderId == r.Id
                    ? new DataGridCellStyle { TextColor = BrandTheme.Primary, FontAttributes = FontAttributes.Bold }
                    : new DataGridCellStyle { TextColor = BrandTheme.TextPrimary, FontAttributes = FontAttributes.Bold }
            },
            new()
            {
                Title = "Phone",
                PropertyName = nameof(LenderRow.Phone),
                Width = new GridLength(130, GridUnitType.Absolute),
                NullText = "—",
                ValueGetter = x => ((LenderRow)x).Phone
            },
            new()
            {
                Title = "Opening",
                PropertyName = nameof(LenderRow.Opening),
                Width = new GridLength(116, GridUnitType.Absolute),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((LenderRow)x).Opening,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
            },
            new()
            {
                Title = "Balance",
                PropertyName = nameof(LenderRow.Balance),
                Width = new GridLength(122, GridUnitType.Absolute),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((LenderRow)x).Balance,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                CellStyle = x => x is LenderRow r
                    ? new DataGridCellStyle
                    {
                        TextColor = r.Balance > 0 ? BrandTheme.Danger : BrandTheme.Success,
                        FontAttributes = FontAttributes.Bold
                    }
                    : null
            }
        ];

        IReadOnlyList<DataGridColumn> BuildHistoryColumns() =>
        [
            new()
            {
                Title = "#ID",
                PropertyName = nameof(DebtHistoryRow.Id),
                Width = new GridLength(66, GridUnitType.Absolute),
                ValueGetter = x => ((DebtHistoryRow)x).Id,
                TextFormatter = v => v is int id ? $"#{id}" : "—"
            },
            new()
            {
                Title = "Date",
                PropertyName = nameof(DebtHistoryRow.Date),
                Width = new GridLength(110, GridUnitType.Absolute),
                ValueGetter = x => ((DebtHistoryRow)x).Date,
                TextFormatter = v => v is DateOnly d ? d.ToString("dd MMM yyyy", CultureInfo.InvariantCulture) : "—"
            },
            new()
            {
                Title = "Lender",
                PropertyName = nameof(DebtHistoryRow.Lender),
                Width = new GridLength(1.4, GridUnitType.Star),
                Wrap = true,
                MaxLines = 3,
                ValueGetter = x => ((DebtHistoryRow)x).Lender
            },
            new()
            {
                Title = "Type",
                PropertyName = nameof(DebtHistoryRow.Kind),
                Width = new GridLength(106, GridUnitType.Absolute),
                ValueGetter = x => ((DebtHistoryRow)x).IsVoided ? $"{((DebtHistoryRow)x).Kind} (Void)" : ((DebtHistoryRow)x).Kind.ToString()
            },
            new()
            {
                Title = "Method",
                PropertyName = nameof(DebtHistoryRow.Method),
                Width = new GridLength(102, GridUnitType.Absolute),
                NullText = "—",
                ValueGetter = x => ((DebtHistoryRow)x).Method?.ToString()
            },
            new()
            {
                Title = "Amount",
                PropertyName = nameof(DebtHistoryRow.Amount),
                Width = new GridLength(114, GridUnitType.Absolute),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((DebtHistoryRow)x).Amount,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                CellStyle = x => x is DebtHistoryRow r
                    ? new DataGridCellStyle
                    {
                        TextColor = r.IsVoided
                            ? BrandTheme.TextMuted
                            : (r.Kind == DebtEntryKind.Repayment ? BrandTheme.Success : BrandTheme.Warning),
                        FontAttributes = FontAttributes.Bold
                    }
                    : null
            },
            new()
            {
                Title = "Balance After",
                PropertyName = nameof(DebtHistoryRow.BalanceAfter),
                Width = new GridLength(120, GridUnitType.Absolute),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((DebtHistoryRow)x).BalanceAfter,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
            },
            new()
            {
                Title = "Notes",
                PropertyName = nameof(DebtHistoryRow.Notes),
                Width = new GridLength(1.4, GridUnitType.Star),
                Wrap = true,
                MaxLines = 3,
                NullText = "—",
                ValueGetter = x => string.IsNullOrWhiteSpace(((DebtHistoryRow)x).Notes) ? null : ((DebtHistoryRow)x).Notes
            }
        ];

        var lenders = debtPage?.Lenders ?? [];
        var lInfo = debtPage?.LenderPagination;
        var hInfo = debtPage?.HistoryPagination;
        var displayedHistory = allHistoryMode
            ? (debtPage?.History ?? [])
            : (debtPage?.DayEntries.Count > 0 || debtPage?.ViewDate == filterDate ? (debtPage?.DayEntries ?? debtPage?.History ?? []) : (debtPage?.History ?? []));
        var displayedBorrowed = allHistoryMode
            ? (debtPage?.BorrowedToday ?? 0m)
            : (debtPage is not null && (debtPage.DayBorrowed != 0m || debtPage.DayCount > 0) ? debtPage.DayBorrowed : debtPage?.BorrowedToday ?? 0m);
        var displayedRepaid = allHistoryMode
            ? (debtPage?.RepaidToday ?? 0m)
            : (debtPage is not null && (debtPage.DayRepaid != 0m || debtPage.DayCount > 0) ? debtPage.DayRepaid : debtPage?.RepaidToday ?? 0m);
        var lendersGridHeight = Math.Clamp(lenders.Count * 52 + 76, 180, 320);
        var historyGridHeight = Math.Clamp(displayedHistory.Count * 54 + 86, 240, 460);

        if (editingDebtId.HasValue)
        {
            return Grid("*", "*",
                new RecordEditModal()
                    .Kind("debt")
                    .RecordId(editingDebtId.Value)
                    .Tier(_tier)
                    .OnClose(() => setEditingDebtId(null))
                    .OnChanged(_result => _ = LoadAsync())
            ).Padding(pad).WithKey($"debt:admin-edit:{editingDebtId.Value}");
        }

        return ScrollView(
            VStack(12,
                // Header actions
                new ShinyFlexLayout([
                    Label("Lenders, Debts & Loans")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(17)
                        .FontAttributes(FontAttributes.Bold)
                        .VCenter(),
                    new ShinyButton()
                        .Text(showAddLender ? "Cancel" : "+ Add Lender")
                        .Type(ButtonType.Primary)
                        .Appearance(showAddLender ? ButtonAppearance.Outlined : ButtonAppearance.Tonal)
                        .HeightRequest(34)
                        .OnClicked(() => setShowAddLender(!showAddLender)),
                    new ShinyButton()
                        .Text(loading ? "Refreshing…" : "Refresh")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .IsBusy(loading)
                        .HeightRequest(34)
                        .OnClicked(() => _ = LoadAsync())
                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6),

                error is not null ? UiHelpers.ErrorBanner(error) : null,

                // KPI summary strip
                debtPage is not null
                    ? (compact
                        ? Grid("Auto,Auto", "*,*",
                            UiHelpers.KpiTile("Total Outstanding", UiHelpers.ShortMoney(debtPage.TotalOutstanding, currency), $"{lInfo?.Total ?? lenders.Count} lenders", BrandTheme.Danger, true).GridRow(0).GridColumnSpan(2),
                            UiHelpers.KpiTile(allHistoryMode ? "Borrowed Today" : "Borrowed", UiHelpers.ShortMoney(displayedBorrowed, currency), allHistoryMode ? "Today" : $"{(filterDate ?? debtPage.WorkingDate):MMM d}", BrandTheme.Warning, true).GridRow(1).GridColumn(0),
                            UiHelpers.KpiTile(allHistoryMode ? "Repaid Today" : "Repaid", UiHelpers.ShortMoney(displayedRepaid, currency), allHistoryMode ? "Today" : $"{(filterDate ?? debtPage.WorkingDate):MMM d}", BrandTheme.Success, true).GridRow(1).GridColumn(1)
                        ).RowSpacing(8).ColumnSpacing(8)
                        : Grid("Auto", "*,*,*",
                            UiHelpers.KpiTile("Total Outstanding", UiHelpers.ShortMoney(debtPage.TotalOutstanding, currency), $"{lInfo?.Total ?? lenders.Count} lenders", BrandTheme.Danger).GridColumn(0),
                            UiHelpers.KpiTile(allHistoryMode ? "Borrowed Today" : "Borrowed", UiHelpers.ShortMoney(displayedBorrowed, currency), allHistoryMode ? "New borrowings" : $"On {(filterDate ?? debtPage.WorkingDate):MMM d, yyyy}", BrandTheme.Warning).GridColumn(1),
                            UiHelpers.KpiTile(allHistoryMode ? "Repaid Today" : "Repaid", UiHelpers.ShortMoney(displayedRepaid, currency), allHistoryMode ? "Repayments posted" : $"On {(filterDate ?? debtPage.WorkingDate):MMM d, yyyy}", BrandTheme.Success).GridColumn(2)
                        ).ColumnSpacing(12))
                    : null,

                // Add Lender panel
                showAddLender
                    ? UiHelpers.Card(
                        VStack(8,
                            Label("Add New Lender").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                            Grid(compact ? "Auto,Auto,Auto" : "Auto", compact ? "*" : "*,*,*",
                                new ShinyTextEntry().Placeholder("Lender name *").Text(newLenderName).OnTextChanged((_, e) => setNewLenderName(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                                new ShinyTextEntry().Placeholder("Phone").Text(newLenderPhone).OnTextChanged((_, e) => setNewLenderPhone(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1),
                                new ShinyTextEntry().Placeholder("Opening balance").Text(newLenderOpening).Keyboard(Keyboard.Numeric).OnTextChanged((_, e) => setNewLenderOpening(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 2 : 0).GridColumn(compact ? 0 : 2)
                            ).ColumnSpacing(8).RowSpacing(8),
                            new ShinyButton()
                                .Text(saving ? "Saving…" : "Save Lender")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(saving)
                                .HeightRequest(38)
                                .HStart()
                                .OnClicked(AddLenderAsync)
                        ),
                        padding: 14)
                    : null,

                // Lenders directory table (#ID first, horizontal scroll, wrap on Lender name)
                UiHelpers.Card(
                    VStack(8,
                        Grid("Auto", "*,Auto",
                            Label($"Lenders Directory ({lInfo?.Total ?? lenders.Count})")
                                .TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold).VCenter().GridColumn(0),
                            lInfo is not null && lInfo.Pages > 1
                                ? HStack(6,
                                    new ShinyButton().Text("Prev").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(30).IsEnabled(lenderPage > 1).OnClicked(() => setLenderPage(Math.Max(1, lenderPage - 1))),
                                    Label($"{lInfo.Number}/{lInfo.Pages}").TextColor(BrandTheme.TextMuted).FontSize(11).VCenter(),
                                    new ShinyButton().Text("Next").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(30).IsEnabled(lenderPage < lInfo.Pages).OnClicked(() => setLenderPage(lenderPage + 1))
                                ).GridColumn(1)
                                : null
                        ),
                        new ShinyDataGrid<LenderRow>()
                            .ItemsSource(lenders)
                            .Columns($"lenders:{currency}:{BrandTheme.IsDark}:{selectedLenderId}", BuildLenderColumns)
                            .ServerPaginated()
                            .HorizontalScroll(true)
                            .SelectionMode(DataGridSelectionMode.Single)
                            .Striped(true)
                            .Bordered(true)
                            .Dense(compact)
                            .HeightRequest(lendersGridHeight)
                            .IsLoading(loading)
                            .EmptyText("No lenders yet. Add a lender above to start tracking loans.")
                            .OnItemSelected(row =>
                            {
                                if (row is not null)
                                {
                                    setSelectedLenderId(row.Id);
                                    setHistoryPage(1);
                                }
                            })
                    ),
                    padding: 14),

                // Borrow / Repay form using unified LenderPicker & LocationPicker + admin backdate
                debtPage?.CanPost == true
                    ? UiHelpers.Card(
                        VStack(10,
                            Label("Record Borrowing / Repayment")
                                .TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),

                            new ShinyFlexLayout([
                                UiHelpers.Chip("Borrowing", entryKind == DebtEntryKind.Borrowing, () => setEntryKind(DebtEntryKind.Borrowing)),
                                UiHelpers.Chip("Repayment", entryKind == DebtEntryKind.Repayment, () => setEntryKind(DebtEntryKind.Repayment))
                            ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                            new LenderPicker()
                                .Label("Lender")
                                .Items(lenders)
                                .SelectedId(selectedLenderId)
                                .Currency(currency)
                                .Placeholder("Select lender…")
                                .OnSelectedId(id =>
                                {
                                    setSelectedLenderId(id);
                                    setHistoryPage(1);
                                }),

                            Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "1*,1.6*",
                                new ShinyTextEntry()
                                    .Placeholder("Amount")
                                    .Text(amountText)
                                    .Keyboard(Keyboard.Numeric)
                                    .OnTextChanged((_, e) => setAmountText(e.NewTextValue ?? string.Empty))
                                    .HeightRequest(40)
                                    .GridRow(0)
                                    .GridColumn(0),
                                new ShinyTextEntry()
                                    .Placeholder("Notes (optional)")
                                    .Text(notes)
                                    .OnTextChanged((_, e) => setNotes(e.NewTextValue ?? string.Empty))
                                    .HeightRequest(40)
                                    .GridRow(compact ? 1 : 0)
                                    .GridColumn(compact ? 0 : 1)
                            ).ColumnSpacing(8).RowSpacing(8),

                            new ShinyFlexLayout([
                                UiHelpers.Chip("Cash", method == PaymentMethod.Cash, () => setMethod(PaymentMethod.Cash)),
                                UiHelpers.Chip("Bank", method == PaymentMethod.BankTransfer, () => setMethod(PaymentMethod.BankTransfer)),
                                UiHelpers.Chip("Mobile Wallet", method == PaymentMethod.MobileWallet, () => setMethod(PaymentMethod.MobileWallet))
                            ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                            method == PaymentMethod.Cash && debtPage.Locations.Count > 0
                                ? new LocationPicker()
                                    .Label("Cash Location")
                                    .DebtLocations(debtPage.Locations)
                                    .SelectedId(cashLocationId)
                                    .Placeholder("Select cash location…")
                                    .OnSelectedId(setCashLocationId)
                                : null,

                            isAdmin
                                ? new ShinyFlexLayout([
                                    UiHelpers.Chip(backdate ? "Backdate ON" : "Backdate", backdate, () => setBackdate(!backdate)),
                                    backdate
                                        ? new AppDatePicker()
                                            .DateTimeValue(backdateDateTime ?? DateTime.Now)
                                            .IncludeTime(true)
                                            .Compact(true)
                                            .Placeholder("Select date & time…")
                                            .OnDateTimeChanged(setBackdateDateTime)
                                            .WidthRequest(210)
                                        : null
                                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6)
                                : null,

                            new ShinyButton()
                                .Text(saving ? "Posting…" : $"Post {entryKind}")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(saving)
                                .IsEnabled(selectedLenderId.HasValue && !saving)
                                .HeightRequest(40)
                                .HStart()
                                .OnClicked(PostEntryAsync)
                        ),
                        padding: 14)
                    : null,

                // History filter bar: Working day / All history toggle + AppDatePicker
                UiHelpers.Card(
                    VStack(8,
                        new ShinyFlexLayout([
                            Label("Debt Activity").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold).VCenter(),
                            UiHelpers.Chip("Current working day", !allHistoryMode, () =>
                            {
                                var wd = debtPage?.WorkingDate ?? today;
                                setAllHistoryMode(false);
                                setFilterDate(wd);
                                setHistoryPage(1);
                                _ = LoadAsync(overrideDate: wd, useExplicitDate: true, overrideAllHistory: false);
                            }),
                            UiHelpers.Chip("All history", allHistoryMode, () =>
                            {
                                setAllHistoryMode(true);
                                setHistoryPage(1);
                                _ = LoadAsync(overrideDate: null, useExplicitDate: true, overrideAllHistory: true);
                            }),
                            !allHistoryMode
                                ? new AppDatePicker()
                                    .Value(filterDate ?? debtPage?.WorkingDate ?? today)
                                    .Compact(true)
                                    .Placeholder("Select date…")
                                    .OnChanged(d =>
                                    {
                                        var next = d ?? debtPage?.WorkingDate ?? today;
                                        setFilterDate(next);
                                        setHistoryPage(1);
                                        _ = LoadAsync(overrideDate: next, useExplicitDate: true, overrideAllHistory: false);
                                    })
                                    .WidthRequest(175)
                                : null
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6),

                        isAdmin && (selectedHistoryRow is not null || displayedHistory.FirstOrDefault() is not null)
                            ? Grid("Auto", "*,Auto",
                                VStack(1,
                                    Label(selectedHistoryRow is { } sr
                                            ? $"Selected: #{sr.Id} · {sr.Lender} · {sr.Kind} · {UiHelpers.Money(sr.Amount, currency)}"
                                            : $"Select a row above or edit latest entry (#{displayedHistory[0].Id})")
                                        .TextColor(BrandTheme.TextSecondary).FontSize(12),
                                    selectedHistoryRow is { IsVoided: true }
                                        ? new PillView().Text("VOIDED").Type(PillType.Critical).FontSize(10).HStart()
                                        : null
                                ).VCenter().GridColumn(0),
                                new ShinyButton()
                                    .Text("Edit / Void Record")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(34)
                                    .OnClicked(() =>
                                    {
                                        var targetId = selectedHistoryRow?.Id ?? displayedHistory[0].Id;
                                        setEditingDebtId(targetId);
                                    })
                                    .GridColumn(1)
                            )
                            : null,

                        new ShinyDataGrid<DebtHistoryRow>()
                            .ItemsSource(displayedHistory)
                            .Columns($"debts:{currency}:{BrandTheme.IsDark}:{allHistoryMode}", BuildHistoryColumns)
                            .ServerPaginated()
                            .HorizontalScroll(true)
                            .SelectionMode(DataGridSelectionMode.Single)
                            .Striped(true)
                            .Bordered(true)
                            .Dense(compact)
                            .HeightRequest(historyGridHeight)
                            .IsLoading(loading)
                            .EmptyText(allHistoryMode ? "No debt transactions found" : "No debt transactions on this date")
                            .OnItemSelected(setSelectedHistoryRow),

                        allHistoryMode && hInfo is not null && hInfo.Pages > 1
                            ? HStack(8,
                                new ShinyButton().Text("← Prev").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).IsEnabled(historyPage > 1).OnClicked(() => setHistoryPage(Math.Max(1, historyPage - 1))),
                                Label($"History page {hInfo.Number} of {hInfo.Pages} ({hInfo.Total} total)").TextColor(BrandTheme.TextSecondary).FontSize(12).VCenter(),
                                new ShinyButton().Text("Next →").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).IsEnabled(historyPage < hInfo.Pages).OnClicked(() => setHistoryPage(historyPage + 1))
                            ).HCenter()
                            : BoxView().HeightRequest(0)
                    ),
                    padding: 14)
            ).Padding(pad)
        );
    }
}
