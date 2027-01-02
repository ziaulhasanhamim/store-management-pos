using System.Runtime.InteropServices;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Components.Reports;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Dialogs;
using Shiny.Maui.Controls.Toast;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonGroupSelectionMode = Shiny.Maui.Controls.ButtonGroupSelectionMode;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed partial class MoreView : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] ConnectionStore _connection;
    [Inject] SessionController _session;
    [Inject] IAuthClient _authClient;
    [Inject] PosPreferences _posPrefs;
    [Inject] DeviceEssentials _essentials;
    [Inject] IDialogService? _dialogs;
    [Inject] IToaster? _toaster;

    private LayoutTier _tier = LayoutTier.Desktop;
    private string _section = "account";
    private string _themeMode = "dark";
    private Action<string>? _onSectionChanged;
    private Action<string>? _onNavigate;
    private Action<string>? _onThemeChanged;

    public MoreView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public MoreView Section(string section)
    {
        _section = section;
        return this;
    }

    public MoreView OnSectionChanged(Action<string> callback)
    {
        _onSectionChanged = callback;
        return this;
    }

    public MoreView OnNavigate(Action<string> callback)
    {
        _onNavigate = callback;
        return this;
    }

    public MoreView ThemeMode(string mode)
    {
        _themeMode = mode;
        return this;
    }

    public MoreView OnThemeChanged(Action<string> callback)
    {
        _onThemeChanged = callback;
        return this;
    }

    public override VisualNode Render()
    {

        var compact = _tier == LayoutTier.Phone;
        var pad = new Thickness(compact ? 14 : 20);

        var (currentPwd, setCurrentPwd) = UseState(string.Empty);
        var (newPwd, setNewPwd) = UseState(string.Empty);
        var (confirmPwd, setConfirmPwd) = UseState(string.Empty);
        var (savingPwd, setSavingPwd) = UseState(false);
        var (error, setError) = UseState<string?>(null);
        var (prefTick, setPrefTick) = UseState(0);

        var mountedRef = UseRef(true);

        UseEffect(() =>
        {
            mountedRef.Current = true;
            return () => mountedRef.Current = false;
        }, []);

        async Task HandleChangePasswordAsync()
        {
            if (savingPwd) return;
            if (string.IsNullOrEmpty(currentPwd) || string.IsNullOrEmpty(newPwd))
            {
                setError("Enter your current and new password.");
                return;
            }
            if (newPwd.Length < 6)
            {
                setError("New password must be at least 6 characters.");
                return;
            }
            if (!string.Equals(newPwd, confirmPwd, StringComparison.Ordinal))
            {
                setError("New passwords do not match.");
                return;
            }

            setSavingPwd(true); setError(null);
            var res = await ResultTaskExtensions.TryAsync(() => _session.ChangePasswordAsync(currentPwd, newPwd));
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError(res.UserMessage());
            }
            else
            {
                _essentials.HapticClick();
                setCurrentPwd(string.Empty);
                setNewPwd(string.Empty);
                setConfirmPwd(string.Empty);
                if (_toaster is not null) await _toaster.SuccessAsync("Password changed successfully.");
            }
            setSavingPwd(false);
        }

        async Task HandleSignOutAsync()
        {
            if (_dialogs is not null)
            {
                var ok = await _dialogs.Confirm("Sign out", "Sign out of this device and clear cached credentials?", "Sign out", "Cancel");
                if (!ok) return;
            }
            await _session.LogoutAsync();
        }

        var current = _session.CurrentSession;
        var canAdmin = current?.HasPermission("ManageUsers") == true;
        var canManageDrawer = current?.HasPermission("ManageDrawer") == true;
        var canRecordExpense = current?.HasPermission("RecordExpense") == true;
        var canReports = current?.HasPermission("ViewFinancialReports") == true;
        var canClearing = current?.HasPermission("ManagePaymentClearing") == true;
        var canDebtBanking = current?.HasPermission("ManageDebtAndBanking") == true;
        var canPayroll = current?.HasPermission("ManagePayroll") == true;
        var canParties = current?.HasPermission("MakeSales") == true
            || current?.HasPermission("ManageInventory") == true
            || current?.HasPermission("ManageParties") == true;

        if (_section == "menu")
        {
            return ScrollView(
                RenderQuickLaunchMenu(
                    canAdmin,
                    canManageDrawer || canReports,
                    canRecordExpense || canManageDrawer || canReports,
                    canDebtBanking,
                    canClearing,
                    canPayroll,
                    canReports,
                    canParties,
                    key =>
                    {
                        if (key is "receiving" or "stock" or "admin"
                            or "drawer" or "expenses" or "bank" or "clearing" or "payroll" or "finance_reports"
                            or "payments" or "lenders")
                        {
                            _onNavigate?.Invoke(key);
                        }
                        else
                        {
                            _onSectionChanged?.Invoke(key);
                        }
                    })
                .Padding(pad)
            );
        }

        var tabBar = HScrollView(
            UiHelpers.SegmentedTabs(
                [
                    ("menu", "All"),
                    ("account", "Account"),
                    ("customers", "Customers"),
                    ("suppliers", "Suppliers"),
                    ("reports", "Reports")
                ],
                _section,
                key => _onSectionChanged?.Invoke(key))
        );

        if (_section == "reports")
        {
            return Grid("Auto,*", "*",
                tabBar.GridRow(0),
                new ReportsHubView()
                    .Tier(_tier)
                    .GridRow(1)
            )
            .RowSpacing(12)
            .Padding(pad)
            .WithKey("more:reports");
        }

        if (_section == "customers")
        {
            return Grid("Auto,*", "*",
                tabBar.GridRow(0),
                new CustomersView()
                    .Tier(_tier)
                    .GridRow(1)
            )
            .RowSpacing(12)
            .Padding(pad)
            .WithKey("more:customers");
        }

        if (_section == "suppliers")
        {
            return Grid("Auto,*", "*",
                tabBar.GridRow(0),
                new SuppliersView()
                    .Tier(_tier)
                    .GridRow(1)
            )
            .RowSpacing(12)
            .Padding(pad)
            .WithKey("more:suppliers");
        }

        return ScrollView(
            VStack(16,
                tabBar,
                error is not null ? UiHelpers.ErrorBanner(error) : null,
                RenderAccount(_brand, _connection, _session, _posPrefs, () => setPrefTick(prefTick + 1), _themeMode, _onThemeChanged, HandleSignOutAsync,
                    currentPwd, setCurrentPwd, newPwd, setNewPwd, confirmPwd, setConfirmPwd, savingPwd, HandleChangePasswordAsync,
                    _essentials, _toaster, compact)
            )
            .Padding(pad)
        );
    }

    private static VStack RenderQuickLaunchMenu(
        bool canAdmin,
        bool canDrawer,
        bool canExpenses,
        bool canDebtBanking,
        bool canClearing,
        bool canPayroll,
        bool canFinanceReports,
        bool canParties,
        Action<string> onLaunch)
    {
        VisualNode Tile(string code, string title, string subtitle, Color accent, Action onTap) =>
            Border(
                Grid("Auto", "Auto,*,Auto",
                    Border(
                        Label(code)
                            .TextColor(BrandTheme.OnPrimary)
                            .FontSize(12)
                            .FontAttributes(FontAttributes.Bold)
                            .HCenter()
                            .VCenter()
                    )
                    .WidthRequest(40)
                    .HeightRequest(40)
                    .BackgroundColor(accent)
                    .StrokeThickness(0)
                    .StrokeShape(RoundRectangle().CornerRadius(10))
                    .VCenter()
                    .GridColumn(0),

                    VStack(2,
                        Label(title)
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(14)
                            .FontAttributes(FontAttributes.Bold),
                        Label(subtitle)
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(11)
                            .LineBreakMode(LineBreakMode.TailTruncation)
                    )
                    .Margin(12, 0, 0, 0)
                    .VCenter()
                    .GridColumn(1),

                    Label("›")
                        .TextColor(BrandTheme.TextMuted)
                        .FontSize(20)
                        .VCenter()
                        .GridColumn(2)
                )
                .Padding(14, 12)
            )
            .BackgroundColor(BrandTheme.CardSurface)
            .Stroke(BrandTheme.CardBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius))
            .OnTapped(onTap);

        var moneyTiles = new List<VisualNode>();
        if (canDrawer) moneyTiles.Add(Tile("CD", "Cash Drawer", "Live balances, counts, transfers & adjustments", BrandTheme.Primary, () => onLaunch("drawer")));
        if (canExpenses) moneyTiles.Add(Tile("EX", "Expenses", "Daily expense log, categories & batch entry", BrandTheme.Warning, () => onLaunch("expenses")));
        if (canDebtBanking) moneyTiles.Add(Tile("BK", "Bank", "Bank accounts, deposits & withdrawals", BrandTheme.Info, () => onLaunch("bank")));
        if (canClearing) moneyTiles.Add(Tile("CL", "Clearing / COD", "Card, wallet & courier settlements", BrandTheme.Success, () => onLaunch("clearing")));
        if (canPayroll) moneyTiles.Add(Tile("PR", "Payroll", "Staff salaries, advances & history", BrandTheme.TextSecondary, () => onLaunch("payroll")));
        if (canFinanceReports) moneyTiles.Add(Tile("FR", "Summary & Report", "Daily summary & monthly finance pack", BrandTheme.Primary, () => onLaunch("finance_reports")));

        return VStack(16,
            VStack(8,
                Label("OPERATIONS & INVENTORY")
                    .TextColor(BrandTheme.TextMuted)
                    .FontSize(10)
                    .FontAttributes(FontAttributes.Bold),
                Tile("RC", "Receiving & Purchases", "Receive stock, supplier returns, and receipts", BrandTheme.Primary, () => onLaunch("receiving")),
                Tile("ST", "Stock Ops", "Stock takes, damage & waste, adjustments, transfers", BrandTheme.Warning, () => onLaunch("stock"))
            ),
            moneyTiles.Count > 0
                ? VStack(8,
                    [
                        Label("MONEY")
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(10)
                            .FontAttributes(FontAttributes.Bold),
                        ..moneyTiles
                    ])
                : null,
            VStack(8,
                Label("PARTIES")
                    .TextColor(BrandTheme.TextMuted)
                    .FontSize(10)
                    .FontAttributes(FontAttributes.Bold),
                Tile("CU", "Customers", "Customer accounts, dues, and ledger statements", BrandTheme.Success, () => onLaunch("customers")),
                Tile("SP", "Suppliers", "Supplier payables, archives, and ledgers", BrandTheme.Info, () => onLaunch("suppliers")),
                canDebtBanking
                    ? Tile("LN", "Lenders", "Borrowings, repayments, and lender balances", BrandTheme.Warning, () => onLaunch("lenders"))
                    : null,
                canParties
                    ? Tile("PP", "Party Payments", "Collect dues & record supplier payouts", BrandTheme.Primary, () => onLaunch("payments"))
                    : null
            ),
            VStack(8,
                Label("INSIGHTS & SYSTEM")
                    .TextColor(BrandTheme.TextMuted)
                    .FontSize(10)
                    .FontAttributes(FontAttributes.Bold),
                Tile("RP", "Reports", "Sales, purchases, margin matrix, and stock loss", BrandTheme.Primary, () => onLaunch("reports")),
                canAdmin
                    ? Tile("AD", "Administration", "Users, store settings, calendar, audit & health", BrandTheme.Danger, () => onLaunch("admin"))
                    : null,
                Tile("AC", "Account & Settings", "Theme, password, server diagnostics, sign out", BrandTheme.TextSecondary, () => onLaunch("account"))
            )
        );
    }

    private static VisualNode RenderAccount(
        AppBrandConfig brand,
        ConnectionStore connection,
        SessionController session,
        PosPreferences posPrefs,
        Action onPrefsChanged,
        string themeMode,
        Action<string>? onThemeChanged,
        Func<Task> onSignOut,
        string currentPwd,
        Action<string> setCurrentPwd,
        string newPwd,
        Action<string> setNewPwd,
        string confirmPwd,
        Action<string> setConfirmPwd,
        bool savingPwd,
        Func<Task> onChangePassword,
        DeviceEssentials essentials,
        IToaster? toaster,
        bool compact)
    {
        var user = session.CurrentSession;
        var roleLabel = user?.Roles.FirstOrDefault() ?? "Staff";
        var diag = essentials.GetDiagnostics();

        var themeIndex = themeMode.ToLowerInvariant() switch
        {
            "light" => 1,
            "dark" => 2,
            _ => 0
        };

        return VStack(14,
            UiHelpers.Card(
                Grid(compact ? "Auto,Auto" : "Auto", compact ? "Auto,*" : "Auto,*,Auto",
                    new Avatar()
                        .Name(user?.Username ?? "User")
                        .Size(52)
                        .ColorFromName(true)
                        .VCenter()
                        .GridRow(0)
                        .GridColumn(0),

                    VStack(3,
                        Label(user?.Username ?? "Operator")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(17)
                            .FontAttributes(FontAttributes.Bold)
                            .LineBreakMode(LineBreakMode.TailTruncation),
                        HStack(8,
                            new PillView().Text(roleLabel).Type(PillType.Info).FontSize(10),
                            new PillView().Text(brand.Currency).Type(PillType.Success).FontSize(10)
                        )
                    )
                    .Margin(12, 0, 0, 0)
                    .VCenter()
                    .GridRow(0)
                    .GridColumn(1),

                    new ShinyButton()
                        .Text("Sign out")
                        .Type(ButtonType.Critical)
                        .Appearance(ButtonAppearance.Outlined)
                        .HeightRequest(44)
                        .Padding(16, 0)
                        .Margin(0, compact ? 12 : 0, 0, 0)
                        .VCenter()
                        .OnClicked(onSignOut)
                        .GridRow(compact ? 1 : 0)
                        .GridColumn(compact ? 0 : 2)
                        .GridColumnSpan(compact ? 2 : 1)
                ),
                padding: 18),

            UiHelpers.Card(
                VStack(12,
                    Label("Appearance")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(15)
                        .FontAttributes(FontAttributes.Bold),
                    new ButtonGroup(
                    [
                        new ShinyButton().Text("System").HeightRequest(38),
                        new ShinyButton().Text("Light").HeightRequest(38),
                        new ShinyButton().Text("Dark").HeightRequest(38)
                    ])
                    .SelectionMode(ButtonGroupSelectionMode.Single)
                    .SelectedIndex(themeIndex)
                    .OnSelectionChanged((_, e) =>
                    {
                        var next = e.SelectedIndex switch
                        {
                            1 => "light",
                            2 => "dark",
                            _ => "system"
                        };
                        onThemeChanged?.Invoke(next);
                    })
                ),
                padding: 18),

            UiHelpers.Card(
                VStack(12,
                    Label("POS Terminal Preferences")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(15)
                        .FontAttributes(FontAttributes.Bold),
                    Label("Choose between super-shop speed or a web-familiar checkout flow")
                        .TextColor(BrandTheme.TextMuted)
                        .FontSize(11),
                    new ButtonGroup(
                    [
                        new ShinyButton().Text("Super-Shop Express").HeightRequest(38).FontSize(12),
                        new ShinyButton().Text("Web-Style Standard").HeightRequest(38).FontSize(12)
                    ])
                    .SelectionMode(ButtonGroupSelectionMode.Single)
                    .SelectedIndex(posPrefs.PosMode == PosPreferences.ModeStandard ? 1 : 0)
                    .OnSelectionChanged((_, e) =>
                    {
                        var next = e.SelectedIndex == 1 ? PosPreferences.ModeStandard : PosPreferences.ModeExpress;
                        posPrefs.PosMode = next;
                        onPrefsChanged();
                        _ = toaster?.InfoAsync(next == PosPreferences.ModeStandard
                            ? "POS set to Web-Style Standard mode"
                            : "POS set to Super-Shop Express mode");
                    }),
                    new ButtonGroup(
                    [
                        new ShinyButton().Text("Full A4 Invoice").HeightRequest(36).FontSize(12),
                        new ShinyButton().Text("Thermal Receipt (80mm)").HeightRequest(36).FontSize(12)
                    ])
                    .SelectionMode(ButtonGroupSelectionMode.Single)
                    .SelectedIndex(posPrefs.DefaultBillFormat == PosPreferences.FormatThermal ? 1 : 0)
                    .OnSelectionChanged((_, e) =>
                    {
                        posPrefs.DefaultBillFormat = e.SelectedIndex == 1 ? PosPreferences.FormatThermal : PosPreferences.FormatA4;
                        onPrefsChanged();
                    }),
                    UiHelpers.Chip(
                        posPrefs.AutoOpenBillOnSale ? "☑ Auto-open bill preview after sale" : "☐ Auto-open bill preview after sale",
                        posPrefs.AutoOpenBillOnSale,
                        () =>
                        {
                            posPrefs.AutoOpenBillOnSale = !posPrefs.AutoOpenBillOnSale;
                            onPrefsChanged();
                        })
                ),
                padding: 18),

            UiHelpers.Card(
                VStack(10,
                    Label("Change Password")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(15)
                        .FontAttributes(FontAttributes.Bold),
                    new ShinyTextEntry()
                        .Placeholder("Current password")
                        .IsPassword(true)
                        .Text(currentPwd)
                        .OnTextChanged((_, e) => setCurrentPwd(e.NewTextValue ?? string.Empty))
                        .HeightRequest(42),
                    new ShinyTextEntry()
                        .Placeholder("New password (min 6 characters)")
                        .IsPassword(true)
                        .Text(newPwd)
                        .OnTextChanged((_, e) => setNewPwd(e.NewTextValue ?? string.Empty))
                        .HeightRequest(42),
                    new ShinyTextEntry()
                        .Placeholder("Confirm new password")
                        .IsPassword(true)
                        .Text(confirmPwd)
                        .OnTextChanged((_, e) => setConfirmPwd(e.NewTextValue ?? string.Empty))
                        .HeightRequest(42),
                    new ShinyButton()
                        .Text(savingPwd ? "Updating…" : "Update Password")
                        .Type(ButtonType.Primary)
                        .Appearance(ButtonAppearance.Filled)
                        .IsBusy(savingPwd)
                        .HeightRequest(42)
                        .OnClicked(onChangePassword)
                ),
                padding: 18),

            UiHelpers.Card(
                VStack(10,
                    Label("Environment & Diagnostics")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(15)
                        .FontAttributes(FontAttributes.Bold),
                    Label("Server endpoint is locked at build time for security.")
                        .TextColor(BrandTheme.TextSecondary)
                        .FontSize(12),
                    UiHelpers.InfoRow("Application", $"{brand.AppName} · {diag.AppVersion}"),
                    UiHelpers.InfoRow("Device", $"{diag.DeviceModel} ({diag.DeviceIdiom})"),
                    UiHelpers.InfoRow("Platform", diag.DevicePlatform),
                    UiHelpers.InfoRow("Live Network", diag.ConnectionSummary),
                    UiHelpers.InfoRow("Server URL", connection.ServerUrl),
                    UiHelpers.InfoRow("Skia Backend", OperatingSystem.IsSkia() ? "Active (GPU surface)" : "Inactive"),
                    UiHelpers.InfoRow("OS / Runtime", $"{RuntimeInformation.OSDescription} · {RuntimeInformation.FrameworkDescription}"),
                    UiHelpers.InfoRow("Shared Clients", $"{MauiProgram.SharedClientCount} registered"),

                    Grid("Auto", "*,*",
                        new ShinyButton()
                            .Text("Copy Server URL")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Tonal)
                            .HeightRequest(38)
                            .OnClicked(async () =>
                            {
                                var ok = await essentials.CopyTextAsync(connection.ServerUrl);
                                if (toaster is not null)
                                {
                                    await toaster.InfoAsync(ok ? "Server URL copied" : "Unable to copy URL");
                                }
                            })
                            .GridColumn(0),
                        new ShinyButton()
                            .Text("Open Web App")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(38)
                            .OnClicked(async () =>
                            {
                                var opened = await essentials.OpenUrlAsync(connection.ServerUri);
                                if (!opened && toaster is not null)
                                {
                                    await toaster.DangerAsync("Unable to open web app");
                                }
                            })
                            .GridColumn(1)
                    )
                    .ColumnSpacing(8)
                ),
                padding: 18)
        );
    }
}
