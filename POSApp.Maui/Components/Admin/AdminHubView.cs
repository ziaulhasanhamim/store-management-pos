using MauiReactor;
using static MauiReactor.Component;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using ButtonGroupSelectionMode = Shiny.Maui.Controls.ButtonGroupSelectionMode;

namespace POSApp.Maui.Components;

public sealed class AdminHubView : HookComponent
{
    private sealed record SubTab(string Key, string Label);

    private static readonly SubTab[] Tabs =
    [
        new("settings", "Store Settings"),
        new("users", "Users & Roles"),
        new("calendar", "Trading Calendar"),
        new("audit", "Audit Log"),
        new("tools", "Date Corrections & Health")
    ];

    private LayoutTier _tier = LayoutTier.Desktop;

    public AdminHubView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public override VisualNode Render()
    {
        var session = Component.Services.GetRequiredService<SessionController>();
        var canAdmin = session.CurrentSession?.HasPermission("ManageUsers") == true;
        var padH = _tier == LayoutTier.Phone ? 14 : 20;

        if (!canAdmin)
        {
            return VStack(12,
                UiHelpers.EmptyState(
                    "Administrator access required",
                    "You need the Manage Users permission to access store administration.")
            )
            .Padding(padH);
        }

        var (activeSubTab, setActiveSubTab) = UseState("settings");
        var selectedIndex = Math.Max(0, Array.FindIndex(Tabs, t => t.Key == activeSubTab));

        VisualNode RenderContent() => activeSubTab switch
        {
            "users" => new UsersRolesView().Tier(_tier),
            "calendar" => new TradingCalendarView().Tier(_tier),
            "audit" => new AuditLogView().Tier(_tier),
            "tools" => new AdminToolsView().Tier(_tier),
            _ => new StoreSettingsView().Tier(_tier)
        };

        return Grid("Auto,1,*", "*",
            HScrollView(
                new ButtonGroup(
                    Tabs.Select(t => new ShinyButton().Text(t.Label).HeightRequest(36)).ToArray()
                )
                .SelectionMode(ButtonGroupSelectionMode.Single)
                .SelectedIndex(selectedIndex)
                .OnSelectionChanged((_, e) =>
                {
                    if (e.SelectedIndex >= 0 && e.SelectedIndex < Tabs.Length)
                    {
                        var next = Tabs[e.SelectedIndex].Key;
                        if (next != activeSubTab) setActiveSubTab(next);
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
                RenderContent()
            )
            .GridRow(2)
        );
    }
}
