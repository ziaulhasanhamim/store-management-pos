using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Extensions.DependencyInjection;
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
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed class TradingCalendarView : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;

    public TradingCalendarView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public override VisualNode Render()
    {
        var adminClient = Component.Services.GetRequiredService<IAdminClient>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var dialogs = Component.Services.GetService<IDialogService>();
        var toaster = Component.Services.GetService<IToaster>();

        var compact = _tier == LayoutTier.Phone;
        var pad = new Thickness(compact ? 14 : 20);
        var today = DateOnly.FromDateTime(DateTime.Today);

        var (year, setYear) = UseState(today.Year);
        var (data, setData) = UseState<TradingCalendarPageData?>(null);
        var (loading, setLoading) = UseState(false);
        var (saving, setSaving) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var (dateText, setDateText) = UseState(today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var (locationId, setLocationId) = UseState<int?>(null);
        var (reason, setReason) = UseState(string.Empty);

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
            SafeSet(() => { setLoading(true); setError(null); });
            try
            {
                var res = await adminClient.GetCalendarAsync(year, CancellationToken.None);
                if (!ct.IsCancellationRequested) SafeSet(() => setData(res));
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setError($"Unable to load trading calendar. {ex.Message}"));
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
            _ = LoadAsync();
        }, [year]);

        async Task MarkClosedAsync()
        {
            if (saving) return;
            if (!DateOnly.TryParseExact(dateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                SafeSet(() => setError("Enter a valid date in YYYY-MM-DD format."));
                return;
            }
            SafeSet(() => { setSaving(true); setError(null); });
            try
            {
                await adminClient.MarkClosedDayAsync(new MarkNonTradingDayInput
                {
                    Date = date,
                    StockLocationId = locationId,
                    Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim()
                }, CancellationToken.None);
                essentials.HapticClick();
                if (toaster is not null) await toaster.SuccessAsync($"Marked {date:MMM d, yyyy} as non-trading.");
                SafeSet(() => setReason(string.Empty));
                if (date.Year != year) SafeSet(() => setYear(date.Year));
                else await LoadAsync();
            }
            catch (Exception ex) { SafeSet(() => setError(ex.Message)); }
            finally { SafeSet(() => setSaving(false)); }
        }

        async Task RemoveClosureAsync(NonTradingDayDto row)
        {
            if (saving) return;
            if (dialogs is not null)
            {
                var ok = await dialogs.Confirm(
                    "Remove Closure",
                    $"Re-open {row.Date:MMM d, yyyy} ({row.LocationName ?? "All locations"}) as a trading day?",
                    "Remove",
                    "Cancel");
                if (!ok) return;
            }
            SafeSet(() => { setSaving(true); setError(null); });
            try
            {
                await adminClient.RemoveClosedDayAsync(row.Id, CancellationToken.None);
                essentials.HapticClick();
                if (toaster is not null) await toaster.InfoAsync($"Removed closure for {row.Date:MMM d, yyyy}.");
                await LoadAsync();
            }
            catch (Exception ex) { SafeSet(() => setError(ex.Message)); }
            finally { SafeSet(() => setSaving(false)); }
        }

        return ScrollView(
            VStack(14,
                new ShinyFlexLayout([
                    Label("Trading Calendar").TextColor(BrandTheme.TextPrimary).FontSize(17).FontAttributes(FontAttributes.Bold).VCenter(),
                    new ShinyButton().Text("‹ Prev Year").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).OnClicked(() => setYear(year - 1)),
                    new PillView().Text(year.ToString(CultureInfo.InvariantCulture)).Type(PillType.Info).FontSize(12).VCenter(),
                    new ShinyButton().Text("Next Year ›").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).OnClicked(() => setYear(year + 1)),
                    new ShinyButton().Text(loading ? "Loading…" : "Refresh").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Tonal).IsBusy(loading).HeightRequest(34).OnClicked(LoadAsync)
                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6),

                error is not null ? UiHelpers.ErrorBanner(error) : null,

                UiHelpers.Card(
                    VStack(10,
                        Label("Mark Non-Trading Day").TextColor(BrandTheme.TextPrimary).FontSize(15).FontAttributes(FontAttributes.Bold),
                        Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "1*,1.8*",
                            new ShinyTextEntry().Placeholder("Date (YYYY-MM-DD)").Text(dateText).OnTextChanged((_, e) => setDateText(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                            new ShinyTextEntry().Placeholder("Reason (e.g., Holiday, Maintenance)").Text(reason).OnTextChanged((_, e) => setReason(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1)
                        ).ColumnSpacing(8).RowSpacing(8),
                        data?.Locations.Count > 0
                            ? new ShinyFlexLayout([
                                UiHelpers.Chip("All Locations", !locationId.HasValue, () => setLocationId(null)),
                                ..data.Locations.Select(loc => (VisualNode)UiHelpers.Chip(loc.Name, locationId == loc.Id, () => setLocationId(loc.Id)))
                            ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
                            : null,
                        new ShinyButton()
                            .Text(saving ? "Saving…" : "Mark Closed Day")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .IsBusy(saving)
                            .HeightRequest(40)
                            .HStart()
                            .OnClicked(MarkClosedAsync)
                    ),
                    padding: 16),

                UiHelpers.Card(
                    VStack(8,
                        Label($"Closed / Non-Trading Days in {year} ({data?.Closures.Count ?? 0})")
                            .TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                        data is null || data.Closures.Count == 0
                            ? UiHelpers.EmptyState($"No closures in {year}", "All days are marked as trading days.")
                            : VStack(6,
                                data.Closures.OrderBy(c => c.Date).Select(c =>
                                    Border(
                                        Grid("Auto", "*,Auto",
                                            VStack(2,
                                                HStack(6,
                                                    Label(c.Date.ToString("ddd, MMM d, yyyy")).TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                                                    new PillView().Text(c.LocationName ?? "All locations").Type(PillType.Warning).FontSize(10)
                                                ),
                                                Label($"{(string.IsNullOrWhiteSpace(c.Reason) ? "No reason specified" : c.Reason)} · by {c.MarkedByName}")
                                                    .TextColor(BrandTheme.TextMuted).FontSize(11)
                                            ).GridColumn(0),
                                            new ShinyButton()
                                                .Text("Remove")
                                                .Type(ButtonType.Critical)
                                                .Appearance(ButtonAppearance.Outlined)
                                                .HeightRequest(32)
                                                .IsEnabled(!saving)
                                                .VCenter()
                                                .OnClicked(() => RemoveClosureAsync(c))
                                                .GridColumn(1)
                                        ).Padding(10, 8)
                                    )
                                    .BackgroundColor(BrandTheme.CardElevated)
                                    .Stroke(BrandTheme.CardBorder)
                                    .StrokeThickness(1)
                                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                            )
                    ),
                    padding: 16)
            ).Padding(pad)
        );
    }
}
