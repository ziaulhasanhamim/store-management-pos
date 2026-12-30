using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Layouts;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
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

public sealed class BankView : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;

    public BankView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var financeClient = Component.Services.GetRequiredService<IFinanceBookClient>();
        var cache = Component.Services.GetRequiredService<AppDataCache>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var compact = _tier == LayoutTier.Phone;
        var pad = new Thickness(compact ? 14 : 20);
        var today = DateOnly.FromDateTime(DateTime.Today);

        var (mode, setMode) = UseState("transfer");
        var (bankPage, setBankPage) = UseState<BankPage?>(cache.Get<BankPage>("money:bank"));
        var (loading, setLoading) = UseState(false);
        var (saving, setSaving) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var (transferAction, setTransferAction) = UseState("deposit");
        var (adjustAction, setAdjustAction) = UseState("adjustment");
        var (amountText, setAmountText) = UseState(string.Empty);
        var (dateText, setDateText) = UseState(today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var (notes, setNotes) = UseState(string.Empty);

        var mountedRef = UseRef(true);
        var loadCtsRef = UseRef<CancellationTokenSource?>(null);

        void SafeSet(Action update)
        {
            if (!mountedRef.Current) return;
            UiHelpers.OnMainThread(() =>
            {
                if (mountedRef.Current) update();
            });
        }

        async Task LoadAsync()
        {
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);
            SafeSet(() =>
            {
                setLoading(true);
                setError(null);
            });
            try
            {
                var res = await financeClient.GetBankAsync(CancellationToken.None);
                if (ct.IsCancellationRequested) return;
                cache.Set("money:bank", res);
                SafeSet(() => setBankPage(res));
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (InventoryRequestException ex)
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setError(ex.Message));
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setError($"Unable to load bank account. {ex.Message}"));
            }
            finally
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setLoading(false));
                RequestCancellation.ReleaseOwned(loadCtsRef, cts);
            }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            _ = LoadAsync();
            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(loadCtsRef);
            };
        }, []);

        async Task SubmitAsync()
        {
            if (saving) return;
            var action = mode == "transfer" ? transferAction : adjustAction;
            if (!decimal.TryParse(amountText, NumberStyles.Any, CultureInfo.InvariantCulture, out var amount)
                || (action == "adjustment" ? amount == 0 : amount <= 0))
            {
                SafeSet(() => setError(action == "adjustment"
                    ? "Enter a non-zero adjustment amount (use negative to decrease)."
                    : "Enter an amount greater than 0."));
                return;
            }
            if (!DateOnly.TryParseExact(dateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                SafeSet(() => setError("Enter a valid date in YYYY-MM-DD format."));
                return;
            }
            if (action == "adjustment" && string.IsNullOrWhiteSpace(notes))
            {
                SafeSet(() => setError("Add a reason note for direct bank adjustments."));
                return;
            }

            SafeSet(() =>
            {
                setSaving(true);
                setError(null);
            });
            try
            {
                await financeClient.SaveBankAsync(new BankInput
                {
                    RequestId = Guid.NewGuid(),
                    Action = action,
                    Amount = amount,
                    Date = date,
                    Notes = notes.Trim()
                });
                essentials.HapticClick();
                if (toaster is not null)
                {
                    var label = action switch
                    {
                        "deposit" => "Deposited cash into bank",
                        "withdraw" => "Withdrew bank funds to cash",
                        "opening" => "Opening balance saved",
                        _ => "Bank adjustment recorded"
                    };
                    await toaster.SuccessAsync($"{label} · {UiHelpers.Money(amount, currency)}");
                }
                SafeSet(() =>
                {
                    setAmountText(string.Empty);
                    setNotes(string.Empty);
                });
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

        IReadOnlyList<DataGridColumn> BuildColumns() =>
        [
            new()
            {
                Title = "Date",
                PropertyName = nameof(BankRow.Date),
                Width = new GridLength(1.0, GridUnitType.Star),
                ValueGetter = x => ((BankRow)x).Date,
                TextFormatter = v => v is DateOnly d ? d.ToString("MMM d, yyyy") : "—"
            },
            new()
            {
                Title = "Kind",
                PropertyName = nameof(BankRow.Kind),
                Width = new GridLength(1.3, GridUnitType.Star),
                ValueGetter = x => ((BankRow)x).Kind
            },
            new()
            {
                Title = "Method",
                PropertyName = nameof(BankRow.Method),
                Width = new GridLength(0.9, GridUnitType.Star),
                ValueGetter = x => ((BankRow)x).Method.ToString()
            },
            new()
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
            },
            new()
            {
                Title = "Balance After",
                PropertyName = nameof(BankRow.BalanceAfter),
                Width = new GridLength(1.1, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((BankRow)x).BalanceAfter,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
            },
            new()
            {
                Title = "Notes",
                PropertyName = nameof(BankRow.Notes),
                Width = new GridLength(1.4, GridUnitType.Star),
                NullText = "—",
                ValueGetter = x => string.IsNullOrWhiteSpace(((BankRow)x).Notes) ? null : ((BankRow)x).Notes
            }
        ];

        VisualNode formCard = UiHelpers.Card(
            VStack(10,
                new ShinyFlexLayout([
                    UiHelpers.Chip("Cash ↔ Bank Transfer", mode == "transfer", () => { setMode("transfer"); setError(null); }),
                    UiHelpers.Chip("Direct Adjustment", mode == "adjust", () => { setMode("adjust"); setError(null); })
                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                mode == "transfer"
                    ? new ShinyFlexLayout([
                        UiHelpers.Chip("Cash → Bank (Deposit)", transferAction == "deposit", () => setTransferAction("deposit")),
                        UiHelpers.Chip("Bank → Cash (Withdraw)", transferAction == "withdraw", () => setTransferAction("withdraw"))
                    ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
                    : new ShinyFlexLayout([
                        UiHelpers.Chip("Adjustment (+ / -)", adjustAction == "adjustment", () => setAdjustAction("adjustment")),
                        UiHelpers.Chip("Opening Balance", adjustAction == "opening", () => setAdjustAction("opening"))
                    ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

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
                    .Text(saving ? "Saving…" : mode == "transfer"
                        ? (transferAction == "deposit" ? "Post Deposit" : "Post Withdrawal")
                        : (adjustAction == "opening" ? "Save Opening Balance" : "Post Adjustment"))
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
                .Columns($"bank:{currency}:{BrandTheme.IsDark}", BuildColumns)
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Toolbar)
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
