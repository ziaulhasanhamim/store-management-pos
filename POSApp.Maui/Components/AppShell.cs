using MauiReactor;
using MauiReactor.Shapes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using Aspect = Microsoft.Maui.Aspect;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed record NavItem(string Key, string Label, string ShortLabel, string Code, string Group, string Subtitle);

public sealed class AppShell : HookComponent
{
    private static readonly NavItem[] PrimaryTabs =
    [
        new("pulse", "Pulse", "Pulse", "PL", "STORE", "Live sales, cash position, month pace, and alerts."),
        new("pos", "Express POS", "POS", "PS", "STORE", "Barcode search, cart, customer lookup, and checkout."),
        new("stock", "Stock & Barcodes", "Stock", "ST", "STORE", "Live catalog, location balances, and label previews."),
        new("money", "Cash & Money", "Money", "CS", "STORE", "Drawer status, counts, movements, and daily expenses."),
        new("customers", "Customers", "Dues", "CU", "INSIGHTS & HUB", "Customer accounts, dues, and ledger history."),
        new("suppliers", "Suppliers", "Supply", "SP", "INSIGHTS & HUB", "Supplier payables and account ledgers."),
        new("reports", "Reports", "Report", "RP", "INSIGHTS & HUB", "Sales, purchases, category margin, and stock loss."),
        new("account", "Account & More", "More", "AC", "INSIGHTS & HUB", "Profile, locked server info, appearance, and sign out.")
    ];

    private static readonly (string Key, string Label, string Code)[] PhoneTabs =
    [
        ("pulse", "Pulse", "PL"),
        ("pos", "POS", "PS"),
        ("stock", "Stock", "ST"),
        ("money", "Money", "CS"),
        ("more", "More", "MR")
    ];

    private static double ResolveInitialWidth() =>
        double.TryParse(Environment.GetEnvironmentVariable("SKIA_SNAPSHOT_WIDTH"), out var w) && w > 0 ? w : 1240;

    private static double ResolveInitialHeight() =>
        double.TryParse(Environment.GetEnvironmentVariable("SKIA_SNAPSHOT_HEIGHT"), out var h) && h > 0 ? h : 820;

    private int _sessionVersion;

    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var connection = Component.Services.GetRequiredService<ConnectionStore>();
        var session = Component.Services.GetRequiredService<SessionController>();

        var (sessionTick, setSessionTick) = UseState(0);
        var (activeKey, setActiveKey) = UseState("pulse");
        var (moreSection, setMoreSection) = UseState("account");
        var (windowWidth, setWindowWidth) = UseState(ResolveInitialWidth());
        var (themeMode, setThemeMode) = UseState(connection.ThemeMode);

        // Subscribe to session state changes and validate once on mount
        UseEffect(() =>
        {
            void OnChanged()
            {
                var next = Interlocked.Increment(ref _sessionVersion);
                var dispatcher = Microsoft.Maui.Controls.Application.Current?.Dispatcher;
                if (dispatcher is not null && dispatcher.IsDispatchRequired)
                {
                    dispatcher.Dispatch(() => setSessionTick(next));
                }
                else
                {
                    setSessionTick(next);
                }
            }

            session.SessionChanged += OnChanged;
            _ = session.ValidateSessionAsync();
        }, []);

        // Ensure we re-render whenever session ticks change
        _ = sessionTick;

        void ToggleTheme()
        {
            var next = BrandTheme.IsDark ? "light" : "dark";
            connection.ThemeMode = next;
            BrandTheme.ApplyMode(next);
            setThemeMode(next);
        }

        void SetTheme(string mode)
        {
            connection.ThemeMode = mode;
            BrandTheme.ApplyMode(mode);
            setThemeMode(mode);
        }

        void Navigate(string key)
        {
            if (key is "customers" or "suppliers" or "reports" or "account")
            {
                setMoreSection(key);
                setActiveKey(key);
            }
            else if (key == "more")
            {
                setActiveKey("more");
            }
            else
            {
                setActiveKey(key);
            }
        }

        var showLogin = !session.IsAuthenticated || session.MustChangePassword;
        var initialW = ResolveInitialWidth();
        var initialH = ResolveInitialHeight();

        if (showLogin)
        {
            return new Window
            {
                new ContentPage(brand.AppName)
                {
                    new LoginView()
                }
                .BackgroundColor(BrandTheme.WindowBackground)
            }
            .Title($"{brand.AppName} · Sign In")
            .Width(initialW)
            .Height(initialH)
            .OnSizeChanged((sender, _) =>
            {
                if (sender is Microsoft.Maui.Controls.Window win && win.Width > 0)
                {
                    setWindowWidth(win.Width);
                }
            });
        }

        var isDesktop = windowWidth >= 1024;
        var isTablet = windowWidth >= 640 && windowWidth < 1024;
        var bodyWidth = isDesktop ? windowWidth - 236 : isTablet ? windowWidth - 84 : windowWidth;

        var activeItem = activeKey == "more"
            ? PrimaryTabs.First(t => t.Key == moreSection)
            : PrimaryTabs.FirstOrDefault(t => t.Key == activeKey) ?? PrimaryTabs[0];

        VisualNode RenderBody() => activeKey switch
        {
            "pulse" => new PulseView().AvailableWidth(bodyWidth).OnNavigate(Navigate),
            "pos" => new PosView().AvailableWidth(bodyWidth),
            "stock" => new StockView().AvailableWidth(bodyWidth),
            "money" => new MoneyView().AvailableWidth(bodyWidth),
            "customers" or "suppliers" or "reports" or "account" or "more" =>
                new MoreView()
                    .AvailableWidth(bodyWidth)
                    .Section(moreSection)
                    .OnSectionChanged(s =>
                    {
                        setMoreSection(s);
                        if (isDesktop || isTablet) setActiveKey(s);
                    })
                    .ThemeMode(themeMode)
                    .OnThemeChanged(SetTheme),
            _ => new PulseView().AvailableWidth(bodyWidth).OnNavigate(Navigate)
        };

        var shellContent = isDesktop
            ? RenderDesktopLayout(brand, session, activeKey, Navigate, activeItem, ToggleTheme, RenderBody())
            : isTablet
                ? RenderTabletRailLayout(brand, session, activeKey, Navigate, activeItem, ToggleTheme, RenderBody())
                : RenderPhoneLayout(brand, activeKey, moreSection, Navigate, activeItem, ToggleTheme, RenderBody());

        return new Window
        {
            new ContentPage(brand.AppName)
            {
                shellContent
            }
            .BackgroundColor(BrandTheme.WindowBackground)
        }
        .Title($"{brand.AppName} · {brand.StoreName}")
        .Width(initialW)
        .Height(initialH)
        .OnSizeChanged((sender, _) =>
        {
            if (sender is Microsoft.Maui.Controls.Window win && win.Width > 0)
            {
                setWindowWidth(win.Width);
            }
        });
    }

    private static VisualNode RenderDesktopLayout(
        AppBrandConfig brand,
        SessionController session,
        string activeKey,
        Action<string> navigate,
        NavItem activeItem,
        Action toggleTheme,
        VisualNode body)
    {
        var groups = PrimaryTabs.Select(i => i.Group).Distinct().ToList();
        var user = session.CurrentSession;
        var roleLabel = user?.Roles.FirstOrDefault() ?? "Staff";

        return new Grid("*", "236,1,*")
        {
            // 236px Command Dock Sidebar
            new Border
            {
                new Grid("Auto,*,Auto", "*")
                {
                    // Brand header
                    new HStack(spacing: 11)
                    {
                        new Border
                        {
                            new Image("app_logo.png")
                                .Aspect(Aspect.AspectFill)
                                .WidthRequest(32)
                                .HeightRequest(32)
                        }
                        .StrokeShape(new RoundRectangle().CornerRadius(10))
                        .StrokeThickness(0)
                        .WidthRequest(36)
                        .HeightRequest(36)
                        .BackgroundColor(Color.FromArgb("#1E293B"))
                        .VCenter(),

                        new VStack(spacing: 1)
                        {
                            new Label(brand.AppName)
                                .TextColor(Colors.White)
                                .FontSize(15)
                                .FontAttributes(FontAttributes.Bold),
                            new Label("Store Command")
                                .TextColor(BrandTheme.SidebarMutedText)
                                .FontSize(11)
                        }
                        .VCenter()
                    }
                    .Padding(16, 20, 16, 14)
                    .GridRow(0),

                    // Nav groups
                    new ScrollView
                    {
                        new VStack(spacing: 4)
                        {
                            groups.Select(group =>
                                new VStack(spacing: 2)
                                {
                                    new Label(group)
                                        .TextColor(Color.FromArgb("#94A3B8"))
                                        .FontSize(10)
                                        .FontAttributes(FontAttributes.Bold)
                                        .Margin(12, 14, 12, 4),

                                    PrimaryTabs.Where(i => i.Group == group).Select(item =>
                                    {
                                        var selected = item.Key == activeKey;
                                        return new Border
                                        {
                                            new Grid("Auto", "3,*")
                                            {
                                                new BoxView()
                                                    .WidthRequest(3)
                                                    .CornerRadius(2)
                                                    .Color(selected ? BrandTheme.SidebarActiveIndicator : Colors.Transparent)
                                                    .Margin(0, 6)
                                                    .GridColumn(0),

                                                new HStack(spacing: 10)
                                                {
                                                    new Border
                                                    {
                                                        new Label(item.Code)
                                                            .TextColor(selected ? BrandTheme.PrimarySoftFg : Color.FromArgb("#94A3B8"))
                                                            .FontSize(9)
                                                            .FontAttributes(FontAttributes.Bold)
                                                            .HCenter()
                                                            .VCenter()
                                                    }
                                                    .WidthRequest(24)
                                                    .HeightRequest(24)
                                                    .StrokeThickness(0)
                                                    .StrokeShape(new RoundRectangle().CornerRadius(6))
                                                    .BackgroundColor(selected ? Color.FromArgb("#1E3A8A") : Color.FromArgb("#111B2E"))
                                                    .VCenter(),

                                                    new Label(item.Label)
                                                        .TextColor(selected ? Colors.White : Color.FromArgb("#CBD5E1"))
                                                        .FontSize(13)
                                                        .FontAttributes(selected ? FontAttributes.Bold : FontAttributes.None)
                                                        .LineBreakMode(LineBreakMode.TailTruncation)
                                                        .VCenter()
                                                }
                                                .Padding(10, 8)
                                                .GridColumn(1)
                                            }
                                        }
                                        .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                                        .StrokeThickness(0)
                                        .BackgroundColor(selected ? BrandTheme.SidebarActiveSurface : Colors.Transparent)
                                        .OnTapped(() => navigate(item.Key));
                                    })
                                })
                        }
                        .Padding(10, 0, 10, 12)
                    }
                    .GridRow(1),

                    // User Footer with single interior top hairline
                    new VStack(spacing: 0)
                    {
                        new BoxView()
                            .HeightRequest(1)
                            .Color(BrandTheme.SidebarBorder)
                            .HFill(),

                        new VStack(spacing: 10)
                        {
                            new HStack(spacing: 10)
                            {
                                new Avatar()
                                    .Name(user?.Username ?? "User")
                                    .Size(34)
                                    .ColorFromName(true)
                                    .VCenter(),
                                new VStack(spacing: 1)
                                {
                                    new Label(user?.Username ?? "Operator")
                                        .TextColor(Colors.White)
                                        .FontSize(12)
                                        .FontAttributes(FontAttributes.Bold)
                                        .LineBreakMode(LineBreakMode.TailTruncation),
                                    new PillView()
                                        .Text(roleLabel)
                                        .Type(PillType.Info)
                                        .FontSize(9)
                                }
                                .VCenter()
                            },
                            new Grid("Auto", "*,*")
                            {
                                new Button(BrandTheme.IsDark ? "Light" : "Dark", toggleTheme)
                                    .BackgroundColor(Color.FromArgb("#162032"))
                                    .TextColor(Colors.White)
                                    .FontSize(11)
                                    .CornerRadius(7)
                                    .HeightRequest(36)
                                    .MinimumWidthRequest(36)
                                    .GridColumn(0),
                                new Button("Sign Out", () => _ = session.LogoutAsync())
                                    .BackgroundColor(Color.FromArgb("#450A0A"))
                                    .TextColor(Color.FromArgb("#FCA5A5"))
                                    .FontSize(11)
                                    .CornerRadius(7)
                                    .HeightRequest(36)
                                    .GridColumn(1)
                            }
                            .ColumnSpacing(6)
                        }
                        .Padding(12)
                    }
                    .BackgroundColor(BrandTheme.SidebarBackground)
                    .GridRow(2)
                }
            }
            .BackgroundColor(BrandTheme.SidebarBackground)
            .StrokeThickness(0)
            .GridColumn(0),

            // Single 1px vertical hairline divider
            new BoxView()
                .WidthRequest(1)
                .Color(BrandTheme.SidebarBorder)
                .VFill()
                .GridColumn(1),

            // Main Area
            new Grid("Auto,1,*", "*")
            {
                new Grid("Auto", "*,Auto")
                {
                    new VStack(spacing: 1)
                    {
                        new Label(activeItem.Label)
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(18)
                            .FontAttributes(FontAttributes.Bold),
                        new Label(activeItem.Subtitle)
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(12)
                            .LineBreakMode(LineBreakMode.TailTruncation)
                    }
                    .VCenter()
                    .GridColumn(0),

                    new HStack(spacing: 8)
                    {
                        new PillView().Text(brand.Currency).Type(PillType.Info).FontSize(10).VCenter(),
                        new PillView().Text(OperatingSystem.IsSkia() ? "Skia GPU" : "Native").Type(PillType.Success).FontSize(10).VCenter()
                    }
                    .VCenter()
                    .GridColumn(1)
                }
                .Padding(24, 13)
                .BackgroundColor(BrandTheme.CardSurface)
                .GridRow(0),

                // Single 1px bottom hairline under top bar
                new BoxView()
                    .HeightRequest(1)
                    .Color(BrandTheme.CardBorder)
                    .HFill()
                    .GridRow(1),

                new ScrollView
                {
                    body
                }
                .BackgroundColor(BrandTheme.WindowBackground)
                .GridRow(2)
            }
            .GridColumn(2)
        };
    }

    private static VisualNode RenderTabletRailLayout(
        AppBrandConfig brand,
        SessionController session,
        string activeKey,
        Action<string> navigate,
        NavItem activeItem,
        Action toggleTheme,
        VisualNode body)
    {
        return new Grid("*", "84,1,*")
        {
            // 84px Icon Rail
            new Border
            {
                new Grid("Auto,*,Auto", "*")
                {
                    new Border
                    {
                        new Image("app_logo.png")
                            .Aspect(Aspect.AspectFill)
                            .WidthRequest(32)
                            .HeightRequest(32)
                    }
                    .StrokeShape(new RoundRectangle().CornerRadius(10))
                    .StrokeThickness(0)
                    .WidthRequest(40)
                    .HeightRequest(40)
                    .BackgroundColor(Color.FromArgb("#1E293B"))
                    .HCenter()
                    .Margin(0, 14, 0, 10)
                    .GridRow(0),

                    new ScrollView
                    {
                        new VStack(spacing: 6)
                        {
                            PrimaryTabs.Select(item =>
                            {
                                var selected = item.Key == activeKey;
                                return new Border
                                {
                                    new Grid("Auto", "3,*")
                                    {
                                        new BoxView()
                                            .WidthRequest(3)
                                            .CornerRadius(2)
                                            .Color(selected ? BrandTheme.SidebarActiveIndicator : Colors.Transparent)
                                            .Margin(0, 7)
                                            .GridColumn(0),

                                        new VStack(spacing: 3)
                                        {
                                            new Label(item.Code)
                                                .TextColor(selected ? Colors.White : Color.FromArgb("#CBD5E1"))
                                                .FontSize(12)
                                                .FontAttributes(FontAttributes.Bold)
                                                .HCenter(),
                                            new Label(item.ShortLabel)
                                                .TextColor(selected ? BrandTheme.PrimarySoftFg : Color.FromArgb("#94A3B8"))
                                                .FontSize(10)
                                                .MaxLines(1)
                                                .HCenter()
                                        }
                                        .Padding(2, 8)
                                        .GridColumn(1)
                                    }
                                }
                                .BackgroundColor(selected ? BrandTheme.SidebarActiveSurface : Colors.Transparent)
                                .StrokeThickness(0)
                                .StrokeShape(new RoundRectangle().CornerRadius(10))
                                .Margin(6, 0)
                                .MinimumHeightRequest(48)
                                .OnTapped(() => navigate(item.Key));
                            })
                        }
                    }
                    .GridRow(1),

                    new VStack(spacing: 6)
                    {
                        new BoxView()
                            .HeightRequest(1)
                            .Color(BrandTheme.SidebarBorder)
                            .HFill()
                            .Margin(0, 0, 0, 4),
                        new Button(BrandTheme.IsDark ? "Lt" : "Dk", toggleTheme)
                            .BackgroundColor(Color.FromArgb("#162032"))
                            .TextColor(Colors.White)
                            .FontSize(11)
                            .CornerRadius(8)
                            .HeightRequest(44)
                            .MinimumWidthRequest(44)
                            .Margin(12, 0),
                        new Button("Out", () => _ = session.LogoutAsync())
                            .BackgroundColor(Color.FromArgb("#450A0A"))
                            .TextColor(Color.FromArgb("#FCA5A5"))
                            .FontSize(11)
                            .CornerRadius(8)
                            .HeightRequest(44)
                            .MinimumWidthRequest(44)
                            .Margin(12, 0, 12, 12)
                    }
                    .GridRow(2)
                }
            }
            .BackgroundColor(BrandTheme.SidebarBackground)
            .StrokeThickness(0)
            .GridColumn(0),

            // Single 1px vertical hairline divider
            new BoxView()
                .WidthRequest(1)
                .Color(BrandTheme.SidebarBorder)
                .VFill()
                .GridColumn(1),

            new Grid("Auto,1,*", "*")
            {
                new Grid("Auto", "*,Auto")
                {
                    new Label(activeItem.Label)
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(17)
                        .FontAttributes(FontAttributes.Bold)
                        .VCenter()
                        .GridColumn(0),
                    new PillView().Text(brand.Currency).Type(PillType.Info).FontSize(10).VCenter().GridColumn(1)
                }
                .Padding(20, 13)
                .BackgroundColor(BrandTheme.CardSurface)
                .GridRow(0),

                new BoxView()
                    .HeightRequest(1)
                    .Color(BrandTheme.CardBorder)
                    .HFill()
                    .GridRow(1),

                new ScrollView
                {
                    body
                }
                .BackgroundColor(BrandTheme.WindowBackground)
                .GridRow(2)
            }
            .GridColumn(2)
        };
    }

    private static VisualNode RenderPhoneLayout(
        AppBrandConfig brand,
        string activeKey,
        string moreSection,
        Action<string> navigate,
        NavItem activeItem,
        Action toggleTheme,
        VisualNode body)
    {
        var activeTab = activeKey is "customers" or "suppliers" or "reports" or "account" or "more"
            ? "more"
            : activeKey;

        return new Grid("56,1,*,1,Auto", "*")
        {
            // Compact 56px Top Bar (no 4-sided border)
            new Grid("*", "Auto,*,Auto")
            {
                new Border
                {
                    new Image("app_logo.png")
                        .Aspect(Aspect.AspectFill)
                        .WidthRequest(28)
                        .HeightRequest(28)
                }
                .StrokeShape(new RoundRectangle().CornerRadius(8))
                .StrokeThickness(0)
                .WidthRequest(32)
                .HeightRequest(32)
                .BackgroundColor(BrandTheme.SidebarBackground)
                .VCenter()
                .GridColumn(0),

                new VStack(spacing: 0)
                {
                    new Label(activeItem.Label)
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(15)
                        .FontAttributes(FontAttributes.Bold)
                        .LineBreakMode(LineBreakMode.TailTruncation),
                    new Label(brand.AppName)
                        .TextColor(BrandTheme.TextMuted)
                        .FontSize(10)
                }
                .Margin(10, 0, 0, 0)
                .VCenter()
                .GridColumn(1),

                new Button(BrandTheme.IsDark ? "Light" : "Dark", toggleTheme)
                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(11)
                    .CornerRadius(10)
                    .Padding(12, 0)
                    .HeightRequest(44)
                    .MinimumWidthRequest(44)
                    .VCenter()
                    .GridColumn(2)
            }
            .Padding(14, 0)
            .BackgroundColor(BrandTheme.CardSurface)
            .GridRow(0),

            // Single 1px bottom hairline under top bar
            new BoxView()
                .HeightRequest(1)
                .Color(BrandTheme.CardBorder)
                .HFill()
                .GridRow(1),

            new ScrollView
            {
                body
            }
            .BackgroundColor(BrandTheme.WindowBackground)
            .GridRow(2),

            // Single 1px top hairline above bottom nav bar
            new BoxView()
                .HeightRequest(1)
                .Color(BrandTheme.CardBorder)
                .HFill()
                .GridRow(3),

            // 64px 5-tab Bottom Navigation Bar + comfortable bottom padding
            new Grid("64", "*,*,*,*,*")
            {
                PhoneTabs.Select((tab, idx) =>
                {
                    var selected = tab.Key == activeTab;
                    return new VStack(spacing: 4)
                    {
                        new Border
                        {
                            new Label(tab.Code)
                                .TextColor(selected ? BrandTheme.PrimarySoftFg : BrandTheme.TextMuted)
                                .FontSize(11)
                                .FontAttributes(selected ? FontAttributes.Bold : FontAttributes.None)
                                .MaxLines(1)
                                .HCenter()
                                .VCenter()
                        }
                        .WidthRequest(56)
                        .HeightRequest(30)
                        .StrokeThickness(0)
                        .StrokeShape(new RoundRectangle().CornerRadius(15))
                        .BackgroundColor(selected ? BrandTheme.PrimarySoft : Colors.Transparent)
                        .HCenter(),

                        new Label(tab.Label)
                            .TextColor(selected ? BrandTheme.PrimarySoftFg : BrandTheme.TextMuted)
                            .FontSize(11)
                            .FontAttributes(selected ? FontAttributes.Bold : FontAttributes.None)
                            .MaxLines(1)
                            .LineBreakMode(LineBreakMode.TailTruncation)
                            .HCenter()
                    }
                    .MinimumWidthRequest(44)
                    .MinimumHeightRequest(48)
                    .VCenter()
                    .GridColumn(idx)
                    .OnTapped(() =>
                    {
                        if (tab.Key == "more")
                        {
                            navigate(moreSection);
                            navigate("more");
                        }
                        else
                        {
                            navigate(tab.Key);
                        }
                    });
                })
            }
            .Padding(4, 4, 4, 10)
            .BackgroundColor(BrandTheme.CardSurface)
            .GridRow(4)
        };
    }
}
