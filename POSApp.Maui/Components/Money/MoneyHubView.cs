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
using ButtonGroupSelectionMode = Shiny.Maui.Controls.ButtonGroupSelectionMode;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed partial class MoneyHubView : HookComponent
{
    [Inject] SessionController _session;
    [Inject] AppNavigationState _navState;
    [Inject] AppDataCache _cache;
    [Inject] IFinanceBookClient _financeClient;
    [Inject] AppBrandConfig _brand;

    private sealed record SubTab(string Key, string Label);

    private LayoutTier _tier = LayoutTier.Desktop;
    private string? _focusGroup;

    public MoneyHubView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    /// <summary>
    /// Optional focused section group (<c>clearing</c> or <c>finance_reports</c>)
    /// so dedicated sidebar entries only show their relevant sub-tabs.
    /// </summary>
    public MoneyHubView FocusGroup(string? group)
    {
        _focusGroup = group;
        return this;
    }

    private static string ResolveInitialSubTab(IReadOnlyList<SubTab> allowed)
    {
        var raw = Environment.GetEnvironmentVariable("SKIA_SNAPSHOT_SUBTAB")?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(raw) && allowed.Any(t => t.Key == raw))
        {
            return raw;
        }
        return allowed.FirstOrDefault()?.Key ?? "drawer";
    }

    public override VisualNode Render()
    {
        var current = _session.CurrentSession;

        var canReports = current?.HasPermission("ViewFinancialReports") == true;
        var canClearing = current?.HasPermission("ManagePaymentClearing") == true;
        var canParties = current?.HasPermission("MakeSales") == true
            || current?.HasPermission("ManageInventory") == true
            || current?.HasPermission("ManageParties") == true;
        var canDebtBanking = current?.HasPermission("ManageDebtAndBanking") == true;
        var canPayroll = current?.HasPermission("ManagePayroll") == true;

        var onlineDeliveryEnabled = _cache.Get<AppCustomizationSettings>("store:profile")?.OnlineDeliveryEnabled
            ?? _cache.Get<SalesOptions>("pos:options")?.OnlineDeliveryEnabled
            ?? true;

        var tabs = UseMemo(() =>
        {
            if (_focusGroup == "clearing")
            {
                var clr = new List<SubTab>();
                if (canClearing)
                {
                    clr.Add(new("clearing", "Card & Wallet"));
                    if (onlineDeliveryEnabled)
                    {
                        clr.Add(new("cod", "COD Delivery"));
                    }
                }
                return clr;
            }

            if (_focusGroup == "finance_reports")
            {
                var fr = new List<SubTab>();
                if (canReports)
                {
                    fr.Add(new("summary", "Daily Summary"));
                    fr.Add(new("report", "Monthly Finance Report"));
                }
                return fr;
            }

            var list = new List<SubTab> { new("drawer", "Cash Drawer"), new("expenses", "Expenses") };
            if (canReports)
            {
                list.Add(new("summary", "Summary"));
                list.Add(new("report", "Finance Report"));
            }
            if (canClearing)
            {
                list.Add(new("clearing", "Card & Wallet"));
                if (onlineDeliveryEnabled)
                {
                    list.Add(new("cod", "COD Delivery"));
                }
            }
            if (canParties)
            {
                list.Add(new("payments", "Party Payments"));
            }
            if (canDebtBanking)
            {
                list.Add(new("bank", "Bank"));
                list.Add(new("debts", "Lenders & Debts"));
            }
            if (canPayroll)
            {
                list.Add(new("payroll", "Payroll"));
            }
            return list;
        }, _focusGroup, canReports, canClearing, canParties, canDebtBanking, canPayroll, onlineDeliveryEnabled);

        var (activeSubTab, setActiveSubTab) = UseState(ResolveInitialSubTab(tabs));
        var (overview, setOverview) = UseState<DayOverview?>(_cache.Get<DayOverview>("money:overview"));

        UseEffect(() =>
        {
            var requested = _navState.ConsumeMoneyTab();
            if (!string.IsNullOrEmpty(requested) && tabs.Any(t => t.Key == requested))
            {
                setActiveSubTab(requested);
            }
            _ = ResultTaskExtensions.TryAsync(async () =>
            {
                var ov = await _financeClient.GetOverviewAsync();
                _cache.Set("money:overview", ov);
                setOverview(ov);
                return true;
            });
        }, []);

        var effectiveTab = tabs.Any(t => t.Key == activeSubTab)
            ? activeSubTab
            : tabs.FirstOrDefault()?.Key ?? "drawer";
        var selectedIndex = Math.Max(0, tabs.FindIndex(t => t.Key == effectiveTab));
        var padH = _tier == LayoutTier.Phone ? 14 : 20;
        var currency = current?.CurrencyCode ?? _brand.Currency;

        VisualNode? RenderWorkdayStrip() => overview is null
            ? null
            : Border(
                new ShinyFlexLayout([
                    new PillView()
                        .Text(overview.ClosedAt.HasValue ? $"Workday {overview.Date:MMM d} · CLOSED" : $"Workday {overview.Date:MMM d} · OPEN")
                        .Type(overview.ClosedAt.HasValue ? PillType.Warning : PillType.Success)
                        .FontSize(10).VCenter(),
                    Label($"Open {UiHelpers.ShortMoney(overview.OpeningCash, currency)}")
                        .TextColor(BrandTheme.TextSecondary).FontSize(11).VCenter(),
                    Label($"In +{UiHelpers.ShortMoney(overview.CashIn, currency)}")
                        .TextColor(BrandTheme.Success).FontSize(11).FontAttributes(FontAttributes.Bold).VCenter(),
                    Label($"Out −{UiHelpers.ShortMoney(overview.CashOut, currency)}")
                        .TextColor(BrandTheme.Danger).FontSize(11).FontAttributes(FontAttributes.Bold).VCenter(),
                    Label($"Expected {UiHelpers.ShortMoney(overview.ExpectedCash, currency)}")
                        .TextColor(BrandTheme.TextPrimary).FontSize(11).FontAttributes(FontAttributes.Bold).VCenter(),
                    UiHelpers.Chip("EOD Checklist", false, () => _navState.OpenEodChecklist())
                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(12).RowSpacing(4).Padding(padH, 6)
            )
            .BackgroundColor(BrandTheme.CardElevated)
            .Stroke(BrandTheme.CardBorder)
            .StrokeThickness(1);

        VisualNode RenderContent() => effectiveTab switch
        {
            "summary" => new FinanceSummaryView().Tier(_tier),
            "report" => new FinanceReportView().Tier(_tier),
            "clearing" => new ClearingView().Tier(_tier),
            "cod" => new CodDeliveryView().Tier(_tier),
            "payments" => new PartyPaymentsView().Tier(_tier),
            "bank" => new BankView().Tier(_tier),
            "debts" => new DebtsView().Tier(_tier),
            "payroll" => new PayrollView().Tier(_tier),
            "expenses" => new MoneyView().Tier(_tier).InitialTab("expenses").LockTab(true),
            _ => new MoneyView().Tier(_tier).InitialTab("drawer").LockTab(true)
        };

        if (tabs.Count == 1)
        {
            return RenderContent();
        }

        return Grid("Auto,Auto,1,*", "*",
            RenderWorkdayStrip()?.GridRow(0),

            HScrollView(
                new ButtonGroup(
                    tabs.Select(t => new ShinyButton().Text(t.Label).HeightRequest(36)).ToArray()
                )
                .SelectionMode(ButtonGroupSelectionMode.Single)
                .SelectedIndex(selectedIndex)
                .OnSelectionChanged((_, e) =>
                {
                    if (e.SelectedIndex >= 0 && e.SelectedIndex < tabs.Count)
                    {
                        var next = tabs[e.SelectedIndex].Key;
                        if (next != effectiveTab)
                        {
                            setActiveSubTab(next);
                        }
                    }
                })
            )
            .Padding(padH, 10)
            .BackgroundColor(BrandTheme.CardSurface)
            .GridRow(1),

            BoxView()
                .HeightRequest(1)
                .Color(BrandTheme.CardBorder)
                .HFill()
                .GridRow(2),

            Grid("*", "*",
                RenderContent().WithKey($"money:{effectiveTab}")
            )
            .GridRow(3)
        );
    }
}
