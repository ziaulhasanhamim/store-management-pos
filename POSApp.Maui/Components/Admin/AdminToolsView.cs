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
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Dialogs;
using Shiny.Maui.Controls.Toast;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed partial class AdminToolsView : HookComponent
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

    public AdminToolsView Tier(LayoutTier tier)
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

        var (busy, setBusy) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        // Date Corrections state
        var (recordType, setRecordType) = UseState("sale");
        var (query, setQuery) = UseState(string.Empty);
        var (candidates, setCandidates) = UseState<IReadOnlyList<DateCorrectionCandidate>>([]);
        var (selectedIds, setSelectedIds) = UseState<HashSet<int>>([]);
        var (newTimestampText, setNewTimestampText) = UseState($"{today:yyyy-MM-dd} 12:00");
        var (corrReason, setCorrReason) = UseState(string.Empty);

        // Balance Integrity Checks state
        var (checksRun, setChecksRun) = UseState(false);
        var (issues, setIssues) = UseState<IReadOnlyList<BalanceIssue>>([]);

        // Reopen Closed Shift state (backend supports kind = "drawer")
        var (reopenIdText, setReopenIdText) = UseState(string.Empty);
        var (reopenDateText, setReopenDateText) = UseState(today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var (recentClosedSessions, setRecentClosedSessions) = UseState<IReadOnlyList<CashSessionRow>>([]);
        var (reopenTarget, setReopenTarget) = UseState<ReopenTarget?>(null);
        var (reopenReason, setReopenReason) = UseState(string.Empty);

        // Record Edit / Void modal state
        var (editingRecord, setEditingRecord) = UseState<(string Kind, int Id)?>(null);
        var (directKind, setDirectKind) = UseState("sale");
        var (directIdText, setDirectIdText) = UseState(string.Empty);

        var mountedRef = UseRef(true);
        var opCtsRef = UseRef<CancellationTokenSource?>(null);

        UseEffect(() =>
        {
            mountedRef.Current = true;
            _ = ResultTaskExtensions.TryAsync(async () =>
            {
                var page = await _drawerClient.GetCashDrawerAsync(sessionPage: 1, pageSize: 30);
                if (!mountedRef.Current) return false;
                var closed = page.Recent.Where(s => s.ClosedAt.HasValue).ToList();
                setRecentClosedSessions(closed);
                return true;
            });
            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(opCtsRef);
            };
        }, []);

        async Task SearchCandidatesAsync()
        {
            if (busy) return;
            var cts = RequestCancellation.Replace(opCtsRef, out var ct);
            setBusy(true); setError(null); setSelectedIds([]);
            try
            {
                var found = await _adminClient.SearchDateCorrectionsAsync(
                    recordType: recordType,
                    query: string.IsNullOrWhiteSpace(query) ? null : query.Trim(),
                    limit: 50,
                    ct: ct);
                if (mountedRef.Current && !ct.IsCancellationRequested) setCandidates(found);
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { if (mountedRef.Current && !ct.IsCancellationRequested) setError(ex.Message); }
            finally
            {
                if (mountedRef.Current && !ct.IsCancellationRequested) setBusy(false);
                RequestCancellation.ReleaseOwned(opCtsRef, cts);
            }
        }

        void ToggleCandidate(int id)
        {
            var next = new HashSet<int>(selectedIds);
            if (!next.Add(id)) next.Remove(id);
            setSelectedIds(next);
        }

        async Task ApplyDateCorrectionsAsync()
        {
            if (busy) return;
            if (selectedIds.Count == 0)
            {
                setError("Select at least one record to rewrite its timestamp.");
                return;
            }
            if (string.IsNullOrWhiteSpace(corrReason))
            {
                setError("A mandatory audit reason is required for date corrections.");
                return;
            }
            if (!DateTimeOffset.TryParse(newTimestampText.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var newTs))
            {
                setError("Enter a valid timestamp (e.g., 2026-12-30 14:30).");
                return;
            }
            if (_dialogs is not null)
            {
                var ok = await _dialogs.Confirm(
                    "Rewrite Timestamps",
                    $"Rewrite timestamp for {selectedIds.Count} {recordType} record(s) to {newTs.ToLocalTime():MMM d, yyyy HH:mm}?",
                    "Apply",
                    "Cancel");
                if (!ok) return;
            }
            setBusy(true); setError(null);
            try
            {
                var updated = await _adminClient.BulkDateCorrectionsAsync(new BulkDateCorrectionInput(
                    recordType,
                    selectedIds.ToArray(),
                    newTs,
                    corrReason.Trim()), CancellationToken.None);
                _essentials.HapticLongPress();
                if (_toaster is not null) await _toaster.SuccessAsync($"Updated {updated} record timestamp(s).");
                setSelectedIds([]); setCorrReason(string.Empty);
                await SearchCandidatesAsync();
            }
            catch (Exception ex) { setError(ex.Message); }
            finally { setBusy(false); }
        }

        async Task RunBalanceChecksAsync()
        {
            if (busy) return;
            var cts = RequestCancellation.Replace(opCtsRef, out var ct);
            setBusy(true); setError(null);
            try
            {
                var found = await _financeClient.GetBalanceChecksAsync(ct);
                if (!mountedRef.Current || ct.IsCancellationRequested) return;
                setIssues(found); setChecksRun(true);
                if (_toaster is not null)
                {
                    if (found.Count == 0) await _toaster.SuccessAsync("All balances passed integrity checks.");
                    else await _toaster.DangerAsync($"{found.Count} balance issue(s) detected.");
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { if (mountedRef.Current && !ct.IsCancellationRequested) setError(ex.Message); }
            finally
            {
                if (mountedRef.Current && !ct.IsCancellationRequested) setBusy(false);
                RequestCancellation.ReleaseOwned(opCtsRef, cts);
            }
        }

        async Task LookupReopenTargetAsync()
        {
            if (busy) return;
            if (!int.TryParse(reopenIdText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) || id <= 0)
            {
                setError("Enter a valid closed drawer session ID.");
                return;
            }
            if (!DateOnly.TryParseExact(reopenDateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                setError("Enter a valid date in YYYY-MM-DD format.");
                return;
            }
            var cts = RequestCancellation.Replace(opCtsRef, out var ct);
            setBusy(true); setError(null); setReopenTarget(null);
            try
            {
                var target = await _financeClient.GetReopenTargetAsync("drawer", id, date, ct);
                if (mountedRef.Current && !ct.IsCancellationRequested) setReopenTarget(target);
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { if (mountedRef.Current && !ct.IsCancellationRequested) setError(ex.Message); }
            finally
            {
                if (mountedRef.Current && !ct.IsCancellationRequested) setBusy(false);
                RequestCancellation.ReleaseOwned(opCtsRef, cts);
            }
        }

        async Task ConfirmReopenAsync()
        {
            if (busy || reopenTarget is null) return;
            if (string.IsNullOrWhiteSpace(reopenReason))
            {
                setError("Enter a mandatory reason to reopen this closed shift.");
                return;
            }
            if (_dialogs is not null)
            {
                var ok = await _dialogs.Confirm(
                    "Reopen Closed Shift",
                    $"Reopen {reopenTarget.Title} ({reopenTarget.Date:MMM d, yyyy})?",
                    "Reopen",
                    "Cancel");
                if (!ok) return;
            }
            setBusy(true); setError(null);
            try
            {
                await _financeClient.ReopenAsync(new ReopenInput
                {
                    RequestId = Guid.NewGuid(),
                    Kind = reopenTarget.Kind,
                    Id = reopenTarget.Id,
                    Date = reopenTarget.Date,
                    Revision = reopenTarget.Revision,
                    Reason = reopenReason.Trim(),
                    Confirmed = true
                }, CancellationToken.None);
                _essentials.HapticLongPress();
                if (_toaster is not null) await _toaster.SuccessAsync($"Reopened {reopenTarget.Title}.");
                setReopenTarget(null); setReopenReason(string.Empty); setReopenIdText(string.Empty);
            }
            catch (Exception ex) { setError(ex.Message); }
            finally { setBusy(false); }
        }

        if (editingRecord is { } rec)
        {
            return Grid("*", "*",
                new RecordEditModal()
                    .Kind(rec.Kind)
                    .RecordId(rec.Id)
                    .Tier(_tier)
                    .OnClose(() => setEditingRecord(null))
                    .OnChanged(_result => _ = SearchCandidatesAsync())
            )
            .Padding(pad)
            .WithKey($"admin:edit:{rec.Kind}:{rec.Id}");
        }

        return ScrollView(
            VStack(14,
                error is not null ? UiHelpers.ErrorBanner(error) : null,

                // 0. Direct Edit / Void Record
                UiHelpers.Card(
                    VStack(10,
                        Label("Edit / Void Record").TextColor(BrandTheme.TextPrimary).FontSize(15).FontAttributes(FontAttributes.Bold),
                        Label("Open any supported record to inspect stock reversal effects, reassign party, fix timestamps, or void/delete with an audit reason.")
                            .TextColor(BrandTheme.TextMuted).FontSize(11).LineBreakMode(LineBreakMode.WordWrap),
                        new ShinyFlexLayout([
                            ..new[] { ("sale", "Sale"), ("purchase", "Purchase"), ("stock-adjustment", "Adjustment"), ("stock-take", "Stock Take"), ("stock-transfer", "Transfer"), ("payroll", "Payroll"), ("debt", "Debt"), ("cash-transfer", "Cash Transfer") }
                                .Select(k => UiHelpers.Chip(k.Item2, directKind == k.Item1, () => setDirectKind(k.Item1)))
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),
                        Grid("Auto", "*,Auto",
                            new ShinyTextEntry().Placeholder("Record ID (e.g. 1024)…").Text(directIdText).OnTextChanged((_, e) => setDirectIdText(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                            new ShinyButton().Text("Edit / Void Record").Type(ButtonType.Primary).Appearance(ButtonAppearance.Filled).HeightRequest(40).Margin(8, 0, 0, 0).OnClicked(() =>
                            {
                                if (!int.TryParse(directIdText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rid) || rid <= 0)
                                {
                                    setError("Enter a valid numeric record ID.");
                                    return;
                                }
                                setError(null);
                                setEditingRecord((directKind, rid));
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
                            UiHelpers.Chip("Sales", recordType == "sale", () => { setRecordType("sale"); setCandidates([]); setSelectedIds([]); }),
                            UiHelpers.Chip("Purchases", recordType == "purchase", () => { setRecordType("purchase"); setCandidates([]); setSelectedIds([]); }),
                            UiHelpers.Chip("Expenses", recordType == "expense", () => { setRecordType("expense"); setCandidates([]); setSelectedIds([]); }),
                            UiHelpers.Chip("Payments", recordType == "payment", () => { setRecordType("payment"); setCandidates([]); setSelectedIds([]); })
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),
                        Grid("Auto", "*,Auto",
                            new ShinyTextEntry().Placeholder("Search receipt, ID, party, or note…").Text(query).OnTextChanged((_, e) => setQuery(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                            new ShinyButton().Text(busy ? "Searching…" : "Find").Type(ButtonType.Primary).Appearance(ButtonAppearance.Tonal).IsBusy(busy).HeightRequest(40).Margin(8, 0, 0, 0).OnClicked(SearchCandidatesAsync).GridColumn(1)
                        ),

                        candidates.Count > 0
                            ? VStack(6,
                                [
                                    Label($"Found {candidates.Count} candidate(s) · {selectedIds.Count} selected").TextColor(BrandTheme.TextSecondary).FontSize(12).FontAttributes(FontAttributes.Bold),
                                    ..candidates.Take(25).Select(c =>
                                    {
                                        var isSel = selectedIds.Contains(c.Id);
                                        return Border(
                                            Grid("Auto", "*,Auto,Auto",
                                                VStack(1,
                                                    Label($"[{(isSel ? "✓" : " ")}] {c.DisplayTitle}").TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold),
                                                    Label($"{c.CurrentTimestamp.ToLocalTime():MMM d, yyyy HH:mm} · {c.Reference ?? c.Details ?? ""}").TextColor(BrandTheme.TextMuted).FontSize(11).LineBreakMode(LineBreakMode.TailTruncation)
                                                ).GridColumn(0),
                                                Label(UiHelpers.Money(c.Amount, currency)).TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold).VCenter().Margin(8, 0).GridColumn(1),
                                                recordType is "sale" or "purchase"
                                                    ? new ShinyButton()
                                                        .Text("Edit / Void")
                                                        .Type(ButtonType.Secondary)
                                                        .Appearance(ButtonAppearance.Tonal)
                                                        .HeightRequest(30)
                                                        .OnClicked(() => setEditingRecord((recordType, c.Id)))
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

                        selectedIds.Count > 0
                            ? VStack(8,
                                Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "1*,1.6*",
                                    new ShinyTextEntry().Placeholder("YYYY-MM-DD HH:mm").Text(newTimestampText).OnTextChanged((_, e) => setNewTimestampText(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                                    new ShinyTextEntry().Placeholder("Audit reason (required)").Text(corrReason).OnTextChanged((_, e) => setCorrReason(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1)
                                ).ColumnSpacing(8).RowSpacing(8),
                                new ShinyButton()
                                    .Text($"Rewrite {selectedIds.Count} Record(s)")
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
                        checksRun
                            ? (issues.Count == 0
                                ? UiHelpers.SuccessBanner("All ledger balances match stored totals. Zero discrepancies found.")
                                : VStack(6,
                                    issues.Select(i =>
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
                        recentClosedSessions.Count > 0
                            ? VStack(4,
                                Label("Select Recent Closed Session")
                                    .TextColor(BrandTheme.TextSecondary).FontSize(11).FontAttributes(FontAttributes.Bold),
                                new SearchablePicker<CashSessionRow>()
                                    .Placeholder("Choose a recent closed shift…")
                                    .Items(recentClosedSessions)
                                    .IdSelector(s => s.Id)
                                    .LabelSelector(s => $"#{s.Id} · {s.Location} · {s.BusinessDate:MMM d} ({s.Cashier})")
                                    .SelectedId(int.TryParse(reopenIdText, out var parsedSid) ? parsedSid : null)
                                    .AllowClear(true)
                                    .OnSelectedItem(picked =>
                                    {
                                        if (picked is not null)
                                        {
                                            setReopenIdText(picked.Id.ToString(CultureInfo.InvariantCulture));
                                            setReopenDateText(picked.BusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                                        }
                                        else
                                        {
                                            setReopenIdText(string.Empty);
                                        }
                                    })
                            )
                            : null,
                        Grid(compact ? "Auto,Auto,Auto" : "Auto", compact ? "*" : "1*,1*,Auto",
                            new ShinyTextEntry().Placeholder("Or enter Session ID").Text(reopenIdText).OnTextChanged((_, e) => setReopenIdText(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                            new ShinyTextEntry().Placeholder("Date (YYYY-MM-DD)").Text(reopenDateText).OnTextChanged((_, e) => setReopenDateText(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1),
                            new ShinyButton().Text("Lookup").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Tonal).IsBusy(busy).HeightRequest(40).OnClicked(LookupReopenTargetAsync).GridRow(compact ? 2 : 0).GridColumn(compact ? 0 : 2)
                        ).ColumnSpacing(8).RowSpacing(8),

                        reopenTarget is not null
                            ? Border(
                                VStack(8,
                                    UiHelpers.InfoRow("Shift", reopenTarget.Title),
                                    UiHelpers.InfoRow("Business Date", reopenTarget.Date.ToString("MMM d, yyyy")),
                                    UiHelpers.InfoRow("Closed At", reopenTarget.ClosedAt.ToLocalTime().ToString("MMM d, yyyy HH:mm")),
                                    new ShinyTextEntry().Placeholder("Reason for reopening (required)").Text(reopenReason).OnTextChanged((_, e) => setReopenReason(e.NewTextValue ?? string.Empty)).HeightRequest(40),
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
