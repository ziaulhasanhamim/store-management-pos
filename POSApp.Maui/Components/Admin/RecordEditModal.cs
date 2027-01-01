using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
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

public sealed partial class RecordEditModal : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IAdminClient _adminClient;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] IDialogService? _dialogs;
    [Inject] IToaster? _toaster;

    private string _kind = "sale";
    private int _recordId;
    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onClose;
    private Action<RecordActionResultDto>? _onChanged;

    public RecordEditModal Kind(string kind)
    {
        _kind = kind;
        return this;
    }

    public RecordEditModal RecordId(int id)
    {
        _recordId = id;
        return this;
    }

    public RecordEditModal Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public RecordEditModal OnClose(Action onClose)
    {
        _onClose = onClose;
        return this;
    }

    public RecordEditModal OnChanged(Action<RecordActionResultDto> onChanged)
    {
        _onChanged = onChanged;
        return this;
    }

    public override VisualNode Render()
    {
        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var compact = _tier == LayoutTier.Phone;
        var canManage = _session.CurrentSession?.HasPermission("ManageUsers") == true;

        var (snapshot, setSnapshot) = UseState<RecordEditSnapshotDto?>(null);
        var (loading, setLoading) = UseState(true);
        var (saving, setSaving) = UseState(false);
        var (error, setError) = UseState<string?>(null);
        var (partyId, setPartyId) = UseState<int?>(null);
        var (timestampText, setTimestampText) = UseState(string.Empty);
        var (reason, setReason) = UseState(string.Empty);

        var mountedRef = UseRef(true);
        var loadCtsRef = UseRef<CancellationTokenSource?>(null);

        async Task LoadAsync()
        {
            if (_recordId <= 0 || string.IsNullOrWhiteSpace(_kind))
            {
                setLoading(false);
                setError("Invalid record reference.");
                return;
            }
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);
            setLoading(true);
            setError(null);

            var res = await _adminClient.GetRecordAsync(_kind, _recordId, ct).ToResultAsync(ct);
            if (!mountedRef.Current || ct.IsCancellationRequested)
            {
                RequestCancellation.ReleaseOwned(loadCtsRef, cts);
                return;
            }
            RequestCancellation.ReleaseOwned(loadCtsRef, cts);
            setLoading(false);

            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError(res.UserMessage("Unable to load record."));
                return;
            }
            if (!res.TryGetOk(out var dto) || dto is null)
            {
                setSnapshot(null);
                setError($"Record {_kind} #{_recordId} was not found.");
                return;
            }

            setSnapshot(dto);
            setPartyId(dto.PartyId);
            setTimestampText(dto.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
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
        }, [_kind, _recordId]);

        async Task SaveUpdateAsync()
        {
            if (saving || snapshot is null) return;
            var trimmedReason = reason.Trim();
            if (string.IsNullOrWhiteSpace(trimmedReason))
            {
                setError("Enter a mandatory audit reason before saving changes.");
                return;
            }

            DateTimeOffset? newTs = null;
            if (snapshot.CanEditTimestamp && !string.IsNullOrWhiteSpace(timestampText))
            {
                if (!DateTimeOffset.TryParse(timestampText.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsedTs))
                {
                    setError("Enter a valid timestamp in YYYY-MM-DD HH:mm format.");
                    return;
                }
                newTs = parsedTs;
            }

            setSaving(true);
            setError(null);
            var req = new RecordEditRequest(
                PartyId: snapshot.CanEditParty ? partyId : snapshot.PartyId,
                NewTimestamp: newTs,
                Reason: trimmedReason,
                ExpectedRevision: snapshot.Revision,
                ConfirmRemoval: false);

            var res = await _adminClient.UpdateRecordAsync(snapshot.Kind, snapshot.Id, req).ToResultAsync();
            if (!mountedRef.Current) return;
            setSaving(false);

            if (res.IsFailure)
            {
                setError(res.UserMessage("Unable to update record."));
                return;
            }
            if (res.TryGetOk(out var result) && result is not null)
            {
                CacheInvalidator.InvalidateAll(_cache);
                _essentials.HapticClick();
                if (_toaster is not null) await _toaster.SuccessAsync(result.Message);
                setReason(string.Empty);
                _onChanged?.Invoke(result);
                await LoadAsync();
            }
        }

        async Task VoidOrDeleteAsync()
        {
            if (saving || snapshot is null) return;
            var trimmedReason = reason.Trim();
            if (string.IsNullOrWhiteSpace(trimmedReason))
            {
                setError("Enter a mandatory audit reason before voiding or deleting this record.");
                return;
            }

            var verb = snapshot.IsSetupKind ? "Archive / Delete" : "Void / Delete";
            if (_dialogs is not null)
            {
                var effectSummary = snapshot.StockEffects.Count > 0
                    ? $"\nThis will reverse {snapshot.StockEffects.Count} stock effect(s)."
                    : string.Empty;
                var ok = await _dialogs.Confirm(
                    $"{verb} Record?",
                    $"{verb} {snapshot.Kind} #{snapshot.Id} ({snapshot.Name})?{effectSummary}\nReason: {trimmedReason}",
                    verb,
                    "Cancel");
                if (!ok) return;
            }

            setSaving(true);
            setError(null);
            var req = new RecordEditRequest(
                PartyId: snapshot.PartyId,
                Reason: trimmedReason,
                ExpectedRevision: snapshot.Revision,
                ConfirmRemoval: true);

            var res = await _adminClient.DeleteRecordAsync(snapshot.Kind, snapshot.Id, req).ToResultAsync();
            if (!mountedRef.Current) return;
            setSaving(false);

            if (res.IsFailure)
            {
                setError(res.UserMessage("Unable to void/delete record."));
                return;
            }
            if (res.TryGetOk(out var result) && result is not null)
            {
                CacheInvalidator.InvalidateAll(_cache);
                _essentials.HapticLongPress();
                if (_toaster is not null) await _toaster.SuccessAsync(result.Message);
                setReason(string.Empty);
                _onChanged?.Invoke(result);
                await LoadAsync();
            }
        }

        if (!canManage)
        {
            return UiHelpers.Card(
                VStack(12,
                    UiHelpers.EmptyState("Admin permission required", "You need the Manage Users permission to edit or void records."),
                    _onClose is not null
                        ? new ShinyButton()
                            .Text("Close")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(38)
                            .HStart()
                            .OnClicked(_onClose)
                        : null
                ),
                padding: 20);
        }

        var partyOptions = snapshot?.Parties ?? [];

        return Border(
            Grid("Auto,1,*", "*",
                // Header
                Grid("Auto", "*,Auto",
                    VStack(2,
                        HStack(8,
                            Label($"Admin Record Editor · {_kind} #{_recordId}")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(compact ? 16 : 18)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter(),
                            snapshot?.Deleted == true
                                ? new PillView().Text("VOIDED / DELETED").Type(PillType.Critical).FontSize(10).VCenter()
                                : snapshot is not null
                                    ? new PillView().Text("ACTIVE").Type(PillType.Success).FontSize(10).VCenter()
                                    : null
                        ),
                        Label(snapshot?.Name ?? "Loading record details…")
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(12)
                            .LineBreakMode(LineBreakMode.TailTruncation)
                    ).GridColumn(0),
                    HStack(6,
                        new ShinyButton()
                            .Text("Refresh")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(34)
                            .IsBusy(loading)
                            .OnClicked(LoadAsync),
                        _onClose is not null
                            ? new ShinyButton()
                                .Text("Close")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Tonal)
                                .HeightRequest(34)
                                .OnClicked(_onClose)
                            : null
                    ).VCenter().GridColumn(1)
                )
                .Padding(16, 12)
                .GridRow(0),

                BoxView().HeightRequest(1).Color(BrandTheme.CardBorder).HFill().GridRow(1),

                ScrollView(
                    VStack(14,
                        error is not null ? UiHelpers.ErrorBanner(error) : null,

                        loading && snapshot is null
                            ? UiHelpers.EmptyState("Loading record…", "Fetching snapshot, stock effects, and change history.")
                            : snapshot is null
                                ? null
                                : VStack(14,
                                    // Summary Card
                                    UiHelpers.Card(
                                        VStack(6,
                                            Label("Record Summary").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                                            UiHelpers.InfoRow("Kind / ID", $"{snapshot.Kind} #{snapshot.Id}"),
                                            UiHelpers.InfoRow("Title", snapshot.Name),
                                            UiHelpers.InfoRow("Timestamp", snapshot.At.ToLocalTime().ToString("MMM d, yyyy HH:mm", CultureInfo.InvariantCulture)),
                                            snapshot.Total.HasValue
                                                ? UiHelpers.InfoRow("Total", UiHelpers.Money(snapshot.Total.Value, currency))
                                                : null,
                                            snapshot.Paid.HasValue
                                                ? UiHelpers.InfoRow("Paid", UiHelpers.Money(snapshot.Paid.Value, currency))
                                                : null,
                                            UiHelpers.InfoRow("Revision", string.IsNullOrWhiteSpace(snapshot.Revision) ? "—" : snapshot.Revision)
                                        ),
                                        padding: 14),

                                    // Reversal Stock Effects
                                    snapshot.StockEffects.Count > 0
                                        ? UiHelpers.Card(
                                            VStack(8,
                                                [
                                                    Label($"Reversal Stock Effects ({snapshot.StockEffects.Count})")
                                                        .TextColor(BrandTheme.WarningSoftFg).FontSize(14).FontAttributes(FontAttributes.Bold),
                                                    Label("Voiding or deleting this record will apply the following net stock changes:")
                                                        .TextColor(BrandTheme.TextMuted).FontSize(11).LineBreakMode(LineBreakMode.WordWrap),
                                                    ..snapshot.StockEffects.Select(e =>
                                                        UiHelpers.InfoRow(
                                                            e.Product,
                                                            $"{(e.Quantity >= 0 ? "+" : "")}{e.Quantity:0.###} {e.Unit}",
                                                            e.Quantity >= 0 ? BrandTheme.Success : BrandTheme.Danger))
                                                ]
                                            ),
                                            padding: 14)
                                        : null,

                                    // Edit & Void Actions
                                    !snapshot.Deleted
                                        ? UiHelpers.Card(
                                            VStack(10,
                                                Label("Corrections & Audit Action")
                                                    .TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),

                                                snapshot.CanEditParty && partyOptions.Count > 0
                                                    ? VStack(4,
                                                        Label(snapshot.Kind == "purchase" ? "Reassign Supplier" : "Reassign Customer")
                                                            .TextColor(BrandTheme.TextSecondary).FontSize(11).FontAttributes(FontAttributes.Bold),
                                                        new SearchablePicker<RecordLookupOptionDto>()
                                                            .Placeholder(snapshot.Kind == "purchase" ? "Select supplier…" : "Walk-in / select customer…")
                                                            .Items(partyOptions)
                                                            .IdSelector(p => p.Id)
                                                            .LabelSelector(p => p.Name)
                                                            .SelectedId(partyId)
                                                            .AllowClear(snapshot.Kind != "purchase")
                                                            .OnSelectedId(setPartyId)
                                                    )
                                                    : null,

                                                snapshot.CanEditTimestamp
                                                    ? VStack(4,
                                                        Label("Timestamp (YYYY-MM-DD HH:mm)")
                                                            .TextColor(BrandTheme.TextSecondary).FontSize(11).FontAttributes(FontAttributes.Bold),
                                                        new ShinyTextEntry()
                                                            .Placeholder("YYYY-MM-DD HH:mm")
                                                            .Text(timestampText)
                                                            .OnTextChanged((_, e) => setTimestampText(e.NewTextValue ?? string.Empty))
                                                            .HeightRequest(40)
                                                    )
                                                    : null,

                                                VStack(4,
                                                    Label("Audit Reason (required)")
                                                        .TextColor(BrandTheme.TextSecondary).FontSize(11).FontAttributes(FontAttributes.Bold),
                                                    new ShinyTextEntry()
                                                        .Placeholder("Explain why this record is being modified or voided…")
                                                        .Text(reason)
                                                        .OnTextChanged((_, e) => setReason(e.NewTextValue ?? string.Empty))
                                                        .HeightRequest(42)
                                                ),

                                                new ShinyFlexLayout([
                                                    snapshot.CanEditParty || snapshot.CanEditTimestamp
                                                        ? new ShinyButton()
                                                            .Text(saving ? "Saving…" : "Save Changes")
                                                            .Type(ButtonType.Primary)
                                                            .Appearance(ButtonAppearance.Filled)
                                                            .IsBusy(saving)
                                                            .IsEnabled(!saving)
                                                            .HeightRequest(40)
                                                            .OnClicked(SaveUpdateAsync)
                                                        : null,
                                                    new ShinyButton()
                                                        .Text(saving ? "Processing…" : snapshot.IsSetupKind ? "Archive / Delete Record" : "Void / Delete Record")
                                                        .Type(ButtonType.Critical)
                                                        .Appearance(ButtonAppearance.Filled)
                                                        .IsBusy(saving)
                                                        .IsEnabled(!saving)
                                                        .HeightRequest(40)
                                                        .OnClicked(VoidOrDeleteAsync)
                                                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6)
                                            ),
                                            padding: 14)
                                        : UiHelpers.ErrorBanner("This record is already voided or deleted. Review its audit history below."),

                                    // Change History
                                    UiHelpers.Card(
                                        VStack(8,
                                            Label($"Audit History ({snapshot.History.Count})")
                                                .TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                                            snapshot.History.Count == 0
                                                ? Label("No prior admin changes recorded for this record.")
                                                    .TextColor(BrandTheme.TextMuted).FontSize(12)
                                                : VStack(6,
                                                    snapshot.History.Select(h =>
                                                        Border(
                                                            VStack(2,
                                                                Grid("Auto", "*,Auto",
                                                                    Label(h.Action).TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold).GridColumn(0),
                                                                    Label(h.At.ToLocalTime().ToString("MMM d, yyyy HH:mm", CultureInfo.InvariantCulture)).TextColor(BrandTheme.TextMuted).FontSize(10).GridColumn(1)
                                                                ),
                                                                Label($"By {h.Actor}: {h.Reason}")
                                                                    .TextColor(BrandTheme.TextSecondary).FontSize(11).LineBreakMode(LineBreakMode.WordWrap)
                                                            ).Padding(10, 7)
                                                        )
                                                        .BackgroundColor(BrandTheme.CardElevated)
                                                        .Stroke(BrandTheme.CardBorder)
                                                        .StrokeThickness(1)
                                                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                                                )
                                        ),
                                        padding: 14)
                                )
                    )
                    .Padding(16)
                ).GridRow(2)
            )
        )
        .BackgroundColor(BrandTheme.CardSurface)
        .Stroke(BrandTheme.CardBorder)
        .StrokeThickness(1)
        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.CardRadius));
    }
}
