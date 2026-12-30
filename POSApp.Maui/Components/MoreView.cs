using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using MauiReactor;
using MauiReactor.Shapes;
using Microsoft.Extensions.DependencyInjection;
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
using DataGridAggregateType = Shiny.Maui.Controls.DataGrid.DataGridAggregateType;
using DataGridCellAlignment = Shiny.Maui.Controls.DataGrid.DataGridCellAlignment;
using DataGridCellStyle = Shiny.Maui.Controls.DataGrid.DataGridCellStyle;
using DataGridColumn = Shiny.Maui.Controls.DataGrid.DataGridColumn;
using DataGridFilterMode = Shiny.Maui.Controls.DataGrid.DataGridFilterMode;
using DataGridSelectionMode = Shiny.Maui.Controls.DataGrid.DataGridSelectionMode;
using DataGridSortMode = Shiny.Maui.Controls.DataGrid.DataGridSortMode;
using DataGridSummaryCell = Shiny.Maui.Controls.DataGrid.DataGridSummaryCell;
using DataGridSummaryRow = Shiny.Maui.Controls.DataGrid.DataGridSummaryRow;
using DataGridSummaryScope = Shiny.Maui.Controls.DataGrid.DataGridSummaryScope;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed class MoreView : HookComponent
{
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
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var connection = Component.Services.GetRequiredService<ConnectionStore>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var customerClient = Component.Services.GetRequiredService<ICustomerDirectoryClient>();
        var supplierClient = Component.Services.GetRequiredService<ISupplierDirectoryClient>();
        var salesClient = Component.Services.GetRequiredService<ISalesClient>();
        var receivingClient = Component.Services.GetRequiredService<IReceivingClient>();
        var authClient = Component.Services.GetRequiredService<IAuthClient>();
        var cache = Component.Services.GetRequiredService<AppDataCache>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var dialogs = Component.Services.GetService<IDialogService>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var compact = _tier == LayoutTier.Phone;
        var pad = new Thickness(compact ? 14 : 20);

        var (customers, setCustomers) = UseState<CustomerDirectory?>(cache.Get<CustomerDirectory>("more:customers"));
        var (selectedCustomer, setSelectedCustomer) = UseState<CustomerAccount?>(null);
        var (showAddCustomer, setShowAddCustomer) = UseState(false);
        var (newCustName, setNewCustName) = UseState(string.Empty);
        var (newCustPhone, setNewCustPhone) = UseState(string.Empty);
        var (newCustBalance, setNewCustBalance) = UseState("0");

        var (suppliers, setSuppliers) = UseState<PagedResult<SupplierRow>?>(cache.Get<PagedResult<SupplierRow>>("more:suppliers"));
        var (selectedSupplier, setSelectedSupplier) = UseState<SupplierDetail?>(null);
        var (showArchivedSuppliers, setShowArchivedSuppliers) = UseState(false);
        var (showAddSupplier, setShowAddSupplier) = UseState(false);
        var (newSuppName, setNewSuppName) = UseState(string.Empty);
        var (newSuppPhone, setNewSuppPhone) = UseState(string.Empty);
        var (newSuppBalance, setNewSuppBalance) = UseState("0");

        // Full Party Ledger state (shared for Customer / Supplier)
        var (ledgerParty, setLedgerParty) = UseState<(bool IsSupplier, int Id, string Name)?>(null);
        var (ledgerPeriod, setLedgerPeriod) = UseState("month");
        var (ledgerReport, setLedgerReport) = UseState<PartyLedgerReport?>(null);
        var (ledgerLoading, setLedgerLoading) = UseState(false);

        // Selected Sale Bill ID from Reports -> Sales
        var (viewingBillId, setViewingBillId) = UseState<int?>(null);

        var (currentPwd, setCurrentPwd) = UseState(string.Empty);
        var (newPwd, setNewPwd) = UseState(string.Empty);
        var (confirmPwd, setConfirmPwd) = UseState(string.Empty);
        var (savingPwd, setSavingPwd) = UseState(false);
        var (savingParty, setSavingParty) = UseState(false);

        var (loading, setLoading) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var custSearchRef = UseRef(string.Empty);
        var suppSearchRef = UseRef(string.Empty);
        var mountedRef = UseRef(true);
        var sectionCtsRef = UseRef<CancellationTokenSource?>(null);
        var detailCtsRef = UseRef<CancellationTokenSource?>(null);

        void SafeSet(Action update)
        {
            if (!mountedRef.Current) return;
            UiHelpers.OnMainThread(() =>
            {
                if (mountedRef.Current)
                {
                    update();
                }
            });
        }

        async Task LoadSectionAsync()
        {
            if (_section is "account" or "menu")
            {
                RequestCancellation.CancelSlot(sectionCtsRef);
                SafeSet(() => setLoading(false));
                return;
            }

            var cts = RequestCancellation.Replace(sectionCtsRef, out var ct);

            SafeSet(() =>
            {
                setLoading(true);
                setError(null);
            });
            try
            {
                switch (_section)
                {
                    case "customers":
                    {
                        var q = string.IsNullOrWhiteSpace(custSearchRef.Current) ? null : custSearchRef.Current.Trim();
                        var res = await customerClient.GetCustomersAsync(q, page: 1, pageSize: 50, ct: CancellationToken.None);
                        if (ct.IsCancellationRequested) return;
                        if (q is null) cache.Set("more:customers", res);
                        SafeSet(() => setCustomers(res));
                        break;
                    }
                    case "suppliers":
                    {
                        var q = string.IsNullOrWhiteSpace(suppSearchRef.Current) ? null : suppSearchRef.Current.Trim();
                        var res = await supplierClient.GetSuppliersAsync(q, archived: showArchivedSuppliers, page: 1, pageSize: 50, ct: CancellationToken.None);
                        if (ct.IsCancellationRequested) return;
                        if (q is null && !showArchivedSuppliers) cache.Set("more:suppliers", res);
                        SafeSet(() => setSuppliers(res));
                        break;
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (InventoryRequestException ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setError(ex.Message));
                }
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setError($"Unable to load {_section}. {ex.Message}"));
                }
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setLoading(false));
                }
                RequestCancellation.ReleaseOwned(sectionCtsRef, cts);
            }
        }

        async Task InspectCustomerAsync(int id)
        {
            var cts = RequestCancellation.Replace(detailCtsRef, out var ct);
            try
            {
                var detail = await customerClient.GetCustomerAsync(id, ct: CancellationToken.None);
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setSelectedCustomer(detail));
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setError(ex.Message));
                }
            }
            finally
            {
                RequestCancellation.ReleaseOwned(detailCtsRef, cts);
            }
        }

        async Task InspectSupplierAsync(int id)
        {
            var cts = RequestCancellation.Replace(detailCtsRef, out var ct);
            try
            {
                var detail = await supplierClient.GetSupplierAsync(id, ct: CancellationToken.None);
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setSelectedSupplier(detail));
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setError(ex.Message));
                }
            }
            finally
            {
                RequestCancellation.ReleaseOwned(detailCtsRef, cts);
            }
        }

        async Task LoadPartyLedgerAsync(bool isSupplier, int id, string name, string targetPeriod)
        {
            var cts = RequestCancellation.Replace(detailCtsRef, out var ct);

            SafeSet(() =>
            {
                setLedgerParty((isSupplier, id, name));
                setLedgerPeriod(targetPeriod);
                setLedgerLoading(true);
                setError(null);
            });
            try
            {
                var report = isSupplier
                    ? await supplierClient.GetLedgerAsync(id, period: targetPeriod, ct: CancellationToken.None)
                    : await customerClient.GetLedgerAsync(id, period: targetPeriod, ct: CancellationToken.None);
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setLedgerReport(report));
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setError($"Unable to load ledger. {ex.Message}"));
                }
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setLedgerLoading(false));
                }
                RequestCancellation.ReleaseOwned(detailCtsRef, cts);
            }
        }

        async Task SharePartyLedgerAsync(PartyLedgerReport report)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"{(report.IsSupplier ? "Supplier" : "Customer")} Ledger: {report.PartyName}");
            sb.AppendLine($"Period: {report.Start:MMM d, yyyy} – {report.End:MMM d, yyyy}");
            sb.AppendLine($"Opening: {UiHelpers.Money(report.OpeningBalance, currency)}");
            sb.AppendLine($"Total Debit: {UiHelpers.Money(report.TotalDebit, currency)}");
            sb.AppendLine($"Total Credit: {UiHelpers.Money(report.TotalCredit, currency)}");
            sb.AppendLine($"Closing: {UiHelpers.Money(report.ClosingBalance, currency)}");
            sb.AppendLine("--------------------------------");
            foreach (var row in report.Entries.Take(40))
            {
                sb.AppendLine($"{row.Date.ToLocalTime():MMM d} · {row.Subject} | Dr:{row.Debit?.ToString("N2") ?? "-"} Cr:{row.Credit?.ToString("N2") ?? "-"} Bal:{row.Balance:N2}");
            }
            var shared = await essentials.ShareTextAsync($"{report.PartyName} Ledger", sb.ToString().TrimEnd());
            if (toaster is not null)
            {
                await toaster.InfoAsync(shared ? "Ledger shared" : "Ledger copied to clipboard");
            }
        }

        async Task ToggleSupplierArchiveAsync(SupplierRow row)
        {
            var action = row.IsArchived ? "restore" : "archive";
            var label = row.IsArchived ? "Restore" : "Archive";
            if (dialogs is not null)
            {
                var ok = await dialogs.Confirm(
                    $"{label} Supplier",
                    $"{label} \"{row.Name}\"?",
                    label,
                    "Cancel");
                if (!ok) return;
            }
            SafeSet(() => setError(null));
            try
            {
                await supplierClient.SetArchiveAsync(row.Id, action);
                essentials.HapticLongPress();
                if (toaster is not null) await toaster.SuccessAsync($"{label}: {row.Name}");
                SafeSet(() => setSelectedSupplier(null));
                await LoadSectionAsync();
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Unable to {label.ToLowerInvariant()} supplier. {ex.Message}"));
            }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(sectionCtsRef);
                RequestCancellation.CancelSlot(detailCtsRef);
            };
        }, []);

        UseEffect(() =>
        {
            _ = LoadSectionAsync();
        }, [_section, showArchivedSuppliers]);

        async Task AddCustomerAsync()
        {
            if (savingParty) return;
            var name = newCustName.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                SafeSet(() => setError("Enter a customer name."));
                return;
            }
            if (!decimal.TryParse(newCustBalance, NumberStyles.Any, CultureInfo.InvariantCulture, out var opening))
            {
                opening = 0m;
            }

            SafeSet(() =>
            {
                setSavingParty(true);
                setError(null);
            });
            try
            {
                await salesClient.AddCustomerAsync(new CustomerInput(name, string.IsNullOrWhiteSpace(newCustPhone) ? null : newCustPhone.Trim(), opening));
                essentials.HapticClick();
                if (toaster is not null) await toaster.SuccessAsync($"Customer \"{name}\" added.");
                SafeSet(() =>
                {
                    setNewCustName(string.Empty);
                    setNewCustPhone(string.Empty);
                    setNewCustBalance("0");
                    setShowAddCustomer(false);
                });
                await LoadSectionAsync();
            }
            catch (Exception ex)
            {
                SafeSet(() => setError(ex.Message));
            }
            finally
            {
                SafeSet(() => setSavingParty(false));
            }
        }

        async Task AddSupplierAsync()
        {
            if (savingParty) return;
            var name = newSuppName.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                SafeSet(() => setError("Enter a supplier name."));
                return;
            }
            if (!decimal.TryParse(newSuppBalance, NumberStyles.Any, CultureInfo.InvariantCulture, out var opening))
            {
                opening = 0m;
            }

            SafeSet(() =>
            {
                setSavingParty(true);
                setError(null);
            });
            try
            {
                await receivingClient.AddSupplierAsync(new SupplierInput(name, string.IsNullOrWhiteSpace(newSuppPhone) ? null : newSuppPhone.Trim(), opening));
                essentials.HapticClick();
                if (toaster is not null) await toaster.SuccessAsync($"Supplier \"{name}\" added.");
                SafeSet(() =>
                {
                    setNewSuppName(string.Empty);
                    setNewSuppPhone(string.Empty);
                    setNewSuppBalance("0");
                    setShowAddSupplier(false);
                });
                await LoadSectionAsync();
            }
            catch (Exception ex)
            {
                SafeSet(() => setError(ex.Message));
            }
            finally
            {
                SafeSet(() => setSavingParty(false));
            }
        }

        async Task HandleChangePasswordAsync()
        {
            if (savingPwd) return;
            if (string.IsNullOrEmpty(currentPwd) || string.IsNullOrEmpty(newPwd))
            {
                SafeSet(() => setError("Enter your current and new password."));
                return;
            }
            if (newPwd.Length < 6)
            {
                SafeSet(() => setError("New password must be at least 6 characters."));
                return;
            }
            if (!string.Equals(newPwd, confirmPwd, StringComparison.Ordinal))
            {
                SafeSet(() => setError("New passwords do not match."));
                return;
            }

            SafeSet(() =>
            {
                setSavingPwd(true);
                setError(null);
            });
            try
            {
                await authClient.ChangePasswordAsync(new ChangePasswordRequest(currentPwd, newPwd));
                await session.ValidateSessionAsync();
                essentials.HapticClick();
                SafeSet(() =>
                {
                    setCurrentPwd(string.Empty);
                    setNewPwd(string.Empty);
                    setConfirmPwd(string.Empty);
                });
                if (toaster is not null) await toaster.SuccessAsync("Password changed successfully.");
            }
            catch (Exception ex)
            {
                SafeSet(() => setError(ex.Message));
            }
            finally
            {
                SafeSet(() => setSavingPwd(false));
            }
        }

        async Task HandleSignOutAsync()
        {
            if (dialogs is not null)
            {
                var ok = await dialogs.Confirm("Sign out", "Sign out of this device and clear cached credentials?", "Sign out", "Cancel");
                if (!ok) return;
            }
            await session.LogoutAsync();
        }

        var canAdmin = session.CurrentSession?.HasPermission("ManageUsers") == true;

        if (_section == "menu")
        {
            return ScrollView(
                RenderQuickLaunchMenu(canAdmin, compact, key =>
                {
                    if (key is "receiving" or "stock" or "admin")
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

        // Dedicated Reports Hub & per-report pages (never fetch eagerly on hub landing)
        if (_section == "reports")
        {
            return Grid("Auto,*", "*",
                tabBar.GridRow(0),
                new ReportsHubView()
                    .Tier(_tier)
                    .GridRow(1)
            )
            .RowSpacing(12)
            .Padding(pad);
        }

        // Non-scrolling bounded Grid shell for DataGrid sections (never inside an outer ScrollView!)
        if (_section is "customers" or "suppliers")
        {
            VisualNode headerWithTabs = error is not null
                ? VStack(10, tabBar, UiHelpers.ErrorBanner(error))
                : tabBar;

            VisualNode sectionBody;
            if (ledgerParty is { } lp && _section is "customers" or "suppliers")
            {
                sectionBody = RenderFullPartyLedger(
                    lp,
                    ledgerPeriod,
                    ledgerReport,
                    ledgerLoading,
                    currency,
                    compact,
                    onPeriodChanged: nextP => _ = LoadPartyLedgerAsync(lp.IsSupplier, lp.Id, lp.Name, nextP),
                    onShare: () => ledgerReport is not null ? SharePartyLedgerAsync(ledgerReport) : Task.CompletedTask,
                    onClose: () =>
                    {
                        setLedgerParty(null);
                        setLedgerReport(null);
                    });
            }
            else
            {
                sectionBody = _section switch
                {
                    "customers" => RenderCustomers(
                        customers, selectedCustomer, setSelectedCustomer, custSearchRef,
                        showAddCustomer, setShowAddCustomer, newCustName, setNewCustName, newCustPhone, setNewCustPhone, newCustBalance, setNewCustBalance, savingParty, AddCustomerAsync,
                        currency, loading, LoadSectionAsync, InspectCustomerAsync,
                        onOpenLedger: c => _ = LoadPartyLedgerAsync(false, c.Id, c.Name, ledgerPeriod),
                        essentials, toaster),
                    _ => RenderSuppliers(
                        suppliers, selectedSupplier, setSelectedSupplier, suppSearchRef,
                        showArchivedSuppliers, setShowArchivedSuppliers,
                        showAddSupplier, setShowAddSupplier, newSuppName, setNewSuppName, newSuppPhone, setNewSuppPhone, newSuppBalance, setNewSuppBalance, savingParty, AddSupplierAsync,
                        currency, loading, LoadSectionAsync, InspectSupplierAsync,
                        onOpenLedger: s => _ = LoadPartyLedgerAsync(true, s.Id, s.Name, ledgerPeriod),
                        onToggleArchive: s => _ = ToggleSupplierArchiveAsync(s),
                        essentials, toaster)
                };
            }

            return Grid("Auto,*", "*",
                headerWithTabs.GridRow(0),
                sectionBody.GridRow(1)
            )
            .RowSpacing(12)
            .Padding(pad);
        }

        // Scrollable layout for Account & Settings
        return ScrollView(
            VStack(16,
                tabBar,
                error is not null ? UiHelpers.ErrorBanner(error) : null,
                RenderAccount(brand, connection, session, _themeMode, _onThemeChanged, HandleSignOutAsync,
                    currentPwd, setCurrentPwd, newPwd, setNewPwd, confirmPwd, setConfirmPwd, savingPwd, HandleChangePasswordAsync,
                    essentials, toaster)
            )
            .Padding(pad)
        );
    }

    private static VStack RenderQuickLaunchMenu(bool canAdmin, bool compact, Action<string> onLaunch)
    {
        VisualNode Tile(string code, string title, string subtitle, Color accent, Action onTap) =>
            Border(
                Grid("Auto", "Auto,*,Auto",
                    Border(
                        Label(code)
                            .TextColor(Colors.White)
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

        return VStack(16,
            VStack(8,
                Label("OPERATIONS")
                    .TextColor(BrandTheme.TextMuted)
                    .FontSize(10)
                    .FontAttributes(FontAttributes.Bold),
                Tile("RC", "Receiving & Purchases", "Receive stock, supplier returns, and receipts", BrandTheme.Primary, () => onLaunch("receiving")),
                Tile("ST", "Stock Ops", "Stock takes, damage & waste, adjustments, transfers", BrandTheme.Warning, () => onLaunch("stock"))
            ),
            VStack(8,
                Label("PEOPLE & FINANCE")
                    .TextColor(BrandTheme.TextMuted)
                    .FontSize(10)
                    .FontAttributes(FontAttributes.Bold),
                Tile("CU", "Customers", "Customer accounts, dues, and ledger statements", BrandTheme.Success, () => onLaunch("customers")),
                Tile("SP", "Suppliers", "Supplier payables, archives, and ledgers", BrandTheme.Info, () => onLaunch("suppliers"))
            ),
            VStack(8,
                Label("INSIGHTS & SYSTEM")
                    .TextColor(BrandTheme.TextMuted)
                    .FontSize(10)
                    .FontAttributes(FontAttributes.Bold),
                Tile("RP", "Reports", "Sales, purchases, margin matrix, and stock loss", BrandTheme.Primary, () => onLaunch("reports")),
                canAdmin
                    ? Tile("AD", "Administration", "Users, store settings, calendar, audit & backups", BrandTheme.Danger, () => onLaunch("admin"))
                    : null,
                Tile("AC", "Account & Settings", "Theme, password, server diagnostics, sign out", BrandTheme.TextSecondary, () => onLaunch("account"))
            )
        );
    }

    private static VisualNode RenderAccount(
        AppBrandConfig brand,
        ConnectionStore connection,
        SessionController session,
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
        IToaster? toaster)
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
                Grid("Auto", "Auto,*,Auto",
                    new Avatar()
                        .Name(user?.Username ?? "User")
                        .Size(52)
                        .ColorFromName(true)
                        .VCenter()
                        .GridColumn(0),

                    VStack(3,
                        Label(user?.Username ?? "Operator")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(17)
                            .FontAttributes(FontAttributes.Bold),
                        HStack(8,
                            new PillView().Text(roleLabel).Type(PillType.Info).FontSize(10),
                            new PillView().Text(brand.Currency).Type(PillType.Success).FontSize(10)
                        )
                    )
                    .Margin(12, 0, 0, 0)
                    .VCenter()
                    .GridColumn(1),

                    new ShinyButton()
                        .Text("Sign out")
                        .Type(ButtonType.Critical)
                        .Appearance(ButtonAppearance.Outlined)
                        .HeightRequest(44)
                        .Padding(16, 0)
                        .VCenter()
                        .OnClicked(onSignOut)
                        .GridColumn(2)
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

    private static VisualNode RenderCustomers(
        CustomerDirectory? directory,
        CustomerAccount? selected,
        Action<CustomerAccount?> setSelected,
        Ref<string> searchRef,
        bool showAdd,
        Action<bool> setShowAdd,
        string newName,
        Action<string> setNewName,
        string newPhone,
        Action<string> setNewPhone,
        string newBalance,
        Action<string> setNewBalance,
        bool savingParty,
        Func<Task> onAddCustomer,
        string currency,
        bool loading,
        Func<Task> onSearch,
        Func<int, Task> onInspect,
        Action<CustomerRow> onOpenLedger,
        DeviceEssentials essentials,
        IToaster? toaster)
    {
        IReadOnlyList<DataGridColumn> BuildColumns() =>
        [
            new()
            {
                Title = "Customer",
                PropertyName = nameof(CustomerRow.Name),
                Width = new GridLength(2, GridUnitType.Star),
                ValueGetter = x => ((CustomerRow)x).Name
            },
            new()
            {
                Title = "Phone",
                PropertyName = nameof(CustomerRow.Phone),
                Width = new GridLength(1.2, GridUnitType.Star),
                NullText = "—",
                ValueGetter = x => ((CustomerRow)x).Phone
            },
            new()
            {
                Title = "Balance",
                PropertyName = nameof(CustomerRow.Balance),
                Width = new GridLength(1.1, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((CustomerRow)x).Balance,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                CellStyle = x => x is CustomerRow r
                    ? new DataGridCellStyle
                    {
                        TextColor = r.Balance > 0 ? BrandTheme.Danger : BrandTheme.Success,
                        FontAttributes = FontAttributes.Bold
                    }
                    : null
            }
        ];

        return Grid("Auto,Auto,Auto,Auto,Auto,*", "*",
            // Row 0: Header
            Grid("Auto", "*,Auto",
                Label("Customer Directory")
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(16)
                    .FontAttributes(FontAttributes.Bold)
                    .VCenter()
                    .GridColumn(0),
                new ShinyButton()
                    .Text(showAdd ? "Cancel" : "+ Add Customer")
                    .Type(ButtonType.Primary)
                    .Appearance(showAdd ? ButtonAppearance.Outlined : ButtonAppearance.Tonal)
                    .HeightRequest(34)
                    .OnClicked(() => setShowAdd(!showAdd))
                    .GridColumn(1)
            ).GridRow(0),

            // Row 1: Inline quick-create card
            showAdd
                ? UiHelpers.Card(
                    VStack(8,
                        Label("New Customer").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                        Grid("Auto", "*,*,*",
                            new ShinyTextEntry().Placeholder("Name *").Text(newName).OnTextChanged((_, e) => setNewName(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                            new ShinyTextEntry().Placeholder("Phone").Text(newPhone).OnTextChanged((_, e) => setNewPhone(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(1),
                            new ShinyTextEntry().Placeholder("Opening balance").Text(newBalance).OnTextChanged((_, e) => setNewBalance(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(2)
                        ).ColumnSpacing(8),
                        new ShinyButton()
                            .Text(savingParty ? "Saving…" : "Save Customer")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .IsBusy(savingParty)
                            .HeightRequest(38)
                            .OnClicked(onAddCustomer)
                            .HStart()
                    ),
                    padding: 12).GridRow(1)
                : BoxView().HeightRequest(0).GridRow(1),

            // Row 2: Search bar
            Grid("Auto", "*,Auto",
                new ShinyTextEntry()
                    .Placeholder("Search customer name or phone…")
                    .Text(searchRef.Current)
                    .OnTextChanged((_, e) => searchRef.Current = e.NewTextValue ?? string.Empty)
                    .HeightRequest(44)
                    .GridColumn(0),
                new ShinyButton()
                    .Text("Search")
                    .Type(ButtonType.Primary)
                    .Appearance(ButtonAppearance.Tonal)
                    .IsBusy(loading)
                    .HeightRequest(44)
                    .Margin(8, 0, 0, 0)
                    .OnClicked(onSearch)
                    .GridColumn(1)
            )
            .GridRow(2),

            // Row 3: Due / Credit KPIs
            directory is not null
                ? Grid("Auto", "*,*",
                    UiHelpers.KpiTile("Total Due", UiHelpers.ShortMoney(directory.Due, currency), "Receivable from customers", BrandTheme.Warning).GridColumn(0),
                    UiHelpers.KpiTile("Total Credit", UiHelpers.ShortMoney(directory.Credit, currency), $"{directory.Listing.Pagination.Total} accounts", BrandTheme.Success).GridColumn(1)
                )
                .ColumnSpacing(10)
                .GridRow(3)
                : null,

            // Row 4: Optional selected customer detail card
            selected is not null
                ? UiHelpers.Card(
                    VStack(10,
                        Grid("Auto", "*,Auto",
                            VStack(2,
                                Label(selected.Customer.Name).TextColor(BrandTheme.TextPrimary).FontSize(15).FontAttributes(FontAttributes.Bold),
                                Label($"{selected.Customer.Phone ?? "No phone"} · Balance {UiHelpers.Money(selected.Customer.Balance, currency)} · {selected.History.Count} entries")
                                    .TextColor(BrandTheme.TextSecondary)
                                    .FontSize(12)
                            ).GridColumn(0),
                            new ShinyButton()
                                .Text("Close")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(32)
                                .OnClicked(() => setSelected(null))
                                .GridColumn(1)
                        ),

                        HStack(8,
                            new ShinyButton()
                                .Text("Full Ledger")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .HeightRequest(34)
                                .OnClicked(() => onOpenLedger(selected.Customer)),
                            !string.IsNullOrWhiteSpace(selected.Customer.Phone)
                                ? new ShinyButton()
                                    .Text("Copy Phone")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(34)
                                    .OnClicked(async () =>
                                    {
                                        await essentials.CopyTextAsync(selected.Customer.Phone!);
                                        if (toaster is not null) await toaster.InfoAsync($"Copied {selected.Customer.Phone}");
                                    })
                                : null,
                            !string.IsNullOrWhiteSpace(selected.Customer.Phone)
                                ? new ShinyButton()
                                    .Text("Call")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .HeightRequest(34)
                                    .OnClicked(async () =>
                                    {
                                        if (!essentials.DialPhone(selected.Customer.Phone!))
                                        {
                                            await essentials.CopyTextAsync(selected.Customer.Phone!);
                                            if (toaster is not null) await toaster.InfoAsync("Dialer unavailable — phone copied");
                                        }
                                    })
                                : null
                        ),

                        selected.History.Count > 0
                            ? HScrollView(
                                HStack(8,
                                    selected.History.Take(6).Select(h =>
                                        Border(
                                            VStack(1,
                                                Label(h.Type).TextColor(BrandTheme.TextPrimary).FontSize(11).FontAttributes(FontAttributes.Bold),
                                                Label(UiHelpers.Money(h.Amount, currency))
                                                    .TextColor(h.Amount >= 0 ? BrandTheme.Warning : BrandTheme.Success)
                                                    .FontSize(11)
                                                    .FontAttributes(FontAttributes.Bold),
                                                Label(h.At.ToLocalTime().ToString("MMM d")).TextColor(BrandTheme.TextMuted).FontSize(10)
                                            )
                                            .Padding(10, 6)
                                        )
                                        .BackgroundColor(BrandTheme.CardElevated)
                                        .Stroke(BrandTheme.CardBorder)
                                        .StrokeThickness(1)
                                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                                )
                            )
                            : null
                    ),
                    padding: 14)
                    .GridRow(4)
                : null,

            // Row 5: DataGrid in '*'
            new ShinyDataGrid<CustomerRow>()
                .ItemsSource(directory?.Listing.Items ?? [])
                .Columns($"customers:{currency}:{BrandTheme.IsDark}", BuildColumns)
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Toolbar)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .IsLoading(loading)
                .EmptyText("No customers found")
                .OnItemSelected(row =>
                {
                    if (row is not null) _ = onInspect(row.Id);
                })
                .GridRow(5)
        )
        .RowSpacing(10);
    }

    private static VisualNode RenderSuppliers(
        PagedResult<SupplierRow>? suppliers,
        SupplierDetail? selected,
        Action<SupplierDetail?> setSelected,
        Ref<string> searchRef,
        bool showArchived,
        Action<bool> setShowArchived,
        bool showAdd,
        Action<bool> setShowAdd,
        string newName,
        Action<string> setNewName,
        string newPhone,
        Action<string> setNewPhone,
        string newBalance,
        Action<string> setNewBalance,
        bool savingParty,
        Func<Task> onAddSupplier,
        string currency,
        bool loading,
        Func<Task> onSearch,
        Func<int, Task> onInspect,
        Action<SupplierRow> onOpenLedger,
        Action<SupplierRow> onToggleArchive,
        DeviceEssentials essentials,
        IToaster? toaster)
    {
        IReadOnlyList<DataGridColumn> BuildColumns() =>
        [
            new()
            {
                Title = "Supplier",
                PropertyName = nameof(SupplierRow.Name),
                Width = new GridLength(1.9, GridUnitType.Star),
                ValueGetter = x => ((SupplierRow)x).Name
            },
            new()
            {
                Title = "Phone",
                PropertyName = nameof(SupplierRow.Phone),
                Width = new GridLength(1.1, GridUnitType.Star),
                NullText = "—",
                ValueGetter = x => ((SupplierRow)x).Phone
            },
            new()
            {
                Title = "Stock Value",
                PropertyName = nameof(SupplierRow.StockValue),
                Width = new GridLength(1.1, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((SupplierRow)x).StockValue,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
            },
            new()
            {
                Title = "Payable",
                PropertyName = nameof(SupplierRow.Balance),
                Width = new GridLength(1.1, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((SupplierRow)x).Balance,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                CellStyle = x => x is SupplierRow r
                    ? new DataGridCellStyle
                    {
                        TextColor = r.Balance > 0 ? BrandTheme.Warning : BrandTheme.Success,
                        FontAttributes = FontAttributes.Bold
                    }
                    : null
            }
        ];

        return Grid("Auto,Auto,Auto,Auto,*", "*",
            // Row 0: Header
            Grid("Auto", "*,Auto,Auto",
                Label("Supplier Directory")
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(16)
                    .FontAttributes(FontAttributes.Bold)
                    .VCenter()
                    .GridColumn(0),
                UiHelpers.Chip(showArchived ? "Showing Archived" : "Show Archived", showArchived, () =>
                {
                    setShowArchived(!showArchived);
                    setSelected(null);
                })
                .Margin(0, 0, 8, 0)
                .VCenter()
                .GridColumn(1),
                new ShinyButton()
                    .Text(showAdd ? "Cancel" : "+ Add Supplier")
                    .Type(ButtonType.Primary)
                    .Appearance(showAdd ? ButtonAppearance.Outlined : ButtonAppearance.Tonal)
                    .HeightRequest(34)
                    .OnClicked(() => setShowAdd(!showAdd))
                    .GridColumn(2)
            ).GridRow(0),

            // Row 1: Inline quick-create card
            showAdd
                ? UiHelpers.Card(
                    VStack(8,
                        Label("New Supplier").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                        Grid("Auto", "*,*,*",
                            new ShinyTextEntry().Placeholder("Name *").Text(newName).OnTextChanged((_, e) => setNewName(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                            new ShinyTextEntry().Placeholder("Phone").Text(newPhone).OnTextChanged((_, e) => setNewPhone(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(1),
                            new ShinyTextEntry().Placeholder("Opening due").Text(newBalance).OnTextChanged((_, e) => setNewBalance(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(2)
                        ).ColumnSpacing(8),
                        new ShinyButton()
                            .Text(savingParty ? "Saving…" : "Save Supplier")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .IsBusy(savingParty)
                            .HeightRequest(38)
                            .OnClicked(onAddSupplier)
                            .HStart()
                    ),
                    padding: 12).GridRow(1)
                : BoxView().HeightRequest(0).GridRow(1),

            // Row 2: Search bar
            Grid("Auto", "*,Auto",
                new ShinyTextEntry()
                    .Placeholder("Search supplier name or phone…")
                    .Text(searchRef.Current)
                    .OnTextChanged((_, e) => searchRef.Current = e.NewTextValue ?? string.Empty)
                    .HeightRequest(44)
                    .GridColumn(0),
                new ShinyButton()
                    .Text("Search")
                    .Type(ButtonType.Primary)
                    .Appearance(ButtonAppearance.Tonal)
                    .IsBusy(loading)
                    .HeightRequest(44)
                    .Margin(8, 0, 0, 0)
                    .OnClicked(onSearch)
                    .GridColumn(1)
            )
            .GridRow(2),

            // Row 3: Optional selected supplier detail card
            selected is not null
                ? UiHelpers.Card(
                    VStack(10,
                        Grid("Auto", "*,Auto",
                            VStack(2,
                                Label(selected.Supplier.Name).TextColor(BrandTheme.TextPrimary).FontSize(15).FontAttributes(FontAttributes.Bold),
                                Label($"{selected.Supplier.Phone ?? "No phone"} · Payable {UiHelpers.Money(selected.Supplier.Balance, currency)} · {selected.Entries.Count} entries")
                                    .TextColor(BrandTheme.TextSecondary)
                                    .FontSize(12)
                            ).GridColumn(0),
                            new ShinyButton()
                                .Text("Close")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(32)
                                .OnClicked(() => setSelected(null))
                                .GridColumn(1)
                        ),

                        HScrollView(
                            HStack(8,
                                new ShinyButton()
                                    .Text("Full Ledger")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Filled)
                                    .HeightRequest(34)
                                    .OnClicked(() => onOpenLedger(selected.Supplier)),
                                new ShinyButton()
                                    .Text(selected.Supplier.IsArchived ? "Restore" : "Archive")
                                    .Type(selected.Supplier.IsArchived ? ButtonType.Primary : ButtonType.Critical)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .HeightRequest(34)
                                    .OnClicked(() => onToggleArchive(selected.Supplier)),
                                !string.IsNullOrWhiteSpace(selected.Supplier.Phone)
                                    ? new ShinyButton()
                                        .Text("Copy Phone")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Tonal)
                                        .HeightRequest(34)
                                        .OnClicked(async () =>
                                        {
                                            await essentials.CopyTextAsync(selected.Supplier.Phone!);
                                            if (toaster is not null) await toaster.InfoAsync($"Copied {selected.Supplier.Phone}");
                                        })
                                    : null,
                                !string.IsNullOrWhiteSpace(selected.Supplier.Phone)
                                    ? new ShinyButton()
                                        .Text("Call")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Outlined)
                                        .HeightRequest(34)
                                        .OnClicked(async () =>
                                        {
                                            if (!essentials.DialPhone(selected.Supplier.Phone!))
                                            {
                                                await essentials.CopyTextAsync(selected.Supplier.Phone!);
                                                if (toaster is not null) await toaster.InfoAsync("Dialer unavailable — phone copied");
                                            }
                                        })
                                    : null
                            )
                        ),

                        selected.Entries.Count > 0
                            ? HScrollView(
                                HStack(8,
                                    selected.Entries.Take(6).Select(h =>
                                        Border(
                                            VStack(1,
                                                Label(h.Type).TextColor(BrandTheme.TextPrimary).FontSize(11).FontAttributes(FontAttributes.Bold),
                                                Label(UiHelpers.Money(h.Amount, currency))
                                                    .TextColor(h.Amount >= 0 ? BrandTheme.Danger : BrandTheme.Success)
                                                    .FontSize(11)
                                                    .FontAttributes(FontAttributes.Bold),
                                                Label(h.At.ToLocalTime().ToString("MMM d")).TextColor(BrandTheme.TextMuted).FontSize(10)
                                            )
                                            .Padding(10, 6)
                                        )
                                        .BackgroundColor(BrandTheme.CardElevated)
                                        .Stroke(BrandTheme.CardBorder)
                                        .StrokeThickness(1)
                                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                                )
                            )
                            : null
                    ),
                    padding: 14)
                    .GridRow(3)
                : null,

            // Row 4: DataGrid in '*'
            new ShinyDataGrid<SupplierRow>()
                .ItemsSource(suppliers?.Items ?? [])
                .Columns($"suppliers:{showArchived}:{currency}:{BrandTheme.IsDark}", BuildColumns)
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Toolbar)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .IsLoading(loading)
                .EmptyText("No suppliers found")
                .OnItemSelected(row =>
                {
                    if (row is not null) _ = onInspect(row.Id);
                })
                .GridRow(4)
        )
        .RowSpacing(10);
    }

    private static DataGridSummaryRow BuildSumRow(string labelColumn, params (string Column, string Format)[] sums)
    {
        var row = new DataGridSummaryRow { Scope = DataGridSummaryScope.Grid };
        row.Cells.Add(new DataGridSummaryCell
        {
            Column = labelColumn,
            Text = "Total",
            Bold = true
        });
        foreach (var (col, fmt) in sums)
        {
            row.Cells.Add(new DataGridSummaryCell
            {
                Column = col,
                Aggregate = DataGridAggregateType.Sum,
                StringFormat = fmt,
                Bold = true,
                Alignment = DataGridCellAlignment.End
            });
        }
        return row;
    }

    private static VisualNode RenderFullPartyLedger(
        (bool IsSupplier, int Id, string Name) party,
        string period,
        PartyLedgerReport? report,
        bool loading,
        string currency,
        bool compact,
        Action<string> onPeriodChanged,
        Func<Task> onShare,
        Action onClose)
    {
        IReadOnlyList<DataGridColumn> BuildCols()
        {
            var cols = new List<DataGridColumn>
            {
                new()
                {
                    Title = "Date",
                    PropertyName = nameof(PartyLedgerRow.Date),
                    Width = new GridLength(1.0, GridUnitType.Star),
                    ValueGetter = x => ((PartyLedgerRow)x).Date,
                    TextFormatter = v => v is DateTimeOffset dt ? dt.ToLocalTime().ToString("MMM d, yyyy") : "—"
                },
                new()
                {
                    Title = "Subject",
                    PropertyName = nameof(PartyLedgerRow.Subject),
                    Width = new GridLength(1.7, GridUnitType.Star),
                    ValueGetter = x => ((PartyLedgerRow)x).Subject
                }
            };
            if (!compact)
            {
                cols.Add(new()
                {
                    Title = "Ref",
                    PropertyName = nameof(PartyLedgerRow.Reference),
                    Width = new GridLength(0.95, GridUnitType.Star),
                    NullText = "—",
                    ValueGetter = x => ((PartyLedgerRow)x).Reference
                });
            }
            cols.Add(new()
            {
                Title = "Debit",
                PropertyName = nameof(PartyLedgerRow.Debit),
                Width = new GridLength(0.95, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                NullText = "—",
                ValueGetter = x => ((PartyLedgerRow)x).Debit,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
            });
            cols.Add(new()
            {
                Title = "Credit",
                PropertyName = nameof(PartyLedgerRow.Credit),
                Width = new GridLength(0.95, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                NullText = "—",
                ValueGetter = x => ((PartyLedgerRow)x).Credit,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
            });
            cols.Add(new()
            {
                Title = "Balance",
                PropertyName = nameof(PartyLedgerRow.Balance),
                Width = new GridLength(1.05, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((PartyLedgerRow)x).Balance,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                CellStyle = x => x is PartyLedgerRow r
                    ? new DataGridCellStyle
                    {
                        TextColor = r.Balance > 0 ? BrandTheme.Warning : BrandTheme.Success,
                        FontAttributes = FontAttributes.Bold
                    }
                    : null
            });
            return cols;
        }

        return Grid("Auto,Auto,Auto,*", "*",
            Grid("Auto", "*,Auto,Auto",
                VStack(2,
                    Label($"{(party.IsSupplier ? "Supplier" : "Customer")} Ledger · {party.Name}")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(compact ? 15 : 17)
                        .FontAttributes(FontAttributes.Bold),
                    report is not null
                        ? Label($"{report.Start:MMM d, yyyy} – {report.End:MMM d, yyyy} · {report.Entries.Count} entries")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(11)
                        : null
                ).GridColumn(0),
                new ShinyButton()
                    .Text("Share Ledger")
                    .Type(ButtonType.Primary)
                    .Appearance(ButtonAppearance.Tonal)
                    .IsEnabled(report is not null)
                    .HeightRequest(34)
                    .Margin(0, 0, 8, 0)
                    .OnClicked(onShare)
                    .GridColumn(1),
                new ShinyButton()
                    .Text("← Back")
                    .Type(ButtonType.Secondary)
                    .Appearance(ButtonAppearance.Outlined)
                    .HeightRequest(34)
                    .OnClicked(onClose)
                    .GridColumn(2)
            ).GridRow(0),

            HScrollView(
                HStack(6,
                    UiHelpers.Chip("This Month", period == "month", () => onPeriodChanged("month")),
                    UiHelpers.Chip("Last 30 Days", period == "30days", () => onPeriodChanged("30days")),
                    UiHelpers.Chip("Last Month", period == "lastmonth", () => onPeriodChanged("lastmonth")),
                    UiHelpers.Chip("All Time", period == "all", () => onPeriodChanged("all"))
                )
            ).GridRow(1),

            report is not null
                ? (compact
                    ? Grid("Auto,Auto", "*,*",
                        UiHelpers.KpiTile("Opening", UiHelpers.ShortMoney(report.OpeningBalance, currency), "Start balance", BrandTheme.Info, true).GridRow(0).GridColumn(0),
                        UiHelpers.KpiTile("Debit", UiHelpers.ShortMoney(report.TotalDebit, currency), "Charges", BrandTheme.Warning, true).GridRow(0).GridColumn(1),
                        UiHelpers.KpiTile("Credit", UiHelpers.ShortMoney(report.TotalCredit, currency), "Payments", BrandTheme.Success, true).GridRow(1).GridColumn(0),
                        UiHelpers.KpiTile("Closing", UiHelpers.ShortMoney(report.ClosingBalance, currency), "End balance", BrandTheme.Primary, true).GridRow(1).GridColumn(1)
                    ).RowSpacing(8).ColumnSpacing(8)
                    : Grid("Auto", "*,*,*,*",
                        UiHelpers.KpiTile("Opening", UiHelpers.ShortMoney(report.OpeningBalance, currency), "Start balance", BrandTheme.Info).GridColumn(0),
                        UiHelpers.KpiTile("Total Debit", UiHelpers.ShortMoney(report.TotalDebit, currency), "Invoices / charges", BrandTheme.Warning).GridColumn(1),
                        UiHelpers.KpiTile("Total Credit", UiHelpers.ShortMoney(report.TotalCredit, currency), "Payments / returns", BrandTheme.Success).GridColumn(2),
                        UiHelpers.KpiTile("Closing", UiHelpers.ShortMoney(report.ClosingBalance, currency), "End balance", BrandTheme.Primary).GridColumn(3)
                    ).ColumnSpacing(10))
                    .GridRow(2)
                : UiHelpers.EmptyState(loading ? "Loading ledger…" : "No ledger data", "Select a period to view full history.")
                    .GridRow(2),

            new ShinyDataGrid<PartyLedgerRow>()
                .ItemsSource(report?.Entries ?? [])
                .Columns($"ledger:{party.IsSupplier}:{party.Id}:{period}:{compact}:{currency}:{BrandTheme.IsDark}", BuildCols)
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Toolbar)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(compact)
                .IsLoading(loading)
                .EmptyText("No ledger entries in this period")
                .GridRow(3)
        ).RowSpacing(10);
    }

}
