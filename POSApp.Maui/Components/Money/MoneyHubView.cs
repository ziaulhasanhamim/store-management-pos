using MauiReactor;
using static MauiReactor.Component;
using Microsoft.Maui;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using ButtonGroupSelectionMode = Shiny.Maui.Controls.ButtonGroupSelectionMode;

namespace POSApp.Maui.Components;

public sealed partial class MoneyHubView : HookComponent
{
    [Inject] SessionController _session;
    [Inject] AppNavigationState _navState;
    [Inject] AppDataCache _cache;

    private sealed record SubTab(string Key, string Label);

    private LayoutTier _tier = LayoutTier.Desktop;

    public MoneyHubView Tier(LayoutTier tier)
    {
        _tier = tier;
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
            var list = new List<SubTab> { new("drawer", "Drawer & Expenses") };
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
                list.Add(new("debts", "Debts & Loans"));
            }
            if (canPayroll)
            {
                list.Add(new("payroll", "Payroll"));
            }
            return list;
        }, canReports, canClearing, canParties, canDebtBanking, canPayroll, onlineDeliveryEnabled);

        var (activeSubTab, setActiveSubTab) = UseState(ResolveInitialSubTab(tabs));

        UseEffect(() =>
        {
            var requested = _navState.ConsumeMoneyTab();
            if (!string.IsNullOrEmpty(requested) && tabs.Any(t => t.Key == requested))
            {
                setActiveSubTab(requested);
            }
        }, []);

        var effectiveTab = tabs.Any(t => t.Key == activeSubTab) ? activeSubTab : "drawer";
        var selectedIndex = Math.Max(0, tabs.FindIndex(t => t.Key == effectiveTab));
        var padH = _tier == LayoutTier.Phone ? 14 : 20;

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
            _ => new MoneyView().Tier(_tier)
        };

        if (tabs.Count == 1)
        {
            return RenderContent();
        }

        return Grid("Auto,1,*", "*",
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
            .GridRow(0),

            BoxView()
                .HeightRequest(1)
                .Color(BrandTheme.CardBorder)
                .HFill()
                .GridRow(1),

            Grid("*", "*",
                RenderContent().WithKey($"money:{effectiveTab}")
            )
            .GridRow(2)
        );
    }
}
