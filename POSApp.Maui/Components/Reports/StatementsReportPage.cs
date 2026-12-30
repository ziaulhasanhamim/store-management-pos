using MauiReactor;
using MauiReactor.Shapes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Toast;
using DataGridCellAlignment = Shiny.Maui.Controls.DataGrid.DataGridCellAlignment;
using DataGridCellStyle = Shiny.Maui.Controls.DataGrid.DataGridCellStyle;
using DataGridColumn = Shiny.Maui.Controls.DataGrid.DataGridColumn;
using DataGridFilterMode = Shiny.Maui.Controls.DataGrid.DataGridFilterMode;
using DataGridSortMode = Shiny.Maui.Controls.DataGrid.DataGridSortMode;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using FlexWrap = Microsoft.Maui.Layouts.FlexWrap;

namespace POSApp.Maui.Components.Reports;

public sealed class StatementsReportPage : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onBack;

    public StatementsReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public StatementsReportPage OnBack(Action onBack)
    {
        _onBack = onBack;
        return this;
    }

    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var reportsClient = Component.Services.GetRequiredService<IReportsClient>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var canFinance = session.CurrentSession?.HasPermission("ViewFinancialReports") == true;
        var canInventory = session.CurrentSession?.HasPermission("ManageInventory") == true;
        var canViewCost = session.CurrentSession?.HasPermission("ViewCostPrice") == true;

        var defaultTab = canFinance ? "cash" : "stock";
        var defaultRange = ReportPageChrome.ResolveDateRange("month");
        const int StockPageSize = 50;
        const int BalancePageSize = 30;

        var (ledgerTab, setLedgerTab) = UseState(defaultTab);
        var (period, setPeriod) = UseState("month");
        var (startInput, setStartInput) = UseState(defaultRange.Start.ToString("yyyy-MM-dd"));
        var (endInput, setEndInput) = UseState(defaultRange.End.ToString("yyyy-MM-dd"));
        var (customStart, setCustomStart) = UseState<DateOnly?>(defaultRange.Start);
        var (customEnd, setCustomEnd) = UseState<DateOnly?>(defaultRange.End);
        var (dateError, setDateError) = UseState<string?>(null);

        var (drawerId, setDrawerId) = UseState<int?>(null);
        var (productId, setProductId) = UseState<int?>(null);
        var (locationId, setLocationId) = UseState<int?>(null);
        var (page, setPage) = UseState(1);

        var (balanceReport, setBalanceReport) = UseState<BalanceStatement?>(null);
        var (stockReport, setStockReport) = UseState<StockStatement?>(null);
        var (loading, setLoading) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var mountedRef = UseRef(true);
        var ctsRef = UseRef<CancellationTokenSource?>(null);

        void SafeSet(Action update)
        {
            if (!mountedRef.Current) return;
            UiHelpers.OnMainThread(() =>
            {
                if (mountedRef.Current) update();
            });
        }

        async Task LoadAsync()
        {
            var isCustom = period == "custom";
            var s = isCustom ? customStart : null;
            var e = isCustom ? customEnd : null;
            var apiPeriod = isCustom ? "custom" : period;

            var cts = RequestCancellation.Replace(ctsRef, out var token);
            SafeSet(() =>
            {
                setLoading(true);
                setError(null);
            });
            try
            {
                if (ledgerTab == "stock")
                {
                    var data = await reportsClient.GetStockStatementAsync(
                        productId: productId,
                        locationId: locationId,
                        period: apiPeriod,
                        start: s,
                        end: e,
                        page: page,
                        pageSize: StockPageSize,
                        ct: CancellationToken.None);
                    if (mountedRef.Current && !token.IsCancellationRequested)
                    {
                        SafeSet(() =>
                        {
                            setStockReport(data);
                            if (!productId.HasValue && data.ProductId > 0)
                            {
                                setProductId(data.ProductId);
                            }
                        });
                    }
                }
                else
                {
                    var data = await reportsClient.GetBalanceStatementAsync(
                        account: ledgerTab,
                        period: apiPeriod,
                        start: s,
                        end: e,
                        drawerId: ledgerTab == "cash" ? drawerId : null,
                        page: page,
                        ct: CancellationToken.None);
                    if (mountedRef.Current && !token.IsCancellationRequested)
                    {
                        SafeSet(() => setBalanceReport(data));
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (mountedRef.Current && !token.IsCancellationRequested) SafeSet(() => setError(ex.Message));
            }
            finally
            {
                if (mountedRef.Current && !token.IsCancellationRequested) SafeSet(() => setLoading(false));
                RequestCancellation.ReleaseOwned(ctsRef, cts);
            }
        }

        UseEffect(() =>
        {
            _ = LoadAsync();
        }, [ledgerTab, period, customStart, customEnd, drawerId, productId, locationId, page]);

        UseEffect(() =>
        {
            mountedRef.Current = true;
            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(ctsRef);
            };
        }, []);

        void ApplyCustomDates()
        {
            if (!ReportPageChrome.TryParseDate(startInput, out var s) || !ReportPageChrome.TryParseDate(endInput, out var e))
            {
                setDateError("Enter valid YYYY-MM-DD dates.");
                return;
            }
            if (s > e)
            {
                setDateError("Start date must be on or before end date.");
                return;
            }
            setDateError(null);
            setPage(1);
            setCustomStart(s);
            setCustomEnd(e);
        }

        async Task ShareAsync()
        {
            if (ledgerTab == "stock" && stockReport is not null)
            {
                var summary = $"{brand.StoreName} · Stock Ledger ({stockReport.ProductName})\n" +
                    $"Period: {ReportPageChrome.PeriodLabel(period, customStart, customEnd)}\n" +
                    $"Opening: {stockReport.OpeningQuantity:0.##} · In: +{stockReport.InQuantity:0.##} · Out: -{stockReport.OutQuantity:0.##}\n" +
                    $"Closing: {stockReport.ClosingQuantity:0.##} {stockReport.Unit}" +
                    (canViewCost ? $"\nClosing Value: {UiHelpers.Money(stockReport.ClosingValue, currency)}" : "");
                var shared = await essentials.ShareTextAsync($"{brand.StoreName} Stock Ledger", summary);
                if (toaster is not null) await toaster.InfoAsync(shared ? "Statement shared" : "Statement copied to clipboard");
                return;
            }

            if (balanceReport is not null)
            {
                var accTitle = ledgerTab == "bank" ? "Bank Ledger" : "Cash Ledger";
                var summary = $"{brand.StoreName} · {accTitle} ({ReportPageChrome.PeriodLabel(period, customStart, customEnd)})\n" +
                    $"Opening: {UiHelpers.Money(balanceReport.Opening, currency)}\n" +
                    $"Money In: {UiHelpers.Money(balanceReport.MoneyIn, currency)}\n" +
                    $"Money Out: {UiHelpers.Money(balanceReport.MoneyOut, currency)}\n" +
                    $"Closing: {UiHelpers.Money(balanceReport.Closing, currency)}";
                var shared = await essentials.ShareTextAsync($"{brand.StoreName} {accTitle}", summary);
                if (toaster is not null) await toaster.InfoAsync(shared ? "Statement shared" : "Statement copied to clipboard");
                return;
            }

            if (toaster is not null) await toaster.InfoAsync("No statement loaded yet");
        }

        var tabChips = new List<VisualNode>();
        if (canFinance)
        {
            tabChips.Add(UiHelpers.Chip("Cash Ledger", ledgerTab == "cash", () => { setPage(1); setLedgerTab("cash"); }));
            tabChips.Add(UiHelpers.Chip("Bank Ledger", ledgerTab == "bank", () => { setPage(1); setLedgerTab("bank"); }));
        }
        if (canInventory)
        {
            tabChips.Add(UiHelpers.Chip("Stock Ledger", ledgerTab == "stock", () => { setPage(1); setLedgerTab("stock"); }));
        }

        var subtitle = ledgerTab switch
        {
            "cash" => "Cash drawer inflows, outflows & running balance",
            "bank" => "Bank account ledger & running balance",
            _ => "Per-product stock movement & running quantity"
        };

        var totalRows = ledgerTab == "stock" ? stockReport?.TotalCount ?? 0 : balanceReport?.Count ?? 0;
        var activePageSize = ledgerTab == "stock" ? StockPageSize : BalancePageSize;

        return Grid("Auto,*,Auto", "*",
            VStack(10,
                ReportPageChrome.Header(
                    "Account & Stock Statements",
                    $"{subtitle} · {ReportPageChrome.PeriodLabel(period, customStart, customEnd)}",
                    () => _onBack?.Invoke(),
                    LoadAsync,
                    ShareAsync,
                    loading,
                    tier: _tier),

                new ShinyFlexLayout(tabChips.ToArray())
                    .Wrap(FlexWrap.Wrap)
                    .ColumnSpacing(6)
                    .RowSpacing(6),

                ReportPageChrome.PeriodBar(period, next =>
                {
                    setDateError(null);
                    setPage(1);
                    setPeriod(next);
                }),

                period == "custom"
                    ? ReportPageChrome.CustomDateBar(startInput, endInput, setStartInput, setEndInput, ApplyCustomDates, dateError, _tier)
                    : null,

                ledgerTab == "cash" && (balanceReport?.Drawers.Count ?? 0) > 0
                    ? new ShinyFlexLayout([
                        UiHelpers.Chip("All Drawers", !drawerId.HasValue, () => { setPage(1); setDrawerId(null); }),
                        ..balanceReport!.Drawers.Select(d =>
                            UiHelpers.Chip(d.Name, drawerId == d.Id, () => { setPage(1); setDrawerId(d.Id); }))
                    ])
                    .Wrap(FlexWrap.Wrap)
                    .ColumnSpacing(6)
                    .RowSpacing(6)
                    : null,

                ledgerTab == "stock"
                    ? VStack(8,
                        new SearchablePicker<Lookup>()
                            .Items(stockReport?.AvailableProducts ?? [])
                            .IdSelector(p => p.Id)
                            .LabelSelector(p => p.Name)
                            .SelectedId(productId)
                            .Placeholder("Select product for stock ledger…")
                            .SearchPlaceholder("Search product…")
                            .OnSelectedId(id => { setPage(1); setProductId(id); }),
                        ReportPageChrome.LocationChips(stockReport?.AvailableLocations ?? [], locationId, loc =>
                        {
                            setPage(1);
                            setLocationId(loc);
                        }))
                    : null,

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync())
                    : null,

                ledgerTab != "stock" && balanceReport?.PendingCountDifference is { } diff && diff != 0m
                    ? Border(
                        Label($"Pending cash count variance: {UiHelpers.Money(diff, currency)}" +
                              (!string.IsNullOrWhiteSpace(balanceReport.PendingCountNotes) ? $" · {balanceReport.PendingCountNotes}" : ""))
                            .TextColor(BrandTheme.WarningSoftFg)
                            .FontSize(12)
                            .Padding(12, 8)
                    )
                    .BackgroundColor(BrandTheme.WarningSoft)
                    .Stroke(BrandTheme.WarningSoftBorder)
                    .StrokeThickness(1)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                    : null,

                ledgerTab == "stock" && stockReport is not null
                    ? ReportPageChrome.KpiGrid(_tier,
                        UiHelpers.KpiTile("Opening", $"{stockReport.OpeningQuantity:0.##}", stockReport.Unit, BrandTheme.Info, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("In / Out", $"+{stockReport.InQuantity:0.##} / -{stockReport.OutQuantity:0.##}", "Period movement", BrandTheme.Primary, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Closing Qty", $"{stockReport.ClosingQuantity:0.##}", stockReport.LocationName ?? "All locations", BrandTheme.Success, _tier == LayoutTier.Phone),
                        canViewCost
                            ? UiHelpers.KpiTile("Closing Value", UiHelpers.ShortMoney(stockReport.ClosingValue, currency), $"Cost {stockReport.CurrentCostPrice:N2}", BrandTheme.Warning, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Movements", $"{stockReport.TotalCount}", "Ledger rows", BrandTheme.Warning, _tier == LayoutTier.Phone))
                    : ledgerTab != "stock" && balanceReport is not null
                        ? ReportPageChrome.KpiGrid(_tier,
                            UiHelpers.KpiTile("Opening", UiHelpers.ShortMoney(balanceReport.Opening, currency), ledgerTab == "bank" ? "Bank start" : "Cash start", BrandTheme.Info, _tier == LayoutTier.Phone),
                            UiHelpers.KpiTile("Money In", UiHelpers.ShortMoney(balanceReport.MoneyIn, currency), "Total inflows", BrandTheme.Success, _tier == LayoutTier.Phone),
                            UiHelpers.KpiTile("Money Out", UiHelpers.ShortMoney(balanceReport.MoneyOut, currency), "Total outflows", BrandTheme.Danger, _tier == LayoutTier.Phone),
                            UiHelpers.KpiTile("Closing", UiHelpers.ShortMoney(balanceReport.Closing, currency), $"{balanceReport.Count} entries", BrandTheme.Primary, _tier == LayoutTier.Phone))
                        : null
            )
            .Margin(0, 0, 0, 10)
            .GridRow(0),

            ledgerTab == "stock"
                ? new ShinyDataGrid<StockStatementRow>()
                    .ItemsSource(stockReport?.Rows ?? [])
                    .Columns($"report:stmt-stock:{_tier}:{BrandTheme.IsDark}:{currency}:{canViewCost}", () =>
                    {
                        var cols = new List<DataGridColumn>
                        {
                            new() { Title = "Date", Width = new GridLength(0.85, GridUnitType.Star), ValueGetter = x => ((StockStatementRow)x).Date, TextFormatter = v => v is DateOnly d ? d.ToString("dd MMM") : "—" },
                            new() { Title = "Type", Width = new GridLength(1.0, GridUnitType.Star), ValueGetter = x => ((StockStatementRow)x).Type },
                            new()
                            {
                                Title = "Change",
                                Width = new GridLength(0.85, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((StockStatementRow)x).QuantityChange,
                                TextFormatter = v => v is decimal q ? (q > 0 ? $"+{q:0.##}" : $"{q:0.##}") : "—",
                                CellStyle = x => new DataGridCellStyle
                                {
                                    TextColor = ((StockStatementRow)x).QuantityChange >= 0m ? BrandTheme.Success : BrandTheme.Danger,
                                    FontAttributes = FontAttributes.Bold
                                }
                            },
                            new() { Title = "Balance", Width = new GridLength(0.85, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((StockStatementRow)x).RunningBalance, TextFormatter = v => v is decimal b ? $"{b:0.##}" : "—" }
                        };
                        if (_tier != LayoutTier.Phone)
                        {
                            cols.Add(new() { Title = "Reference", Width = new GridLength(1.1, GridUnitType.Star), ValueGetter = x => ((StockStatementRow)x).Reference });
                            cols.Add(new() { Title = "Location", Width = new GridLength(1.0, GridUnitType.Star), ValueGetter = x => ((StockStatementRow)x).LocationName });
                            if (canViewCost)
                            {
                                cols.Add(new() { Title = "Value Δ", Width = new GridLength(1.0, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((StockStatementRow)x).ValueChange, TextFormatter = v => v is decimal vc ? UiHelpers.Money(vc, currency) : "—" });
                            }
                        }
                        return cols;
                    })
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Menu)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(_tier == LayoutTier.Phone)
                    .IsLoading(loading)
                    .EmptyText("No stock ledger movements in this period")
                    .GridRow(1)
                : new ShinyDataGrid<StatementRow>()
                    .ItemsSource(balanceReport?.Rows ?? [])
                    .Columns($"report:stmt-bal:{_tier}:{BrandTheme.IsDark}:{currency}:{ledgerTab}", () =>
                    {
                        var cols = new List<DataGridColumn>
                        {
                            new() { Title = "Date", Width = new GridLength(0.85, GridUnitType.Star), ValueGetter = x => ((StatementRow)x).Date, TextFormatter = v => v is DateOnly d ? d.ToString("dd MMM") : "—" },
                            new() { Title = "Type", Width = new GridLength(1.05, GridUnitType.Star), ValueGetter = x => ((StatementRow)x).Type },
                            new()
                            {
                                Title = "Amount",
                                Width = new GridLength(1.05, GridUnitType.Star),
                                Alignment = DataGridCellAlignment.End,
                                ValueGetter = x => ((StatementRow)x).Amount,
                                TextFormatter = v => v is decimal a ? UiHelpers.Money(a, currency) : "—",
                                CellStyle = x => new DataGridCellStyle
                                {
                                    TextColor = ((StatementRow)x).Amount >= 0m ? BrandTheme.Success : BrandTheme.Danger,
                                    FontAttributes = FontAttributes.Bold
                                }
                            },
                            new() { Title = "Balance", Width = new GridLength(1.1, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((StatementRow)x).Balance, TextFormatter = v => v is decimal b ? UiHelpers.Money(b, currency) : "—" }
                        };
                        if (_tier != LayoutTier.Phone)
                        {
                            cols.Add(new() { Title = "Reference", Width = new GridLength(1.05, GridUnitType.Star), ValueGetter = x => ((StatementRow)x).Reference });
                            cols.Add(new() { Title = "Notes", Width = new GridLength(1.35, GridUnitType.Star), ValueGetter = x => ((StatementRow)x).Notes });
                        }
                        return cols;
                    })
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Menu)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(_tier == LayoutTier.Phone)
                    .IsLoading(loading)
                    .EmptyText($"No {ledgerTab} ledger entries in this period")
                    .GridRow(1),

            ReportPageChrome.PaginationFooter(page, totalRows, activePageSize, setPage, loading)
                .Margin(0, 8, 0, 0)
                .GridRow(2)
        );
    }
}
