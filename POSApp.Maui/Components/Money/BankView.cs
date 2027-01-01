using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
using Microsoft.Maui;
using Microsoft.Maui.Layouts;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Dialogs;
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

public sealed partial class BankView : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IFinanceBookClient _financeClient;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] IDialogService? _dialogs;
    [Inject] IToaster? _toaster;

    private LayoutTier _tier = LayoutTier.Desktop;

    public BankView Tier(LayoutTier tier)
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

        var (mode, setMode) = UseState("transfer");
        var (bankPage, setBankPage) = UseState<BankPage?>(_cache.Get<BankPage>("money:bank"));
        var (loading, setLoading) = UseState(false);
        var (saving, setSaving) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var (transferAction, setTransferAction) = UseState("deposit");
        var (ownerAction, setOwnerAction) = UseState("contribution");
        var (adjustAction, setAdjustAction) = UseState("adjustment");
        var (amountText, setAmountText) = UseState(string.Empty);
        var (dateText, setDateText) = UseState(today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var (notes, setNotes) = UseState(string.Empty);

        var loadCtsRef = UseRef<CancellationTokenSource?>(null);

        async Task LoadAsync()
        {
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);
            setLoading(true);
            setError(null);
            var res = await _financeClient.GetBankAsync(CancellationToken.None).ToResultAsync(ct);
            if (!ct.IsCancellationRequested)
            {
                if (res.IsFailure)
                {
                    if (!res.IsCanceled())
                    {
                        var prefix = res.TryGetError(out var f) && f is BetterErrors.UnavailableError
                            ? "Unable to load bank account. "
                            : string.Empty;
                        setError($"{prefix}{res.UserMessage()}");
                    }
                }
                else if (res.TryGetOk(out var data) && data is not null)
                {
                    _cache.Set("money:bank", data);
                    setBankPage(data);
                }
                setLoading(false);
            }
            RequestCancellation.ReleaseOwned(loadCtsRef, cts);
        }

        UseEffect(() =>
        {
            _ = LoadAsync();
            return () =>
            {
                RequestCancellation.CancelSlot(loadCtsRef);
            };
        }, []);

        async Task SubmitAsync()
        {
            if (saving) return;
            var action = mode switch
            {
                "transfer" => transferAction,
                "owner" => ownerAction,
                _ => adjustAction
            };
            if (!decimal.TryParse(amountText, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount)
                || (action == "adjustment" ? amount == 0 : amount <= 0))
            {
                setError(action == "adjustment"
                    ? "Enter a non-zero adjustment amount (use negative to decrease)."
                    : "Enter an amount greater than 0.");
                return;
            }
            if (!DateOnly.TryParseExact(dateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                setError("Enter a valid date in YYYY-MM-DD format.");
                return;
            }
            if (action == "adjustment" && string.IsNullOrWhiteSpace(notes))
            {
                setError("Add a reason note for direct bank adjustments.");
                return;
            }

            if (_dialogs is not null)
            {
                var actionTitle = action switch
                {
                    "deposit" => "Cash → Bank Deposit",
                    "withdraw" => "Bank → Cash Withdrawal",
                    "contribution" => "Owner Contribution",
                    "owner-withdrawal" => "Owner Draw",
                    "opening" => "Opening Bank Balance",
                    _ => "Bank Adjustment"
                };
                var ok = await _dialogs.Confirm(
                    $"Confirm {actionTitle}",
                    $"Post {actionTitle} of {UiHelpers.Money(amount, currency)} on {date:MMM d, yyyy}?",
                    "Confirm",
                    "Cancel");
                if (!ok) return;
            }

            setSaving(true);
            setError(null);
            var res = await _financeClient.SaveBankAsync(new BankInput
            {
                RequestId = Guid.NewGuid(),
                Action = action,
                Amount = amount,
                Date = date,
                Notes = notes.Trim()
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
                var label = action switch
                {
                    "deposit" => "Deposited cash into bank",
                    "withdraw" => "Withdrew bank funds to cash",
                    "contribution" => "Owner contribution recorded",
                    "owner-withdrawal" => "Owner draw recorded",
                    "opening" => "Opening balance saved",
                    _ => "Bank adjustment recorded"
                };
                await _toaster.SuccessAsync($"{label} · {UiHelpers.Money(amount, currency)}");
            }
            CacheInvalidator.InvalidateMoney(_cache);
            setAmountText(string.Empty);
            setNotes(string.Empty);
            setSaving(false);
            await LoadAsync();
        }

        IReadOnlyList<DataGridColumn> BuildColumns()
        {
            var cols = new List<DataGridColumn>
            {
                new()
                {
                    Title = "Date",
                    PropertyName = nameof(BankRow.Date),
                    Width = new GridLength(compact ? 0.9 : 1.0, GridUnitType.Star),
                    ValueGetter = x => ((BankRow)x).Date,
                    TextFormatter = v => v is DateOnly d ? d.ToString(compact ? "MMM d" : "MMM d, yyyy") : "—"
                },
                new()
                {
                    Title = "Kind",
                    PropertyName = nameof(BankRow.Kind),
                    Width = new GridLength(1.3, GridUnitType.Star),
                    ValueGetter = x => ((BankRow)x).Kind
                }
            };
            if (!compact)
            {
                cols.Add(new()
                {
                    Title = "Method",
                    PropertyName = nameof(BankRow.Method),
                    Width = new GridLength(0.9, GridUnitType.Star),
                    ValueGetter = x => ((BankRow)x).Method.ToString()
                });
            }
            cols.Add(new()
            {
                Title = "Amount",
                PropertyName = nameof(BankRow.Amount),
                Width = new GridLength(1.0, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((BankRow)x).Amount,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                CellStyle = x => x is BankRow r
                    ? new DataGridCellStyle
                    {
                        TextColor = r.Amount >= 0 ? BrandTheme.Success : BrandTheme.Danger,
                        FontAttributes = FontAttributes.Bold
                    }
                    : null
            });
            cols.Add(new()
            {
                Title = compact ? "Balance" : "Balance After",
                PropertyName = nameof(BankRow.BalanceAfter),
                Width = new GridLength(1.05, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((BankRow)x).BalanceAfter,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
            });
            if (!compact)
            {
                cols.Add(new()
                {
                    Title = "Notes",
                    PropertyName = nameof(BankRow.Notes),
                    Width = new GridLength(1.4, GridUnitType.Star),
                    NullText = "—",
                    ValueGetter = x => string.IsNullOrWhiteSpace(((BankRow)x).Notes) ? null : ((BankRow)x).Notes
                });
            }
            return cols;
        }

        VisualNode formCard = UiHelpers.Card(
            VStack(10,
                new ShinyFlexLayout([
                    UiHelpers.Chip("Cash ↔ Bank Transfer", mode == "transfer", () => { setMode("transfer"); setError(null); }),
                    UiHelpers.Chip("Owner Equity", mode == "owner", () => { setMode("owner"); setError(null); }),
                    UiHelpers.Chip("Direct Adjustment", mode == "adjust", () => { setMode("adjust"); setError(null); })
                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                (mode switch
                {
                    "transfer" => new ShinyFlexLayout([
                        UiHelpers.Chip("Cash → Bank (Deposit)", transferAction == "deposit", () => setTransferAction("deposit")),
                        UiHelpers.Chip("Bank → Cash (Withdraw)", transferAction == "withdraw", () => setTransferAction("withdraw"))
                    ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),
                    "owner" => new ShinyFlexLayout([
                        UiHelpers.Chip("Owner Contribution (+)", ownerAction == "contribution", () => setOwnerAction("contribution")),
                        UiHelpers.Chip("Owner Draw (−)", ownerAction == "owner-withdrawal", () => setOwnerAction("owner-withdrawal"))
                    ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),
                    _ => new ShinyFlexLayout([
                        UiHelpers.Chip("Adjustment (+ / -)", adjustAction == "adjustment", () => setAdjustAction("adjustment")),
                        UiHelpers.Chip("Opening Balance", adjustAction == "opening", () => setAdjustAction("opening"))
                    ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
                }).WithKey($"bank:mode:{mode}"),

                Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "*,*",
                    new ShinyTextEntry()
                        .Placeholder(mode == "adjust" && adjustAction == "adjustment" ? "Amount (+ add / - deduct)" : "Amount")
                        .Text(amountText)
                        .OnTextChanged((_, e) => setAmountText(e.NewTextValue ?? string.Empty))
                        .HeightRequest(42)
                        .GridRow(0)
                        .GridColumn(0),
                    new ShinyTextEntry()
                        .Placeholder("Date (YYYY-MM-DD)")
                        .Text(dateText)
                        .OnTextChanged((_, e) => setDateText(e.NewTextValue ?? string.Empty))
                        .HeightRequest(42)
                        .GridRow(compact ? 1 : 0)
                        .GridColumn(compact ? 0 : 1)
                ).ColumnSpacing(8).RowSpacing(8),

                new ShinyTextEntry()
                    .Placeholder(mode == "adjust" && adjustAction == "adjustment" ? "Reason for adjustment (required)" : "Notes / reference (optional)")
                    .Text(notes)
                    .OnTextChanged((_, e) => setNotes(e.NewTextValue ?? string.Empty))
                    .HeightRequest(42),

                new ShinyButton()
                    .Text(saving ? "Saving…" : mode switch
                    {
                        "transfer" => transferAction == "deposit" ? "Post Deposit" : "Post Withdrawal",
                        "owner" => ownerAction == "contribution" ? "Post Owner Contribution" : "Post Owner Draw",
                        _ => adjustAction == "opening" ? "Save Opening Balance" : "Post Adjustment"
                    })
                    .Type(ButtonType.Primary)
                    .Appearance(ButtonAppearance.Filled)
                    .IsBusy(saving)
                    .IsEnabled(!saving)
                    .HeightRequest(42)
                    .OnClicked(SubmitAsync)
            ),
            padding: 16);

        return Grid("Auto,Auto,Auto,*", "*",
            Grid("Auto", "*,Auto",
                Label("Bank Account & Transfers")
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(16)
                    .FontAttributes(FontAttributes.Bold)
                    .VCenter()
                    .GridColumn(0),
                new ShinyButton()
                    .Text(loading ? "Refreshing…" : "Refresh")
                    .Type(ButtonType.Secondary)
                    .Appearance(ButtonAppearance.Outlined)
                    .IsBusy(loading)
                    .HeightRequest(36)
                    .OnClicked(LoadAsync)
                    .GridColumn(1)
            ).GridRow(0),

            VStack(10,
                error is not null ? UiHelpers.ErrorBanner(error) : null,
                bankPage is not null
                    ? (compact
                        ? Grid("Auto,Auto", "*,*",
                            UiHelpers.KpiTile("Current Balance", UiHelpers.ShortMoney(bankPage.Balance, currency), "Live bank balance", BrandTheme.Success, true).GridRow(0).GridColumn(0),
                            UiHelpers.KpiTile("Month Opening", UiHelpers.ShortMoney(bankPage.MonthOpening, currency), bankPage.MonthDate?.ToString("MMM yyyy") ?? "Current month", BrandTheme.Info, true).GridRow(0).GridColumn(1),
                            UiHelpers.KpiTile("Initial Opening", UiHelpers.ShortMoney(bankPage.Opening, currency), bankPage.OpeningDate?.ToString("MMM d, yyyy") ?? "Not set", BrandTheme.Primary, true).GridRow(1).GridColumnSpan(2)
                        ).RowSpacing(8).ColumnSpacing(8)
                        : Grid("Auto", "*,*,*",
                            UiHelpers.KpiTile("Current Bank Balance", UiHelpers.ShortMoney(bankPage.Balance, currency), "Live ledger balance", BrandTheme.Success).GridColumn(0),
                            UiHelpers.KpiTile("Month Opening", UiHelpers.ShortMoney(bankPage.MonthOpening, currency), bankPage.MonthDate?.ToString("MMM yyyy") ?? "Current month", BrandTheme.Info).GridColumn(1),
                            UiHelpers.KpiTile("Initial Opening", UiHelpers.ShortMoney(bankPage.Opening, currency), bankPage.OpeningDate?.ToString("MMM d, yyyy") ?? "Not set", BrandTheme.Primary).GridColumn(2)
                        ).ColumnSpacing(12))
                    : null
            ).GridRow(1),

            formCard.GridRow(2),

            new ShinyDataGrid<BankRow>()
                .ItemsSource(bankPage?.History ?? [])
                .Columns($"bank:{compact}:{currency}:{BrandTheme.IsDark}", BuildColumns)
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Menu)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(compact)
                .IsLoading(loading)
                .EmptyText("No bank transactions recorded yet")
                .GridRow(3)
        )
        .RowSpacing(10)
        .Padding(pad);
    }
}
