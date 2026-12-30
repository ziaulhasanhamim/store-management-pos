using System.Text;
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

public sealed class PartyLedgerView : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;
    private bool _isSupplier;
    private int _partyId;
    private string _partyName = string.Empty;
    private Action? _onClose;

    public PartyLedgerView Tier(LayoutTier tier) { _tier = tier; return this; }
    public PartyLedgerView Party(bool isSupplier, int id, string name)
    {
        _isSupplier = isSupplier;
        _partyId = id;
        _partyName = name;
        return this;
    }
    public PartyLedgerView OnClose(Action onClose) { _onClose = onClose; return this; }

    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var customerClient = Component.Services.GetRequiredService<ICustomerDirectoryClient>();
        var supplierClient = Component.Services.GetRequiredService<ISupplierDirectoryClient>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var compact = _tier == LayoutTier.Phone;

        var (period, setPeriod) = UseState("month");
        var (report, setReport) = UseState<PartyLedgerReport?>(null);
        var (loading, setLoading) = UseState(false);
        var (error, setError) = UseState<string?>(null);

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

        async Task LoadAsync(string targetPeriod)
        {
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);
            SafeSet(() => { setLoading(true); setError(null); });
            try
            {
                var res = _isSupplier
                    ? await supplierClient.GetLedgerAsync(_partyId, period: targetPeriod, ct: CancellationToken.None)
                    : await customerClient.GetLedgerAsync(_partyId, period: targetPeriod, ct: CancellationToken.None);
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setReport(res));
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setError($"Unable to load ledger. {ex.Message}"));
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
            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(loadCtsRef);
            };
        }, []);

        UseEffect(() =>
        {
            _ = LoadAsync(period);
        }, [_partyId, _isSupplier, period]);

        async Task ShareLedgerAsync()
        {
            if (report is null) return;
            var sb = new StringBuilder();
            sb.AppendLine($"{(report.IsSupplier ? "Supplier" : "Customer")} Ledger: {report.PartyName}");
            sb.AppendLine($"Period: {report.Start:MMM d, yyyy} – {report.End:MMM d, yyyy}");
            sb.AppendLine($"Opening: {UiHelpers.Money(report.OpeningBalance, currency)}");
            sb.AppendLine($"Total Debit: {UiHelpers.Money(report.TotalDebit, currency)}");
            sb.AppendLine($"Total Credit: {UiHelpers.Money(report.TotalCredit, currency)}");
            sb.AppendLine($"Closing: {UiHelpers.Money(report.ClosingBalance, currency)}");
            sb.AppendLine("--------------------------------");
            foreach (var row in report.Entries.Take(40))
            {
                sb.AppendLine($"{row.Date.ToLocalTime():MMM d} · {row.Subject} | Dr:{row.Debit?.ToString("N2") ?? "-"} Cr:{row.Credit?.ToString("N2") ?? "-"} Bal:{row.Balance:N2}");
            }
            var shared = await essentials.ShareTextAsync($"{report.PartyName} Ledger", sb.ToString().TrimEnd());
            if (toaster is not null)
            {
                await toaster.InfoAsync(shared ? "Ledger shared" : "Ledger copied to clipboard");
            }
        }

        IReadOnlyList<DataGridColumn> BuildCols()
        {
            var cols = new List<DataGridColumn>
            {
                new()
                {
                    Title = "Date",
                    PropertyName = nameof(PartyLedgerRow.Date),
                    Width = new GridLength(1.0, GridUnitType.Star),
                    ValueGetter = x => ((PartyLedgerRow)x).Date,
                    TextFormatter = v => v is DateTimeOffset dt ? dt.ToLocalTime().ToString("MMM d, yyyy") : "—"
                },
                new()
                {
                    Title = "Subject",
                    PropertyName = nameof(PartyLedgerRow.Subject),
                    Width = new GridLength(1.7, GridUnitType.Star),
                    ValueGetter = x => ((PartyLedgerRow)x).Subject
                }
            };
            if (!compact)
            {
                cols.Add(new()
                {
                    Title = "Ref",
                    PropertyName = nameof(PartyLedgerRow.Reference),
                    Width = new GridLength(0.95, GridUnitType.Star),
                    NullText = "—",
                    ValueGetter = x => ((PartyLedgerRow)x).Reference
                });
            }
            cols.Add(new()
            {
                Title = "Debit",
                PropertyName = nameof(PartyLedgerRow.Debit),
                Width = new GridLength(0.95, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                NullText = "—",
                ValueGetter = x => ((PartyLedgerRow)x).Debit,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
            });
            cols.Add(new()
            {
                Title = "Credit",
                PropertyName = nameof(PartyLedgerRow.Credit),
                Width = new GridLength(0.95, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                NullText = "—",
                ValueGetter = x => ((PartyLedgerRow)x).Credit,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
            });
            cols.Add(new()
            {
                Title = "Balance",
                PropertyName = nameof(PartyLedgerRow.Balance),
                Width = new GridLength(1.05, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((PartyLedgerRow)x).Balance,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                CellStyle = x => x is PartyLedgerRow r
                    ? new DataGridCellStyle
                    {
                        TextColor = r.Balance > 0 ? BrandTheme.Warning : BrandTheme.Success,
                        FontAttributes = FontAttributes.Bold
                    }
                    : null
            });
            return cols;
        }

        return Grid("Auto,Auto,Auto,*", "*",
            Grid("Auto", "*,Auto,Auto",
                VStack(2,
                    Label($"{(_isSupplier ? "Supplier" : "Customer")} Ledger · {_partyName}")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(compact ? 15 : 17)
                        .FontAttributes(FontAttributes.Bold),
                    report is not null
                        ? Label($"{report.Start:MMM d, yyyy} – {report.End:MMM d, yyyy} · {report.Entries.Count} entries")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(11)
                        : null
                ).GridColumn(0),
                new ShinyButton()
                    .Text("Share Ledger")
                    .Type(ButtonType.Primary)
                    .Appearance(ButtonAppearance.Tonal)
                    .IsEnabled(report is not null)
                    .HeightRequest(34)
                    .Margin(0, 0, 8, 0)
                    .OnClicked(ShareLedgerAsync)
                    .GridColumn(1),
                new ShinyButton()
                    .Text("← Back")
                    .Type(ButtonType.Secondary)
                    .Appearance(ButtonAppearance.Outlined)
                    .HeightRequest(34)
                    .OnClicked(() => _onClose?.Invoke())
                    .GridColumn(2)
            ).GridRow(0),

            VStack(8,
                error is not null ? UiHelpers.ErrorBanner(error) : null,
                new ShinyFlexLayout([
                    UiHelpers.Chip("This Month", period == "month", () => setPeriod("month")),
                    UiHelpers.Chip("Last 30 Days", period == "30days", () => setPeriod("30days")),
                    UiHelpers.Chip("Last Month", period == "lastmonth", () => setPeriod("lastmonth")),
                    UiHelpers.Chip("All Time", period == "all", () => setPeriod("all"))
                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
            ).GridRow(1),

            report is not null
                ? (compact
                    ? Grid("Auto,Auto", "*,*",
                        UiHelpers.KpiTile("Opening", UiHelpers.ShortMoney(report.OpeningBalance, currency), "Start balance", BrandTheme.Info, true).GridRow(0).GridColumn(0),
                        UiHelpers.KpiTile("Debit", UiHelpers.ShortMoney(report.TotalDebit, currency), "Charges", BrandTheme.Warning, true).GridRow(0).GridColumn(1),
                        UiHelpers.KpiTile("Credit", UiHelpers.ShortMoney(report.TotalCredit, currency), "Payments", BrandTheme.Success, true).GridRow(1).GridColumn(0),
                        UiHelpers.KpiTile("Closing", UiHelpers.ShortMoney(report.ClosingBalance, currency), "End balance", BrandTheme.Primary, true).GridRow(1).GridColumn(1)
                    ).RowSpacing(8).ColumnSpacing(8)
                    : Grid("Auto", "*,*,*,*",
                        UiHelpers.KpiTile("Opening", UiHelpers.ShortMoney(report.OpeningBalance, currency), "Start balance", BrandTheme.Info).GridColumn(0),
                        UiHelpers.KpiTile("Total Debit", UiHelpers.ShortMoney(report.TotalDebit, currency), "Invoices / charges", BrandTheme.Warning).GridColumn(1),
                        UiHelpers.KpiTile("Total Credit", UiHelpers.ShortMoney(report.TotalCredit, currency), "Payments / returns", BrandTheme.Success).GridColumn(2),
                        UiHelpers.KpiTile("Closing", UiHelpers.ShortMoney(report.ClosingBalance, currency), "End balance", BrandTheme.Primary).GridColumn(3)
                    ).ColumnSpacing(10))
                    .GridRow(2)
                : UiHelpers.EmptyState(loading ? "Loading ledger…" : "No ledger data", "Select a period to view full history.")
                    .GridRow(2),

            new ShinyDataGrid<PartyLedgerRow>()
                .ItemsSource(report?.Entries ?? [])
                .Columns($"ledger:{_isSupplier}:{_partyId}:{period}:{compact}:{currency}:{BrandTheme.IsDark}", BuildCols)
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Toolbar)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(compact)
                .IsLoading(loading)
                .EmptyText("No ledger entries in this period")
                .GridRow(3)
        ).RowSpacing(10);
    }
}
