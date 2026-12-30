using MauiReactor;
using static MauiReactor.Component;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using ButtonGroupSelectionMode = Shiny.Maui.Controls.ButtonGroupSelectionMode;

namespace POSApp.Maui.Components;

/// <summary>
/// Stock Ops Hub hosting Stock Takes, Damage & Waste, Adjustments, Transfers, and Manage.
/// (Catalog & Receiving are promoted to top-level destinations in AppShell.)
/// </summary>
public sealed class StockHubView : HookComponent
{
    private sealed record SubTab(string Key, string Label);

    private LayoutTier _tier = LayoutTier.Desktop;

    public StockHubView Tier(LayoutTier tier)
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
        return allowed.FirstOrDefault()?.Key ?? "takes";
    }

    public override VisualNode Render()
    {
        var session = Component.Services.GetRequiredService<SessionController>();
        var current = session.CurrentSession;

        var canInventory = current?.HasPermission("ManageInventory") == true;
        var canAdjust = current?.HasPermission("ManageStockAdjustment") == true;

        var tabs = UseMemo(() =>
        {
            var list = new List<SubTab>();
            if (canInventory)
            {
                list.Add(new("takes", "Stock Takes"));
            }
            if (canAdjust || canInventory)
            {
                list.Add(new("waste", "Damage & Waste"));
            }
            if (canAdjust)
            {
                list.Add(new("adjustments", "Adjustments"));
            }
            if (canInventory)
            {
                list.Add(new("transfers", "Transfers"));
                list.Add(new("manage", "Manage"));
            }
            return list;
        }, canInventory, canAdjust);

        var (activeSubTab, setActiveSubTab) = UseState(ResolveInitialSubTab(tabs));

        if (tabs.Count == 0)
        {
            return VStack(12,
                UiHelpers.EmptyState(
                    "Stock Ops restricted",
                    "You need Inventory or Stock Adjustment permissions to access Stock Ops."))
                .Padding(_tier == LayoutTier.Phone ? 14 : 20);
        }

        var effectiveTab = tabs.Any(t => t.Key == activeSubTab) ? activeSubTab : tabs[0].Key;
        var selectedIndex = Math.Max(0, tabs.FindIndex(t => t.Key == effectiveTab));
        var padH = _tier == LayoutTier.Phone ? 14 : 20;

        VisualNode RenderContent() => effectiveTab switch
        {
            "waste" => new StockWasteView().Tier(_tier),
            "adjustments" => new StockAdjustmentView().Tier(_tier),
            "transfers" => Grid("*", "*", new StockTransferView().Tier(_tier)).Padding(padH),
            "manage" => new StockManageView().Tier(_tier),
            _ => new StockTakeView().Tier(_tier)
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
                RenderContent()
            )
            .GridRow(2)
        );
    }
}
