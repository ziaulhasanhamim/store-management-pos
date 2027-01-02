using System.Globalization;
using MauiReactor;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Devices;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Dialogs;
using Shiny.Maui.Controls.Toast;
using Aspect = Microsoft.Maui.Aspect;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using IKeyboardShortcutService = Shiny.Maui.Controls.IKeyboardShortcutService;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed record NavItem(string Key, string Label, string ShortLabel, string Code, string Group, string Subtitle);

public sealed partial class AppShell : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] ConnectionStore _connection;
    [Inject] SessionController _session;
    [Inject] AppNavigationState _navState;
    [Inject] PickerOverlayService _pickerOverlay;
    [Inject] DeviceEssentials _essentials;
    [Inject] PrintCoordinator _printCoordinator;
    [Inject] PosPreferences _posPrefs;
    [Inject] IDialogService? _dialogs;
    [Inject] IToaster? _toaster;
    [Inject] IKeyboardShortcutService? _shortcuts;

    private static readonly NavItem[] PrimaryTabs =
    [
        // OPERATIONS
        new("pulse", "Pulse", "Pulse", "PL", "OPERATIONS", "Live sales, cash position, month pace, and alerts."),
        new("pos", "POS", "POS", "PS", "OPERATIONS", "Barcode search, cart, customer lookup, and checkout."),
        new("catalog", "Items & Catalog", "Catalog", "CT", "OPERATIONS", "Full catalog, filters, custom attributes, and barcode labels."),
        new("receiving", "Receiving & Purchases", "Receive", "RC", "OPERATIONS", "Purchase receiving, supplier returns, and receipt history."),

        // INVENTORY
        new("stock", "Stock Ops", "Stock", "ST", "INVENTORY", "Stock takes, waste, adjustments, transfers, and setup."),

        // MONEY
        new("drawer", "Cash Drawer", "Drawer", "CD", "MONEY", "Live cash balances, counts, transfers, and adjustments."),
        new("expenses", "Expenses", "Expense", "EX", "MONEY", "Daily expense log, categories, and quick batch entry."),
        new("bank", "Bank", "Bank", "BK", "MONEY", "Bank accounts, deposits, withdrawals, and statements."),
        new("clearing", "Clearing / COD", "Clear", "CL", "MONEY", "Card & wallet settlements and COD courier collections."),
        new("payroll", "Payroll", "Payroll", "PR", "MONEY", "Staff salaries, advances, and payroll history."),
        new("finance_reports", "Summary & Monthly Report", "Finance", "FR", "MONEY", "Daily finance summary and monthly P&L pack."),

        // PARTIES
        new("customers", "Customers", "Dues", "CU", "PARTIES", "Customer accounts, dues, and ledger history."),
        new("suppliers", "Suppliers", "Supply", "SP", "PARTIES", "Supplier payables and account ledgers."),
        new("payments", "Party Payments", "Pay", "PP", "PARTIES", "Record customer collections and supplier payouts."),
        new("lenders", "Lenders", "Loans", "LN", "PARTIES", "Borrowings, repayments, and lender balances."),

        // INSIGHTS & SYSTEM
        new("reports", "Reports", "Report", "RP", "INSIGHTS & SYSTEM", "Sales, purchases, category margin, and stock loss."),
        new("admin", "Administration", "Admin", "AD", "INSIGHTS & SYSTEM", "Users, store settings, trading calendar, audit log, and backups."),
        new("account", "Account & Settings", "More", "AC", "INSIGHTS & SYSTEM", "Profile, locked server info, appearance, and sign out.")
    ];

    private static readonly string[] TabletRailKeys = ["pulse", "pos", "catalog", "receiving", "stock", "money"];

    private static readonly (string Key, string Label, string Code)[] PhoneTabs =
    [
        ("pulse", "Pulse", "PL"),
        ("pos", "POS", "PS"),
        ("catalog", "Catalog", "CT"),
        ("money", "Money", "CS"),
        ("more", "More", "MR")
    ];

    public static double ResolveInitialWidth()
    {
        if (double.TryParse(Environment.GetEnvironmentVariable("SKIA_SNAPSHOT_WIDTH"), NumberStyles.Float, CultureInfo.InvariantCulture, out var w) && w > 0)
        {
            return w;
        }

        var idiom = DeviceInfo.Current.Idiom;
        if (idiom == DeviceIdiom.Phone)
        {
            var display = DeviceDisplay.Current.MainDisplayInfo;
            var logical = display.Density > 0 ? display.Width / display.Density : 0;
            return logical > 0 ? Math.Clamp(logical, 360, 639) : 390;
        }

        if (idiom == DeviceIdiom.Tablet)
        {
            var display = DeviceDisplay.Current.MainDisplayInfo;
            var logical = display.Density > 0 ? display.Width / display.Density : 0;
            return logical > 0 ? Math.Clamp(logical, 640, 1023) : 820;
        }

        return 1280;
    }

    private static string ResolveInitialTab()
    {
        var raw = Environment.GetEnvironmentVariable("SKIA_SNAPSHOT_TAB")?.Trim().ToLowerInvariant();
        return raw is "pulse" or "pos" or "catalog" or "receiving" or "stock" or "money"
            or "drawer" or "expenses" or "bank" or "clearing" or "payroll" or "finance_reports"
            or "customers" or "suppliers" or "payments" or "lenders"
            or "reports" or "admin" or "account" or "more"
            ? raw
            : "pulse";
    }

    private static string ResolveInitialMoreSection(string initialTab) =>
        initialTab is "customers" or "suppliers" or "reports" or "account" or "menu"
            ? initialTab
            : initialTab == "more"
                ? "menu"
                : "account";

    private int _sessionVersion;
    private int _prefTickVersion;

    public override VisualNode Render()
    {

        var initialTab = ResolveInitialTab();
        var initialTier = UiHelpers.GetTier(ResolveInitialWidth());

        var (sessionTick, setSessionTick) = UseState(0);
        var (activeKey, setActiveKey) = UseState(initialTab);
        var (moreSection, setMoreSection) = UseState(ResolveInitialMoreSection(initialTab));
        var (tier, setTier) = UseState(initialTier);
        var (isOnline, setIsOnline) = UseState(_essentials.IsOnline);
        var (connLabel, setConnLabel) = UseState(_essentials.ConnectionStatusLabel);
        var tierRef = UseRef(initialTier);
        var mountedRef = UseRef(true);
        var pageRef = UseRef<Microsoft.Maui.Controls.ContentPage?>(null);
        var (prefTick, setPrefTick) = UseState(0);
        var (themeMode, setThemeMode) = UseState(_connection.ThemeMode);
        var (showPalette, setShowPalette) = UseState(false);
        var (showEod, setShowEod) = UseState(false);

        void ToggleTheme()
        {
            var next = BrandTheme.IsDark ? "light" : "dark";
            _connection.ThemeMode = next;
            BrandTheme.ApplyMode(next);
            setThemeMode(next);
        }

        void SetTheme(string mode)
        {
            _connection.ThemeMode = mode;
            BrandTheme.ApplyMode(mode);
            setThemeMode(mode);
        }

        void Navigate(string key)
        {
            if (key == "admin" && _session.CurrentSession?.HasPermission("ManageUsers") != true)
            {
                return;
            }
            if (key == "more")
            {
                setMoreSection("menu");
                setActiveKey("more");
            }
            else if (key is "customers" or "suppliers" or "reports" or "account")
            {
                setMoreSection(key);
                setActiveKey(key);
            }
            else
            {
                setActiveKey(key);
            }
        }

        async Task TriggerGlobalPrintAsync()
        {
            var res = await ResultTaskExtensions.TryAsync(() => _printCoordinator.InvokeAsync());
            if (res.IsFailure)
            {
                if (!res.IsCanceled() && _toaster is not null)
                {
                    await _toaster.DangerAsync($"Print failed: {res.UserMessage()}");
                }
                return;
            }
            if (res.TryGetOk(out var invoked) && !invoked && _toaster is not null)
            {
                await _toaster.InfoAsync("Nothing printable on this screen");
            }
        }

        async Task ConfirmSignOutAsync()
        {
            if (_dialogs is not null)
            {
                var confirmed = await _dialogs.Confirm(
                    "Sign out",
                    "Sign out of this device and clear cached credentials?",
                    "Sign out",
                    "Cancel");
                if (!confirmed) return;
            }
            await _session.LogoutAsync();
        }

        var navigateRef = UseRef<Action<string>>(Navigate);
        var toggleThemeRef = UseRef<Action>(ToggleTheme);
        var wasAuthenticatedRef = UseRef(_session.IsAuthenticated);
        navigateRef.Current = Navigate;
        toggleThemeRef.Current = ToggleTheme;

        // Subscribe to session state changes, POS prefs, and live connectivity updates once on mount
        UseEffect(() =>
        {
            mountedRef.Current = true;

            void OnChanged()
            {
                if (!mountedRef.Current) return;
                var isNowAuth = _session.IsAuthenticated;
                var loggedOut = wasAuthenticatedRef.Current && !isNowAuth;
                wasAuthenticatedRef.Current = isNowAuth;
                var next = Interlocked.Increment(ref _sessionVersion);
                UiHelpers.OnMainThread(() =>
                {
                    if (!mountedRef.Current) return;
                    if (loggedOut)
                    {
                        _pickerOverlay.Close();
                        setActiveKey("pulse");
                        setMoreSection("account");
                    }
                    setSessionTick(next);
                });
            }

            void OnPosPrefsChanged()
            {
                if (!mountedRef.Current) return;
                var next = Interlocked.Increment(ref _prefTickVersion);
                UiHelpers.OnMainThread(() =>
                {
                    if (mountedRef.Current)
                    {
                        setPrefTick(next);
                    }
                });
            }

            void OnConnectivityChanged(bool online, string label)
            {
                if (!mountedRef.Current) return;
                UiHelpers.OnMainThread(() =>
                {
                    if (mountedRef.Current)
                    {
                        setIsOnline(online);
                        setConnLabel(label);
                    }
                });
            }

            _session.SessionChanged += OnChanged;
            _posPrefs.Changed += OnPosPrefsChanged;
            _essentials.ConnectivityChanged += OnConnectivityChanged;
            _navState.NavigateHandler = key =>
            {
                if (!mountedRef.Current) return;
                UiHelpers.OnMainThread(() =>
                {
                    if (mountedRef.Current)
                    {
                        navigateRef.Current(key);
                    }
                });
            };
            _navState.OpenEodChecklistHandler = () =>
            {
                if (!mountedRef.Current) return;
                UiHelpers.OnMainThread(() =>
                {
                    if (mountedRef.Current) setShowEod(true);
                });
            };
            var cmdKHandle = _shortcuts is not null && _shortcuts.IsSupported
                ? _shortcuts.Register("Primary+K", _ =>
                {
                    if (!mountedRef.Current || !_session.IsAuthenticated) return;
                    UiHelpers.OnMainThread(() =>
                    {
                        if (mountedRef.Current) setShowPalette(true);
                    });
                }, configure: null, window: null)
                : null;
            _ = _session.ValidateSessionAsync();

            return () =>
            {
                mountedRef.Current = false;
                _session.SessionChanged -= OnChanged;
                _posPrefs.Changed -= OnPosPrefsChanged;
                _essentials.ConnectivityChanged -= OnConnectivityChanged;
                _navState.NavigateHandler = null;
                _navState.OpenEodChecklistHandler = null;
                UiDispatch.SafeDispose(cmdKHandle);
            };
        }, []);

        // Ensure we re-render whenever session ticks change
        _ = sessionTick;
        _ = prefTick;

        var showLogin = !_session.IsAuthenticated || _session.MustChangePassword;
        var isDesktop = tier == LayoutTier.Desktop;
        var isTablet = tier == LayoutTier.Tablet;

        var currentSession = _session.CurrentSession;
        var currency = currentSession?.CurrencyCode ?? _brand.Currency;
        var canMakeSales = currentSession?.HasPermission("MakeSales") == true;
        var canManageInventory = currentSession?.HasPermission("ManageInventory") == true;
        var canManageStockAdjustment = currentSession?.HasPermission("ManageStockAdjustment") == true;
        var canManageDrawer = currentSession?.HasPermission("ManageDrawer") == true;
        var canRecordExpense = currentSession?.HasPermission("RecordExpense") == true;
        var canViewFinancialReports = currentSession?.HasPermission("ViewFinancialReports") == true;
        var canClearing = currentSession?.HasPermission("ManagePaymentClearing") == true;
        var canDebtBanking = currentSession?.HasPermission("ManageDebtAndBanking") == true;
        var canPayroll = currentSession?.HasPermission("ManagePayroll") == true;
        var canManageParties = currentSession?.HasPermission("ManageParties") == true;
        var canAdmin = currentSession?.HasPermission("ManageUsers") == true;
        var visibleNavItems = PrimaryTabs
            .Where(item => item.Key switch
            {
                "pos" => canMakeSales,
                "catalog" => canManageInventory || canMakeSales,
                "receiving" => canManageInventory,
                "stock" => canManageInventory || canManageStockAdjustment,
                "drawer" => canManageDrawer || canViewFinancialReports,
                "expenses" => canRecordExpense || canManageDrawer || canViewFinancialReports,
                "bank" => canDebtBanking,
                "clearing" => canClearing,
                "payroll" => canPayroll,
                "finance_reports" => canViewFinancialReports,
                "customers" => canMakeSales,
                "suppliers" => canManageInventory,
                "payments" => canMakeSales || canManageInventory || canManageParties,
                "lenders" => canDebtBanking,
                "reports" => canMakeSales || canManageInventory || canViewFinancialReports,
                "admin" => canAdmin,
                _ => true
            })
            .ToArray();

        var activeItem = activeKey == "more"
            ? (moreSection == "menu"
                ? new NavItem("more", "More & Hub", "More", "MR", "INSIGHTS & SYSTEM", "Operations, money, parties, reports, administration, and account.")
                : visibleNavItems.FirstOrDefault(t => t.Key == moreSection) ?? visibleNavItems[0])
            : activeKey == "money"
                ? new NavItem("money", "Cash & Finance", "Money", "CS", "MONEY", "Drawer, expenses, bank, clearing, payroll, and reports.")
                : visibleNavItems.FirstOrDefault(t => t.Key == activeKey) ?? visibleNavItems[0];

        VisualNode RenderBody()
        {
            VisualNode body = activeKey switch
            {
                "pulse" => new PulseView().Tier(tier).OnNavigate(Navigate),
                "pos" => new PosView().Tier(tier),
                "catalog" => new StockView().Tier(tier),
                "receiving" => new ReceivingView().Tier(tier),
                "stock" => new StockHubView().Tier(tier),
                "money" => new MoneyHubView().Tier(tier),
                "drawer" => new MoneyView().Tier(tier).InitialTab("drawer").LockTab(true),
                "expenses" => new MoneyView().Tier(tier).InitialTab("expenses").LockTab(true),
                "bank" => new BankView().Tier(tier),
                "clearing" => new MoneyHubView().Tier(tier).FocusGroup("clearing"),
                "payroll" => new PayrollView().Tier(tier),
                "finance_reports" => new MoneyHubView().Tier(tier).FocusGroup("finance_reports"),
                "payments" => new PartyPaymentsView().Tier(tier),
                "lenders" => new DebtsView().Tier(tier),
                "admin" => new AdminHubView().Tier(tier),
                "customers" or "suppliers" or "reports" or "account" or "more" =>
                    new MoreView()
                        .Tier(tier)
                        .Section(activeKey == "more" ? moreSection : activeKey)
                        .OnSectionChanged(s =>
                        {
                            setMoreSection(s);
                            if (isDesktop || isTablet)
                            {
                                setActiveKey(s == "menu" ? "account" : s);
                            }
                        })
                        .OnNavigate(Navigate)
                        .ThemeMode(themeMode)
                        .OnThemeChanged(SetTheme),
                _ => new PulseView().Tier(tier).OnNavigate(Navigate)
            };
            return body.WithKey($"nav:{activeKey}");
        }

        var menuKey = $"{!showLogin}:{canAdmin}:{themeMode}:{_posPrefs.PosMode}:{_posPrefs.DefaultBillFormat}:{_posPrefs.AutoOpenBillOnSale}";
        void SyncMenuBar(Microsoft.Maui.Controls.ContentPage page) =>
            DesktopMenus.SyncAppMenuBar(
                page,
                _brand.AppName,
                !showLogin,
                canAdmin,
                themeMode,
                _posPrefs.PosMode,
                _posPrefs.DefaultBillFormat,
                _posPrefs.AutoOpenBillOnSale,
                navigate: Navigate,
                printActive: () => MainThread.BeginInvokeOnMainThread(async () =>
                {
                    var res = await ResultTaskExtensions.TryAsync(() => TriggerGlobalPrintAsync());
                    if (res.IsFailure && !res.IsCanceled() && _toaster is not null)
                    {
                        await _toaster.DangerAsync($"Print failed: {res.UserMessage()}");
                    }
                }),
                setTheme: SetTheme,
                toggleTheme: ToggleTheme,
                setPosMode: m => { _posPrefs.PosMode = m; },
                setBillFormat: f => { _posPrefs.DefaultBillFormat = f; },
                toggleAutoOpenBill: () => { _posPrefs.AutoOpenBillOnSale = !_posPrefs.AutoOpenBillOnSale; },
                openCommandPalette: () => setShowPalette(!showPalette),
                copyServerUrl: () => _ = _essentials.CopyTextAsync(_connection.ServerUrl),
                openWebApp: () => _ = _essentials.OpenUrlAsync(_connection.ServerUri),
                signOut: () => _ = ConfirmSignOutAsync(),
                        showShortcuts: () =>
                {
                    if (_dialogs is not null)
                    {
                        _ = _dialogs.Alert(
                            "Keyboard Shortcuts",
                            "⌘K — Open Command Palette\n" +
                            "⌘P — Print active bill / receipt / labels / statement\n" +
                            "⌘⇧P — Toggle Parked carts (POS)\n" +
                            "⌘F / ⌘U — Focus POS Search / Customer\n" +
                            "⌘N — Express POS\n" +
                            "⌘1–⌘6 — Jump between main workspaces\n" +
                            "⌘T — Toggle Dark / Light theme\n" +
                            "Right-click — Context actions on nav items & cards",
                            "OK");
                    }
                });

        UseEffect(() =>
        {
            if (pageRef.Current is { } page) SyncMenuBar(page);
        }, [menuKey]);

        VisualNode shellContent = showLogin
            ? new LoginView().WithKey("shell:login")
            : Grid("*", "*",
                (isDesktop
                    ? RenderDesktopLayout(_brand, _session, visibleNavItems, activeKey, Navigate, activeItem, ToggleTheme, () => _ = ConfirmSignOutAsync(), isOnline, connLabel, () => setShowPalette(true), RenderBody())
                    : isTablet
                        ? RenderTabletRailLayout(_brand, currency, visibleNavItems, activeKey, Navigate, activeItem, ToggleTheme, () => _ = ConfirmSignOutAsync(), isOnline, connLabel, () => setShowPalette(true), RenderBody())
                        : RenderPhoneLayout(_brand, activeKey, setActiveKey, setMoreSection, Navigate, activeItem, ToggleTheme, isOnline, connLabel, () => setShowPalette(true), RenderBody())),
                showPalette
                    ? new CommandPaletteModal()
                        .OnNavigate(Navigate)
                        .OnToggleTheme(ToggleTheme)
                        .OnOpenEod(() => setShowEod(true))
                        .OnClose(() => setShowPalette(false))
                        .WithKey("shell:palette")
                    : null,
                showEod
                    ? new EodChecklistModal()
                        .OnNavigate(Navigate)
                        .OnClose(() => setShowEod(false))
                        .WithKey("shell:eod")
                    : null,
                new PickerOverlayHost().WithKey("shell:picker-overlay"),
                new DatePickerOverlayHost().WithKey("shell:date-picker-overlay")
            ).WithKey($"shell:{tier}");

        return Window(
            new ContentPage(p =>
            {
                var wasNull = pageRef.Current is null;
                pageRef.Current = p;
                if (wasNull && p is not null) SyncMenuBar(p);
            })
            {
                shellContent
            }
            .Title(_brand.AppName)
            .BackgroundColor(BrandTheme.WindowBackground)
        )
        .Title(showLogin ? $"{_brand.AppName} · Sign In" : $"{_brand.AppName} · {_brand.StoreName}")
        .OnSizeChanged((sender, _) =>
        {
            if (sender is Microsoft.Maui.Controls.Window win && win.Width > 0)
            {
                var nextTier = UiHelpers.GetTier(win.Width);
                if (nextTier != tierRef.Current)
                {
                    tierRef.Current = nextTier;
                    setTier(nextTier);
                }
            }
        });
    }

    private static PillView RenderConnectivityPill(bool isOnline, string connLabel)
    {
        var pillType = !isOnline
            ? PillType.Critical
            : string.Equals(connLabel, "Limited", StringComparison.OrdinalIgnoreCase)
              || string.Equals(connLabel, "Local only", StringComparison.OrdinalIgnoreCase)
                ? PillType.Warning
                : PillType.Success;

        return new PillView()
            .Text($"● {connLabel}")
            .Type(pillType)
            .FontSize(10)
            .VCenter();
    }

    private static VisualNode RenderOfflineStrip(string connLabel) =>
        Border(
            HStack(8,
                BoxView()
                    .WidthRequest(6)
                    .HeightRequest(6)
                    .CornerRadius(3)
                    .Color(BrandTheme.DangerSoftFg)
                    .VCenter(),
                Label($"No live connection ({connLabel}) — showing cached data where available.")
                    .TextColor(BrandTheme.DangerSoftFg)
                    .FontSize(11)
                    .FontAttributes(FontAttributes.Bold)
                    .LineBreakMode(LineBreakMode.TailTruncation)
                    .VCenter()
            )
            .Padding(16, 6)
        )
        .BackgroundColor(BrandTheme.DangerSoft)
        .Stroke(BrandTheme.DangerSoftBorder)
        .StrokeThickness(0)
        .HFill();

    private static VisualNode RenderDesktopLayout(
        AppBrandConfig brand,
        SessionController session,
        IReadOnlyList<NavItem> navItems,
        string activeKey,
        Action<string> navigate,
        NavItem activeItem,
        Action toggleTheme,
        Action onSignOut,
        bool isOnline,
        string connLabel,
        Action openPalette,
        VisualNode body)
    {
        var groups = navItems.Select(i => i.Group).Distinct().ToArray();
        var user = session.CurrentSession;
        var roleLabel = user?.Roles.FirstOrDefault() ?? "Staff";

        return Grid("*", "236,1,*",
            // 236px Command Dock Sidebar
            Border(
                Grid("Auto,*,Auto", "*",
                    // Brand header
                    HStack(11,
                        Border(
                            Image("app_logo.png")
                                .Aspect(Aspect.AspectFill)
                                .WidthRequest(32)
                                .HeightRequest(32)
                        )
                        .StrokeShape(RoundRectangle().CornerRadius(10))
                        .StrokeThickness(0)
                        .WidthRequest(36)
                        .HeightRequest(36)
                        .BackgroundColor(BrandTheme.SidebarLogoBg)
                        .VCenter(),

                        VStack(1,
                            Label(brand.AppName)
                                .TextColor(BrandTheme.OnSidebar)
                                .FontSize(15)
                                .FontAttributes(FontAttributes.Bold),
                            Label("Store Command")
                                .TextColor(BrandTheme.SidebarMutedText)
                                .FontSize(11)
                        )
                        .VCenter()
                    )
                    .Padding(16, 20, 16, 14)
                    .GridRow(0),

                    // Nav groups
                    ScrollView(
                        VStack(4,
                            groups.Select(group =>
                                VStack(2,
                                    [
                                        Label(group)
                                            .TextColor(BrandTheme.SidebarMutedText)
                                            .FontSize(10)
                                            .FontAttributes(FontAttributes.Bold)
                                            .Margin(12, 14, 12, 4),

                                        ..navItems.Where(i => i.Group == group).Select(item =>
                                        {
                                            var selected = item.Key == activeKey;
                                            return Border(
                                                Grid("Auto", "3,*",
                                                    BoxView()
                                                        .WidthRequest(3)
                                                        .CornerRadius(2)
                                                        .Color(selected ? BrandTheme.SidebarActiveIndicator : Colors.Transparent)
                                                        .Margin(0, 6)
                                                        .GridColumn(0),

                                                    HStack(10,
                                                        Border(
                                                            Label(item.Code)
                                                                .TextColor(selected ? BrandTheme.PrimarySoftFg : BrandTheme.SidebarMutedText)
                                                                .FontSize(9)
                                                                .FontAttributes(FontAttributes.Bold)
                                                                .HCenter()
                                                                .VCenter()
                                                        )
                                                        .WidthRequest(24)
                                                        .HeightRequest(24)
                                                        .StrokeThickness(0)
                                                        .StrokeShape(RoundRectangle().CornerRadius(6))
                                                        .BackgroundColor(selected ? BrandTheme.SidebarActiveChipBg : BrandTheme.SidebarHover)
                                                        .VCenter(),

                                                        Label(item.Label)
                                                            .TextColor(selected ? BrandTheme.OnSidebar : BrandTheme.SidebarInactiveText)
                                                            .FontSize(13)
                                                            .FontAttributes(selected ? FontAttributes.Bold : FontAttributes.None)
                                                            .LineBreakMode(LineBreakMode.TailTruncation)
                                                            .VCenter()
                                                    )
                                                    .Padding(10, 8)
                                                    .GridColumn(1)
                                                )
                                            )
                                            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                                            .StrokeThickness(0)
                                            .BackgroundColor(selected ? BrandTheme.SidebarActiveSurface : Colors.Transparent)
                                            .OnTapped(() => navigate(item.Key))
                                            .WithContextMenu(
                                                new ContextMenuAction($"Open {item.Label}", () => navigate(item.Key)),
                                                new ContextMenuAction("Toggle Dark / Light Theme", toggleTheme, IsSeparatorBefore: true),
                                                new ContextMenuAction("Go to Express POS", () => navigate("pos")),
                                                new ContextMenuAction("Go to Account & Settings", () => navigate("account"))
                                            );
                                        })
                                    ]
                                ))
                        )
                        .Padding(10, 0, 10, 12)
                    )
                    .GridRow(1),

                    // User Footer with single interior top hairline
                    VStack(0,
                        BoxView()
                            .HeightRequest(1)
                            .Color(BrandTheme.SidebarBorder)
                            .HFill(),

                        VStack(10,
                            HStack(10,
                                new Avatar()
                                    .Name(user?.Username ?? "User")
                                    .Size(34)
                                    .ColorFromName(true)
                                    .VCenter(),
                                VStack(1,
                                    Label(user?.Username ?? "Operator")
                                        .TextColor(BrandTheme.OnSidebar)
                                        .FontSize(12)
                                        .FontAttributes(FontAttributes.Bold)
                                        .LineBreakMode(LineBreakMode.TailTruncation),
                                    new PillView()
                                        .Text(roleLabel)
                                        .Type(PillType.Info)
                                        .FontSize(9)
                                )
                                .VCenter()
                            ),
                            Grid("Auto", "*,*",
                                Button(BrandTheme.IsDark ? "Light" : "Dark", toggleTheme)
                                    .BackgroundColor(BrandTheme.SidebarChipBg)
                                    .TextColor(BrandTheme.OnSidebar)
                                    .FontSize(11)
                                    .CornerRadius(7)
                                    .HeightRequest(36)
                                    .MinimumWidthRequest(36)
                                    .GridColumn(0),
                                Button("Sign out", onSignOut)
                                    .BackgroundColor(BrandTheme.SidebarDangerBg)
                                    .TextColor(BrandTheme.SidebarDangerFg)
                                    .FontSize(11)
                                    .CornerRadius(7)
                                    .HeightRequest(36)
                                    .GridColumn(1)
                            )
                            .ColumnSpacing(6)
                        )
                        .Padding(12)
                    )
                    .BackgroundColor(BrandTheme.SidebarBackground)
                    .GridRow(2)
                )
            )
            .BackgroundColor(BrandTheme.SidebarBackground)
            .StrokeThickness(0)
            .GridColumn(0),

            // Single 1px vertical hairline divider
            BoxView()
                .WidthRequest(1)
                .Color(BrandTheme.SidebarBorder)
                .VFill()
                .GridColumn(1),

            // Main Area
            Grid("Auto,Auto,1,*", "*",
                Grid("Auto", "*,Auto",
                    VStack(1,
                        Label(activeItem.Label)
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(18)
                            .FontAttributes(FontAttributes.Bold),
                        Label(activeItem.Subtitle)
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(12)
                            .LineBreakMode(LineBreakMode.TailTruncation)
                    )
                    .VCenter()
                    .GridColumn(0),

                    HStack(8,
                        Border(
                            Label("⌘K  Search…")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold)
                                .Padding(10, 5)
                        )
                        .BackgroundColor(BrandTheme.SurfaceSubtle)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(8))
                        .VCenter()
                        .OnTapped(openPalette),
                        new PillView().Text(session.CurrentSession?.CurrencyCode ?? brand.Currency).Type(PillType.Info).FontSize(10).VCenter(),
                        RenderConnectivityPill(isOnline, connLabel)
                    )
                    .VCenter()
                    .GridColumn(1)
                )
                .Padding(24, 13)
                .BackgroundColor(BrandTheme.CardSurface)
                .GridRow(0),

                !isOnline ? RenderOfflineStrip(connLabel).GridRow(1) : null,

                // Single 1px bottom hairline under top bar
                BoxView()
                    .HeightRequest(1)
                    .Color(BrandTheme.CardBorder)
                    .HFill()
                    .GridRow(2),

                Grid("*", "*",
                    body
                )
                .BackgroundColor(BrandTheme.WindowBackground)
                .GridRow(3)
            )
            .GridColumn(2)
        );
    }

    private static VisualNode RenderTabletRailLayout(
        AppBrandConfig brand,
        string currency,
        IReadOnlyList<NavItem> navItems,
        string activeKey,
        Action<string> navigate,
        NavItem activeItem,
        Action toggleTheme,
        Action onSignOut,
        bool isOnline,
        string connLabel,
        Action openPalette,
        VisualNode body)
    {
        var railItems = TabletRailKeys
            .Select(k => k == "money"
                ? new NavItem("money", "Cash & Finance", "Money", "CS", "MONEY", "Drawer, expenses, bank, clearing, payroll, and reports.")
                : navItems.FirstOrDefault(t => t.Key == k))
            .Where(t => t is not null)
            .Cast<NavItem>()
            .Append(new NavItem("more", "More & Hub", "More", "MR", "INSIGHTS & SYSTEM", "All other modules"))
            .ToArray();

        return Grid("*", "84,1,*",
            // 84px Icon Rail
            Border(
                Grid("Auto,*,Auto", "*",
                    Border(
                        Image("app_logo.png")
                            .Aspect(Aspect.AspectFill)
                            .WidthRequest(32)
                            .HeightRequest(32)
                    )
                    .StrokeShape(RoundRectangle().CornerRadius(10))
                    .StrokeThickness(0)
                    .WidthRequest(40)
                    .HeightRequest(40)
                    .BackgroundColor(BrandTheme.SidebarLogoBg)
                    .HCenter()
                    .Margin(0, 14, 0, 10)
                    .GridRow(0),

                    ScrollView(
                        VStack(6,
                            railItems.Select(item =>
                            {
                                var selected = item.Key == "more"
                                    ? activeKey is "more" or "customers" or "suppliers" or "payments" or "lenders" or "reports" or "admin" or "account"
                                    : item.Key == "money"
                                        ? activeKey is "money" or "drawer" or "expenses" or "bank" or "clearing" or "payroll" or "finance_reports"
                                        : item.Key == activeKey;
                                return Border(
                                    Grid("Auto", "3,*",
                                        BoxView()
                                            .WidthRequest(3)
                                            .CornerRadius(2)
                                            .Color(selected ? BrandTheme.SidebarActiveIndicator : Colors.Transparent)
                                            .Margin(0, 7)
                                            .GridColumn(0),

                                        VStack(3,
                                            Label(item.Code)
                                                .TextColor(selected ? BrandTheme.OnSidebar : BrandTheme.SidebarInactiveText)
                                                .FontSize(12)
                                                .FontAttributes(FontAttributes.Bold)
                                                .HCenter(),
                                            Label(item.ShortLabel)
                                                .TextColor(selected ? BrandTheme.PrimarySoftFg : BrandTheme.SidebarMutedText)
                                                .FontSize(10)
                                                .MaxLines(1)
                                                .HCenter()
                                        )
                                        .Padding(2, 8)
                                        .GridColumn(1)
                                    )
                                )
                                .BackgroundColor(selected ? BrandTheme.SidebarActiveSurface : Colors.Transparent)
                                .StrokeThickness(0)
                                .StrokeShape(RoundRectangle().CornerRadius(10))
                                .Margin(6, 0)
                                .MinimumHeightRequest(48)
                                .OnTapped(() => navigate(item.Key));
                            })
                        )
                    )
                    .GridRow(1),

                    VStack(6,
                        BoxView()
                            .HeightRequest(1)
                            .Color(BrandTheme.SidebarBorder)
                            .HFill()
                            .Margin(0, 0, 0, 4),
                        Button(BrandTheme.IsDark ? "Lt" : "Dk", toggleTheme)
                            .BackgroundColor(BrandTheme.SidebarChipBg)
                            .TextColor(BrandTheme.OnSidebar)
                            .FontSize(11)
                            .CornerRadius(8)
                            .HeightRequest(44)
                            .MinimumWidthRequest(44)
                            .Margin(12, 0),
                        Button("Out", onSignOut)
                            .BackgroundColor(BrandTheme.SidebarDangerBg)
                            .TextColor(BrandTheme.SidebarDangerFg)
                            .FontSize(11)
                            .CornerRadius(8)
                            .HeightRequest(44)
                            .MinimumWidthRequest(44)
                            .Margin(12, 0, 12, 12)
                    )
                    .GridRow(2)
                )
            )
            .BackgroundColor(BrandTheme.SidebarBackground)
            .StrokeThickness(0)
            .GridColumn(0),

            // Single 1px vertical hairline divider
            BoxView()
                .WidthRequest(1)
                .Color(BrandTheme.SidebarBorder)
                .VFill()
                .GridColumn(1),

            Grid("Auto,Auto,1,*", "*",
                Grid("Auto", "*,Auto",
                    Label(activeItem.Label)
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(17)
                        .FontAttributes(FontAttributes.Bold)
                        .VCenter()
                        .GridColumn(0),
                    HStack(8,
                        Border(
                            Label((OperatingSystem.IsAndroid() || OperatingSystem.IsIOS()) ? "Search" : "⌘K")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold)
                                .Padding(10, 5)
                        )
                        .BackgroundColor(BrandTheme.SurfaceSubtle)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(8))
                        .VCenter()
                        .OnTapped(openPalette),
                        new PillView().Text(currency).Type(PillType.Info).FontSize(10).VCenter(),
                        RenderConnectivityPill(isOnline, connLabel)
                    )
                    .VCenter()
                    .GridColumn(1)
                )
                .Padding(20, 13)
                .BackgroundColor(BrandTheme.CardSurface)
                .GridRow(0),

                !isOnline ? RenderOfflineStrip(connLabel).GridRow(1) : null,

                BoxView()
                    .HeightRequest(1)
                    .Color(BrandTheme.CardBorder)
                    .HFill()
                    .GridRow(2),

                Grid("*", "*",
                    body
                )
                .BackgroundColor(BrandTheme.WindowBackground)
                .GridRow(3)
            )
            .GridColumn(2)
        );
    }

    private static VisualNode RenderPhoneLayout(
        AppBrandConfig brand,
        string activeKey,
        Action<string> setActiveKey,
        Action<string> setMoreSection,
        Action<string> navigate,
        NavItem activeItem,
        Action toggleTheme,
        bool isOnline,
        string connLabel,
        Action openPalette,
        VisualNode body)
    {
        var isMobileOs = OperatingSystem.IsAndroid() || OperatingSystem.IsIOS();
        var activeTab = activeKey is "receiving" or "stock" or "customers" or "suppliers" or "payments" or "lenders" or "reports" or "admin" or "account" or "more"
            ? "more"
            : activeKey is "drawer" or "expenses" or "bank" or "clearing" or "payroll" or "finance_reports"
                ? "money"
                : activeKey;

        return Grid("56,Auto,1,*,1,Auto", "*",
            // Compact 56px Top Bar (no desktop menu bar, no 4-sided border)
            Grid("*", "Auto,*,Auto,Auto,Auto",
                Border(
                    Image("app_logo.png")
                        .Aspect(Aspect.AspectFill)
                        .WidthRequest(28)
                        .HeightRequest(28)
                )
                .StrokeShape(RoundRectangle().CornerRadius(8))
                .StrokeThickness(0)
                .WidthRequest(32)
                .HeightRequest(32)
                .BackgroundColor(BrandTheme.SidebarBackground)
                .VCenter()
                .GridColumn(0),

                VStack(0,
                    Label(activeItem.Label)
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(15)
                        .FontAttributes(FontAttributes.Bold)
                        .LineBreakMode(LineBreakMode.TailTruncation),
                    Label(brand.AppName)
                        .TextColor(BrandTheme.TextMuted)
                        .FontSize(10)
                )
                .Margin(10, 0, 0, 0)
                .VCenter()
                .GridColumn(1),

                RenderConnectivityPill(isOnline, connLabel)
                    .Margin(0, 0, 6, 0)
                    .GridColumn(2),

                Button("⌕", openPalette)
                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(18)
                    .CornerRadius(10)
                    .WidthRequest(44)
                    .HeightRequest(44)
                    .Margin(0, 0, 6, 0)
                    .VCenter()
                    .GridColumn(3),

                Button(BrandTheme.IsDark ? "☀" : "☾", toggleTheme)
                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(14)
                    .CornerRadius(10)
                    .WidthRequest(44)
                    .HeightRequest(44)
                    .VCenter()
                    .GridColumn(4)
            )
            .Padding(14, 0)
            .BackgroundColor(BrandTheme.CardSurface)
            .GridRow(0),

            !isOnline ? RenderOfflineStrip(connLabel).GridRow(1) : null,

            // Single 1px bottom hairline under top bar
            BoxView()
                .HeightRequest(1)
                .Color(BrandTheme.CardBorder)
                .HFill()
                .GridRow(2),

            Grid("*", "*",
                body
            )
            .BackgroundColor(BrandTheme.WindowBackground)
            .GridRow(3),

            // Single 1px top hairline above bottom nav bar
            BoxView()
                .HeightRequest(1)
                .Color(BrandTheme.CardBorder)
                .HFill()
                .GridRow(4),

            // 64px 5-tab Bottom Navigation Bar + comfortable bottom padding
            Grid("64", "*,*,*,*,*",
                PhoneTabs.Select((tab, idx) =>
                {
                    var selected = tab.Key == activeTab;
                    return VStack(4,
                        Border(
                            Label(tab.Code)
                                .TextColor(selected ? BrandTheme.PrimarySoftFg : BrandTheme.TextMuted)
                                .FontSize(11)
                                .FontAttributes(selected ? FontAttributes.Bold : FontAttributes.None)
                                .MaxLines(1)
                                .HCenter()
                                .VCenter()
                        )
                        .WidthRequest(56)
                        .HeightRequest(30)
                        .StrokeThickness(0)
                        .StrokeShape(RoundRectangle().CornerRadius(15))
                        .BackgroundColor(selected ? BrandTheme.PrimarySoft : Colors.Transparent)
                        .HCenter(),

                        Label(tab.Label)
                            .TextColor(selected ? BrandTheme.PrimarySoftFg : BrandTheme.TextMuted)
                            .FontSize(11)
                            .FontAttributes(selected ? FontAttributes.Bold : FontAttributes.None)
                            .MaxLines(1)
                            .LineBreakMode(LineBreakMode.TailTruncation)
                            .HCenter()
                    )
                    .MinimumWidthRequest(44)
                    .MinimumHeightRequest(48)
                    .VCenter()
                    .GridColumn(idx)
                    .OnTapped(() =>
                    {
                        if (tab.Key == "more")
                        {
                            setMoreSection("menu");
                            setActiveKey("more");
                        }
                        else
                        {
                            navigate(tab.Key);
                        }
                    });
                })
            )
            .Padding(4, 4, 4, isMobileOs ? 16 : 10)
            .BackgroundColor(BrandTheme.CardSurface)
            .GridRow(5)
        );
    }
}
