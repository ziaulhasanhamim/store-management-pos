using System.Runtime.InteropServices;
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
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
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
        var reportsClient = Component.Services.GetRequiredService<IReportsClient>();
        var cache = Component.Services.GetRequiredService<AppDataCache>();
        var dialogs = Component.Services.GetService<IDialogService>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var compact = _tier == LayoutTier.Phone;

        var (customers, setCustomers) = UseState<CustomerDirectory?>(cache.Get<CustomerDirectory>("more:customers"));
        var (selectedCustomer, setSelectedCustomer) = UseState<CustomerAccount?>(null);

        var (suppliers, setSuppliers) = UseState<PagedResult<SupplierRow>?>(cache.Get<PagedResult<SupplierRow>>("more:suppliers"));
        var (selectedSupplier, setSelectedSupplier) = UseState<SupplierDetail?>(null);

        var (reportKind, setReportKind) = UseState("sales");
        var (period, setPeriod) = UseState("month");
        var (salesReport, setSalesReport) = UseState<ReportPage?>(cache.Get<ReportPage>("more:report:sales"));
        var (purchaseReport, setPurchaseReport) = UseState<ReportPage?>(cache.Get<ReportPage>("more:report:purchases"));
        var (categoryReport, setCategoryReport) = UseState<CategoryPerformanceReportData?>(cache.Get<CategoryPerformanceReportData>("more:report:categories"));
        var (lossReport, setLossReport) = UseState<StockLossReportPage?>(cache.Get<StockLossReportPage>("more:report:loss"));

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

        void CancelAndDispose(Ref<CancellationTokenSource?> refBox)
        {
            var prev = refBox.Current;
            refBox.Current = null;
            if (prev is not null)
            {
                prev.Cancel();
                prev.Dispose();
            }
        }

        async Task LoadSectionAsync()
        {
            CancelAndDispose(sectionCtsRef);
            if (_section == "account")
            {
                SafeSet(() => setLoading(false));
                return;
            }

            var cts = new CancellationTokenSource();
            sectionCtsRef.Current = cts;
            var ct = cts.Token;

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
                        var res = await customerClient.GetCustomersAsync(q, page: 1, pageSize: 25, ct: ct);
                        if (ct.IsCancellationRequested) return;
                        if (q is null) cache.Set("more:customers", res);
                        SafeSet(() => setCustomers(res));
                        break;
                    }
                    case "suppliers":
                    {
                        var q = string.IsNullOrWhiteSpace(suppSearchRef.Current) ? null : suppSearchRef.Current.Trim();
                        var res = await supplierClient.GetSuppliersAsync(q, page: 1, pageSize: 25, ct: ct);
                        if (ct.IsCancellationRequested) return;
                        if (q is null) cache.Set("more:suppliers", res);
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
                            var res = await reportsClient.GetPurchasesReportAsync(period: period, start: start, end: today, page: 1, pageSize: 20, ct: ct);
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
                            var res = await reportsClient.GetStockLossReportAsync(period: period, start: start, end: today, page: 1, pageSize: 20, ct: ct);
                            if (ct.IsCancellationRequested) return;
                            cache.Set("more:report:loss", res);
                            SafeSet(() => setLossReport(res));
                        }
                        else
                        {
                            var res = await reportsClient.GetSalesReportAsync(period: period, start: start, end: today, page: 1, pageSize: 20, ct: ct);
                            if (ct.IsCancellationRequested) return;
                            cache.Set("more:report:sales", res);
                            SafeSet(() => setSalesReport(res));
                        }
                        break;
                    }
                }
            }
            catch (OperationCanceledException) { }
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
            }
        }

        async Task InspectCustomerAsync(int id)
        {
            CancelAndDispose(detailCtsRef);
            var cts = new CancellationTokenSource();
            detailCtsRef.Current = cts;
            try
            {
                var detail = await customerClient.GetCustomerAsync(id, ct: cts.Token);
                if (!cts.Token.IsCancellationRequested)
                {
                    SafeSet(() => setSelectedCustomer(detail));
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!cts.Token.IsCancellationRequested)
                {
                    SafeSet(() => setError(ex.Message));
                }
            }
        }

        async Task InspectSupplierAsync(int id)
        {
            CancelAndDispose(detailCtsRef);
            var cts = new CancellationTokenSource();
            detailCtsRef.Current = cts;
            try
            {
                var detail = await supplierClient.GetSupplierAsync(id, ct: cts.Token);
                if (!cts.Token.IsCancellationRequested)
                {
                    SafeSet(() => setSelectedSupplier(detail));
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!cts.Token.IsCancellationRequested)
                {
                    SafeSet(() => setError(ex.Message));
                }
            }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            return () =>
            {
                mountedRef.Current = false;
                CancelAndDispose(sectionCtsRef);
                CancelAndDispose(detailCtsRef);
            };
        }, []);

        UseEffect(() =>
        {
            _ = LoadSectionAsync();
        }, [_section, reportKind, period]);

        async Task HandleSignOutAsync()
        {
            if (dialogs is not null)
            {
                var ok = await dialogs.Confirm("Sign Out", "Are you sure you want to sign out from this device?", "Sign Out", "Cancel");
                if (!ok) return;
            }
            await session.LogoutAsync();
        }

        return new ScrollView
        {
            new VStack(spacing: 16)
            {
                new ScrollView
                {
                    UiHelpers.SegmentedTabs(
                        [
                            ("account", "Account"),
                            ("customers", "Customers"),
                            ("suppliers", "Suppliers"),
                            ("reports", "Reports")
                        ],
                        _section,
                        key => _onSectionChanged?.Invoke(key))
                }
                .Orientation(ScrollOrientation.Horizontal),

                error is not null ? UiHelpers.ErrorBanner(error) : null,

                _section switch
                {
                    "customers" => RenderCustomers(customers, selectedCustomer, setSelectedCustomer, custSearchRef, currency, loading, LoadSectionAsync, InspectCustomerAsync),
                    "suppliers" => RenderSuppliers(suppliers, selectedSupplier, setSelectedSupplier, suppSearchRef, currency, loading, LoadSectionAsync, InspectSupplierAsync),
                    "reports" => RenderReports(reportKind, setReportKind, period, setPeriod, salesReport, purchaseReport, categoryReport, lossReport, currency, loading),
                    _ => RenderAccount(brand, connection, session, _themeMode, _onThemeChanged, HandleSignOutAsync)
                }
            }
            .Padding(compact ? 14 : 20)
        };
    }

    private static VisualNode RenderAccount(
        AppBrandConfig brand,
        ConnectionStore connection,
        SessionController session,
        string themeMode,
        Action<string>? onThemeChanged,
        Func<Task> onSignOut)
    {
        var user = session.CurrentSession;
        var roleLabel = user?.Roles.FirstOrDefault() ?? "Staff";

        VisualNode ThemeButton(string mode, string label)
        {
            var active = string.Equals(themeMode, mode, StringComparison.OrdinalIgnoreCase);
            return new ShinyButton()
                .Text(label)
                .Type(active ? ButtonType.Primary : ButtonType.Secondary)
                .Appearance(active ? ButtonAppearance.Filled : ButtonAppearance.Outlined)
                .HeightRequest(38)
                .OnClicked(() => onThemeChanged?.Invoke(mode));
        }

        return new VStack(spacing: 14)
        {
            UiHelpers.Card(
                new Grid("Auto", "Auto,*,Auto")
                {
                    new Avatar()
                        .Name(user?.Username ?? "User")
                        .Size(52)
                        .ColorFromName(true)
                        .VCenter()
                        .GridColumn(0),

                    new VStack(spacing: 3)
                    {
                        new Label(user?.Username ?? "Operator")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(17)
                            .FontAttributes(FontAttributes.Bold),
                        new HStack(spacing: 8)
                        {
                            new PillView().Text(roleLabel).Type(PillType.Info).FontSize(10),
                            new PillView().Text(brand.Currency).Type(PillType.Success).FontSize(10)
                        }
                    }
                    .Margin(12, 0, 0, 0)
                    .VCenter()
                    .GridColumn(1),

                    new ShinyButton()
                        .Text("Sign Out")
                        .Type(ButtonType.Critical)
                        .Appearance(ButtonAppearance.Outlined)
                        .HeightRequest(48)
                        .Padding(16, 0)
                        .VCenter()
                        .OnClicked(onSignOut)
                        .GridColumn(2)
                },
                padding: 18),

            UiHelpers.Card(
                new VStack(spacing: 10)
                {
                    new Label("Server & Endpoint")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(15)
                        .FontAttributes(FontAttributes.Bold),
                    new Label("Server endpoint is locked at build time for security.")
                        .TextColor(BrandTheme.TextSecondary)
                        .FontSize(12),
                    UiHelpers.InfoRow("Host", connection.ServerHost),
                    UiHelpers.InfoRow("Endpoint", connection.ServerUrl)
                },
                padding: 18),

            UiHelpers.Card(
                new VStack(spacing: 12)
                {
                    new Label("Appearance")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(15)
                        .FontAttributes(FontAttributes.Bold),
                    new HStack(spacing: 10)
                    {
                        ThemeButton("dark", "Dark"),
                        ThemeButton("light", "Light"),
                        ThemeButton("system", "System")
                    }
                },
                padding: 18),

            UiHelpers.Card(
                new VStack(spacing: 8)
                {
                    new Label("Runtime Diagnostics")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(15)
                        .FontAttributes(FontAttributes.Bold),
                    UiHelpers.InfoRow("Application", brand.AppName),
                    UiHelpers.InfoRow("Skia Backend", OperatingSystem.IsSkia() ? "Active (GPU surface)" : "Inactive"),
                    UiHelpers.InfoRow("Operating System", RuntimeInformation.OSDescription),
                    UiHelpers.InfoRow("Runtime", RuntimeInformation.FrameworkDescription),
                    UiHelpers.InfoRow("Shared Clients", $"{MauiProgram.SharedClientCount} registered")
                },
                padding: 18)
        };
    }

    private static VisualNode RenderCustomers(
        CustomerDirectory? directory,
        CustomerAccount? selected,
        Action<CustomerAccount?> setSelected,
        Ref<string> searchRef,
        string currency,
        bool loading,
        Func<Task> onSearch,
        Func<int, Task> onInspect)
    {
        if (selected is not null)
        {
            return UiHelpers.Card(
                new VStack(spacing: 12)
                {
                    new Grid("Auto", "*,Auto")
                    {
                        new VStack(spacing: 2)
                        {
                            new Label(selected.Customer.Name).TextColor(BrandTheme.TextPrimary).FontSize(16).FontAttributes(FontAttributes.Bold),
                            new Label($"{selected.Customer.Phone ?? "No phone"} · Balance {UiHelpers.Money(selected.Customer.Balance, currency)}").TextColor(BrandTheme.TextSecondary).FontSize(12)
                        }.GridColumn(0),
                        new ShinyButton()
                            .Text("← Back")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(34)
                            .OnClicked(() => setSelected(null))
                            .GridColumn(1)
                    },
                    selected.History.Count == 0
                        ? UiHelpers.EmptyState("No ledger entries", "Customer transactions will appear here.")
                        : new VStack(spacing: 6)
                        {
                            selected.History.Take(25).Select(h =>
                                new Border
                                {
                                    new Grid("Auto", "*,Auto")
                                    {
                                        new VStack(spacing: 1)
                                        {
                                            new Label(h.Type).TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                                            new Label($"{h.At.ToLocalTime():MMM d, HH:mm} · {h.Notes ?? "—"}").TextColor(BrandTheme.TextMuted).FontSize(11)
                                        }.GridColumn(0),
                                        new Label(UiHelpers.Money(h.Amount, currency))
                                            .TextColor(h.Amount >= 0 ? BrandTheme.Warning : BrandTheme.Success)
                                            .FontSize(13)
                                            .FontAttributes(FontAttributes.Bold)
                                            .VCenter()
                                            .GridColumn(1)
                                    }
                                    .Padding(10, 8)
                                }
                                .BackgroundColor(BrandTheme.CardElevated)
                                .Stroke(BrandTheme.CardBorder)
                                .StrokeThickness(1)
                                .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                        }
                },
                padding: 16);
        }

        return new VStack(spacing: 12)
        {
            new Grid("Auto", "*,Auto")
            {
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
            },

            directory is not null
                ? new Grid("Auto", "*,*")
                {
                    UiHelpers.KpiTile("Total Due", UiHelpers.ShortMoney(directory.Due, currency), "Receivable from customers", BrandTheme.Warning).GridColumn(0),
                    UiHelpers.KpiTile("Total Credit", UiHelpers.ShortMoney(directory.Credit, currency), $"{directory.Listing.Pagination.Total} accounts", BrandTheme.Success).GridColumn(1)
                }
                .ColumnSpacing(10)
                : null,

            directory is null || directory.Listing.Items.Count == 0
                ? UiHelpers.EmptyState(loading ? "Loading customers…" : "No customers found", "Customer accounts appear here.")
                : new VStack(spacing: 8)
                {
                    directory.Listing.Items.Take(25).Select(c =>
                        new Border
                        {
                            new Grid("Auto", "*,Auto")
                            {
                                new VStack(spacing: 2)
                                {
                                    new Label(c.Name).TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                                    new Label(c.Phone ?? "No phone").TextColor(BrandTheme.TextMuted).FontSize(11)
                                }.GridColumn(0),
                                new Label(UiHelpers.Money(c.Balance, currency))
                                    .TextColor(c.Balance > 0 ? BrandTheme.Warning : BrandTheme.Success)
                                    .FontSize(13)
                                    .FontAttributes(FontAttributes.Bold)
                                    .VCenter()
                                    .GridColumn(1)
                            }
                            .Padding(12, 10)
                        }
                        .BackgroundColor(BrandTheme.CardSurface)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.TileRadius))
                        .OnTapped(() => _ = onInspect(c.Id)))
                }
        };
    }

    private static VisualNode RenderSuppliers(
        PagedResult<SupplierRow>? suppliers,
        SupplierDetail? selected,
        Action<SupplierDetail?> setSelected,
        Ref<string> searchRef,
        string currency,
        bool loading,
        Func<Task> onSearch,
        Func<int, Task> onInspect)
    {
        if (selected is not null)
        {
            return UiHelpers.Card(
                new VStack(spacing: 12)
                {
                    new Grid("Auto", "*,Auto")
                    {
                        new VStack(spacing: 2)
                        {
                            new Label(selected.Supplier.Name).TextColor(BrandTheme.TextPrimary).FontSize(16).FontAttributes(FontAttributes.Bold),
                            new Label($"{selected.Supplier.Phone ?? "No phone"} · Due {UiHelpers.Money(selected.Supplier.Balance, currency)}").TextColor(BrandTheme.TextSecondary).FontSize(12)
                        }.GridColumn(0),
                        new ShinyButton()
                            .Text("← Back")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(34)
                            .OnClicked(() => setSelected(null))
                            .GridColumn(1)
                    },
                    selected.Entries.Count == 0
                        ? UiHelpers.EmptyState("No ledger entries", "Supplier receipts and payments appear here.")
                        : new VStack(spacing: 6)
                        {
                            selected.Entries.Take(25).Select(h =>
                                new Border
                                {
                                    new Grid("Auto", "*,Auto")
                                    {
                                        new VStack(spacing: 1)
                                        {
                                            new Label(h.Type).TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                                            new Label($"{h.At.ToLocalTime():MMM d, HH:mm} · {h.Notes ?? "—"}").TextColor(BrandTheme.TextMuted).FontSize(11)
                                        }.GridColumn(0),
                                        new Label(UiHelpers.Money(h.Amount, currency))
                                            .TextColor(h.Amount >= 0 ? BrandTheme.Danger : BrandTheme.Success)
                                            .FontSize(13)
                                            .FontAttributes(FontAttributes.Bold)
                                            .VCenter()
                                            .GridColumn(1)
                                    }
                                    .Padding(10, 8)
                                }
                                .BackgroundColor(BrandTheme.CardElevated)
                                .Stroke(BrandTheme.CardBorder)
                                .StrokeThickness(1)
                                .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                        }
                },
                padding: 16);
        }

        return new VStack(spacing: 12)
        {
            new Grid("Auto", "*,Auto")
            {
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
            },

            suppliers is null || suppliers.Items.Count == 0
                ? UiHelpers.EmptyState(loading ? "Loading suppliers…" : "No suppliers found", "Active suppliers will appear here.")
                : new VStack(spacing: 8)
                {
                    suppliers.Items.Take(25).Select(s =>
                        new Border
                        {
                            new Grid("Auto", "*,Auto")
                            {
                                new VStack(spacing: 2)
                                {
                                    new Label(s.Name).TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                                    new Label($"{s.Phone ?? "No phone"} · Stock {UiHelpers.ShortMoney(s.StockValue, currency)}").TextColor(BrandTheme.TextMuted).FontSize(11)
                                }.GridColumn(0),
                                new Label(UiHelpers.Money(s.Balance, currency))
                                    .TextColor(s.Balance > 0 ? BrandTheme.Danger : BrandTheme.Success)
                                    .FontSize(13)
                                    .FontAttributes(FontAttributes.Bold)
                                    .VCenter()
                                    .GridColumn(1)
                            }
                            .Padding(12, 10)
                        }
                        .BackgroundColor(BrandTheme.CardSurface)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.TileRadius))
                        .OnTapped(() => _ = onInspect(s.Id)))
                }
        };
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
        string currency,
        bool loading)
    {
        return new VStack(spacing: 12)
        {
            new ScrollView
            {
                new HStack(spacing: 8)
                {
                    UiHelpers.Chip("Today", period == "today", () => setPeriod("today")),
                    UiHelpers.Chip("7 Days", period == "week", () => setPeriod("week")),
                    UiHelpers.Chip("This Month", period == "month", () => setPeriod("month"))
                }
            }
            .Orientation(ScrollOrientation.Horizontal),

            new ScrollView
            {
                UiHelpers.SegmentedTabs(
                    [
                        ("sales", "Sales"),
                        ("purchases", "Purchases"),
                        ("categories", "Categories"),
                        ("loss", "Stock Loss")
                    ],
                    reportKind,
                    setReportKind)
            }
            .Orientation(ScrollOrientation.Horizontal),

            reportKind switch
            {
                "purchases" => RenderPagedReport(purchaseReport, currency, loading, "Purchases"),
                "categories" => RenderCategoryReport(categoryReport, currency, loading),
                "loss" => RenderLossReport(lossReport, currency, loading),
                _ => RenderPagedReport(salesReport, currency, loading, "Sales")
            }
        };
    }

    private static VisualNode RenderPagedReport(ReportPage? report, string currency, bool loading, string label)
    {
        if (report is null)
        {
            return UiHelpers.EmptyState(loading ? $"Loading {label.ToLowerInvariant()}…" : $"No {label.ToLowerInvariant()} data", "Select a date range to view totals.");
        }

        return new VStack(spacing: 12)
        {
            new Grid("Auto", "*,*")
            {
                UiHelpers.KpiTile($"{label} Total", UiHelpers.ShortMoney(report.Total, currency), $"{report.Count} receipts", BrandTheme.Primary).GridColumn(0),
                UiHelpers.KpiTile(report.Profit.HasValue ? "Profit" : "Paid",
                    report.Profit.HasValue ? UiHelpers.ShortMoney(report.Profit.Value, currency) : UiHelpers.ShortMoney(report.Paid, currency),
                    $"{report.Range.Start:MMM d} – {report.Range.End:MMM d}",
                    BrandTheme.Success).GridColumn(1)
            }
            .ColumnSpacing(10),

            report.Rows.Count == 0
                ? UiHelpers.EmptyState("No rows in period", "Try widening your date filter.")
                : new VStack(spacing: 6)
                {
                    report.Rows.Take(20).Select(r =>
                        new Border
                        {
                            new Grid("Auto", "*,Auto")
                            {
                                new VStack(spacing: 1)
                                {
                                    new Label($"{r.Number} · {r.Party}")
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(13)
                                        .FontAttributes(FontAttributes.Bold)
                                        .LineBreakMode(LineBreakMode.TailTruncation),
                                    new Label(r.At.ToLocalTime().ToString("MMM d, HH:mm"))
                                        .TextColor(BrandTheme.TextMuted)
                                        .FontSize(11)
                                }.GridColumn(0),
                                new Label(UiHelpers.Money(r.Total, currency))
                                    .TextColor(BrandTheme.PrimaryText)
                                    .FontSize(13)
                                    .FontAttributes(FontAttributes.Bold)
                                    .VCenter()
                                    .GridColumn(1)
                            }
                            .Padding(12, 9)
                        }
                        .BackgroundColor(BrandTheme.CardSurface)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ControlRadius)))
                }
        };
    }

    private static VisualNode RenderCategoryReport(CategoryPerformanceReportData? report, string currency, bool loading)
    {
        if (report is null)
        {
            return UiHelpers.EmptyState(loading ? "Loading categories…" : "No category data", "Select a date range to view category performance.");
        }

        return new VStack(spacing: 12)
        {
            new Grid("Auto", "*,*")
            {
                UiHelpers.KpiTile("Revenue", UiHelpers.ShortMoney(report.TotalRevenue, currency), $"{report.Categories.Count} categories", BrandTheme.Primary).GridColumn(0),
                UiHelpers.KpiTile("Gross Profit", UiHelpers.ShortMoney(report.TotalProfit, currency), $"{report.OverallMarginPercent:0.#}% margin", BrandTheme.Success).GridColumn(1)
            }
            .ColumnSpacing(10),

            new VStack(spacing: 6)
            {
                report.Categories.Take(20).Select(c =>
                    new Border
                    {
                        new Grid("Auto", "*,Auto")
                        {
                            new VStack(spacing: 1)
                            {
                                new Label(c.CategoryName).TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                                new Label($"{c.UnitsSold:0.##} units · {c.MarginPercent:0.#}% margin").TextColor(BrandTheme.TextMuted).FontSize(11)
                            }.GridColumn(0),
                            new Label(UiHelpers.Money(c.TotalRevenue, currency))
                                .TextColor(BrandTheme.Success)
                                .FontSize(13)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(1)
                        }
                        .Padding(12, 9)
                    }
                    .BackgroundColor(BrandTheme.CardSurface)
                    .Stroke(BrandTheme.CardBorder)
                    .StrokeThickness(1)
                    .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ControlRadius)))
            }
        };
    }

    private static VisualNode RenderLossReport(StockLossReportPage? report, string currency, bool loading)
    {
        if (report is null)
        {
            return UiHelpers.EmptyState(loading ? "Loading stock loss…" : "No stock loss data", "Write-offs and shrinkage will appear here.");
        }

        return new VStack(spacing: 12)
        {
            new Grid("Auto", "*,*")
            {
                UiHelpers.KpiTile("Total Loss", UiHelpers.ShortMoney(report.TotalFinancialLoss, currency), $"{report.TotalQuantity:0.##} units", BrandTheme.Danger).GridColumn(0),
                UiHelpers.KpiTile("Reasons", report.Reasons.Count.ToString(), $"{report.Rows.Count} events", BrandTheme.Warning).GridColumn(1)
            }
            .ColumnSpacing(10),

            report.Rows.Count == 0
                ? UiHelpers.EmptyState("Zero stock loss", "No write-offs or shrinkage recorded in this period.")
                : new VStack(spacing: 6)
                {
                    report.Rows.Take(20).Select(r =>
                        new Border
                        {
                            new Grid("Auto", "*,Auto")
                            {
                                new VStack(spacing: 1)
                                {
                                    new Label(r.ProductName).TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold).LineBreakMode(LineBreakMode.TailTruncation),
                                    new Label($"{r.Reason} · {r.Quantity:0.##} {r.Unit} · {r.LocationName}").TextColor(BrandTheme.TextMuted).FontSize(11)
                                }.GridColumn(0),
                                new Label(UiHelpers.Money(r.TotalLoss, currency))
                                    .TextColor(BrandTheme.Danger)
                                    .FontSize(13)
                                    .FontAttributes(FontAttributes.Bold)
                                    .VCenter()
                                    .GridColumn(1)
                            }
                            .Padding(12, 9)
                        }
                        .BackgroundColor(BrandTheme.CardSurface)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ControlRadius)))
                }
        };
    }
}
