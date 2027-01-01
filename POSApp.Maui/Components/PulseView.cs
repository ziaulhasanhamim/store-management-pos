using MauiReactor;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Services;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonGroupSelectionMode = Shiny.Maui.Controls.ButtonGroupSelectionMode;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed class PulseViewState
{
    public DashboardData? Data { get; set; }
    public DayOverview? Overview { get; set; }
    public DashboardMonthPaceResult? Pace { get; set; }
    public bool Loading { get; set; }
    public bool PaceLoading { get; set; }
    public string? Error { get; set; }
    public string FeedTab { get; set; } = "sales";
    public int? ViewingSaleId { get; set; }
}

public sealed partial class PulseView : Component<PulseViewState>
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IDashboardClient _dashboardClient;
    [Inject] IFinanceBookClient _financeClient;
    [Inject] AppDataCache _cache;
    [Inject] AppNavigationState _navState;

    private LayoutTier _tier = LayoutTier.Desktop;
    private Action<string>? _onNavigate;
    private bool _mounted;
    private readonly Ref<CancellationTokenSource?> _loadCts = new(null);

    public PulseView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public PulseView OnNavigate(Action<string> onNavigate)
    {
        _onNavigate = onNavigate;
        return this;
    }

    protected override void OnMounted()
    {
        base.OnMounted();
        _mounted = true;
        var cachedDash = _cache.Get<DashboardData>("dashboard");
        SetState(s =>
        {
            s.Data = cachedDash;
            s.Overview = _cache.Get<DayOverview>("money:overview");
            s.Pace = _cache.Get<DashboardMonthPaceResult>("month_pace");
            s.Loading = cachedDash is null;
        });
        _ = LoadAsync();
    }

    protected override void OnWillUnmount()
    {
        _mounted = false;
        RequestCancellation.CancelSlot(_loadCts);
        base.OnWillUnmount();
    }

    private async Task LoadAsync()
    {
        var currentSession = _session.CurrentSession;
        var canManageDrawer = currentSession?.HasPermission("ManageDrawer") == true;
        var canViewFinancialReports = currentSession?.HasPermission("ViewFinancialReports") == true;
        var canSeePace = canViewFinancialReports;

        var cts = RequestCancellation.Replace(_loadCts, out var ct);

        SetState(s =>
        {
            s.Loading = true;
            s.Error = null;
        });

        async Task LoadDashboardAsync()
        {
            var res = await _dashboardClient.GetDashboardAsync(ct).ToResultAsync(ct);
            if (!_mounted || ct.IsCancellationRequested) return;
            if (res.IsFailure)
            {
                if (!res.IsCanceled())
                {
                    SetState(s =>
                    {
                        s.Loading = false;
                        s.Error = res.UserMessage();
                    });
                }
                return;
            }
            if (res.TryGetOk(out var dash) && dash is not null)
            {
                _cache.Set("dashboard", dash);
                SetState(s =>
                {
                    s.Data = dash;
                    s.Loading = false;
                });
            }
            else
            {
                SetState(s => s.Loading = false);
            }
        }

        async Task LoadPaceAsync()
        {
            if (!canSeePace)
            {
                return;
            }

            SetState(s => s.PaceLoading = true);
            var res = await _dashboardClient.GetMonthPaceAsync(ct).ToResultAsync(ct);
            if (!_mounted || ct.IsCancellationRequested) return;
            if (res.TryGetOk(out var paceData) && paceData is not null)
            {
                _cache.Set("month_pace", paceData);
                SetState(s =>
                {
                    s.Pace = paceData;
                    s.PaceLoading = false;
                });
            }
            else
            {
                SetState(s => s.PaceLoading = false);
            }
        }

        async Task LoadOverviewAsync()
        {
            if (!canManageDrawer && !canViewFinancialReports) return;
            var res = await _financeClient.GetOverviewAsync(ct).ToResultAsync(ct);
            if (!_mounted || ct.IsCancellationRequested) return;
            if (res.TryGetOk(out var ov) && ov is not null)
            {
                _cache.Set("money:overview", ov);
                SetState(s => s.Overview = ov);
            }
        }

        _ = await ResultTaskExtensions.TryAsync(() => Task.WhenAll(LoadDashboardAsync(), LoadPaceAsync(), LoadOverviewAsync()), ct);
        RequestCancellation.ReleaseOwned(_loadCts, cts);
    }

    public override VisualNode Render()
    {
        var data = State.Data;
        var overview = State.Overview;
        var pace = State.Pace;
        var loading = State.Loading;
        var paceLoading = State.PaceLoading;
        var error = State.Error;
        var feedTab = State.FeedTab;
        var viewingSaleId = State.ViewingSaleId;

        var currentSession = _session.CurrentSession;
        var canMakeSales = currentSession?.HasPermission("MakeSales") == true;
        var canManageInventory = currentSession?.HasPermission("ManageInventory") == true;
        var canManageDrawer = currentSession?.HasPermission("ManageDrawer") == true;
        var canViewFinancialReports = currentSession?.HasPermission("ViewFinancialReports") == true;
        var canSeePace = canViewFinancialReports;

        var compact = _tier == LayoutTier.Phone;
        var wide = _tier == LayoutTier.Desktop;
        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var username = _session.CurrentSession?.Username ?? "Operator";

        if (viewingSaleId.HasValue)
        {
            return Grid("*", "*",
                new SaleBillPanel()
                    .SaleId(viewingSaleId.Value)
                    .Tier(_tier)
                    .OnClose(() => SetState(s => s.ViewingSaleId = null))
                    .OnVoided(_bill => _ = LoadAsync())
            )
            .Padding(compact ? 14 : 24)
            .WithKey($"pulse:bill:{viewingSaleId.Value}");
        }

        var alerts = new List<BusinessAlertItem>();
        if (data?.BusinessAlerts is { Count: > 0 }) alerts.AddRange(data.BusinessAlerts);
        if (pace?.Alerts is { Count: > 0 })
        {
            foreach (var a in pace.Alerts)
            {
                if (!alerts.Any(x => x.Title == a.Title && x.Detail == a.Detail))
                {
                    alerts.Add(a);
                }
            }
        }

        var feedIndex = feedTab switch
        {
            "deliveries" => 1,
            "stock" => 2,
            "alerts" => 3,
            _ => 0
        };

        return ScrollView(
            VStack(compact ? 14 : 20,
            // Greeting & Command Header
            UiHelpers.Card(
                Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "*,Auto",
                    VStack(6,
                        HStack(8,
                            new PillView()
                                .Text(data is not null ? data.BusinessDate.ToString("ddd, MMM d") : DateTime.Today.ToString("ddd, MMM d"))
                                .Type(PillType.Info)
                                .FontSize(10),
                            Border(
                                HStack(5,
                                    BoxView()
                                        .WidthRequest(7)
                                        .HeightRequest(7)
                                        .CornerRadius(4)
                                        .Color(BrandTheme.Success)
                                        .VCenter(),
                                    Label(data?.TotalDrawersCount > 0
                                            ? $"{data.OpenDrawersCount}/{data.TotalDrawersCount} drawers open"
                                            : data?.LocationName is { Length: > 0 } locName
                                                ? $"{locName} · Cash Active"
                                                : "Continuous cash drawer")
                                        .TextColor(BrandTheme.TextSecondary)
                                        .FontSize(11)
                                        .VCenter()
                                )
                                .Padding(8, 3)
                            )
                            .BackgroundColor(BrandTheme.SurfaceSubtle)
                            .Stroke(BrandTheme.CardBorder)
                            .StrokeThickness(1)
                            .StrokeShape(RoundRectangle().CornerRadius(99))
                        ),
                        Label($"{UiHelpers.GreetingForNow()}, {username}")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(compact ? 19 : 23)
                            .FontAttributes(FontAttributes.Bold),
                        Label(data?.LocationName is { Length: > 0 } loc
                                ? $"Live store pulse for {loc}"
                                : "Real-time sales, cash drawer, stock, and business alerts.")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(13)
                    )
                    .GridColumn(0),

                    HStack(8,
                        new ShinyButton()
                            .Text("EOD Checklist")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Tonal)
                            .HeightRequest(38)
                            .OnClicked(() => _navState.OpenEodChecklist()),
                        new ShinyButton()
                            .Text(loading ? "Refreshing…" : "Refresh")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .IsBusy(loading)
                            .HeightRequest(38)
                            .OnClicked(LoadAsync),
                        canMakeSales
                            ? new ShinyButton()
                                .Text("New Sale")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .HeightRequest(38)
                                .OnClicked(() => _onNavigate?.Invoke("pos"))
                            : null
                    )
                    .VCenter()
                    .Margin(compact ? 0 : 12, compact ? 12 : 0, 0, 0)
                    .GridRow(compact ? 1 : 0)
                    .GridColumn(compact ? 0 : 1)
                ),
                padding: compact ? 16 : 20),

            error is not null ? UiHelpers.ErrorBanner(error) : null,

            // Live KPI Strip (permission-gated)
            BuildKpiStrip(data, currency, compact, wide, canMakeSales, canManageInventory, canManageDrawer, canViewFinancialReports),

            // Workday Board (from IFinanceBookClient.GetOverviewAsync)
            overview is not null && (canManageDrawer || canViewFinancialReports)
                ? UiHelpers.Card(
                    VStack(10,
                        Grid("Auto", "*,Auto",
                            HStack(8,
                                Label("Workday Board")
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(15)
                                    .FontAttributes(FontAttributes.Bold)
                                    .VCenter(),
                                new PillView()
                                    .Text(overview.ClosedAt.HasValue ? "CLOSED" : "OPEN")
                                    .Type(overview.ClosedAt.HasValue ? PillType.Warning : PillType.Success)
                                    .FontSize(10)
                                    .VCenter()
                            ).GridColumn(0),
                            Label(overview.Date.ToString("ddd, MMM d, yyyy"))
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                                .VCenter()
                                .GridColumn(1)
                        ),
                        compact
                            ? Grid("Auto,Auto", "*,*",
                                UiHelpers.KpiTile("Opening Cash", UiHelpers.ShortMoney(overview.OpeningCash, currency), "Start of day", BrandTheme.Info, true).GridRow(0).GridColumn(0),
                                UiHelpers.KpiTile("Cash In", UiHelpers.ShortMoney(overview.CashIn, currency), "Receipts & inflow", BrandTheme.Success, true).GridRow(0).GridColumn(1),
                                UiHelpers.KpiTile("Cash Out", UiHelpers.ShortMoney(overview.CashOut, currency), "Expenses & payouts", BrandTheme.Danger, true).GridRow(1).GridColumn(0),
                                UiHelpers.KpiTile("Expected Cash", UiHelpers.ShortMoney(overview.ExpectedCash, currency), overview.CountedCash.HasValue ? $"Counted {UiHelpers.ShortMoney(overview.CountedCash.Value, currency)}" : "Unverified", BrandTheme.Primary, true).GridRow(1).GridColumn(1)
                            ).RowSpacing(8).ColumnSpacing(8)
                            : Grid("Auto", "*,*,*,*",
                                UiHelpers.KpiTile("Opening Cash", UiHelpers.ShortMoney(overview.OpeningCash, currency), "Start of day", BrandTheme.Info).GridColumn(0),
                                UiHelpers.KpiTile("Cash In", UiHelpers.ShortMoney(overview.CashIn, currency), "Receipts & inflow", BrandTheme.Success).GridColumn(1),
                                UiHelpers.KpiTile("Cash Out", UiHelpers.ShortMoney(overview.CashOut, currency), "Expenses & payouts", BrandTheme.Danger).GridColumn(2),
                                UiHelpers.KpiTile("Expected Cash", UiHelpers.ShortMoney(overview.ExpectedCash, currency), overview.CountedCash.HasValue ? $"Counted {UiHelpers.ShortMoney(overview.CountedCash.Value, currency)}" : "Not yet counted", BrandTheme.Primary).GridColumn(3)
                            ).ColumnSpacing(10)
                    ),
                    padding: 16)
                : null,

            // Lazy Month Pace Card + Quick Actions Launchpad
            canSeePace
                ? (wide
                    ? Grid("Auto", "1.3*,1*",
                        RenderMonthPaceCard(pace?.MonthPace, paceLoading, currency).GridColumn(0),
                        RenderQuickActions(compact, canMakeSales, canManageInventory, canManageDrawer, canViewFinancialReports).GridColumn(1)
                    )
                    .ColumnSpacing(14)
                    : VStack(14,
                        RenderMonthPaceCard(pace?.MonthPace, paceLoading, currency),
                        RenderQuickActions(compact, canMakeSales, canManageInventory, canManageDrawer, canViewFinancialReports)
                    ))
                : RenderQuickActions(compact, canMakeSales, canManageInventory, canManageDrawer, canViewFinancialReports),

            // Segmented Feed Card (Recent Sales | Stock Alerts | Alerts)
            UiHelpers.Card(
                VStack(14,
                    Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "*,Auto",
                        VStack(2,
                            Label("Store Activity Feed")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(16)
                                .FontAttributes(FontAttributes.Bold),
                            Label("Recent transactions, low-stock items, and operational alerts.")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(12)
                        )
                        .GridColumn(0),

                        compact
                            ? HScrollView(
                                new ButtonGroup(
                                [
                                    new ShinyButton()
                                        .Text($"Sales ({data?.RecentSales.Count ?? 0})")
                                        .HeightRequest(34),
                                    new ShinyButton()
                                        .Text($"Deliveries ({data?.Receipts.Count ?? 0})")
                                        .HeightRequest(34),
                                    new ShinyButton()
                                        .Text($"Stock ({data?.StockAlerts.Count ?? 0})")
                                        .HeightRequest(34),
                                    new ShinyButton()
                                        .Text($"Alerts ({alerts.Count})")
                                        .HeightRequest(34)
                                ])
                                .SelectionMode(ButtonGroupSelectionMode.Single)
                                .SelectedIndex(feedIndex)
                                .OnSelectionChanged((_, e) =>
                                {
                                    var next = e.SelectedIndex switch
                                    {
                                        1 => "deliveries",
                                        2 => "stock",
                                        3 => "alerts",
                                        _ => "sales"
                                    };
                                    if (next != feedTab)
                                    {
                                        SetState(s => s.FeedTab = next);
                                    }
                                })
                            )
                            .Margin(0, 10, 0, 0)
                            .GridRow(1)
                            .GridColumn(0)
                            : new ButtonGroup(
                            [
                                new ShinyButton()
                                    .Text($"Sales ({data?.RecentSales.Count ?? 0})")
                                    .HeightRequest(34),
                                new ShinyButton()
                                    .Text($"Deliveries ({data?.Receipts.Count ?? 0})")
                                    .HeightRequest(34),
                                new ShinyButton()
                                    .Text($"Stock ({data?.StockAlerts.Count ?? 0})")
                                    .HeightRequest(34),
                                new ShinyButton()
                                    .Text($"Alerts ({alerts.Count})")
                                    .HeightRequest(34)
                            ])
                            .SelectionMode(ButtonGroupSelectionMode.Single)
                            .SelectedIndex(feedIndex)
                            .OnSelectionChanged((_, e) =>
                            {
                                var next = e.SelectedIndex switch
                                {
                                    1 => "deliveries",
                                    2 => "stock",
                                    3 => "alerts",
                                    _ => "sales"
                                };
                                if (next != feedTab)
                                {
                                    SetState(s => s.FeedTab = next);
                                }
                            })
                            .GridRow(0)
                            .GridColumn(1)
                    ),

                    new SkeletonView(
                    [
                        (feedTab switch
                        {
                            "deliveries" => RenderRecentDeliveriesFeed(data?.Receipts ?? [], currency),
                            "stock" => RenderStockAlertsFeed(data?.StockAlerts ?? []),
                            "alerts" => RenderBusinessAlertsFeed(alerts, _onNavigate),
                            _ => RenderRecentSalesFeed(data?.RecentSales ?? [], currency, id => SetState(s => s.ViewingSaleId = id))
                        }).WithKey($"pulse:feed:{feedTab}")
                    ])
                    .IsBusy(loading && data is null)
                    .ItemCount(4)
                    .BaseColor(BrandTheme.SurfaceSubtle)
                    .MinimumHeightRequest(loading && data is null ? 210 : 0)
                ),
                padding: compact ? 14 : 20)
        )
        .Padding(compact ? 14 : 24)
        );
    }

    private VisualNode RenderMonthPaceCard(DashboardMonthPace? mp, bool loading, string currency)
    {
        var barValue = mp is null ? 0 : Math.Clamp((double)mp.BreakEvenCoveragePercent, 0, 100);
        var gaugeValue = mp is null ? 0 : Math.Clamp((double)mp.BreakEvenCoveragePercent, 0, 150);

        return UiHelpers.Card(
            VStack(12,
                Grid("Auto", "*,Auto",
                    VStack(2,
                        Label("Month Pace")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(15)
                            .FontAttributes(FontAttributes.Bold),
                        Label(mp is null
                                ? (loading ? "Calculating projection…" : "Month projection unavailable")
                                : $"Day {mp.ElapsedCalendarDays} of {mp.TotalCalendarDays} · Avg {UiHelpers.ShortMoney(mp.AverageDailySales, currency)}/day")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(12)
                    )
                    .GridColumn(0),

                    mp is not null
                        ? new PillView()
                            .Text(mp.HealthLabel)
                            .Type(mp.BreakEvenReached ? PillType.Success : PillType.Warning)
                            .FontSize(10)
                            .VCenter()
                            .GridColumn(1)
                        : null
                ),

                mp is not null
                    ? VStack(12,
                        Grid("Auto", "Auto,*",
                            new Gauge()
                                .Minimum(0)
                                .Maximum(150)
                                .Value(gaugeValue)
                                .StartAngle(-120)
                                .SweepAngle(240)
                                .Units("%")
                                .Title("Break-even")
                                .ReadoutDecimals(0)
                                .SweepOnLoad(true)
                                .WidthRequest(150)
                                .HeightRequest(132)
                                .ValueArcColor(mp.BreakEvenReached ? BrandTheme.Success : BrandTheme.Warning)
                                .TrackColor(BrandTheme.SurfaceSubtle)
                                .TextColor(BrandTheme.TextPrimary)
                                .VCenter()
                                .GridColumn(0),

                            VStack(10,
                                VStack(2,
                                    Label("MTD Sales").TextColor(BrandTheme.TextMuted).FontSize(11),
                                    Label(UiHelpers.ShortMoney(mp.MtdSales, currency))
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(18)
                                        .FontAttributes(FontAttributes.Bold)
                                ),
                                VStack(2,
                                    Label("Projected Month").TextColor(BrandTheme.TextMuted).FontSize(11),
                                    Label(UiHelpers.ShortMoney(mp.ProjectedSales, currency))
                                        .TextColor(BrandTheme.PrimaryText)
                                        .FontSize(18)
                                        .FontAttributes(FontAttributes.Bold)
                                )
                            )
                            .VCenter()
                            .Margin(12, 0, 0, 0)
                            .GridColumn(1)
                        ),

                        VStack(6,
                            Grid("Auto", "*,Auto",
                                Label("Break-even coverage").TextColor(BrandTheme.TextSecondary).FontSize(12).GridColumn(0),
                                Label($"{mp.BreakEvenCoveragePercent:0.#}%").TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold).GridColumn(1)
                            ),
                            new ShinyProgressBar()
                                .Value(barValue)
                                .Maximum(100)
                                .TrackHeight(8)
                                .CornerRadius(4)
                                .UseGradient(true)
                                .GradientStartColor(BrandTheme.Primary)
                                .GradientEndColor(BrandTheme.Success)
                                .TrackColor(BrandTheme.SurfaceSubtle)
                        ),

                        Grid("Auto,Auto", "*,*",
                            VStack(1,
                                Label("Projected Gross Profit").TextColor(BrandTheme.TextMuted).FontSize(10),
                                Label($"{UiHelpers.ShortMoney(mp.ProjectedGrossProfit, currency)} ({mp.ProjectedGrossMarginPercent:0.#}%)")
                                    .TextColor(BrandTheme.Success).FontSize(12).FontAttributes(FontAttributes.Bold)
                            ).GridRow(0).GridColumn(0),
                            VStack(1,
                                Label("Projected Expenses").TextColor(BrandTheme.TextMuted).FontSize(10),
                                Label(UiHelpers.ShortMoney(mp.ProjectedTotalExpenses, currency))
                                    .TextColor(BrandTheme.Warning).FontSize(12).FontAttributes(FontAttributes.Bold)
                            ).GridRow(0).GridColumn(1),
                            VStack(1,
                                Label("Projected Net Profit").TextColor(BrandTheme.TextMuted).FontSize(10),
                                Label(UiHelpers.ShortMoney(mp.ProjectedNetProfit, currency))
                                    .TextColor(mp.ProjectedNetProfit >= 0m ? BrandTheme.Success : BrandTheme.Danger)
                                    .FontSize(12).FontAttributes(FontAttributes.Bold)
                            ).GridRow(1).GridColumn(0),
                            mp.SalesVsLastMonthMtdPercent.HasValue
                                ? VStack(1,
                                    Label("vs Last Month MTD").TextColor(BrandTheme.TextMuted).FontSize(10),
                                    Label($"{(mp.SalesVsLastMonthMtdPercent.Value >= 0 ? "+" : "")}{mp.SalesVsLastMonthMtdPercent.Value:0.#}%")
                                        .TextColor(mp.SalesVsLastMonthMtdPercent.Value >= 0 ? BrandTheme.Success : BrandTheme.Danger)
                                        .FontSize(12).FontAttributes(FontAttributes.Bold)
                                ).GridRow(1).GridColumn(1)
                                : BoxView().HeightRequest(0).GridRow(1).GridColumn(1)
                        )
                        .RowSpacing(6)
                        .ColumnSpacing(10)
                    )
                    : UiHelpers.EmptyState(
                        loading ? "Crunching month pace…" : "No pace snapshot yet",
                        "Sales pace updates automatically once sales are recorded.")
            ),
            padding: 18);
    }

    private static VisualNode? BuildKpiStrip(
        DashboardData? data,
        string currency,
        bool compact,
        bool wide,
        bool canMakeSales,
        bool canManageInventory,
        bool canManageDrawer,
        bool canViewFinancialReports)
    {
        var tiles = new List<VisualNode>();
        if (canMakeSales || canViewFinancialReports)
        {
            tiles.Add(UiHelpers.KpiTile("Today's Sales", data is null ? "—" : UiHelpers.ShortMoney(data.TodaySales, currency), data is null ? "Loading…" : $"{data.TodayOrdersCount} orders completed", BrandTheme.Primary, compact));
        }
        if (canManageDrawer || canViewFinancialReports)
        {
            tiles.Add(UiHelpers.KpiTile("Office Cash", data is null ? "—" : UiHelpers.ShortMoney(data.OfficeCash, currency), data?.BankBalance is { } bank ? $"Bank: {UiHelpers.ShortMoney(bank, currency)}" : "Cash drawer balance", BrandTheme.Success, compact));
        }
        if (canManageInventory || canMakeSales)
        {
            tiles.Add(UiHelpers.KpiTile("Stock Alerts", data is null ? "—" : $"{data.OutOfStock} out", data is null ? "Checking levels…" : $"{data.StockAlertsCount} items need restock", data?.OutOfStock > 0 ? BrandTheme.Danger : BrandTheme.Warning, compact));
        }
        if (canManageInventory || canViewFinancialReports)
        {
            tiles.Add(UiHelpers.KpiTile(
                "Inventory Valuation",
                data is null ? "—"
                    : data.StockValue is { } sv ? UiHelpers.ShortMoney(sv, currency)
                    : $"{data.Items} SKUs",
                data is null ? "Loading…" : $"{data.Items} items · {data.Stock:0.##} units",
                BrandTheme.Info, compact));
        }
        if (data?.SupplierDue is { } sd && (canManageInventory || canViewFinancialReports))
        {
            tiles.Add(UiHelpers.KpiTile(
                "Supplier Due",
                UiHelpers.ShortMoney(sd, currency),
                "Open payables balance",
                sd > 0m ? BrandTheme.Warning : BrandTheme.Success, compact));
        }

        if (tiles.Count == 0)
        {
            return null;
        }

        if (wide)
        {
            var cols = string.Join(",", Enumerable.Repeat("*", tiles.Count));
            return Grid("Auto", cols, tiles.Select((t, i) => t.GridColumn(i)).ToArray())
                .ColumnSpacing(12);
        }

        var rows = (tiles.Count + 1) / 2;
        var rowDefs = string.Join(",", Enumerable.Repeat("Auto", rows));
        return Grid(rowDefs, "*,*",
            tiles.Select((t, i) => t.GridRow(i / 2).GridColumn(i % 2)).ToArray())
            .RowSpacing(10)
            .ColumnSpacing(10);
    }

    private VisualNode RenderQuickActions(bool compact, bool canMakeSales, bool canManageInventory, bool canManageDrawer, bool canViewFinancialReports)
    {
        var actions = new List<(string Key, string Title, string Hint, Color Accent)>();
        if (canMakeSales) actions.Add(("pos", "Express POS", "Barcode & checkout", BrandTheme.Primary));
        if (canManageInventory) actions.Add(("receiving", "Receive Stock", "Supplier delivery", BrandTheme.Success));
        if (canManageInventory) actions.Add(("catalog", "Add Item", "Catalog & pricing", BrandTheme.Info));
        if (canManageInventory) actions.Add(("stock", "Stock Take", "Count & reconcile", BrandTheme.Warning));
        if (canManageDrawer || canViewFinancialReports) actions.Add(("money", "Day Finance", "Drawer & expenses", BrandTheme.Primary));
        if (canMakeSales || canManageInventory || canViewFinancialReports) actions.Add(("reports", "Reports", "Sales & loss stats", BrandTheme.Success));

        if (actions.Count == 0)
        {
            return UiHelpers.Card(
                UiHelpers.EmptyState("No quick actions", "Ask an administrator to grant module permissions."),
                padding: 18);
        }

        var rowCount = (actions.Count + 1) / 2;
        var rowDefs = string.Join(",", Enumerable.Repeat("Auto", rowCount));

        return UiHelpers.Card(
            VStack(12,
                Label("Quick Actions")
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(15)
                    .FontAttributes(FontAttributes.Bold),

                Grid(rowDefs, "*,*",
                    actions.Select((a, idx) =>
                        Border(
                            HStack(10,
                                BoxView()
                                    .WidthRequest(8)
                                    .HeightRequest(28)
                                    .CornerRadius(4)
                                    .Color(a.Accent)
                                    .VCenter(),
                                VStack(1,
                                    Label(a.Title)
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(compact ? 12 : 13)
                                        .FontAttributes(FontAttributes.Bold)
                                        .LineBreakMode(LineBreakMode.TailTruncation),
                                    Label(a.Hint)
                                        .TextColor(BrandTheme.TextMuted)
                                        .FontSize(10)
                                        .LineBreakMode(LineBreakMode.TailTruncation)
                                )
                                .VCenter()
                            )
                            .Padding(10, 9)
                        )
                        .BackgroundColor(BrandTheme.CardElevated)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                        .GridRow(idx / 2)
                        .GridColumn(idx % 2)
                        .OnTapped(() => _onNavigate?.Invoke(a.Key)))
                )
                .RowSpacing(8)
                .ColumnSpacing(8)
            ),
            padding: 18);
    }

    private static VisualNode RenderRecentSalesFeed(IReadOnlyList<RecentSaleRow> sales, string currency, Action<int> onOpenBill)
    {
        if (sales.Count == 0)
        {
            return UiHelpers.EmptyState("No recent sales", "Completed POS receipts will appear here live.");
        }

        return VStack(8,
            sales.Take(10).Select(row =>
                Border(
                    Grid("Auto", "*,Auto",
                        VStack(2,
                            HStack(8,
                                Label(row.ReceiptNumber)
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(13)
                                    .FontAttributes(FontAttributes.Bold),
                                new PillView()
                                    .Text(row.PaymentMethod.ToString())
                                    .Type(PillType.Info)
                                    .FontSize(10)
                            ),
                            Label($"{row.Customer} · {row.ItemCount} items · {row.Cashier} · {row.SoldAt.ToLocalTime():HH:mm}")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                                .LineBreakMode(LineBreakMode.TailTruncation)
                        )
                        .GridColumn(0),

                        HStack(6,
                            Label(UiHelpers.Money(row.Total, currency))
                                .TextColor(BrandTheme.Success)
                                .FontSize(13)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter(),
                            Label("›")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(16)
                                .VCenter()
                        )
                        .VCenter()
                        .GridColumn(1)
                    )
                    .Padding(12, 10)
                )
                .BackgroundColor(BrandTheme.CardElevated)
                .Stroke(BrandTheme.CardBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                .OnTapped(() => onOpenBill(row.Id)))
        );
    }

    private static VisualNode RenderRecentDeliveriesFeed(IReadOnlyList<ReceiptRow> receipts, string currency)
    {
        if (receipts.Count == 0)
        {
            return UiHelpers.EmptyState("No recent deliveries", "Received supplier deliveries will appear here.");
        }

        return VStack(8,
            receipts.Take(12).Select(r =>
                Border(
                    Grid("Auto", "*,Auto",
                        VStack(2,
                            HStack(8,
                                Label(r.Number)
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(13)
                                    .FontAttributes(FontAttributes.Bold),
                                new PillView()
                                    .Text(r.Total < 0 ? "RETURN" : "RECEIPT")
                                    .Type(r.Total < 0 ? PillType.Warning : PillType.Success)
                                    .FontSize(10)
                            ),
                            Label($"{r.Supplier} · {r.At.ToLocalTime():MMM d, HH:mm}")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                                .LineBreakMode(LineBreakMode.TailTruncation)
                        ).GridColumn(0),
                        VStack(1,
                            Label(UiHelpers.Money(r.Total, currency))
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(13)
                                .FontAttributes(FontAttributes.Bold)
                                .HorizontalTextAlignment(TextAlignment.End),
                            Label($"Paid {UiHelpers.ShortMoney(r.Paid, currency)}")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(10)
                                .HorizontalTextAlignment(TextAlignment.End)
                        ).VCenter().GridColumn(1)
                    ).Padding(12, 10)
                )
                .BackgroundColor(BrandTheme.CardElevated)
                .Stroke(BrandTheme.CardBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius)))
        );
    }

    private static VisualNode RenderStockAlertsFeed(IReadOnlyList<StockAlertItem> items)
    {
        if (items.Count == 0)
        {
            return UiHelpers.EmptyState("Stock levels healthy", "No items are currently below reorder threshold.");
        }

        return VStack(8,
            items.Take(12).Select(item =>
                Border(
                    Grid("Auto", "*,Auto",
                        VStack(2,
                            Label(item.Name)
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(13)
                                .FontAttributes(FontAttributes.Bold)
                                .LineBreakMode(LineBreakMode.TailTruncation),
                            Label($"{item.Supplier} · {(string.IsNullOrWhiteSpace(item.Barcode) ? "No barcode" : item.Barcode)} · Reorder {item.ReorderLevel}")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                                .LineBreakMode(LineBreakMode.TailTruncation)
                        )
                        .GridColumn(0),

                        new PillView()
                            .Text($"{item.Stock:0.##} {item.Unit}")
                            .Type(item.Stock <= 0 ? PillType.Critical : PillType.Warning)
                            .FontSize(11)
                            .VCenter()
                            .GridColumn(1)
                    )
                    .Padding(12, 10)
                )
                .BackgroundColor(BrandTheme.CardElevated)
                .Stroke(BrandTheme.CardBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius)))
        );
    }

    private static string? MapAlertRoute(string? href)
    {
        if (string.IsNullOrWhiteSpace(href)) return null;
        var h = href.Trim().ToLowerInvariant();
        if (h.StartsWith("/sales") || h.StartsWith("/pos")) return "pos";
        if (h.StartsWith("/inventory/receive") || h.StartsWith("/receiving")) return "receiving";
        if (h.StartsWith("/inventory/items") || h.StartsWith("/catalog")) return "catalog";
        if (h.StartsWith("/inventory")) return "stock";
        if (h.StartsWith("/finance") || h.StartsWith("/money") || h.StartsWith("/cash")) return "money";
        if (h.StartsWith("/customers")) return "customers";
        if (h.StartsWith("/suppliers")) return "suppliers";
        if (h.StartsWith("/reports")) return "reports";
        if (h.StartsWith("/admin")) return "admin";
        return null;
    }

    private static VisualNode RenderBusinessAlertsFeed(IReadOnlyList<BusinessAlertItem> alerts, Action<string>? onNavigate)
    {
        if (alerts.Count == 0)
        {
            return UiHelpers.EmptyState("All clear", "No operational alerts require attention right now.");
        }

        return VStack(8,
            alerts.Take(25).Select(alert =>
            {
                var route = MapAlertRoute(alert.ActionHref);
                var actionLabel = !string.IsNullOrWhiteSpace(alert.ActionLabel) ? alert.ActionLabel : "Open";
                return Border(
                    VStack(8,
                        Grid("Auto", "*,Auto",
                            VStack(2,
                                Label(alert.Title)
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(13)
                                    .FontAttributes(FontAttributes.Bold),
                                Label(alert.Detail)
                                    .TextColor(BrandTheme.TextSecondary)
                                    .FontSize(12)
                                    .LineBreakMode(LineBreakMode.WordWrap)
                            )
                            .GridColumn(0),

                            new PillView()
                                .Text(alert.Severity.ToUpperInvariant())
                                .Type(alert.Severity.Equals("danger", StringComparison.OrdinalIgnoreCase) || alert.Severity.Equals("error", StringComparison.OrdinalIgnoreCase)
                                    ? PillType.Critical
                                    : alert.Severity.Equals("warning", StringComparison.OrdinalIgnoreCase)
                                        ? PillType.Warning
                                        : PillType.Info)
                                .FontSize(10)
                                .VCenter()
                                .GridColumn(1)
                        ),
                        route is not null && onNavigate is not null
                            ? new ShinyButton()
                                .Text($"{actionLabel} →")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Tonal)
                                .HeightRequest(30)
                                .HStart()
                                .OnClicked(() => onNavigate(route))
                            : null
                    )
                    .Padding(12, 10)
                )
                .BackgroundColor(BrandTheme.CardElevated)
                .Stroke(BrandTheme.CardBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
            })
        );
    }
}
