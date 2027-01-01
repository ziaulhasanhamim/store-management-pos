using System.Globalization;
using System.Text;
using System.Text.Json;
using MauiReactor;
using static MauiReactor.Component;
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

public sealed partial class PartyLedgerView : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] ICustomerDirectoryClient _customerClient;
    [Inject] ISupplierDirectoryClient _supplierClient;
    [Inject] ISalesClient _salesClient;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] WhatsAppShareService _whatsApp;
    [Inject] NativePrintService _printer;
    [Inject] PrintCoordinator _printCoordinator;
    [Inject] IToaster? _toaster;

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

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var compact = _tier == LayoutTier.Phone;

        var (period, setPeriod) = UseState("month");
        var (customStartText, setCustomStartText) = UseState(new DateOnly(DateTime.Today.Year, DateTime.Today.Month, 1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var (customEndText, setCustomEndText) = UseState(DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var (includeVoided, setIncludeVoided) = UseState(false);
        var (report, setReport) = UseState<PartyLedgerReport?>(null);
        var (profile, setProfile) = UseState<AppCustomizationSettings?>(_cache.Get<AppCustomizationSettings>("store:profile"));
        var (loading, setLoading) = UseState(false);
        var (printing, setPrinting) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var mountedRef = UseRef(true);
        var loadCtsRef = UseRef<CancellationTokenSource?>(null);
        var profileCtsRef = UseRef<CancellationTokenSource?>(null);
        var printActiveRef = UseRef<Func<Task>>(() => Task.CompletedTask);

        async Task LoadAsync(string targetPeriod, bool withVoided, DateOnly? start = null, DateOnly? end = null)
        {
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);
            setLoading(true); setError(null);
            DateOnly? reqStart = start;
            DateOnly? reqEnd = end;
            string? reqPeriod = targetPeriod;
            if (targetPeriod == "custom")
            {
                if (!reqStart.HasValue && DateOnly.TryParseExact(customStartText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var s)) reqStart = s;
                if (!reqEnd.HasValue && DateOnly.TryParseExact(customEndText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var e)) reqEnd = e;
                reqPeriod = null;
            }
            var res = await (_isSupplier
                ? _supplierClient.GetLedgerAsync(_partyId, period: reqPeriod, start: reqStart, end: reqEnd, includeVoided: withVoided, ct: ct)
                : _customerClient.GetLedgerAsync(_partyId, period: reqPeriod, start: reqStart, end: reqEnd, includeVoided: withVoided, ct: ct)).ToResultAsync(ct);
            if (mountedRef.Current && !ct.IsCancellationRequested)
            {
                if (res.IsFailure)
                {
                    if (!res.IsCanceled()) setError($"Unable to load ledger. {res.UserMessage()}");
                }
                else if (res.TryGetOk(out var ledger))
                {
                    setReport(ledger);
                }
                setLoading(false);
            }
            RequestCancellation.ReleaseOwned(loadCtsRef, cts);
        }

        async Task PrintStatementAsync()
        {
            if (report is null || printing) return;
            setPrinting(true); setError(null);
            var res = await ResultTaskExtensions.TryAsync(async () =>
            {
                var pdf = InvoicePdfRenderer.RenderPartyLedgerA4(report, profile, _brand, currency);
                var fileName = $"Ledger_{(_isSupplier ? "Supplier" : "Customer")}_{_partyId}_{report.Start:yyyyMMdd}_{report.End:yyyyMMdd}.pdf";
                return await _printer.PrintPdfAsync(pdf, fileName, $"{report.PartyName} Ledger Statement");
            });
            setPrinting(false);
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError($"Unable to print statement. {res.UserMessage()}");
                return;
            }
            if (_toaster is not null && res.TryGetOk(out var ok))
            {
                if (ok) await _toaster.SuccessAsync("Opened print dialog for statement");
                else await _toaster.InfoAsync("Print cancelled or unavailable");
            }
        }

        async Task SavePdfAsync()
        {
            if (report is null || printing) return;
            setPrinting(true); setError(null);
            var fileName = $"Ledger_{(_isSupplier ? "Supplier" : "Customer")}_{_partyId}_{report.Start:yyyyMMdd}_{report.End:yyyyMMdd}.pdf";
            var res = await ResultTaskExtensions.TryAsync(async () =>
            {
                var pdf = InvoicePdfRenderer.RenderPartyLedgerA4(report, profile, _brand, currency);
                return await _printer.SaveOrSharePdfAsync(pdf, fileName, $"{report.PartyName} Statement");
            });
            setPrinting(false);
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError($"Unable to save PDF. {res.UserMessage()}");
                return;
            }
            if (_toaster is not null && res.TryGetOk(out var shared))
            {
                await _toaster.InfoAsync(shared ? $"Saved/shared {fileName}" : $"Could not share {fileName}");
            }
        }

        async Task ExportCsvAsync()
        {
            if (report is null) return;
            static string Csv(string? v) => $"\"{(v ?? "").Replace("\"", "\"\"")}\"";
            var sb = new StringBuilder();
            sb.AppendLine("Date,Subject,Reference,Debit,Credit,Balance,Remarks,IsVoided");
            foreach (var r in report.Entries)
            {
                var debitStr = r.Debit?.ToString("0.00", CultureInfo.InvariantCulture) ?? "";
                var creditStr = r.Credit?.ToString("0.00", CultureInfo.InvariantCulture) ?? "";
                var balStr = r.Balance.ToString("0.00", CultureInfo.InvariantCulture);
                sb.AppendLine($"{Csv(r.Date.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))},{Csv(r.Subject)},{Csv(r.Reference)},{debitStr},{creditStr},{balStr},{Csv(r.Remarks)},{(r.IsVoided ? "true" : "false")}");
            }
            var fileName = $"Ledger_{(_isSupplier ? "Supplier" : "Customer")}_{_partyId}_{report.Start:yyyyMMdd}.csv";
            var bytes = Encoding.UTF8.GetBytes(sb.ToString());
            var shared = await _essentials.SaveAndShareFileAsync(fileName, bytes, fileName);
            if (_toaster is not null) await _toaster.InfoAsync(shared ? $"Exported {fileName}" : "CSV copied to clipboard");
        }

        async Task ExportJsonAsync()
        {
            if (report is null) return;
            var json = JsonSerializer.Serialize(report, IndentedExportJsonContext.Default.PartyLedgerReport);
            var fileName = $"Ledger_{(_isSupplier ? "Supplier" : "Customer")}_{_partyId}_{report.Start:yyyyMMdd}.json";
            var bytes = Encoding.UTF8.GetBytes(json);
            var shared = await _essentials.SaveAndShareFileAsync(fileName, bytes, fileName);
            if (_toaster is not null) await _toaster.InfoAsync(shared ? $"Exported {fileName}" : "JSON copied to clipboard");
        }

        printActiveRef.Current = PrintStatementAsync;

        UseEffect(() =>
        {
            mountedRef.Current = true;
            _ = LoadProfileAsync();
            var reg = _printCoordinator.Register(() => printActiveRef.Current(), "Party Ledger Statement");
            return () =>
            {
                mountedRef.Current = false;
                reg.Dispose();
                RequestCancellation.CancelSlot(loadCtsRef);
                RequestCancellation.CancelSlot(profileCtsRef);
            };
        }, []);

        async Task LoadProfileAsync()
        {
            if (profile is not null) return;
            var cts = RequestCancellation.Replace(profileCtsRef, out var ct);
            var res = await _salesClient.GetStoreProfileAsync(ct).ToResultAsync(ct);
            if (mountedRef.Current && !ct.IsCancellationRequested && res.TryGetOk(out var loaded) && loaded is not null)
            {
                _cache.Set("store:profile", loaded);
                setProfile(loaded);
            }
            RequestCancellation.ReleaseOwned(profileCtsRef, cts);
        }

        UseEffect(() =>
        {
            _ = LoadAsync(period, includeVoided);
        }, [_partyId, _isSupplier, period, includeVoided]);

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
            var shared = await _essentials.ShareTextAsync($"{report.PartyName} Ledger", sb.ToString().TrimEnd());
            if (_toaster is not null)
            {
                await _toaster.InfoAsync(shared ? "Ledger shared" : "Ledger copied to clipboard");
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
            if (!compact)
            {
                cols.Add(new()
                {
                    Title = "Remarks",
                    PropertyName = nameof(PartyLedgerRow.Remarks),
                    Width = new GridLength(1.2, GridUnitType.Star),
                    NullText = "—",
                    ValueGetter = x => string.IsNullOrWhiteSpace(((PartyLedgerRow)x).Remarks) ? null : ((PartyLedgerRow)x).Remarks
                });
            }
            return cols;
        }

        return Grid("Auto,Auto,Auto,*", "*",
            VStack(8,
                Grid("Auto", "*,Auto",
                    VStack(2,
                        Label($"{(_isSupplier ? "Supplier" : "Customer")} Ledger · {_partyName}")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(compact ? 15 : 17)
                            .FontAttributes(FontAttributes.Bold),
                        report is not null
                            ? Label($"{report.Start:MMM d, yyyy} – {report.End:MMM d, yyyy} · {report.Entries.Count} entries{(report.VoidedCount > 0 ? $" · {report.VoidedCount} voided" : "")}")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(11)
                            : null
                    ).GridColumn(0),
                    new ShinyButton()
                        .Text("← Back")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .HeightRequest(34)
                        .OnClicked(() => _onClose?.Invoke())
                        .GridColumn(1)
                ),
                new ShinyFlexLayout([
                    new ShinyButton()
                        .Text(printing ? "Preparing…" : "Print Statement (⌘P)")
                        .Type(ButtonType.Primary)
                        .Appearance(ButtonAppearance.Filled)
                        .IsBusy(printing)
                        .IsEnabled(report is not null)
                        .HeightRequest(34)
                        .OnClicked(PrintStatementAsync),
                    new ShinyButton()
                        .Text("Save PDF")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Tonal)
                        .IsEnabled(report is not null && !printing)
                        .HeightRequest(34)
                        .OnClicked(SavePdfAsync),
                    new ShinyButton()
                        .Text("Export CSV")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .IsEnabled(report is not null)
                        .HeightRequest(34)
                        .OnClicked(ExportCsvAsync),
                    new ShinyButton()
                        .Text("Export JSON")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .IsEnabled(report is not null)
                        .HeightRequest(34)
                        .OnClicked(ExportJsonAsync),
                    new ShinyButton()
                        .Text("Share Text")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .IsEnabled(report is not null)
                        .HeightRequest(34)
                        .OnClicked(ShareLedgerAsync),
                    new ShinyButton()
                        .Text("WhatsApp")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Tonal)
                        .IsEnabled(report is not null)
                        .HeightRequest(34)
                        .OnClicked(async () =>
                        {
                            if (report is null) return;
                            var msg = $"{_brand.StoreName} — Ledger Statement\nParty: {report.PartyName}\nPeriod: {report.Start:yyyy-MM-dd} to {report.End:yyyy-MM-dd}\nOpening: {UiHelpers.Money(report.OpeningBalance, currency)}\nClosing: {UiHelpers.Money(report.ClosingBalance, currency)}\nEntries: {report.Entries.Count}";
                            var res = await _whatsApp.OpenWhatsAppAsync(null, msg);
                            if (res.IsFailure && _toaster is not null)
                            {
                                await _toaster.DangerAsync($"WhatsApp failed: {res.UserMessage()}");
                            }
                        })
                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
            ).GridRow(0),

            VStack(8,
                error is not null ? UiHelpers.ErrorBanner(error) : null,
                new ShinyFlexLayout([
                    UiHelpers.Chip("This Month", period == "month", () => setPeriod("month")),
                    UiHelpers.Chip("Last 30 Days", period == "30days", () => setPeriod("30days")),
                    UiHelpers.Chip("Last Month", period == "lastmonth", () => setPeriod("lastmonth")),
                    UiHelpers.Chip("All Time", period == "all", () => setPeriod("all")),
                    UiHelpers.Chip("Custom Range", period == "custom", () => setPeriod("custom")),
                    UiHelpers.Chip(includeVoided ? "Voided: Shown" : "Include Voided", includeVoided, () => setIncludeVoided(!includeVoided))
                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),
                period == "custom"
                    ? new ShinyFlexLayout([
                        new ShinyTextEntry().Placeholder("Start YYYY-MM-DD").Text(customStartText).OnTextChanged((_, e) => setCustomStartText(e.NewTextValue ?? string.Empty)).WidthRequest(148).HeightRequest(40),
                        new ShinyTextEntry().Placeholder("End YYYY-MM-DD").Text(customEndText).OnTextChanged((_, e) => setCustomEndText(e.NewTextValue ?? string.Empty)).WidthRequest(148).HeightRequest(40),
                        new ShinyButton().Text("Apply").Type(ButtonType.Primary).Appearance(ButtonAppearance.Filled).HeightRequest(34).OnClicked(() => _ = LoadAsync("custom", includeVoided))
                    ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
                    : null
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
                .FilterMode(DataGridFilterMode.Menu)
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
