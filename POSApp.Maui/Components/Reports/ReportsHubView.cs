using MauiReactor;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;

namespace POSApp.Maui.Components.Reports;

public sealed partial class ReportsHubView : HookComponent
{
    [Inject] SessionController _session;
    [Inject] AppNavigationState _navState;

    private sealed record ReportEntry(
        string Key,
        string Title,
        string Description,
        string Glyph,
        Color Accent,
        Color AccentBg,
        string[] Policies);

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
        return raw is
            "sales" or "items" or "sales-timing" or "customers"
            or "purchases" or "receiving" or "purchase-items" or "inventory" or "stock-intel" or "order-intel" or "loss"
            or "categories" or "suppliers-sales" or "inventory-velocity" or "margin-matrix" or "expenses"
            or "profit-loss" or "outstanding" or "statements"
            ? raw
            : null;
    }

    public override VisualNode Render()
    {
        var (activeReport, setActiveReport) = UseState<string?>(ReadSnapshotSubTab());
        var (hubQuery, setHubQuery) = UseState(string.Empty);

        UseEffect(() =>
        {
            var requested = _navState.ConsumeReportKey();
            if (!string.IsNullOrEmpty(requested))
            {
                setActiveReport(requested);
            }
        }, []);

        if (activeReport is not null)
        {
            Action goBack = () => setActiveReport(null);
            VisualNode reportNode = activeReport switch
            {
                "sales" => new SalesReportPage().Tier(_tier).OnBack(goBack),
                "items" => new ItemSalesReportPage().Tier(_tier).OnBack(goBack),
                "sales-timing" => new SalesTimingReportPage().Tier(_tier).OnBack(goBack),
                "customers" => new CustomerAnalyticsReportPage().Tier(_tier).OnBack(goBack),

                "purchases" => new PurchasesReportPage().Tier(_tier).OnBack(goBack),
                "receiving" => new ReceivingReportPage().Tier(_tier).OnBack(goBack),
                "purchase-items" => new PurchaseItemsReportPage().Tier(_tier).OnBack(goBack),
                "inventory" => new InventoryValuationReportPage().Tier(_tier).OnBack(goBack),
                "stock-intel" => new StockIntelligenceReportPage().Tier(_tier).OnBack(goBack),
                "order-intel" => new OrderIntelligenceReportPage().Tier(_tier).OnBack(goBack),
                "loss" => new StockLossReportView().Tier(_tier).OnBack(goBack),

                "categories" => new CategoryPerformanceReportPage().Tier(_tier).OnBack(goBack),
                "suppliers-sales" => new SupplierPerformanceReportPage().Tier(_tier).OnBack(goBack),
                "inventory-velocity" => new InventoryVelocityReportPage().Tier(_tier).OnBack(goBack),
                "margin-matrix" => new MarginMatrixReportPage().Tier(_tier).OnBack(goBack),
                "expenses" => new ExpenseReportPage().Tier(_tier).OnBack(goBack),

                "profit-loss" => new ProfitLossReportPage().Tier(_tier).OnBack(goBack),
                "outstanding" => new OutstandingAccountsReportPage().Tier(_tier).OnBack(goBack),
                "statements" => new StatementsReportPage().Tier(_tier).OnBack(goBack),

                _ => new SalesReportPage().Tier(_tier).OnBack(goBack)
            };
            return reportNode.WithKey($"report:{activeReport}");
        }

        ReportEntry[] tradingAndSales =
        [
            new("sales", "Sales Report", "Receipts, gross profit, collections and bill drill-down.", "↗", BrandTheme.Success, BrandTheme.SuccessSoft, ["MakeSales"]),
            new("items", "Item Sales Report", "Per-item units sold, revenue, exact cost and realized profit.", "▦", BrandTheme.PrimaryText, BrandTheme.PrimarySoft, ["ManageInventory"]),
            new("sales-timing", "Sales Timing & Heatmap", "Peak weekdays and 24-hour trading volume patterns.", "◷", BrandTheme.Info, BrandTheme.SkySoft, ["ViewFinancialReports"]),
            new("customers", "Customer Analytics", "Segments, repeat buyer rate, LTV and walk-in share.", "◔", BrandTheme.PrimaryText, BrandTheme.PrimarySoft, ["MakeSales"])
        ];

        ReportEntry[] purchasingAndInventory =
        [
            new("purchases", "Purchases & Receiving", "Supplier receiving bills, paid amounts and receipt drill-down.", "↓", BrandTheme.Info, BrandTheme.SkySoft, ["ManageInventory"]),
            new("receiving", "Receiving Activity", "Combined purchase & transfer movements with line-item details.", "⇄", BrandTheme.PrimaryText, BrandTheme.PrimarySoft, ["ManageInventory"]),
            new("purchase-items", "Purchase Items", "Item-level purchased quantities, returns and weighted unit cost.", "▤", BrandTheme.PrimaryText, BrandTheme.PrimarySoft, ["ManageInventory"]),
            new("inventory", "Inventory Valuation", "Stock on hand valuation by location, supplier and category.", "◫", BrandTheme.Success, BrandTheme.SuccessSoft, ["ManageInventory"]),
            new("stock-intel", "Stock Intelligence", "Reorder urgency, days of supply and dead-stock capital.", "◎", BrandTheme.Warning, BrandTheme.WarningSoft, ["ManageInventory"]),
            new("order-intel", "Order Intelligence (By Supplier)", "Supplier reorder quantities, alternate pricing and receiving prefill.", "⇄", BrandTheme.PrimaryText, BrandTheme.PrimarySoft, ["ManageInventory"]),
            new("loss", "Stock Loss & Waste", "Damaged goods, expired items, samples and shrinkage.", "△", BrandTheme.Danger, BrandTheme.DangerSoft, ["ManageInventory"])
        ];

        ReportEntry[] profitabilityAndAnalytics =
        [
            new("categories", "Category Performance", "Purchased vs sold flow, sell-through %, revenue and margin.", "◐", BrandTheme.PrimaryText, BrandTheme.PrimarySoft, ["MakeSales"]),
            new("suppliers-sales", "Supplier Performance", "Sales velocity, profit margin and stock value by supplier.", "◈", BrandTheme.Info, BrandTheme.SkySoft, ["MakeSales"]),
            new("inventory-velocity", "Inventory Velocity & Dead Stock", "Fast/slow/dead movers and tied-up capital by threshold.", "⚡", BrandTheme.Warning, BrandTheme.WarningSoft, ["ManageInventory"]),
            new("margin-matrix", "Profit Margin Matrix", "AI forecast & historical quadrants: Stars, Cash Cows & Laggards.", "⊞", BrandTheme.Success, BrandTheme.SuccessSoft, ["MakeSales"]),
            new("expenses", "Expense Analysis", "Category breakdown, location comparison and card fees.", "−", BrandTheme.Danger, BrandTheme.DangerSoft, ["ViewFinancialReports"])
        ];

        ReportEntry[] financeAndStatements =
        [
            new("profit-loss", "Profit & Loss (P&L)", "Structured P&L waterfall from gross sales to net profit.", "≡", BrandTheme.Success, BrandTheme.SuccessSoft, ["ViewFinancialReports"]),
            new("outstanding", "Outstanding Accounts", "Customer and supplier dues and advance credit balances.", "⚖", BrandTheme.Warning, BrandTheme.WarningSoft, ["ViewFinancialReports"]),
            new("statements", "Account & Stock Statements", "Cash, bank and stock running balance ledgers.", "◪", BrandTheme.Info, BrandTheme.SkySoft, ["ViewFinancialReports", "ManageInventory"])
        ];

        bool HasAnyAccess(ReportEntry entry) =>
            entry.Policies.Any(p => _session.CurrentSession?.HasPermission(p) == true);

        var trimmed = hubQuery.Trim();
        bool MatchesSearch(ReportEntry entry) =>
            string.IsNullOrEmpty(trimmed)
            || entry.Title.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
            || entry.Description.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
            || entry.Key.Contains(trimmed, StringComparison.OrdinalIgnoreCase);

        var visibleTrading = tradingAndSales.Where(r => HasAnyAccess(r) && MatchesSearch(r)).ToList();
        var visiblePurchasing = purchasingAndInventory.Where(r => HasAnyAccess(r) && MatchesSearch(r)).ToList();
        var visibleProfitability = profitabilityAndAnalytics.Where(r => HasAnyAccess(r) && MatchesSearch(r)).ToList();
        var visibleFinance = financeAndStatements.Where(r => HasAnyAccess(r) && MatchesSearch(r)).ToList();

        var totalVisible = visibleTrading.Count + visiblePurchasing.Count + visibleProfitability.Count + visibleFinance.Count;
        var totalAccessible = tradingAndSales.Count(HasAnyAccess)
            + purchasingAndInventory.Count(HasAnyAccess)
            + profitabilityAndAnalytics.Count(HasAnyAccess)
            + financeAndStatements.Count(HasAnyAccess);

        VisualNode RenderCard(ReportEntry entry) =>
            Border(
                Grid("Auto", "Auto,*,Auto",
                    Border(
                        Label(entry.Glyph)
                            .TextColor(entry.Accent)
                            .FontSize(17)
                            .FontAttributes(FontAttributes.Bold)
                            .HorizontalTextAlignment(TextAlignment.Center)
                            .VerticalTextAlignment(TextAlignment.Center)
                    )
                    .WidthRequest(42)
                    .HeightRequest(42)
                    .BackgroundColor(entry.AccentBg)
                    .StrokeThickness(0)
                    .StrokeShape(RoundRectangle().CornerRadius(11))
                    .VCenter()
                    .GridColumn(0),

                    VStack(3,
                        Label(entry.Title)
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(14)
                            .FontAttributes(FontAttributes.Bold)
                            .LineBreakMode(LineBreakMode.TailTruncation),
                        Label(entry.Description)
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(12)
                            .LineBreakMode(LineBreakMode.WordWrap)
                            .MaxLines(2)
                    )
                    .VCenter()
                    .Margin(12, 0, 8, 0)
                    .GridColumn(1),

                    Label("›")
                        .TextColor(BrandTheme.TextMuted)
                        .FontSize(22)
                        .VCenter()
                        .GridColumn(2)
                )
                .Padding(14)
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

            var header = HStack(8,
                Label(heading)
                    .TextColor(BrandTheme.TextMuted)
                    .FontSize(11)
                    .FontAttributes(FontAttributes.Bold)
                    .VCenter(),
                Border(
                    Label(entries.Count.ToString())
                        .TextColor(BrandTheme.TextSecondary)
                        .FontSize(10)
                        .FontAttributes(FontAttributes.Bold)
                        .Padding(7, 2)
                )
                .BackgroundColor(BrandTheme.SurfaceSubtle)
                .StrokeThickness(0)
                .StrokeShape(RoundRectangle().CornerRadius(8))
                .VCenter()
            );

            if (_tier == LayoutTier.Phone)
            {
                return VStack(10,
                    [
                        header,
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
                    header,
                    ..rows
                ]);
        }

        return ScrollView(
            VStack(18,
                Grid("Auto", "Auto,*",
                    _onBackToMenu is not null
                        ? new ShinyButton()
                            .Text("←")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Tonal)
                            .WidthRequest(42)
                            .HeightRequest(40)
                            .Margin(0, 0, 10, 0)
                            .OnClicked(_onBackToMenu)
                            .GridColumn(0)
                        : BoxView().WidthRequest(0).HeightRequest(0).GridColumn(0),
                    VStack(2,
                        Label("Reports Hub")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(22)
                            .FontAttributes(FontAttributes.Bold),
                        Label($"{totalAccessible} reports available · Sales, inventory, profitability & statements")
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(12)
                    )
                    .VCenter()
                    .GridColumn(1)
                ),

                new ShinyTextEntry()
                    .Placeholder("Search reports…")
                    .Text(hubQuery)
                    .HeightRequest(42)
                    .OnTextChanged((_, e) => setHubQuery(e.NewTextValue ?? string.Empty)),

                totalAccessible == 0
                    ? UiHelpers.EmptyState("Reports restricted", "Your role does not include access to any reports.")
                    : totalVisible == 0
                        ? UiHelpers.EmptyState("No matching reports", $"No reports matched \"{trimmed}\".")
                        : VStack(22,
                            RenderGroup("TRADING & SALES", visibleTrading),
                            RenderGroup("PURCHASING & INVENTORY", visiblePurchasing),
                            RenderGroup("PROFITABILITY & ANALYTICS", visibleProfitability),
                            RenderGroup("FINANCE & STATEMENTS", visibleFinance)
                        )
            )
            .Padding(0, 0, 0, 24)
        );
    }
}
