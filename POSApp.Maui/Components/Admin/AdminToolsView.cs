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
    public string NewTimestampText { get; set; } = $"{DateOnly.FromDateTime(DateTime.Today):yyyy-MM-dd} 12:00";
    public string CorrReason { get; set; } = string.Empty;

    // Balance Integrity Checks state
    public bool ChecksRun { get; set; }
    public IReadOnlyList<BalanceIssue> Issues { get; set; } = [];

    // Reopen Closed Shift state (backend supports kind = "drawer")
    public string ReopenIdText { get; set; } = string.Empty;
    public string ReopenDateText { get; set; } = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public IReadOnlyList<CashSessionRow> RecentClosedSessions { get; set; } = [];
    public ReopenTarget? ReopenTarget { get; set; }
    public string ReopenReason { get; set; } = string.Empty;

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
    [Inject] ICashDrawerClient _drawerClient;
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
        _ = ResultTaskExtensions.TryAsync(async () =>
        {
            var page = await _drawerClient.GetCashDrawerAsync(sessionPage: 1, pageSize: 30);
            if (!_mounted) return false;
            var closed = page.Recent.Where(s => s.ClosedAt.HasValue).ToList();
            SetState(s => s.RecentClosedSessions = closed);
            return true;
        });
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
        if (!DateTimeOffset.TryParse(State.NewTimestampText.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var newTs))
        {
            SetState(s => s.Error = "Enter a valid timestamp (e.g., 2026-12-30 14:30).");
            return;
        }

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

    private async Task LookupReopenTargetAsync()
    {
        if (State.Busy) return;
        if (!int.TryParse(State.ReopenIdText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) || id <= 0)
        {
            SetState(s => s.Error = "Enter a valid closed drawer session ID.");
            return;
        }
        if (!DateOnly.TryParseExact(State.ReopenDateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            SetState(s => s.Error = "Enter a valid date in YYYY-MM-DD format.");
            return;
        }

        var cts = RequestCancellation.Replace(_opCts, out var ct);
        SetState(s =>
        {
            s.Busy = true;
            s.Error = null;
            s.ReopenTarget = null;
        });

        var res = await _financeClient.GetReopenTargetAsync("drawer", id, date, ct).ToResultAsync(ct);
        if (_mounted && !ct.IsCancellationRequested)
        {
            SetState(s =>
            {
                if (res.IsFailure)
                {
                    if (!res.IsCanceled()) s.Error = res.UserMessage();
                }
                else if (res.TryGetOk(out var target))
                {
                    s.ReopenTarget = target;
                }
                s.Busy = false;
            });
        }

        RequestCancellation.ReleaseOwned(_opCts, cts);
    }

    private async Task ConfirmReopenAsync()
    {
        var reopenTarget = State.ReopenTarget;
        if (State.Busy || reopenTarget is null) return;
        if (string.IsNullOrWhiteSpace(State.ReopenReason))
        {
            SetState(s => s.Error = "Enter a mandatory reason to reopen this closed shift.");
            return;
        }
        var reason = State.ReopenReason.Trim();

        if (_dialogs is not null)
        {
            var ok = await _dialogs.Confirm(
                "Reopen Closed Shift",
                $"Reopen {reopenTarget.Title} ({reopenTarget.Date:MMM d, yyyy})?",
                "Reopen",
                "Cancel");
            if (!ok) return;
        }

        SetState(s =>
        {
            s.Busy = true;
            s.Error = null;
        });

        var res = await _financeClient.ReopenAsync(new ReopenInput
        {
            RequestId = Guid.NewGuid(),
            Kind = reopenTarget.Kind,
            Id = reopenTarget.Id,
            Date = reopenTarget.Date,
            Revision = reopenTarget.Revision,
            Reason = reason,
            Confirmed = true
        }, CancellationToken.None).ToResultAsync();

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

        _essentials.HapticLongPress();
        if (_toaster is not null) await _toaster.SuccessAsync($"Reopened {reopenTarget.Title}.");
        if (_mounted)
        {
            SetState(s =>
            {
                s.ReopenTarget = null;
                s.ReopenReason = string.Empty;
                s.ReopenIdText = string.Empty;
                s.Busy = false;
            });
        }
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
                                    new ShinyTextEntry().Placeholder("YYYY-MM-DD HH:mm").Text(State.NewTimestampText).OnTextChanged((_, e) => SetState(s => s.NewTimestampText = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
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
                    padding: 16),

                // 3. Reopen Closed Shift
                UiHelpers.Card(
                    VStack(10,
                        Label("Reopen Closed Drawer Shift").TextColor(BrandTheme.TextPrimary).FontSize(15).FontAttributes(FontAttributes.Bold),
                        Label("Lookup the latest closed drawer session by session ID and business date to reopen it with an audit note.")
                            .TextColor(BrandTheme.TextMuted).FontSize(11).LineBreakMode(LineBreakMode.WordWrap),
                        State.RecentClosedSessions.Count > 0
                            ? VStack(4,
                                Label("Select Recent Closed Session")
                                    .TextColor(BrandTheme.TextSecondary).FontSize(11).FontAttributes(FontAttributes.Bold),
                                new SearchablePicker<CashSessionRow>()
                                    .Placeholder("Choose a recent closed shift…")
                                    .Items(State.RecentClosedSessions)
                                    .IdSelector(s => s.Id)
                                    .LabelSelector(s => $"#{s.Id} · {s.Location} · {s.BusinessDate:MMM d} ({s.Cashier})")
                                    .SelectedId(int.TryParse(State.ReopenIdText, out var parsedSid) ? parsedSid : null)
                                    .AllowClear(true)
                                    .OnSelectedItem(picked => SetState(s =>
                                    {
                                        if (picked is not null)
                                        {
                                            s.ReopenIdText = picked.Id.ToString(CultureInfo.InvariantCulture);
                                            s.ReopenDateText = picked.BusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                                        }
                                        else
                                        {
                                            s.ReopenIdText = string.Empty;
                                        }
                                    }))
                            )
                            : null,
                        Grid(compact ? "Auto,Auto,Auto" : "Auto", compact ? "*" : "1*,1*,Auto",
                            new ShinyTextEntry().Placeholder("Or enter Session ID").Text(State.ReopenIdText).OnTextChanged((_, e) => SetState(s => s.ReopenIdText = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                            new ShinyTextEntry().Placeholder("Date (YYYY-MM-DD)").Text(State.ReopenDateText).OnTextChanged((_, e) => SetState(s => s.ReopenDateText = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1),
                            new ShinyButton().Text("Lookup").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Tonal).IsBusy(busy).HeightRequest(40).OnClicked(LookupReopenTargetAsync).GridRow(compact ? 2 : 0).GridColumn(compact ? 0 : 2)
                        ).ColumnSpacing(8).RowSpacing(8),

                        State.ReopenTarget is { } reopenTarget
                            ? Border(
                                VStack(8,
                                    UiHelpers.InfoRow("Shift", reopenTarget.Title),
                                    UiHelpers.InfoRow("Business Date", reopenTarget.Date.ToString("MMM d, yyyy")),
                                    UiHelpers.InfoRow("Closed At", reopenTarget.ClosedAt.ToLocalTime().ToString("MMM d, yyyy HH:mm")),
                                    new ShinyTextEntry().Placeholder("Reason for reopening (required)").Text(State.ReopenReason).OnTextChanged((_, e) => SetState(s => s.ReopenReason = e.NewTextValue ?? string.Empty)).HeightRequest(40),
                                    new ShinyButton().Text("Confirm Reopen").Type(ButtonType.Critical).Appearance(ButtonAppearance.Filled).IsBusy(busy).HeightRequest(38).HStart().OnClicked(ConfirmReopenAsync)
                                ).Padding(12)
                            ).BackgroundColor(BrandTheme.WarningSoft).Stroke(BrandTheme.WarningSoftBorder).StrokeThickness(1).StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius))
                            : null
                    ),
                    padding: 16)
            ).Padding(pad)
        );
    }
}
