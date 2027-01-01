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
using DataGridFilterMode = Shiny.Maui.Controls.DataGrid.DataGridFilterMode;
using DataGridSelectionMode = Shiny.Maui.Controls.DataGrid.DataGridSelectionMode;
using DataGridSortMode = Shiny.Maui.Controls.DataGrid.DataGridSortMode;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;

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

        var (debtPage, setDebtPage) = UseState<DebtPage?>(_cache.Get<DebtPage>("money:debts"));
        var (lenderPage, setLenderPage) = UseState(1);
        var (historyPage, setHistoryPage) = UseState(1);
        var (selectedLenderId, setSelectedLenderId) = UseState<int?>(null);
        var (loading, setLoading) = UseState(false);
        var (saving, setSaving) = UseState(false);
        var (editingDebtId, setEditingDebtId) = UseState<int?>(null);
        var (error, setError) = UseState<string?>(null);
        var canManageUsers = _session.CurrentSession?.HasPermission("ManageUsers") == true;

        var (showAddLender, setShowAddLender) = UseState(false);
        var (newLenderName, setNewLenderName) = UseState(string.Empty);
        var (newLenderPhone, setNewLenderPhone) = UseState(string.Empty);
        var (newLenderOpening, setNewLenderOpening) = UseState("0");

        var (entryKind, setEntryKind) = UseState(DebtEntryKind.Borrowing);
        var (amountText, setAmountText) = UseState(string.Empty);
        var (method, setMethod) = UseState(PaymentMethod.Cash);
        var (cashLocationId, setCashLocationId) = UseState<int?>(null);
        var (notes, setNotes) = UseState(string.Empty);

        var loadCtsRef = UseRef<CancellationTokenSource?>(null);

        async Task LoadAsync()
        {
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);
            setLoading(true);
            setError(null);
            try
            {
                var res = await _financeClient.GetDebtsAsync(
                    lenderId: selectedLenderId,
                    page: lenderPage,
                    pageSize: 25,
                    historyPage: historyPage,
                    ct: CancellationToken.None);
                if (ct.IsCancellationRequested) return;
                _cache.Set("money:debts", res);
                setDebtPage(res);
                if (!cashLocationId.HasValue && res.Locations.FirstOrDefault() is { } loc)
                {
                    setCashLocationId(loc.Id);
                }
                if (!selectedLenderId.HasValue && res.Lenders.FirstOrDefault() is { } firstLender)
                {
                    setSelectedLenderId(firstLender.Id);
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (InventoryRequestException ex)
            {
                if (!ct.IsCancellationRequested) setError(ex.Message);
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) setError($"Unable to load debts & loans. {ex.Message}");
            }
            finally
            {
                if (!ct.IsCancellationRequested) setLoading(false);
                RequestCancellation.ReleaseOwned(loadCtsRef, cts);
            }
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
        }, [lenderPage, historyPage, selectedLenderId]);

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
            try
            {
                var id = await _financeClient.AddLenderAsync(new LenderInput
                {
                    RequestId = Guid.NewGuid(),
                    WorkingDate = debtPage.WorkingDate,
                    Name = name,
                    Phone = string.IsNullOrWhiteSpace(newLenderPhone) ? null : newLenderPhone.Trim(),
                    OpeningBalance = opening
                });
                _essentials.HapticClick();
                if (_toaster is not null) await _toaster.SuccessAsync($"Lender \"{name}\" added.");
                CacheInvalidator.InvalidateMoney(_cache);
                setNewLenderName(string.Empty);
                setNewLenderPhone(string.Empty);
                setNewLenderOpening("0");
                setShowAddLender(false);
                setSelectedLenderId(id);
                await LoadAsync();
            }
            catch (Exception ex)
            {
                setError(ex.Message);
            }
            finally
            {
                setSaving(false);
            }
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
            setSaving(true);
            setError(null);
            try
            {
                await _financeClient.PostDebtPaymentAsync(new DebtPaymentInput
                {
                    RequestId = Guid.NewGuid(),
                    WorkingDate = debtPage.WorkingDate,
                    LenderId = selectedLenderId.Value,
                    Kind = entryKind,
                    Amount = amount,
                    Method = method,
                    CashLocationId = method == PaymentMethod.Cash ? cashLocationId : null,
                    Notes = notes.Trim()
                });
                _essentials.HapticClick();
                if (_toaster is not null)
                {
                    await _toaster.SuccessAsync($"{entryKind} recorded · {UiHelpers.Money(amount, currency)}");
                }
                CacheInvalidator.InvalidateMoney(_cache);
                setAmountText(string.Empty);
                setNotes(string.Empty);
                await LoadAsync();
            }
            catch (Exception ex)
            {
                setError(ex.Message);
            }
            finally
            {
                setSaving(false);
            }
        }

        IReadOnlyList<DataGridColumn> BuildHistoryColumns() =>
        [
            new()
            {
                Title = "Date",
                PropertyName = nameof(DebtHistoryRow.Date),
                Width = new GridLength(0.95, GridUnitType.Star),
                ValueGetter = x => ((DebtHistoryRow)x).Date,
                TextFormatter = v => v is DateOnly d ? d.ToString("MMM d, yyyy") : "—"
            },
            new()
            {
                Title = "Lender",
                PropertyName = nameof(DebtHistoryRow.Lender),
                Width = new GridLength(1.4, GridUnitType.Star),
                ValueGetter = x => ((DebtHistoryRow)x).Lender
            },
            new()
            {
                Title = "Type",
                PropertyName = nameof(DebtHistoryRow.Kind),
                Width = new GridLength(0.95, GridUnitType.Star),
                ValueGetter = x => ((DebtHistoryRow)x).Kind.ToString()
            },
            new()
            {
                Title = "Amount",
                PropertyName = nameof(DebtHistoryRow.Amount),
                Width = new GridLength(1.0, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((DebtHistoryRow)x).Amount,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                CellStyle = x => x is DebtHistoryRow r
                    ? new DataGridCellStyle
                    {
                        TextColor = r.Kind == DebtEntryKind.Repayment ? BrandTheme.Success : BrandTheme.Warning,
                        FontAttributes = FontAttributes.Bold
                    }
                    : null
            },
            new()
            {
                Title = "Balance After",
                PropertyName = nameof(DebtHistoryRow.BalanceAfter),
                Width = new GridLength(1.05, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((DebtHistoryRow)x).BalanceAfter,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
            },
            new()
            {
                Title = "Notes",
                PropertyName = nameof(DebtHistoryRow.Notes),
                Width = new GridLength(1.3, GridUnitType.Star),
                NullText = "—",
                ValueGetter = x => string.IsNullOrWhiteSpace(((DebtHistoryRow)x).Notes) ? null : ((DebtHistoryRow)x).Notes
            }
        ];

        var lenders = debtPage?.Lenders ?? [];
        var lInfo = debtPage?.LenderPagination;
        var hInfo = debtPage?.HistoryPagination;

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

        return Grid("Auto,Auto,Auto,*,Auto", "*",
            Grid("Auto", "*,Auto,Auto,Auto",
                Label("Debts & Loans")
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(16)
                    .FontAttributes(FontAttributes.Bold)
                    .VCenter()
                    .GridColumn(0),
                new ShinyButton()
                    .Text(showAddLender ? "Cancel" : "+ Add Lender")
                    .Type(ButtonType.Primary)
                    .Appearance(showAddLender ? ButtonAppearance.Outlined : ButtonAppearance.Tonal)
                    .HeightRequest(34)
                    .Margin(0, 0, 8, 0)
                    .OnClicked(() => setShowAddLender(!showAddLender))
                    .GridColumn(1),
                new ShinyButton()
                    .Text(loading ? "Refreshing…" : "Refresh")
                    .Type(ButtonType.Secondary)
                    .Appearance(ButtonAppearance.Outlined)
                    .IsBusy(loading)
                    .HeightRequest(34)
                    .OnClicked(LoadAsync)
                    .GridColumn(2),
                canManageUsers && debtPage?.History.FirstOrDefault() is { } latestDebt
                    ? new ShinyButton()
                        .Text("Edit / Void Record")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Tonal)
                        .HeightRequest(34)
                        .Margin(8, 0, 0, 0)
                        .OnClicked(() => setEditingDebtId(latestDebt.Id))
                        .GridColumn(3)
                    : null
            ).GridRow(0),

            VStack(10,
                error is not null ? UiHelpers.ErrorBanner(error) : null,

                debtPage is not null
                    ? (compact
                        ? Grid("Auto,Auto", "*,*",
                            UiHelpers.KpiTile("Total Debt", UiHelpers.ShortMoney(debtPage.TotalOutstanding, currency), $"{lenders.Count} lenders", BrandTheme.Danger, true).GridRow(0).GridColumnSpan(2),
                            UiHelpers.KpiTile("Borrowed Today", UiHelpers.ShortMoney(debtPage.BorrowedToday, currency), "New loans", BrandTheme.Warning, true).GridRow(1).GridColumn(0),
                            UiHelpers.KpiTile("Repaid Today", UiHelpers.ShortMoney(debtPage.RepaidToday, currency), "Repayments", BrandTheme.Success, true).GridRow(1).GridColumn(1)
                        ).RowSpacing(8).ColumnSpacing(8)
                        : Grid("Auto", "*,*,*",
                            UiHelpers.KpiTile("Total Outstanding", UiHelpers.ShortMoney(debtPage.TotalOutstanding, currency), $"{lInfo?.Total ?? lenders.Count} lenders", BrandTheme.Danger).GridColumn(0),
                            UiHelpers.KpiTile("Borrowed Today", UiHelpers.ShortMoney(debtPage.BorrowedToday, currency), "New borrowings", BrandTheme.Warning).GridColumn(1),
                            UiHelpers.KpiTile("Repaid Today", UiHelpers.ShortMoney(debtPage.RepaidToday, currency), "Repayments posted", BrandTheme.Success).GridColumn(2)
                        ).ColumnSpacing(12))
                    : null,

                showAddLender
                    ? UiHelpers.Card(
                        VStack(8,
                            Label("Add Lender").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                            Grid(compact ? "Auto,Auto,Auto" : "Auto", compact ? "*" : "*,*,*",
                                new ShinyTextEntry().Placeholder("Lender name *").Text(newLenderName).OnTextChanged((_, e) => setNewLenderName(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                                new ShinyTextEntry().Placeholder("Phone").Text(newLenderPhone).OnTextChanged((_, e) => setNewLenderPhone(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1),
                                new ShinyTextEntry().Placeholder("Opening balance").Text(newLenderOpening).OnTextChanged((_, e) => setNewLenderOpening(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 2 : 0).GridColumn(compact ? 0 : 2)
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
                        padding: 12)
                    : null
            ).GridRow(1),

            // Lender directory chips + entry form
            UiHelpers.Card(
                VStack(10,
                    Grid("Auto", "*,Auto",
                        Label($"Lenders ({lInfo?.Total ?? lenders.Count})")
                            .TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold).VCenter().GridColumn(0),
                        lInfo is not null && lInfo.Pages > 1
                            ? HStack(6,
                                new ShinyButton().Text("Prev").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(30).IsEnabled(lenderPage > 1).OnClicked(() => setLenderPage(Math.Max(1, lenderPage - 1))),
                                Label($"{lInfo.Number}/{lInfo.Pages}").TextColor(BrandTheme.TextMuted).FontSize(11).VCenter(),
                                new ShinyButton().Text("Next").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(30).IsEnabled(lenderPage < lInfo.Pages).OnClicked(() => setLenderPage(lenderPage + 1))
                            ).GridColumn(1)
                            : null
                    ),

                    lenders.Count == 0
                        ? Label("No lenders yet. Add a lender above to start tracking loans.").TextColor(BrandTheme.TextMuted).FontSize(12)
                        : new ShinyFlexLayout(
                            lenders.Select(l => (VisualNode)UiHelpers.Chip(
                                $"{l.Name} · {UiHelpers.ShortMoney(l.Balance, currency)}",
                                selectedLenderId == l.Id,
                                () => { setSelectedLenderId(l.Id); setHistoryPage(1); })).ToArray()
                        ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                    debtPage?.CanPost == true
                        ? VStack(8,
                            BoxView().HeightRequest(1).Color(BrandTheme.CardBorder).HFill(),
                            new ShinyFlexLayout([
                                UiHelpers.Chip("Borrowing", entryKind == DebtEntryKind.Borrowing, () => setEntryKind(DebtEntryKind.Borrowing)),
                                UiHelpers.Chip("Repayment", entryKind == DebtEntryKind.Repayment, () => setEntryKind(DebtEntryKind.Repayment))
                            ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),
                            Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "1*,1.6*",
                                new ShinyTextEntry()
                                    .Placeholder("Amount")
                                    .Text(amountText)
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
                            method == PaymentMethod.Cash && debtPage.Locations.Count > 1
                                ? new ShinyFlexLayout(
                                    debtPage.Locations.Select(loc => (VisualNode)UiHelpers.Chip(
                                        loc.Name,
                                        cashLocationId == loc.Id,
                                        () => setCashLocationId(loc.Id))).ToArray()
                                ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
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
                        )
                        : null
                ),
                padding: 14
            ).GridRow(2),

            new ShinyDataGrid<DebtHistoryRow>()
                .ItemsSource(debtPage?.History ?? [])
                .Columns($"debts:{currency}:{BrandTheme.IsDark}", BuildHistoryColumns)
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Menu)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(compact)
                .IsLoading(loading)
                .EmptyText("No debt transactions found")
                .GridRow(3),

            hInfo is not null && hInfo.Pages > 1
                ? HStack(8,
                    new ShinyButton().Text("← Prev").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).IsEnabled(historyPage > 1).OnClicked(() => setHistoryPage(Math.Max(1, historyPage - 1))),
                    Label($"History page {hInfo.Number} of {hInfo.Pages} ({hInfo.Total} total)").TextColor(BrandTheme.TextSecondary).FontSize(12).VCenter(),
                    new ShinyButton().Text("Next →").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).IsEnabled(historyPage < hInfo.Pages).OnClicked(() => setHistoryPage(historyPage + 1))
                ).HCenter().GridRow(4)
                : BoxView().HeightRequest(0).GridRow(4)
        )
        .RowSpacing(10)
        .Padding(pad);
    }
}
