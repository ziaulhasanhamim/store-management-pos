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
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

/// <summary>
/// Global Cmd+K / Ctrl+K command palette: fuzzy jump to all workspaces &amp; all 18 reports,
/// live debounced search across Products, Customers, Suppliers, and Invoice #, plus quick actions.
/// </summary>
public sealed partial class CommandPaletteModal : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] AppNavigationState _navState;
    [Inject] ICatalogClient _catalogClient;
    [Inject] ICustomerDirectoryClient _customerClient;
    [Inject] ISupplierDirectoryClient _supplierClient;
    [Inject] ISalesClient _salesClient;

    private sealed record PaletteItem(string Kind, string Title, string Subtitle, Action Execute, PillType BadgeType);

    private Action<string>? _onNavigate;
    private Action? _onToggleTheme;
    private Action? _onOpenEod;
    private Action? _onClose;

    public CommandPaletteModal OnNavigate(Action<string> callback) { _onNavigate = callback; return this; }
    public CommandPaletteModal OnToggleTheme(Action callback) { _onToggleTheme = callback; return this; }
    public CommandPaletteModal OnOpenEod(Action callback) { _onOpenEod = callback; return this; }
    public CommandPaletteModal OnClose(Action callback) { _onClose = callback; return this; }

    private static readonly (string Key, string Title, string Sub)[] Workspaces =
    [
        ("pulse", "Pulse Dashboard", "Live KPIs, cash position & alerts"),
        ("pos", "Express POS", "Barcode checkout, cart & tenders"),
        ("catalog", "Catalog & Items", "Products, filters, labels & bulk edits"),
        ("receiving", "Receiving & Purchases", "Stock in, supplier returns & receipts"),
        ("stock", "Stock Ops", "Stock takes, waste, adjustments & transfers"),
        ("money", "Cash & Finance", "Drawer counts, expenses, bank & clearing"),
        ("customers", "Customers", "Accounts, dues & ledgers"),
        ("suppliers", "Suppliers", "Payables & account ledgers"),
        ("reports", "Reports Hub", "All 18 trading, stock & financial reports"),
        ("admin", "Administration", "Users, settings, calendar & audit log"),
        ("account", "Account & Settings", "Profile, appearance & server info")
    ];

    private static readonly (string Key, string Title, string Sub)[] AllReports =
    [
        ("sales", "Sales Report", "Receipts, gross profit & collections"),
        ("items", "Item Sales Report", "Per-item units sold, revenue & profit"),
        ("sales-timing", "Sales Timing & Heatmap", "Peak weekdays & 24-hour volume"),
        ("customers", "Customer Analytics", "Segments, repeat buyers & LTV"),
        ("purchases", "Purchases Report", "Supplier purchase summaries"),
        ("purchase-items", "Purchase Items Report", "Line-level purchased quantities & costs"),
        ("inventory", "Inventory Valuation", "Stock value at cost & retail"),
        ("stock-intel", "Stock Intelligence", "Overstock, dead stock & reorder risk"),
        ("order-intel", "Order Intelligence", "Basket size, discounts & channels"),
        ("loss", "Stock Loss Report", "Waste, damage & shrinkage"),
        ("categories", "Category Performance", "Revenue, sell-through & margin by category"),
        ("suppliers-sales", "Supplier Performance", "Sales & margin by supplier"),
        ("inventory-velocity", "Inventory Velocity", "Fast vs slow movers"),
        ("margin-matrix", "Margin Matrix", "Profitability quadrant across SKUs"),
        ("expenses", "Expense Report", "Categories, locations & card fees"),
        ("profit-loss", "Profit & Loss (P&L)", "Waterfall revenue, COGS, OpEx & net profit"),
        ("outstanding", "Outstanding Accounts", "Aged receivables & payables"),
        ("statements", "Statements Report", "Account statements export")
    ];

    public override VisualNode Render()
    {
        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var (query, setQuery) = UseState(string.Empty);
        var (focusToken, setFocusToken) = UseState(1);
        var (liveItems, setLiveItems) = UseState<IReadOnlyList<PaletteItem>>([]);
        var (searching, setSearching) = UseState(false);

        var mountedRef = UseRef(true);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);

        void Close() => _onClose?.Invoke();

        void Jump(string workspace)
        {
            Close();
            _onNavigate?.Invoke(workspace);
        }

        void OpenReport(string key)
        {
            Close();
            _navState.OpenReport(key);
        }

        async Task RunLiveSearchAsync(string raw)
        {
            var q = raw.Trim();
            if (q.Length < 2)
            {
                RequestCancellation.CancelSlot(searchCtsRef);
                setLiveItems([]);
                setSearching(false);
                return;
            }

            var cts = RequestCancellation.Replace(searchCtsRef, out var ct);
            if (!await RequestCancellation.DelayAsync(200, ct))
            {
                RequestCancellation.ReleaseOwned(searchCtsRef, cts);
                return;
            }

            setSearching(true);
            var results = new List<PaletteItem>();

            var prodTask = _catalogClient.GetItemsAsync(search: q, page: 1, pageSize: 5, ct: ct).ToResultAsync(ct);
            var custTask = _customerClient.GetCustomersAsync(q, page: 1, pageSize: 4, ct: ct).ToResultAsync(ct);
            var supTask = _supplierClient.GetSuppliersAsync(q, page: 1, pageSize: 4, ct: ct).ToResultAsync(ct);
            var billTask = int.TryParse(q.TrimStart('#'), out var invNum) && invNum > 0
                ? _salesClient.FindReceiptAsync(invNum.ToString()).ToResultAsync(ct)
                : Task.FromResult<BetterErrors.Result<SaleBill?>>(default(SaleBill?));

            await Task.WhenAll(prodTask, custTask, supTask, billTask);
            RequestCancellation.ReleaseOwned(searchCtsRef, cts);
            if (!mountedRef.Current || ct.IsCancellationRequested) return;

            if (billTask.Result.TryGetOk(out var bill) && bill is not null)
            {
                results.Add(new PaletteItem(
                    "Invoice",
                    $"Invoice #{bill.Number}",
                    $"{bill.Customer ?? "Walk-in"} · {UiHelpers.Money(bill.Total, currency)} · {bill.At.ToLocalTime():MMM d}",
                    () => Jump("pos"),
                    PillType.Success));
            }

            if (prodTask.Result.TryGetOk(out var cat) && cat is not null)
            {
                foreach (var p in cat.Items.Take(5))
                {
                    results.Add(new PaletteItem(
                        "Product",
                        p.Name,
                        $"{p.Barcode ?? $"#{p.Id}"} · {UiHelpers.Money(p.Price, currency)} · Stock {p.Stock:0.##}",
                        () => Jump("catalog"),
                        PillType.Info));
                }
            }

            if (custTask.Result.TryGetOk(out var custs) && custs is not null)
            {
                foreach (var c in custs.Listing.Items.Take(4))
                {
                    results.Add(new PaletteItem(
                        "Customer",
                        c.Name,
                        $"{c.Phone ?? "No phone"} · Due {UiHelpers.Money(c.Balance, currency)}",
                        () => Jump("customers"),
                        PillType.Warning));
                }
            }

            if (supTask.Result.TryGetOk(out var sups) && sups is not null)
            {
                foreach (var s in sups.Items.Take(4))
                {
                    results.Add(new PaletteItem(
                        "Supplier",
                        s.Name,
                        $"{s.Phone ?? "No phone"} · Balance {UiHelpers.Money(s.Balance, currency)}",
                        () => Jump("suppliers"),
                        PillType.Info));
                }
            }

            setLiveItems(results);
            setSearching(false);
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            setFocusToken(1);
            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(searchCtsRef);
            };
        }, []);

        var quickActions = new PaletteItem[]
        {
            new("Action", "New Sale", "Open Express POS checkout", () => Jump("pos"), PillType.Success),
            new("Action", "Log Expense", "Jump to Cash & Finance", () => { Close(); _navState.OpenMoneyTab("drawer"); }, PillType.Warning),
            new("Action", "Physical Cash Count", "Open Drawer & count notes", () => { Close(); _navState.OpenMoneyTab("drawer"); }, PillType.Info),
            new("Action", "Start Stock Take", "Open Stock Ops", () => Jump("stock"), PillType.Info),
            new("Action", "EOD Checklist", "Open End-of-Day summary & print", () => { Close(); _onOpenEod?.Invoke(); }, PillType.Success),
            new("Action", "Toggle Theme", "Switch Light / Dark mode", () => { Close(); _onToggleTheme?.Invoke(); }, PillType.Info)
        };

        var qLower = query.Trim().ToLowerInvariant();
        bool Matches(string title, string sub) =>
            string.IsNullOrEmpty(qLower)
            || title.Contains(qLower, StringComparison.OrdinalIgnoreCase)
            || sub.Contains(qLower, StringComparison.OrdinalIgnoreCase);

        var combined = new List<PaletteItem>();
        combined.AddRange(liveItems);
        combined.AddRange(quickActions.Where(a => Matches(a.Title, a.Subtitle)));
        combined.AddRange(Workspaces.Where(w => Matches(w.Title, w.Sub))
            .Select(w => new PaletteItem("Workspace", w.Title, w.Sub, () => Jump(w.Key), PillType.Info)));
        combined.AddRange(AllReports.Where(r => Matches(r.Title, r.Sub))
            .Select(r => new PaletteItem("Report", r.Title, r.Sub, () => OpenReport(r.Key), PillType.Info)));

        var visible = combined.Take(24).ToArray();

        return Grid("*", "*",
            BoxView()
                .Color(Color.FromArgb("#99000000"))
                .HFill()
                .VFill()
                .OnTapped(Close),

            Border(
                Grid("Auto,Auto,*", "*",
                    Grid("Auto", "*,Auto",
                        new ShinyTextEntry()
                            .Placeholder("Jump to workspace, report, product, customer, or invoice #…")
                            .Text(query)
                            .FocusToken(focusToken)
                            .OnCompleted(() => visible.FirstOrDefault()?.Execute())
                            .OnTextChanged((_, e) =>
                            {
                                var next = e.NewTextValue ?? string.Empty;
                                setQuery(next);
                                _ = RunLiveSearchAsync(next);
                            })
                            .HeightRequest(44)
                            .GridColumn(0),
                        Button("ESC", Close)
                            .BackgroundColor(BrandTheme.SurfaceSubtle)
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(11)
                            .CornerRadius(8)
                            .HeightRequest(36)
                            .Padding(12, 0)
                            .Margin(8, 0, 0, 0)
                            .GridColumn(1)
                    ).GridRow(0),

                    HStack(8,
                        Label(searching ? "Searching live records…" : $"{visible.Length} match(es)")
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(11),
                        Label("Enter opens top match")
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(11)
                    )
                    .Margin(0, 6, 0, 8)
                    .GridRow(1),

                    ScrollView(
                        visible.Length == 0
                            ? UiHelpers.EmptyState("No matches", "Try a report name, product, customer, or invoice #.")
                            : VStack(4,
                                visible.Select(item =>
                                    Border(
                                        Grid("Auto", "*,Auto",
                                            VStack(1,
                                                Label(item.Title)
                                                    .TextColor(BrandTheme.TextPrimary)
                                                    .FontSize(13)
                                                    .FontAttributes(FontAttributes.Bold)
                                                    .LineBreakMode(LineBreakMode.TailTruncation),
                                                Label(item.Subtitle)
                                                    .TextColor(BrandTheme.TextMuted)
                                                    .FontSize(11)
                                                    .LineBreakMode(LineBreakMode.TailTruncation)
                                            ).GridColumn(0),
                                            new PillView()
                                                .Text(item.Kind)
                                                .Type(item.BadgeType)
                                                .FontSize(9)
                                                .VCenter()
                                                .GridColumn(1)
                                        ).Padding(12, 9)
                                    )
                                    .BackgroundColor(BrandTheme.CardElevated)
                                    .Stroke(BrandTheme.CardBorder)
                                    .StrokeThickness(1)
                                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                                    .OnTapped(item.Execute))
                            )
                    )
                    .MaximumHeightRequest(420)
                    .GridRow(2)
                )
                .Padding(16)
            )
            .MaximumWidthRequest(640)
            .HFill()
            .VStart()
            .Margin(16, 72, 16, 16)
            .BackgroundColor(BrandTheme.CardSurface)
            .Stroke(BrandTheme.CardBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.CardRadius))
        );
    }
}
