using MauiReactor;
using MauiReactor.Shapes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;

namespace POSApp.Maui.Components.Reports;

public sealed class ReportsHubView : HookComponent
{
    private sealed record ReportEntry(
        string Key,
        string Title,
        string Description,
        string Glyph,
        Color Accent,
        Color AccentBg,
        string Policy);

    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onBackToMenu;

    public ReportsHubView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public ReportsHubView OnBackToMenu(Action? callback)
    {
        _onBackToMenu = callback;
        return this;
    }

    private static string? ReadSnapshotSubTab()
    {
        var raw = Environment.GetEnvironmentVariable("SKIA_SNAPSHOT_SUBTAB")?.Trim().ToLowerInvariant();
        return raw is "sales" or "purchases" or "purchase-items" or "categories" or "stock-intel" or "loss"
            ? raw
            : null;
    }

    public override VisualNode Render()
    {
        var session = Component.Services.GetRequiredService<SessionController>();
        var (activeReport, setActiveReport) = UseState<string?>(ReadSnapshotSubTab());

        if (activeReport is not null)
        {
            return activeReport switch
            {
                "sales" => new SalesReportPage().Tier(_tier).OnBack(() => setActiveReport(null)),
                "purchases" => new PurchasesReportPage().Tier(_tier).OnBack(() => setActiveReport(null)),
                "purchase-items" => new PurchaseItemsReportPage().Tier(_tier).OnBack(() => setActiveReport(null)),
                "categories" => new CategoryPerformanceReportPage().Tier(_tier).OnBack(() => setActiveReport(null)),
                "stock-intel" => new StockIntelligenceReportPage().Tier(_tier).OnBack(() => setActiveReport(null)),
                "loss" => new StockLossReportView().Tier(_tier).OnBack(() => setActiveReport(null)),
                _ => new SalesReportPage().Tier(_tier).OnBack(() => setActiveReport(null))
            };
        }

        ReportEntry[] trading =
        [
            new("sales", "Sales Report", "Receipts, gross profit, collections and bill drill-down.", "↗", BrandTheme.Success, BrandTheme.SuccessSoft, "MakeSales"),
            new("purchases", "Purchases Report", "Supplier receiving bills, paid amounts and due balances.", "↓", BrandTheme.Info, BrandTheme.SkySoft, "ManageInventory"),
            new("purchase-items", "Purchase Items", "Item-level purchased quantities, returns and weighted unit cost.", "▤", BrandTheme.PrimaryText, BrandTheme.PrimarySoft, "ManageInventory")
        ];

        ReportEntry[] analytics =
        [
            new("categories", "Category Performance", "Revenue share, units sold and profit margins by category.", "◐", BrandTheme.PrimaryText, BrandTheme.PrimarySoft, "ViewFinancialReports"),
            new("stock-intel", "Stock Intelligence", "Reorder urgency, days of supply and dead-stock capital.", "◎", BrandTheme.Warning, BrandTheme.WarningSoft, "ManageInventory"),
            new("loss", "Stock Loss & Write-offs", "Damaged goods, expired items, samples and shrinkage.", "△", BrandTheme.Danger, BrandTheme.DangerSoft, "ManageInventory")
        ];

        var visibleTrading = trading.Where(r => session.CurrentSession?.HasPermission(r.Policy) == true).ToList();
        var visibleAnalytics = analytics.Where(r => session.CurrentSession?.HasPermission(r.Policy) == true).ToList();

        VisualNode RenderCard(ReportEntry entry) =>
            Border(
                Grid("Auto", "Auto,*,Auto",
                    Border(
                        Label(entry.Glyph)
                            .TextColor(entry.Accent)
                            .FontSize(18)
                            .FontAttributes(FontAttributes.Bold)
                            .HorizontalTextAlignment(TextAlignment.Center)
                            .VerticalTextAlignment(TextAlignment.Center)
                    )
                    .WidthRequest(44)
                    .HeightRequest(44)
                    .BackgroundColor(entry.AccentBg)
                    .StrokeThickness(0)
                    .StrokeShape(RoundRectangle().CornerRadius(12))
                    .VCenter()
                    .GridColumn(0),

                    VStack(3,
                        Label(entry.Title)
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(15)
                            .FontAttributes(FontAttributes.Bold)
                            .LineBreakMode(LineBreakMode.TailTruncation),
                        Label(entry.Description)
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(12)
                            .LineBreakMode(LineBreakMode.WordWrap)
                            .MaxLines(2)
                    )
                    .VCenter()
                    .Margin(14, 0, 10, 0)
                    .GridColumn(1),

                    Label("›")
                        .TextColor(BrandTheme.TextMuted)
                        .FontSize(22)
                        .VCenter()
                        .GridColumn(2)
                )
                .Padding(16)
            )
            .BackgroundColor(BrandTheme.CardSurface)
            .Stroke(BrandTheme.CardBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.CardRadius))
            .OnTapped(() => setActiveReport(entry.Key));

        VisualNode RenderGroup(string heading, List<ReportEntry> entries)
        {
            if (entries.Count == 0)
            {
                return BoxView().WidthRequest(0).HeightRequest(0);
            }

            if (_tier == LayoutTier.Phone)
            {
                return VStack(10,
                    [
                        Label(heading)
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(11)
                            .FontAttributes(FontAttributes.Bold),
                        ..entries.Select(RenderCard)
                    ]);
            }

            var rows = new List<VisualNode>();
            for (var i = 0; i < entries.Count; i += 2)
            {
                var left = RenderCard(entries[i]).GridColumn(0);
                VisualNode right = i + 1 < entries.Count
                    ? RenderCard(entries[i + 1]).GridColumn(1)
                    : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(1);
                rows.Add(Grid("Auto", "*,*", left, right).ColumnSpacing(12));
            }

            return VStack(10,
                [
                    Label(heading)
                        .TextColor(BrandTheme.TextMuted)
                        .FontSize(11)
                        .FontAttributes(FontAttributes.Bold),
                    ..rows
                ]);
        }

        var hasAny = visibleTrading.Count > 0 || visibleAnalytics.Count > 0;

        return ScrollView(
            VStack(20,
                Grid("Auto", "Auto,*",
                    _onBackToMenu is not null
                        ? new ShinyButton()
                            .Text("←")
                            .Type(Shiny.Maui.Controls.ButtonType.Secondary)
                            .Appearance(Shiny.Maui.Controls.ButtonAppearance.Tonal)
                            .WidthRequest(42)
                            .HeightRequest(40)
                            .Margin(0, 0, 10, 0)
                            .OnClicked(_onBackToMenu)
                            .GridColumn(0)
                        : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(0),
                    VStack(2,
                        Label("Reports")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(22)
                            .FontAttributes(FontAttributes.Bold),
                        Label("Choose a report to explore sales, purchases, and inventory analytics")
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(12)
                    )
                    .VCenter()
                    .GridColumn(1)
                ),

                hasAny
                    ? VStack(22,
                        RenderGroup("TRADING & TRANSACTIONS", visibleTrading),
                        RenderGroup("INVENTORY & ANALYTICS", visibleAnalytics)
                    )
                    : UiHelpers.EmptyState("Reports restricted", "Your role does not include access to any reports.")
            )
            .Padding(0, 0, 0, 20)
        );
    }
}
