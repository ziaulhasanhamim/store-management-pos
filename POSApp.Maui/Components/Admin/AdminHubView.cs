using MauiReactor;
using static MauiReactor.Component;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

/// <summary>
/// Administration workspace placeholder stub (full 5-tab hub arrives in Wave 4).
/// </summary>
public sealed class AdminHubView : HookComponent
{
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
        var pad = _tier == LayoutTier.Phone ? 14 : 20;

        if (!canAdmin)
        {
            return VStack(12,
                UiHelpers.EmptyState(
                    "Administrator access required",
                    "You need the Manage Users permission to access store administration.")
            )
            .Padding(pad);
        }

        return ScrollView(
            VStack(14,
                UiHelpers.Card(
                    VStack(10,
                        HStack(8,
                            Label("Administration")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(18)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter(),
                            new PillView()
                                .Text("Wave 4")
                                .Type(PillType.Info)
                                .FontSize(10)
                                .VCenter()
                        ),
                        Label("Manage users & roles, business profile, trading calendar, audit logs, and backups.")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(13)
                    ),
                    padding: 18),

                UiHelpers.Card(
                    VStack(8,
                        UiHelpers.InfoRow("Users & Roles", "Create accounts, assign permissions, reset passwords"),
                        UiHelpers.InfoRow("Store Profile", "Business name, receipt footer, tax & currency settings"),
                        UiHelpers.InfoRow("Trading Calendar", "Open/close business dates and lockouts"),
                        UiHelpers.InfoRow("Audit Log", "Trace sensitive actions across staff and registers"),
                        UiHelpers.InfoRow("Backups", "Database snapshots and recovery checks")
                    ),
                    padding: 18)
            )
            .Padding(pad)
        );
    }
}
