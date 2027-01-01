using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Toast;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

/// <summary>
/// Live End-of-Day checklist surfacing open/uncounted drawers, active parked carts,
/// pending Card/Wallet clearing batches, pending COD deliveries, and daily profit/cash summary.
/// </summary>
public sealed partial class EodChecklistModal : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] ICashDrawerClient _drawerClient;
    [Inject] ISalesClient _salesClient;
    [Inject] IPaymentClearingClient _clearingClient;
    [Inject] IDeliveryClearingClient _deliveryClient;
    [Inject] IFinanceBookClient _financeClient;
    [Inject] IReportsClient _reportsClient;
    [Inject] AppDataCache _cache;
    [Inject] NativePrintService _printer;
    [Inject] IToaster? _toaster;

    private Action<string>? _onNavigate;
    private Action? _onClose;

    public EodChecklistModal OnNavigate(Action<string> callback) { _onNavigate = callback; return this; }
    public EodChecklistModal OnClose(Action callback) { _onClose = callback; return this; }

    public override VisualNode Render()
    {
        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var (loading, setLoading) = UseState(true);
        var (printing, setPrinting) = UseState(false);
        var (openDrawerCount, setOpenDrawerCount) = UseState(0);
        var (uncountedDrawerCount, setUncountedDrawerCount) = UseState(0);
        var (parkedCartCount, setParkedCartCount) = UseState(0);
        var (pendingClearingCount, setPendingClearingCount) = UseState(0);
        var (pendingClearingAmount, setPendingClearingAmount) = UseState(0m);
        var (pendingCodCount, setPendingCodCount) = UseState(0);
        var (onlineDeliveryEnabled, setOnlineDeliveryEnabled) = UseState(false);
        var (overview, setOverview) = UseState<DayOverview?>(null);
        var (todayProfit, setTodayProfit) = UseState<decimal?>(null);
        var (todayRevenue, setTodayRevenue) = UseState<decimal?>(null);

        var mountedRef = UseRef(true);

        async Task LoadChecklistAsync()
        {
            setLoading(true);
            var today = DateOnly.FromDateTime(DateTime.Today);

            var drawerTask = _drawerClient.GetCashDrawerAsync().ToResultAsync();
            var salesOptTask = _salesClient.OptionsAsync().ToResultAsync();
            var overviewTask = _financeClient.GetOverviewAsync().ToResultAsync();
            var clearingTask = _clearingClient.ReadAsync().ToResultAsync();
            var plTask = _reportsClient.GetProfitLossAsync("day", today, today, null).ToResultAsync();

            await Task.WhenAll(drawerTask, salesOptTask, overviewTask, clearingTask, plTask);
            if (!mountedRef.Current) return;

            var deliveryOn = false;
            if (salesOptTask.Result.TryGetOk(out var sOpts) && sOpts is not null)
            {
                deliveryOn = sOpts.OnlineDeliveryEnabled;
                setParkedCartCount(sOpts.Drafts.Length);
            }
            setOnlineDeliveryEnabled(deliveryOn);

            if (drawerTask.Result.TryGetOk(out var drw) && drw is not null)
            {
                var openCount = drw.Locations.Count(l => l.SessionId.HasValue && l.SessionId.Value > 0);
                var uncounted = drw.Locations.Count(l => !l.LastCountedAt.HasValue || DateOnly.FromDateTime(l.LastCountedAt.Value.ToLocalTime().DateTime) < today);
                setOpenDrawerCount(openCount);
                setUncountedDrawerCount(uncounted);
            }

            if (overviewTask.Result.TryGetOk(out var ov) && ov is not null)
            {
                setOverview(ov);
            }

            if (clearingTask.Result.TryGetOk(out var clr) && clr is not null)
            {
                setPendingClearingCount(clr.PendingSales.Count);
                setPendingClearingAmount(clr.PendingSales.Sum(s => s.GrossAmount));
            }

            if (plTask.Result.TryGetOk(out var pl) && pl is not null)
            {
                setTodayRevenue(pl.Revenue);
                setTodayProfit(ProfitLossCalculator.NetProfit(pl));
            }

            if (deliveryOn)
            {
                var codRes = await _deliveryClient.ReadAsync().ToResultAsync();
                if (mountedRef.Current && codRes.TryGetOk(out var cod) && cod is not null)
                {
                    setPendingCodCount(cod.PendingDeliveries.Count);
                }
            }

            if (mountedRef.Current) setLoading(false);
        }

        async Task PrintEodPdfAsync()
        {
            if (printing) return;
            setPrinting(true);
            var res = await ResultTaskExtensions.TryAsync(async () =>
            {
                var breakdown = new List<(string Label, decimal Amount)>
                {
                    ("Daily Revenue", todayRevenue ?? 0m),
                    ("Daily Net Profit", todayProfit ?? 0m),
                    ("Pending Card/Wallet", pendingClearingAmount)
                };
                var pdf = InvoicePdfRenderer.RenderShiftReportPdf(
                    "EOD Summary Report",
                    _brand.StoreName,
                    "All Locations",
                    _session.CurrentSession?.Username ?? "Manager",
                    DateTimeOffset.Now,
                    overview?.OpeningCash ?? 0m,
                    overview?.CashIn ?? 0m,
                    overview?.CashOut ?? 0m,
                    overview?.ExpectedCash ?? 0m,
                    null,
                    null,
                    breakdown,
                    currency,
                    thermal80mm: false);
                return await _printer.PrintPdfAsync(pdf, $"EOD_Summary_{DateTime.Now:yyyyMMdd}.pdf", "EOD Summary Report");
            });
            setPrinting(false);
            if (res.IsFailure && _toaster is not null)
            {
                await _toaster.DangerAsync($"Print failed: {res.UserMessage()}");
            }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            _ = LoadChecklistAsync();
            return () => { mountedRef.Current = false; };
        }, []);

        VisualNode CheckRow(string title, string detail, bool isClear, string navKey, string cta) =>
            Border(
                Grid("Auto", "*,Auto",
                    VStack(2,
                        HStack(8,
                            new PillView()
                                .Text(isClear ? "CLEAR" : "ACTION")
                                .Type(isClear ? PillType.Success : PillType.Warning)
                                .FontSize(9)
                                .VCenter(),
                            Label(title)
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(13)
                                .FontAttributes(FontAttributes.Bold)
                                .LineBreakMode(LineBreakMode.TailTruncation)
                                .VCenter()
                        ),
                        Label(detail)
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(11)
                    ).GridColumn(0),
                    new ShinyButton()
                        .Text(cta)
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .HeightRequest(32)
                        .OnClicked(() =>
                        {
                            _onClose?.Invoke();
                            _onNavigate?.Invoke(navKey);
                        })
                        .VCenter()
                        .GridColumn(1)
                ).Padding(12, 10)
            )
            .BackgroundColor(BrandTheme.CardElevated)
            .Stroke(isClear ? BrandTheme.SuccessSoftBorder : BrandTheme.WarningSoftBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));

        return Grid("*", "*",
            BoxView()
                .Color(Color.FromArgb("#99000000"))
                .HFill()
                .VFill()
                .OnTapped(() => _onClose?.Invoke()),

            Border(
                VStack(12,
                    Grid("Auto", "*,Auto",
                        VStack(2,
                            Label("End-of-Day Checklist")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(18)
                                .FontAttributes(FontAttributes.Bold),
                            Label($"Live store closeout verification · {DateTime.Now:MMM d, yyyy}")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(12)
                        ).GridColumn(0),
                        new ShinyButton()
                            .Text("Close")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(34)
                            .OnClicked(() => _onClose?.Invoke())
                            .GridColumn(1)
                    ),

                    loading
                        ? UiHelpers.EmptyState("Checking store status…", "Scanning drawers, parked carts, clearing batches, and daily profit.")
                        : VStack(8,
                            CheckRow(
                                "Cash Drawers",
                                $"{openDrawerCount} open shift(s) · {uncountedDrawerCount} uncounted today",
                                openDrawerCount == 0 && uncountedDrawerCount == 0,
                                "money",
                                "Open Drawer"),
                            CheckRow(
                                "Parked POS Carts",
                                parkedCartCount == 0 ? "No active parked carts" : $"{parkedCartCount} parked cart(s) waiting",
                                parkedCartCount == 0,
                                "pos",
                                "Open POS"),
                            CheckRow(
                                "Card & Wallet Clearing",
                                pendingClearingCount == 0 ? "All batches settled" : $"{pendingClearingCount} unsettled sale(s) · {UiHelpers.Money(pendingClearingAmount, currency)}",
                                pendingClearingCount == 0,
                                "money",
                                "Clearing"),
                            onlineDeliveryEnabled
                                ? CheckRow(
                                    "Pending COD Deliveries",
                                    pendingCodCount == 0 ? "No pending COD orders" : $"{pendingCodCount} delivery order(s) pending",
                                    pendingCodCount == 0,
                                    "money",
                                    "COD Queue")
                                : null,

                            // Daily Profit & Cash Summary
                            Border(
                                Grid("Auto", "*,*,*",
                                    VStack(2,
                                        Label("REVENUE")
                                            .TextColor(BrandTheme.TextMuted).FontSize(9).FontAttributes(FontAttributes.Bold),
                                        Label(todayRevenue.HasValue ? UiHelpers.ShortMoney(todayRevenue.Value, currency) : "—")
                                            .TextColor(BrandTheme.PrimaryText).FontSize(16).FontAttributes(FontAttributes.Bold)
                                    ).GridColumn(0),
                                    VStack(2,
                                        Label("NET PROFIT")
                                            .TextColor(BrandTheme.TextMuted).FontSize(9).FontAttributes(FontAttributes.Bold),
                                        Label(todayProfit.HasValue ? UiHelpers.ShortMoney(todayProfit.Value, currency) : "—")
                                            .TextColor((todayProfit ?? 0m) >= 0m ? BrandTheme.Success : BrandTheme.Danger)
                                            .FontSize(16).FontAttributes(FontAttributes.Bold)
                                    ).GridColumn(1),
                                    VStack(2,
                                        Label("EXPECTED CASH")
                                            .TextColor(BrandTheme.TextMuted).FontSize(9).FontAttributes(FontAttributes.Bold),
                                        Label(overview is not null ? UiHelpers.ShortMoney(overview.ExpectedCash, currency) : "—")
                                            .TextColor(BrandTheme.TextPrimary).FontSize(16).FontAttributes(FontAttributes.Bold)
                                    ).GridColumn(2)
                                ).Padding(14, 12)
                            )
                            .BackgroundColor(BrandTheme.SurfaceSubtle)
                            .Stroke(BrandTheme.CardBorder)
                            .StrokeThickness(1)
                            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius)),

                            HStack(8,
                                new ShinyButton()
                                    .Text(printing ? "Preparing…" : "Print EOD Summary PDF")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Filled)
                                    .IsBusy(printing)
                                    .HeightRequest(40)
                                    .OnClicked(PrintEodPdfAsync),
                                new ShinyButton()
                                    .Text("Refresh")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(40)
                                    .OnClicked(LoadChecklistAsync)
                            )
                        )
                ).Padding(20)
            )
            .MaximumWidthRequest(580)
            .HFill()
            .VCenter()
            .Margin(16)
            .BackgroundColor(BrandTheme.CardSurface)
            .Stroke(BrandTheme.CardBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.CardRadius))
        );
    }
}
