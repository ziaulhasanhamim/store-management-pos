using System.Globalization;
using MauiReactor;
using MauiReactor.Shapes;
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
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed class AdminToolsViewState
{
    public bool Busy { get; set; }
    public string? Error { get; set; }

    // Date Corrections state
    public string RecordType { get; set; } = "sale";
    public string Query { get; set; } = string.Empty;
    public IReadOnlyList<DateCorrectionCandidate> Candidates { get; set; } = [];
    public HashSet<int> SelectedIds { get; set; } = [];
    public DateTime? NewTimestamp { get; set; } = DateTime.Today.AddHours(12);
    public string CorrReason { get; set; } = string.Empty;

    // Balance Integrity Checks state
    public bool ChecksRun { get; set; }
    public IReadOnlyList<BalanceIssue> Issues { get; set; } = [];

    // Record Edit / Void modal state
    public (string Kind, int Id)? EditingRecord { get; set; }
    public string DirectKind { get; set; } = "sale";
    public string DirectIdText { get; set; } = string.Empty;
}

public sealed partial class AdminToolsView : Component<AdminToolsViewState>
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IAdminClient _adminClient;
    [Inject] IFinanceBookClient _financeClient;
    [Inject] DeviceEssentials _essentials;
    [Inject] IDialogService? _dialogs;
    [Inject] IToaster? _toaster;

    private LayoutTier _tier = LayoutTier.Desktop;
    private bool _mounted;
    private readonly Ref<CancellationTokenSource?> _opCts = new(null);

    public AdminToolsView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    private string Currency => _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
    private bool Compact => _tier == LayoutTier.Phone;

    protected override void OnMounted()
    {
        base.OnMounted();
        _mounted = true;
    }

    protected override void OnWillUnmount()
    {
        _mounted = false;
        RequestCancellation.CancelSlot(_opCts);
        base.OnWillUnmount();
    }

    private async Task SearchCandidatesAsync()
    {
        if (State.Busy) return;
        var cts = RequestCancellation.Replace(_opCts, out var ct);
        var recordType = State.RecordType;
        var query = State.Query;

        SetState(s =>
        {
            s.Busy = true;
            s.Error = null;
            s.SelectedIds = [];
        });

        var res = await _adminClient.SearchDateCorrectionsAsync(
            recordType: recordType,
            query: string.IsNullOrWhiteSpace(query) ? null : query.Trim(),
            limit: 50,
            ct: ct).ToResultAsync(ct);

        if (_mounted && !ct.IsCancellationRequested)
        {
            SetState(s =>
            {
                if (res.IsFailure)
                {
                    if (!res.IsCanceled()) s.Error = res.UserMessage();
                }
                else if (res.TryGetOk(out var found) && found is not null)
                {
                    s.Candidates = found;
                }
                s.Busy = false;
            });
        }

        RequestCancellation.ReleaseOwned(_opCts, cts);
    }

    private void ToggleCandidate(int id)
    {
        SetState(s =>
        {
            var next = new HashSet<int>(s.SelectedIds);
            if (!next.Add(id)) next.Remove(id);
            s.SelectedIds = next;
        });
    }

    private async Task ApplyDateCorrectionsAsync()
    {
        if (State.Busy) return;
        if (State.SelectedIds.Count == 0)
        {
            SetState(s => s.Error = "Select at least one record to rewrite its timestamp.");
            return;
        }
        if (string.IsNullOrWhiteSpace(State.CorrReason))
        {
            SetState(s => s.Error = "A mandatory audit reason is required for date corrections.");
            return;
        }
        if (State.NewTimestamp is not { } pickedDt)
        {
            SetState(s => s.Error = "Select a new date and time for the correction.");
            return;
        }
        var newTs = new DateTimeOffset(pickedDt, TimeZoneInfo.Local.GetUtcOffset(pickedDt));

        var recordType = State.RecordType;
        var ids = State.SelectedIds.ToArray();
        var reason = State.CorrReason.Trim();

        if (_dialogs is not null)
        {
            var ok = await _dialogs.Confirm(
                "Rewrite Timestamps",
                $"Rewrite timestamp for {ids.Length} {recordType} record(s) to {newTs.ToLocalTime():MMM d, yyyy HH:mm}?",
                "Apply",
                "Cancel");
            if (!ok) return;
        }

        SetState(s =>
        {
            s.Busy = true;
            s.Error = null;
        });

        var res = await _adminClient.BulkDateCorrectionsAsync(new BulkDateCorrectionInput(
            recordType,
            ids,
            newTs,
            reason), CancellationToken.None).ToResultAsync();

        if (res.IsFailure)
        {
            if (_mounted)
            {
                SetState(s =>
                {
                    if (!res.IsCanceled()) s.Error = res.UserMessage();
                    s.Busy = false;
                });
            }
            return;
        }

        var updated = res.TryGetOk(out var cnt) ? cnt : 0;
        _essentials.HapticLongPress();
        if (_toaster is not null) await _toaster.SuccessAsync($"Updated {updated} record timestamp(s).");
        if (_mounted)
        {
            SetState(s =>
            {
                s.SelectedIds = [];
                s.CorrReason = string.Empty;
                s.Busy = false;
            });
            await SearchCandidatesAsync();
        }
    }

    private async Task RunBalanceChecksAsync()
    {
        if (State.Busy) return;
        var cts = RequestCancellation.Replace(_opCts, out var ct);
        SetState(s =>
        {
            s.Busy = true;
            s.Error = null;
        });

        var res = await _financeClient.GetBalanceChecksAsync(ct).ToResultAsync(ct);
        if (_mounted && !ct.IsCancellationRequested)
        {
            IReadOnlyList<BalanceIssue>? foundIssues = null;
            SetState(s =>
            {
                if (res.IsFailure)
                {
                    if (!res.IsCanceled()) s.Error = res.UserMessage();
                }
                else if (res.TryGetOk(out var found) && found is not null)
                {
                    foundIssues = found;
                    s.Issues = found;
                    s.ChecksRun = true;
                }
                s.Busy = false;
            });

            if (foundIssues is not null && _toaster is not null)
            {
                if (foundIssues.Count == 0) await _toaster.SuccessAsync("All balances passed integrity checks.");
                else await _toaster.DangerAsync($"{foundIssues.Count} balance issue(s) detected.");
            }
        }

        RequestCancellation.ReleaseOwned(_opCts, cts);
    }

    public override VisualNode Render()
    {
        var currency = Currency;
        var compact = Compact;
        var pad = new Thickness(compact ? 14 : 20);
        var busy = State.Busy;

        if (State.EditingRecord is { } rec)
        {
            return Grid("*", "*",
                new RecordEditModal()
                    .Kind(rec.Kind)
                    .RecordId(rec.Id)
                    .Tier(_tier)
                    .OnClose(() => SetState(s => s.EditingRecord = null))
                    .OnChanged(_result => _ = SearchCandidatesAsync())
            )
            .Padding(pad)
            .WithKey($"admin:edit:{rec.Kind}:{rec.Id}");
        }

        return ScrollView(
            VStack(14,
                State.Error is not null ? UiHelpers.ErrorBanner(State.Error) : null,

                // 0. Direct Edit / Void Record
                UiHelpers.Card(
                    VStack(10,
                        Label("Edit / Void Record").TextColor(BrandTheme.TextPrimary).FontSize(15).FontAttributes(FontAttributes.Bold),
                        Label("Open any supported record to inspect stock reversal effects, reassign party, fix timestamps, or void/delete with an audit reason.")
                            .TextColor(BrandTheme.TextMuted).FontSize(11).LineBreakMode(LineBreakMode.WordWrap),
                        new ShinyFlexLayout([
                            ..new[] { ("sale", "Sale"), ("purchase", "Purchase"), ("stock-adjustment", "Adjustment"), ("stock-take", "Stock Take"), ("stock-transfer", "Transfer"), ("payroll", "Payroll"), ("debt", "Debt"), ("cash-transfer", "Cash Transfer") }
                                .Select(k => UiHelpers.Chip(k.Item2, State.DirectKind == k.Item1, () => SetState(s => s.DirectKind = k.Item1)))
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),
                        Grid("Auto", "*,Auto",
                            new ShinyTextEntry().Placeholder("Record ID (e.g. 1024)…").Text(State.DirectIdText).OnTextChanged((_, e) => SetState(s => s.DirectIdText = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                            new ShinyButton().Text("Edit / Void Record").Type(ButtonType.Primary).Appearance(ButtonAppearance.Filled).HeightRequest(40).Margin(8, 0, 0, 0).OnClicked(() =>
                            {
                                if (!int.TryParse(State.DirectIdText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rid) || rid <= 0)
                                {
                                    SetState(s => s.Error = "Enter a valid numeric record ID.");
                                    return;
                                }
                                SetState(s =>
                                {
                                    s.Error = null;
                                    s.EditingRecord = (s.DirectKind, rid);
                                });
                            }).GridColumn(1)
                        )
                    ),
                    padding: 16),

                // 1. Date Corrections
                UiHelpers.Card(
                    VStack(10,
                        Label("Bulk Date Corrections").TextColor(BrandTheme.TextPrimary).FontSize(15).FontAttributes(FontAttributes.Bold),
                        Label("Search transactions and rewrite their business timestamp with a mandatory audit trail reason.")
                            .TextColor(BrandTheme.TextMuted).FontSize(11).LineBreakMode(LineBreakMode.WordWrap),
                        new ShinyFlexLayout([
                            UiHelpers.Chip("Sales", State.RecordType == "sale", () => SetState(s => { s.RecordType = "sale"; s.Candidates = []; s.SelectedIds = []; })),
                            UiHelpers.Chip("Purchases", State.RecordType == "purchase", () => SetState(s => { s.RecordType = "purchase"; s.Candidates = []; s.SelectedIds = []; })),
                            UiHelpers.Chip("Expenses", State.RecordType == "expense", () => SetState(s => { s.RecordType = "expense"; s.Candidates = []; s.SelectedIds = []; })),
                            UiHelpers.Chip("Payments", State.RecordType == "payment", () => SetState(s => { s.RecordType = "payment"; s.Candidates = []; s.SelectedIds = []; }))
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),
                        Grid("Auto", "*,Auto",
                            new ShinyTextEntry().Placeholder("Search receipt, ID, party, or note…").Text(State.Query).OnTextChanged((_, e) => SetState(s => s.Query = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                            new ShinyButton().Text(busy ? "Searching…" : "Find").Type(ButtonType.Primary).Appearance(ButtonAppearance.Tonal).IsBusy(busy).HeightRequest(40).Margin(8, 0, 0, 0).OnClicked(SearchCandidatesAsync).GridColumn(1)
                        ),

                        State.Candidates.Count > 0
                            ? VStack(6,
                                [
                                    Label($"Found {State.Candidates.Count} candidate(s) · {State.SelectedIds.Count} selected").TextColor(BrandTheme.TextSecondary).FontSize(12).FontAttributes(FontAttributes.Bold),
                                    ..State.Candidates.Take(25).Select(c =>
                                    {
                                        var isSel = State.SelectedIds.Contains(c.Id);
                                        return Border(
                                            Grid("Auto", "*,Auto,Auto",
                                                VStack(1,
                                                    Label($"[{(isSel ? "✓" : " ")}] {c.DisplayTitle}").TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold),
                                                    Label($"{c.CurrentTimestamp.ToLocalTime():MMM d, yyyy HH:mm} · {c.Reference ?? c.Details ?? ""}").TextColor(BrandTheme.TextMuted).FontSize(11).LineBreakMode(LineBreakMode.TailTruncation)
                                                ).GridColumn(0),
                                                Label(UiHelpers.Money(c.Amount, currency)).TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold).VCenter().Margin(8, 0).GridColumn(1),
                                                State.RecordType is "sale" or "purchase"
                                                    ? new ShinyButton()
                                                        .Text("Edit / Void")
                                                        .Type(ButtonType.Secondary)
                                                        .Appearance(ButtonAppearance.Tonal)
                                                        .HeightRequest(30)
                                                        .OnClicked(() => SetState(s => s.EditingRecord = (s.RecordType, c.Id)))
                                                        .VCenter()
                                                        .GridColumn(2)
                                                    : null
                                            ).Padding(10, 7)
                                        )
                                        .BackgroundColor(isSel ? BrandTheme.PrimarySoft : BrandTheme.CardElevated)
                                        .Stroke(isSel ? BrandTheme.Primary : BrandTheme.CardBorder)
                                        .StrokeThickness(isSel ? 1.5 : 1)
                                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                                        .OnTapped(() => ToggleCandidate(c.Id));
                                    })
                                ]
                            )
                            : null,

                        State.SelectedIds.Count > 0
                            ? VStack(8,
                                Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "1*,1.6*",
                                    new AppDatePicker()
                                        .DateTimeValue(State.NewTimestamp ?? DateTime.Today.AddHours(12))
                                        .IncludeTime(true)
                                        .Placeholder("Select date & time…")
                                        .OnDateTimeChanged(dt => SetState(s => s.NewTimestamp = dt))
                                        .GridRow(0)
                                        .GridColumn(0),
                                    new ShinyTextEntry().Placeholder("Audit reason (required)").Text(State.CorrReason).OnTextChanged((_, e) => SetState(s => s.CorrReason = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1)
                                ).ColumnSpacing(8).RowSpacing(8),
                                new ShinyButton()
                                    .Text($"Rewrite {State.SelectedIds.Count} Record(s)")
                                    .Type(ButtonType.Critical)
                                    .Appearance(ButtonAppearance.Filled)
                                    .IsBusy(busy)
                                    .HeightRequest(40)
                                    .HStart()
                                    .OnClicked(ApplyDateCorrectionsAsync)
                            )
                            : null
                    ),
                    padding: 16),

                // 2. Balance Integrity Checks
                UiHelpers.Card(
                    VStack(10,
                        Grid("Auto", "*,Auto",
                            VStack(1,
                                Label("Balance Integrity Checks").TextColor(BrandTheme.TextPrimary).FontSize(15).FontAttributes(FontAttributes.Bold),
                                Label("Reconciles stored drawer, bank, customer, supplier, and debt balances against ledger totals.").TextColor(BrandTheme.TextMuted).FontSize(11).LineBreakMode(LineBreakMode.WordWrap)
                            ).GridColumn(0),
                            new ShinyButton().Text(busy ? "Checking…" : "Run Checks").Type(ButtonType.Primary).Appearance(ButtonAppearance.Filled).IsBusy(busy).HeightRequest(38).OnClicked(RunBalanceChecksAsync).GridColumn(1)
                        ),
                        State.ChecksRun
                            ? (State.Issues.Count == 0
                                ? UiHelpers.SuccessBanner("All ledger balances match stored totals. Zero discrepancies found.")
                                : VStack(6,
                                    State.Issues.Select(i =>
                                        Border(
                                            Grid("Auto", "*,Auto",
                                                VStack(1,
                                                    Label($"{i.Account} · {i.Reference}").TextColor(BrandTheme.DangerSoftFg).FontSize(12).FontAttributes(FontAttributes.Bold),
                                                    Label($"Stored {UiHelpers.Money(i.Stored, currency)} vs Expected {UiHelpers.Money(i.Expected, currency)}").TextColor(BrandTheme.TextSecondary).FontSize(11)
                                                ).GridColumn(0),
                                                new PillView().Text($"Δ {UiHelpers.ShortMoney(i.Stored - i.Expected, currency)}").Type(PillType.Critical).FontSize(10).VCenter().GridColumn(1)
                                            ).Padding(10, 7)
                                        ).BackgroundColor(BrandTheme.DangerSoft).Stroke(BrandTheme.DangerSoftBorder).StrokeThickness(1).StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                                ))
                            : null
                    ),
                    padding: 16)
            ).Padding(pad)
        );
    }
}
