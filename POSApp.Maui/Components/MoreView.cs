using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using MauiReactor;
using MauiReactor.Shapes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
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
        var reportsClient = Component.Services.GetRequiredService<IReportsClient>();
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

        var (reportKind, setReportKind) = UseState("sales");
        var (period, setPeriod) = UseState("month");
        var (salesReport, setSalesReport) = UseState<ReportPage?>(cache.Get<ReportPage>("more:report:sales"));
        var (purchaseReport, setPurchaseReport) = UseState<ReportPage?>(cache.Get<ReportPage>("more:report:purchases"));
        var (categoryReport, setCategoryReport) = UseState<CategoryPerformanceReportData?>(cache.Get<CategoryPerformanceReportData>("more:report:categories"));
        var (lossReport, setLossReport) = UseState<StockLossReportPage?>(cache.Get<StockLossReportPage>("more:report:loss"));
        var (purchaseItemsReport, setPurchaseItemsReport) = UseState<PurchaseItemsReport?>(cache.Get<PurchaseItemsReport>("more:report:purchase-items"));
        var (intelReport, setIntelReport) = UseState<StockIntelligenceReportData?>(cache.Get<StockIntelligenceReportData>("more:report:stock-intel"));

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
            if (_section == "account")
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
                        var res = await customerClient.GetCustomersAsync(q, page: 1, pageSize: 50, ct: ct);
                        if (ct.IsCancellationRequested) return;
                        if (q is null) cache.Set("more:customers", res);
                        SafeSet(() => setCustomers(res));
                        break;
                    }
                    case "suppliers":
                    {
                        var q = string.IsNullOrWhiteSpace(suppSearchRef.Current) ? null : suppSearchRef.Current.Trim();
                        var res = await supplierClient.GetSuppliersAsync(q, archived: showArchivedSuppliers, page: 1, pageSize: 50, ct: ct);
                        if (ct.IsCancellationRequested) return;
                        if (q is null && !showArchivedSuppliers) cache.Set("more:suppliers", res);
                        SafeSet(() => setSuppliers(res));
                        break;
                    }
                    case "reports":
                    {
                        var today = DateOnly.FromDateTime(DateTime.Today);
                        var start = period switch
                        {
                            "today" => today,
                            "week" => today.AddDays(-6),
                            _ => new DateOnly(today.Year, today.Month, 1)
                        };
                        if (reportKind == "purchases")
                        {
                            var res = await reportsClient.GetPurchasesReportAsync(period: period, start: start, end: today, page: 1, pageSize: 50, ct: ct);
                            if (ct.IsCancellationRequested) return;
                            cache.Set("more:report:purchases", res);
                            SafeSet(() => setPurchaseReport(res));
                        }
                        else if (reportKind == "categories")
                        {
                            var res = await reportsClient.GetCategoryPerformanceAsync(start, today, ct: ct);
                            if (ct.IsCancellationRequested) return;
                            cache.Set("more:report:categories", res);
                            SafeSet(() => setCategoryReport(res));
                        }
                        else if (reportKind == "loss")
                        {
                            var res = await reportsClient.GetStockLossReportAsync(period: period, start: start, end: today, page: 1, pageSize: 50, ct: ct);
                            if (ct.IsCancellationRequested) return;
                            cache.Set("more:report:loss", res);
                            SafeSet(() => setLossReport(res));
                        }
                        else if (reportKind == "purchase-items")
                        {
                            var res = await reportsClient.GetPurchaseItemsReportAsync(period: period, start: start, end: today, page: 1, pageSize: 50, ct: ct);
                            if (ct.IsCancellationRequested) return;
                            cache.Set("more:report:purchase-items", res);
                            SafeSet(() => setPurchaseItemsReport(res));
                        }
                        else if (reportKind == "stock-intel")
                        {
                            var res = await reportsClient.GetStockIntelligenceAsync(ct: ct);
                            if (ct.IsCancellationRequested) return;
                            cache.Set("more:report:stock-intel", res);
                            SafeSet(() => setIntelReport(res));
                        }
                        else
                        {
                            var res = await reportsClient.GetSalesReportAsync(period: period, start: start, end: today, page: 1, pageSize: 50, ct: ct);
                            if (ct.IsCancellationRequested) return;
                            cache.Set("more:report:sales", res);
                            SafeSet(() => setSalesReport(res));
                        }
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
                var detail = await customerClient.GetCustomerAsync(id, ct: ct);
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
                var detail = await supplierClient.GetSupplierAsync(id, ct: ct);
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
                    ? await supplierClient.GetLedgerAsync(id, period: targetPeriod, ct: ct)
                    : await customerClient.GetLedgerAsync(id, period: targetPeriod, ct: ct);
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

        async Task ShareCurrentReportAsync()
        {
            var sb = new StringBuilder();
            var title = $"{brand.StoreName} Report";

            switch (reportKind)
            {
                case "purchases" when purchaseReport is not null:
                    title = $"Purchases Report ({period})";
                    sb.AppendLine(title);
                    sb.AppendLine($"Range: {purchaseReport.Range.Start:MMM d} – {purchaseReport.Range.End:MMM d}");
                    sb.AppendLine($"Total: {UiHelpers.Money(purchaseReport.Total, currency)} ({purchaseReport.Count} receipts)");
                    sb.AppendLine($"Paid: {UiHelpers.Money(purchaseReport.Paid, currency)}");
                    break;
                case "categories" when categoryReport is not null:
                    title = $"Category Performance ({period})";
                    sb.AppendLine(title);
                    sb.AppendLine($"Revenue: {UiHelpers.Money(categoryReport.TotalRevenue, currency)}");
                    sb.AppendLine($"Gross Profit: {UiHelpers.Money(categoryReport.TotalProfit, currency)} ({categoryReport.OverallMarginPercent:0.#}% margin)");
                    foreach (var c in categoryReport.Categories.Take(10))
                    {
                        sb.AppendLine($"- {c.CategoryName}: {UiHelpers.Money(c.TotalRevenue, currency)} ({c.MarginPercent:0.#}%)");
                    }
                    break;
                case "loss" when lossReport is not null:
                    title = $"Stock Loss Report ({period})";
                    sb.AppendLine(title);
                    sb.AppendLine($"Total Loss: {UiHelpers.Money(lossReport.TotalFinancialLoss, currency)} ({lossReport.TotalQuantity:0.##} units)");
                    sb.AppendLine($"Events: {lossReport.Rows.Count}");
                    break;
                case "purchase-items" when purchaseItemsReport is not null:
                    title = $"Purchase Items Report ({period})";
                    sb.AppendLine(title);
                    sb.AppendLine($"Net Value: {UiHelpers.Money(purchaseItemsReport.TotalNetValue, currency)} ({purchaseItemsReport.TotalNetQuantity:0.##} net units)");
                    sb.AppendLine($"Receipts: {purchaseItemsReport.TotalReceipts} · Suppliers: {purchaseItemsReport.DistinctSuppliers}");
                    break;
                case "stock-intel" when intelReport is not null:
                    title = "Stock Intelligence";
                    sb.AppendLine(title);
                    sb.AppendLine($"Inventory Investment: {UiHelpers.Money(intelReport.TotalInventoryInvestment, currency)}");
                    sb.AppendLine($"Urgent Reorder SKUs: {intelReport.UrgentReorderSkuCount} ({UiHelpers.Money(intelReport.UrgentReorderValue, currency)})");
                    sb.AppendLine($"Dead Stock SKUs: {intelReport.DeadStockSkuCount} ({UiHelpers.Money(intelReport.TrappedDeadStockValue, currency)})");
                    break;
                case "sales" when salesReport is not null:
                    title = $"Sales Report ({period})";
                    sb.AppendLine(title);
                    sb.AppendLine($"Range: {salesReport.Range.Start:MMM d} – {salesReport.Range.End:MMM d}");
                    sb.AppendLine($"Total: {UiHelpers.Money(salesReport.Total, currency)} ({salesReport.Count} receipts)");
                    sb.AppendLine($"Paid: {UiHelpers.Money(salesReport.Paid, currency)}");
                    break;
                default:
                    if (toaster is not null) await toaster.InfoAsync("Load a report first to share it.");
                    return;
            }

            var shared = await essentials.ShareTextAsync(title, sb.ToString().TrimEnd());
            if (toaster is not null)
            {
                await toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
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
        }, [_section, reportKind, period, showArchivedSuppliers]);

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

        var tabBar = HScrollView(
            UiHelpers.SegmentedTabs(
                [
                    ("account", "Account"),
                    ("customers", "Customers"),
                    ("suppliers", "Suppliers"),
                    ("reports", "Reports")
                ],
                _section,
                key => _onSectionChanged?.Invoke(key))
        );

        // Non-scrolling bounded Grid shell for DataGrid sections (never inside an outer ScrollView!)
        if (_section is "customers" or "suppliers" or "reports")
        {
            VisualNode headerWithTabs = error is not null
                ? VStack(10, tabBar, UiHelpers.ErrorBanner(error))
                : tabBar;

            VisualNode sectionBody;
            if (_section == "reports" && viewingBillId.HasValue)
            {
                sectionBody = new SaleBillPanel()
                    .SaleId(viewingBillId.Value)
                    .Tier(_tier)
                    .OnClose(() => setViewingBillId(null))
                    .OnVoided(bill => { _ = LoadSectionAsync(); });
            }
            else if (ledgerParty is { } lp && _section is "customers" or "suppliers")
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
                    "suppliers" => RenderSuppliers(
                        suppliers, selectedSupplier, setSelectedSupplier, suppSearchRef,
                        showArchivedSuppliers, setShowArchivedSuppliers,
                        showAddSupplier, setShowAddSupplier, newSuppName, setNewSuppName, newSuppPhone, setNewSuppPhone, newSuppBalance, setNewSuppBalance, savingParty, AddSupplierAsync,
                        currency, loading, LoadSectionAsync, InspectSupplierAsync,
                        onOpenLedger: s => _ = LoadPartyLedgerAsync(true, s.Id, s.Name, ledgerPeriod),
                        onToggleArchive: s => _ = ToggleSupplierArchiveAsync(s),
                        essentials, toaster),
                    _ => RenderReports(reportKind, setReportKind, period, setPeriod, salesReport, purchaseReport, categoryReport, lossReport, purchaseItemsReport, intelReport, currency, loading, _tier, ShareCurrentReportAsync, onSelectSaleRow: id => setViewingBillId(id))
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
                    new TextEntry()
                        .Placeholder("Current password")
                        .IsPassword(true)
                        .Text(currentPwd)
                        .OnTextChanged((_, e) => setCurrentPwd(e.NewTextValue ?? string.Empty))
                        .HeightRequest(42),
                    new TextEntry()
                        .Placeholder("New password (min 6 characters)")
                        .IsPassword(true)
                        .Text(newPwd)
                        .OnTextChanged((_, e) => setNewPwd(e.NewTextValue ?? string.Empty))
                        .HeightRequest(42),
                    new TextEntry()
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
                            new TextEntry().Placeholder("Name *").Text(newName).OnTextChanged((_, e) => setNewName(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                            new TextEntry().Placeholder("Phone").Text(newPhone).OnTextChanged((_, e) => setNewPhone(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(1),
                            new TextEntry().Placeholder("Opening balance").Text(newBalance).OnTextChanged((_, e) => setNewBalance(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(2)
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
                new TextEntry()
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
                            new TextEntry().Placeholder("Name *").Text(newName).OnTextChanged((_, e) => setNewName(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                            new TextEntry().Placeholder("Phone").Text(newPhone).OnTextChanged((_, e) => setNewPhone(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(1),
                            new TextEntry().Placeholder("Opening due").Text(newBalance).OnTextChanged((_, e) => setNewBalance(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(2)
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
                new TextEntry()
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

    private static VisualNode RenderReports(
        string reportKind,
        Action<string> setReportKind,
        string period,
        Action<string> setPeriod,
        ReportPage? salesReport,
        ReportPage? purchaseReport,
        CategoryPerformanceReportData? categoryReport,
        StockLossReportPage? lossReport,
        PurchaseItemsReport? purchaseItemsReport,
        StockIntelligenceReportData? intelReport,
        string currency,
        bool loading,
        LayoutTier tier,
        Func<Task> onShareReport,
        Action<int> onSelectSaleRow)
    {
        var showDateOrLoc = tier != LayoutTier.Phone;
        var gridKey = $"reports:{reportKind}:{tier}:{currency}:{BrandTheme.IsDark}";
        string[] reportKeys = ["sales", "purchases", "categories", "loss", "purchase-items", "stock-intel"];
        var reportTabIndex = Math.Max(0, Array.IndexOf(reportKeys, reportKind));

        VisualNode kpiRow = reportKind switch
        {
            "purchases" => purchaseReport is not null
                ? Grid("Auto", "*,*",
                    UiHelpers.KpiTile("Purchases Total", UiHelpers.ShortMoney(purchaseReport.Total, currency), $"{purchaseReport.Count} receipts", BrandTheme.Primary).GridColumn(0),
                    UiHelpers.KpiTile("Paid", UiHelpers.ShortMoney(purchaseReport.Paid, currency), $"{purchaseReport.Range.Start:MMM d} – {purchaseReport.Range.End:MMM d}", BrandTheme.Success).GridColumn(1)
                ).ColumnSpacing(10)
                : UiHelpers.EmptyState(loading ? "Loading purchases…" : "No purchases data", "Select a date range to view totals."),
            "categories" => categoryReport is not null
                ? Grid("Auto", "*,*",
                    UiHelpers.KpiTile("Revenue", UiHelpers.ShortMoney(categoryReport.TotalRevenue, currency), $"{categoryReport.Categories.Count} categories", BrandTheme.Primary).GridColumn(0),
                    UiHelpers.KpiTile("Gross Profit", UiHelpers.ShortMoney(categoryReport.TotalProfit, currency), $"{categoryReport.OverallMarginPercent:0.#}% margin", BrandTheme.Success).GridColumn(1)
                ).ColumnSpacing(10)
                : UiHelpers.EmptyState(loading ? "Loading categories…" : "No category data", "Select a date range to view category performance."),
            "loss" => lossReport is not null
                ? Grid("Auto", "*,*",
                    UiHelpers.KpiTile("Total Loss", UiHelpers.ShortMoney(lossReport.TotalFinancialLoss, currency), $"{lossReport.TotalQuantity:0.##} units", BrandTheme.Danger).GridColumn(0),
                    UiHelpers.KpiTile("Reasons", lossReport.Reasons.Count.ToString(), $"{lossReport.Rows.Count} events", BrandTheme.Warning).GridColumn(1)
                ).ColumnSpacing(10)
                : UiHelpers.EmptyState(loading ? "Loading stock loss…" : "No stock loss data", "Write-offs and shrinkage will appear here."),
            "purchase-items" => purchaseItemsReport is not null
                ? Grid("Auto", "*,*",
                    UiHelpers.KpiTile("Net Purchased Value", UiHelpers.ShortMoney(purchaseItemsReport.TotalNetValue, currency), $"{purchaseItemsReport.TotalNetQuantity:0.##} net units", BrandTheme.Primary).GridColumn(0),
                    UiHelpers.KpiTile("Receipts & Suppliers", $"{purchaseItemsReport.TotalReceipts}", $"{purchaseItemsReport.DistinctSuppliers} distinct suppliers", BrandTheme.Info).GridColumn(1)
                ).ColumnSpacing(10)
                : UiHelpers.EmptyState(loading ? "Loading purchase items…" : "No purchase items data", "Item-level purchase aggregates will appear here."),
            "stock-intel" => intelReport is not null
                ? (tier == LayoutTier.Desktop
                    ? Grid("Auto", "*,*,*,*",
                        UiHelpers.KpiTile("Inventory Value", UiHelpers.ShortMoney(intelReport.TotalInventoryInvestment, currency), $"{intelReport.Items.Count} SKUs", BrandTheme.Primary).GridColumn(0),
                        UiHelpers.KpiTile("Urgent Reorder", UiHelpers.ShortMoney(intelReport.UrgentReorderValue, currency), $"{intelReport.UrgentReorderSkuCount} SKUs", BrandTheme.Danger).GridColumn(1),
                        UiHelpers.KpiTile("Dead Stock", UiHelpers.ShortMoney(intelReport.TrappedDeadStockValue, currency), $"{intelReport.DeadStockSkuCount} SKUs", BrandTheme.Warning).GridColumn(2),
                        UiHelpers.KpiTile("Top Performers", $"{intelReport.CapitalCompounderCount + intelReport.CashFlowAnchorCount}", $"{intelReport.CapitalCompounderCount} compounders", BrandTheme.Success).GridColumn(3)
                    ).ColumnSpacing(10)
                    : Grid("Auto,Auto", "*,*",
                        UiHelpers.KpiTile("Inventory Value", UiHelpers.ShortMoney(intelReport.TotalInventoryInvestment, currency), $"{intelReport.Items.Count} SKUs", BrandTheme.Primary, true).GridRow(0).GridColumn(0),
                        UiHelpers.KpiTile("Urgent Reorder", UiHelpers.ShortMoney(intelReport.UrgentReorderValue, currency), $"{intelReport.UrgentReorderSkuCount} SKUs", BrandTheme.Danger, true).GridRow(0).GridColumn(1),
                        UiHelpers.KpiTile("Dead Stock", UiHelpers.ShortMoney(intelReport.TrappedDeadStockValue, currency), $"{intelReport.DeadStockSkuCount} SKUs", BrandTheme.Warning, true).GridRow(1).GridColumn(0),
                        UiHelpers.KpiTile("Top Performers", $"{intelReport.CapitalCompounderCount + intelReport.CashFlowAnchorCount}", $"{intelReport.CashFlowAnchorCount} anchors", BrandTheme.Success, true).GridRow(1).GridColumn(1)
                    ).RowSpacing(8).ColumnSpacing(8))
                : UiHelpers.EmptyState(loading ? "Analyzing inventory…" : "No stock intelligence", "Reorder urgency and dead-stock metrics appear here."),
            _ => salesReport is not null
                ? Grid("Auto", "*,*",
                    UiHelpers.KpiTile("Sales Total", UiHelpers.ShortMoney(salesReport.Total, currency), $"{salesReport.Count} receipts", BrandTheme.Primary).GridColumn(0),
                    UiHelpers.KpiTile(salesReport.Profit.HasValue ? "Profit" : "Paid",
                        salesReport.Profit.HasValue ? UiHelpers.ShortMoney(salesReport.Profit.Value, currency) : UiHelpers.ShortMoney(salesReport.Paid, currency),
                        $"{salesReport.Range.Start:MMM d} – {salesReport.Range.End:MMM d}",
                        BrandTheme.Success).GridColumn(1)
                ).ColumnSpacing(10)
                : UiHelpers.EmptyState(loading ? "Loading sales…" : "No sales data", "Select a date range to view totals.")
        };

        VisualNode dataGridNode = reportKind switch
        {
            "purchases" => new ShinyDataGrid<ReportRow>()
                .ItemsSource(purchaseReport?.Rows ?? [])
                .Columns(gridKey, () => BuildReceiptColumns("Supplier", showDateOrLoc, currency))
                .SummaryRows(() => [BuildSumRow(nameof(ReportRow.Number), (nameof(ReportRow.Total), "N2"), (nameof(ReportRow.Paid), "N2"))])
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Toolbar)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(tier == LayoutTier.Phone)
                .IsLoading(loading)
                .EmptyText("No purchases in period"),

            "categories" => new ShinyDataGrid<CategoryPerformanceRow>()
                .ItemsSource(categoryReport?.Categories ?? [])
                .Columns(gridKey, () =>
                [
                    new()
                    {
                        Title = "Category",
                        PropertyName = nameof(CategoryPerformanceRow.CategoryName),
                        Width = new GridLength(2, GridUnitType.Star),
                        ValueGetter = x => ((CategoryPerformanceRow)x).CategoryName
                    },
                    new()
                    {
                        Title = "Sold",
                        PropertyName = nameof(CategoryPerformanceRow.UnitsSold),
                        Width = new GridLength(0.9, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((CategoryPerformanceRow)x).UnitsSold,
                        TextFormatter = v => v is decimal d ? $"{d:0.##}" : "—"
                    },
                    new()
                    {
                        Title = "Revenue",
                        PropertyName = nameof(CategoryPerformanceRow.TotalRevenue),
                        Width = new GridLength(1.2, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((CategoryPerformanceRow)x).TotalRevenue,
                        TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                    },
                    new()
                    {
                        Title = "Margin %",
                        PropertyName = nameof(CategoryPerformanceRow.MarginPercent),
                        Width = new GridLength(0.9, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((CategoryPerformanceRow)x).MarginPercent,
                        TextFormatter = v => v is decimal d ? $"{d:0.#}%" : "—",
                        CellStyle = x => x is CategoryPerformanceRow r
                            ? new DataGridCellStyle
                            {
                                TextColor = r.MarginPercent < 10 ? BrandTheme.Danger : r.MarginPercent >= 25 ? BrandTheme.Success : BrandTheme.Warning,
                                FontAttributes = FontAttributes.Bold
                            }
                            : null
                    }
                ])
                .SummaryRows(() => [BuildSumRow(nameof(CategoryPerformanceRow.CategoryName), (nameof(CategoryPerformanceRow.UnitsSold), "0.##"), (nameof(CategoryPerformanceRow.TotalRevenue), "N2"))])
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Toolbar)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(tier == LayoutTier.Phone)
                .IsLoading(loading)
                .EmptyText("No category data in period"),

            "loss" => new ShinyDataGrid<StockLossReportRow>()
                .ItemsSource(lossReport?.Rows ?? [])
                .Columns(gridKey, () =>
                {
                    var cols = new List<DataGridColumn>
                    {
                        new()
                        {
                            Title = "Product",
                            PropertyName = nameof(StockLossReportRow.ProductName),
                            Width = new GridLength(1.9, GridUnitType.Star),
                            ValueGetter = x => ((StockLossReportRow)x).ProductName
                        }
                    };
                    if (showDateOrLoc)
                    {
                        cols.Add(new()
                        {
                            Title = "Location",
                            PropertyName = nameof(StockLossReportRow.LocationName),
                            Width = new GridLength(1.1, GridUnitType.Star),
                            ValueGetter = x => ((StockLossReportRow)x).LocationName
                        });
                    }
                    cols.Add(new()
                    {
                        Title = "Reason",
                        PropertyName = nameof(StockLossReportRow.Reason),
                        Width = new GridLength(1.1, GridUnitType.Star),
                        ValueGetter = x => ((StockLossReportRow)x).Reason
                    });
                    cols.Add(new()
                    {
                        Title = "Qty",
                        PropertyName = nameof(StockLossReportRow.Quantity),
                        Width = new GridLength(0.8, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((StockLossReportRow)x).Quantity,
                        TextFormatter = v => v is decimal d ? $"{d:0.##}" : "—"
                    });
                    cols.Add(new()
                    {
                        Title = "Loss",
                        PropertyName = nameof(StockLossReportRow.TotalLoss),
                        Width = new GridLength(1.1, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((StockLossReportRow)x).TotalLoss,
                        TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                        CellStyle = _ => new DataGridCellStyle
                        {
                            TextColor = BrandTheme.Danger,
                            FontAttributes = FontAttributes.Bold
                        }
                    });
                    return cols;
                })
                .SummaryRows(() => [BuildSumRow(nameof(StockLossReportRow.ProductName), (nameof(StockLossReportRow.Quantity), "0.##"), (nameof(StockLossReportRow.TotalLoss), "N2"))])
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Toolbar)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(tier == LayoutTier.Phone)
                .IsLoading(loading)
                .EmptyText("Zero stock loss in period"),

            "purchase-items" => new ShinyDataGrid<PurchaseItemRow>()
                .ItemsSource(purchaseItemsReport?.Rows ?? [])
                .Columns(gridKey, () =>
                {
                    var cols = new List<DataGridColumn>
                    {
                        new()
                        {
                            Title = "Product",
                            PropertyName = nameof(PurchaseItemRow.Name),
                            Width = new GridLength(1.8, GridUnitType.Star),
                            ValueGetter = x => ((PurchaseItemRow)x).Name
                        }
                    };
                    if (showDateOrLoc)
                    {
                        cols.Add(new()
                        {
                            Title = "Suppliers",
                            PropertyName = nameof(PurchaseItemRow.SupplierSummary),
                            Width = new GridLength(1.2, GridUnitType.Star),
                            ValueGetter = x => ((PurchaseItemRow)x).SupplierSummary
                        });
                    }
                    cols.Add(new()
                    {
                        Title = "Net Qty",
                        PropertyName = nameof(PurchaseItemRow.NetQuantity),
                        Width = new GridLength(0.85, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((PurchaseItemRow)x).NetQuantity,
                        TextFormatter = v => v is decimal d ? $"{d:0.##}" : "—"
                    });
                    cols.Add(new()
                    {
                        Title = "Avg Cost",
                        PropertyName = nameof(PurchaseItemRow.AverageUnitCost),
                        Width = new GridLength(0.95, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((PurchaseItemRow)x).AverageUnitCost,
                        TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                    });
                    cols.Add(new()
                    {
                        Title = "Net Value",
                        PropertyName = nameof(PurchaseItemRow.NetValue),
                        Width = new GridLength(1.15, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((PurchaseItemRow)x).NetValue,
                        TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                    });
                    return cols;
                })
                .SummaryRows(() => [BuildSumRow(nameof(PurchaseItemRow.Name), (nameof(PurchaseItemRow.NetQuantity), "0.##"), (nameof(PurchaseItemRow.NetValue), "N2"))])
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Toolbar)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(tier == LayoutTier.Phone)
                .IsLoading(loading)
                .EmptyText("No purchase items in period"),

            "stock-intel" => new ShinyDataGrid<StockIntelligenceRow>()
                .ItemsSource(intelReport?.Items ?? [])
                .Columns(gridKey, () =>
                {
                    var cols = new List<DataGridColumn>
                    {
                        new()
                        {
                            Title = "Product",
                            PropertyName = nameof(StockIntelligenceRow.ProductName),
                            Width = new GridLength(1.7, GridUnitType.Star),
                            ValueGetter = x => ((StockIntelligenceRow)x).ProductName
                        },
                        new()
                        {
                            Title = "Urgency",
                            PropertyName = nameof(StockIntelligenceRow.ReorderUrgency),
                            Width = new GridLength(1.0, GridUnitType.Star),
                            ValueGetter = x => ((StockIntelligenceRow)x).ReorderUrgency.ToString(),
                            CellStyle = x => x is StockIntelligenceRow r
                                ? new DataGridCellStyle
                                {
                                    TextColor = r.ReorderUrgency switch
                                    {
                                        StockReorderUrgency.Critical => BrandTheme.Danger,
                                        StockReorderUrgency.OrderSoon => BrandTheme.Warning,
                                        StockReorderUrgency.Liquidate => BrandTheme.Danger,
                                        StockReorderUrgency.Healthy => BrandTheme.Success,
                                        StockReorderUrgency.Overstocked => BrandTheme.Info,
                                        _ => BrandTheme.TextSecondary
                                    },
                                    FontAttributes = FontAttributes.Bold
                                }
                                : null
                        },
                        new()
                        {
                            Title = "Cover",
                            PropertyName = nameof(StockIntelligenceRow.DaysOfSupply),
                            Width = new GridLength(0.75, GridUnitType.Star),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x => ((StockIntelligenceRow)x).DaysOfSupply,
                            TextFormatter = v => v is decimal d ? $"{d:0.#}d" : "—",
                            CellStyle = x => x is StockIntelligenceRow r
                                ? new DataGridCellStyle
                                {
                                    TextColor = r.DaysOfSupply <= r.LeadTimeDays ? BrandTheme.Danger : r.DaysOfSupply <= r.LeadTimeDays * 2 ? BrandTheme.Warning : BrandTheme.Success,
                                    FontAttributes = FontAttributes.Bold
                                }
                                : null
                        }
                    };
                    if (showDateOrLoc)
                    {
                        cols.Add(new()
                        {
                            Title = "Stock",
                            PropertyName = nameof(StockIntelligenceRow.CurrentStock),
                            Width = new GridLength(0.75, GridUnitType.Star),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x => ((StockIntelligenceRow)x).CurrentStock,
                            TextFormatter = v => v is decimal d ? $"{d:0.##}" : "—"
                        });
                        cols.Add(new()
                        {
                            Title = "Order Qty",
                            PropertyName = nameof(StockIntelligenceRow.RecommendedOrderQty),
                            Width = new GridLength(0.85, GridUnitType.Star),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x => ((StockIntelligenceRow)x).RecommendedOrderQty,
                            TextFormatter = v => v is decimal d ? $"{d:0.##}" : "—"
                        });
                    }
                    cols.Add(new()
                    {
                        Title = "Tied Up",
                        PropertyName = nameof(StockIntelligenceRow.TiedUpCapital),
                        Width = new GridLength(1.05, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((StockIntelligenceRow)x).TiedUpCapital,
                        TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                    });
                    return cols;
                })
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Toolbar)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(tier == LayoutTier.Phone)
                .IsLoading(loading)
                .EmptyText("No stock intelligence items"),

            _ => new ShinyDataGrid<ReportRow>()
                .ItemsSource(salesReport?.Rows ?? [])
                .Columns(gridKey, () => BuildReceiptColumns("Customer", showDateOrLoc, currency))
                .SummaryRows(() => [BuildSumRow(nameof(ReportRow.Number), (nameof(ReportRow.Total), "N2"), (nameof(ReportRow.Paid), "N2"))])
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Toolbar)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(tier == LayoutTier.Phone)
                .IsLoading(loading)
                .EmptyText("No sales in period")
                .OnItemSelected(row =>
                {
                    if (row is not null) onSelectSaleRow(row.Id);
                })
        };

        return Grid("Auto,Auto,Auto,*", "*",
            // Row 0: Header with period chips + Share Report
            Grid("Auto", "*,Auto",
                HScrollView(
                    HStack(8,
                        UiHelpers.Chip("Today", period == "today", () => setPeriod("today")),
                        UiHelpers.Chip("7 Days", period == "week", () => setPeriod("week")),
                        UiHelpers.Chip("This Month", period == "month", () => setPeriod("month"))
                    )
                )
                .VCenter()
                .GridColumn(0),

                new ShinyButton()
                    .Text("Share Report")
                    .Type(ButtonType.Secondary)
                    .Appearance(ButtonAppearance.Tonal)
                    .HeightRequest(36)
                    .Margin(8, 0, 0, 0)
                    .OnClicked(onShareReport)
                    .GridColumn(1)
            )
            .GridRow(0),

            // Row 1: Report type switcher (6 tabs in HScrollView + ButtonGroup)
            HScrollView(
                new ButtonGroup(
                [
                    new ShinyButton().Text("Sales").HeightRequest(34),
                    new ShinyButton().Text("Purchases").HeightRequest(34),
                    new ShinyButton().Text("Categories").HeightRequest(34),
                    new ShinyButton().Text("Stock Loss").HeightRequest(34),
                    new ShinyButton().Text("Purchase Items").HeightRequest(34),
                    new ShinyButton().Text("Stock Intelligence").HeightRequest(34)
                ])
                .SelectionMode(ButtonGroupSelectionMode.Single)
                .SelectedIndex(reportTabIndex)
                .OnSelectionChanged((_, e) =>
                {
                    if (e.SelectedIndex >= 0 && e.SelectedIndex < reportKeys.Length)
                    {
                        var next = reportKeys[e.SelectedIndex];
                        if (next != reportKind) setReportKind(next);
                    }
                })
            )
            .GridRow(1),

            // Row 2: Top 2 KPI cards
            kpiRow.GridRow(2),

            // Row 3: DataGrid in '*'
            dataGridNode.GridRow(3)
        )
        .RowSpacing(10);
    }

    private static IReadOnlyList<DataGridColumn> BuildReceiptColumns(string partyTitle, bool showDate, string currency)
    {
        var cols = new List<DataGridColumn>
        {
            new()
            {
                Title = "Receipt #",
                PropertyName = nameof(ReportRow.Number),
                Width = new GridLength(1.2, GridUnitType.Star),
                ValueGetter = x => ((ReportRow)x).Number
            },
            new()
            {
                Title = partyTitle,
                PropertyName = nameof(ReportRow.Party),
                Width = new GridLength(1.6, GridUnitType.Star),
                ValueGetter = x => ((ReportRow)x).Party
            }
        };

        if (showDate)
        {
            cols.Add(new()
            {
                Title = "Date",
                PropertyName = nameof(ReportRow.At),
                Width = new GridLength(1.2, GridUnitType.Star),
                ValueGetter = x => ((ReportRow)x).At,
                TextFormatter = v => v is DateTimeOffset dt ? dt.ToLocalTime().ToString("MMM d, HH:mm") : "—"
            });
        }

        cols.Add(new()
        {
            Title = "Total",
            PropertyName = nameof(ReportRow.Total),
            Width = new GridLength(1.1, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((ReportRow)x).Total,
            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
        });

        cols.Add(new()
        {
            Title = "Paid",
            PropertyName = nameof(ReportRow.Paid),
            Width = new GridLength(1.1, GridUnitType.Star),
            Alignment = DataGridCellAlignment.End,
            ValueGetter = x => ((ReportRow)x).Paid,
            TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
        });

        return cols;
    }
}
