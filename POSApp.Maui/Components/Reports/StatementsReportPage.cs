using MauiReactor;
using MauiReactor.Shapes;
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

public sealed partial class StatementsReportPage : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IReportsClient _reportsClient;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] NativePrintService _printer;
    [Inject] PrintCoordinator _printCoordinator;
    [Inject] IToaster? _toaster;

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

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var canFinance = _session.CurrentSession?.HasPermission("ViewFinancialReports") == true;
        var canInventory = _session.CurrentSession?.HasPermission("ManageInventory") == true;
        var canViewCost = _session.CurrentSession?.HasPermission("ViewCostPrice") == true;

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
        var (printing, setPrinting) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var mountedRef = UseRef(true);
        var ctsRef = UseRef<CancellationTokenSource?>(null);
        var printActiveRef = UseRef<Func<Task>>(() => Task.CompletedTask);

        async Task LoadAsync()
        {
            var isCustom = period == "custom";
            var s = isCustom ? customStart : null;
            var e = isCustom ? customEnd : null;
            var apiPeriod = isCustom ? "custom" : period;

            var cts = RequestCancellation.Replace(ctsRef, out var token);
            setLoading(true);
            setError(null);
            var loadRes = await ResultTaskExtensions.TryAsync(async () =>
            {
                if (ledgerTab == "stock")
                {
                    var data = await _reportsClient.GetStockStatementAsync(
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
                        setStockReport(data);
                        if (!productId.HasValue && data.ProductId > 0)
                        {
                            setProductId(data.ProductId);
                        }
                    }
                }
                else
                {
                    var data = await _reportsClient.GetBalanceStatementAsync(
                        account: ledgerTab,
                        period: apiPeriod,
                        start: s,
                        end: e,
                        drawerId: ledgerTab == "cash" ? drawerId : null,
                        page: page,
                        ct: CancellationToken.None);
                    if (mountedRef.Current && !token.IsCancellationRequested)
                    {
                        setBalanceReport(data);
                    }
                }
            }, token);
            if (mountedRef.Current && !token.IsCancellationRequested)
            {
                if (loadRes.IsFailure && !loadRes.IsCanceled()) setError(loadRes.UserMessage());
                setLoading(false);
            }
            RequestCancellation.ReleaseOwned(ctsRef, cts);
        }

        UseEffect(() =>
        {
            _ = LoadAsync();
        }, [ledgerTab, period, customStart, customEnd, drawerId, productId, locationId, page]);

        async Task PrintPdfAsync()
        {
            if (printing) return;
            setPrinting(true);
            try
            {
                if (ledgerTab == "stock" && stockReport is not null)
                {
                    var doc = new ReportPrintDocument(
                        Title: $"Stock Ledger · {stockReport.ProductName}",
                        Subtitle: ReportPageChrome.PeriodLabel(period, customStart, customEnd),
                        FilterStrip: $"Location: {stockReport.LocationName ?? "All"} · Unit: {stockReport.Unit}",
                        Kpis: [new("Opening", $"{stockReport.OpeningQuantity:0.##}"), new("In", $"+{stockReport.InQuantity:0.##}"), new("Out", $"-{stockReport.OutQuantity:0.##}"), new("Closing", $"{stockReport.ClosingQuantity:0.##}")],
                        Headers: ["Date", "Type", "Ref", "Location", "Change", "Balance", "Unit Cost", "Value Impact", "Notes"],
                        Rows: stockReport.Rows.Select(r => (IReadOnlyList<string>)
                        [
                            r.Date.ToString("yyyy-MM-dd"), r.Type, r.Reference, r.LocationName,
                            $"{(r.QuantityChange > 0 ? "+" : "")}{r.QuantityChange:0.##}",
                            $"{r.RunningBalance:0.##}",
                            canViewCost ? UiHelpers.Money(r.UnitCost, currency) : "—",
                            canViewCost ? UiHelpers.Money(r.ValueChange, currency) : "—",
                            r.Notes ?? ""
                        ]).ToList(),
                        RightAlign: [false, false, false, false, true, true, true, true, false],
                        Landscape: true);
                    await ReportPageChrome.PrintPdfAsync(_printer, _cache, _brand, _toaster, doc, $"StockLedger_{stockReport.ProductId}");
                }
                else if (balanceReport is not null)
                {
                    var accTitle = ledgerTab == "bank" ? "Bank Ledger" : "Cash Ledger";
                    var doc = new ReportPrintDocument(
                        Title: accTitle,
                        Subtitle: ReportPageChrome.PeriodLabel(period, customStart, customEnd),
                        FilterStrip: $"Account: {accTitle} · Entries: {balanceReport.Count}",
                        Kpis: [new("Opening", UiHelpers.ShortMoney(balanceReport.Opening, currency)), new("Money In", UiHelpers.ShortMoney(balanceReport.MoneyIn, currency)), new("Money Out", UiHelpers.ShortMoney(balanceReport.MoneyOut, currency)), new("Closing", UiHelpers.ShortMoney(balanceReport.Closing, currency))],
                        Headers: ["Date", "Type", "Ref", "Notes", "Amount", "Balance"],
                        Rows: balanceReport.Rows.Select(r => (IReadOnlyList<string>)
                        [
                            r.Date.ToString("yyyy-MM-dd"), r.Type, r.Reference, r.Notes ?? "",
                            UiHelpers.Money(r.Amount, currency), UiHelpers.Money(r.Balance, currency)
                        ]).ToList(),
                        RightAlign: [false, false, false, false, true, true],
                        Landscape: true);
                    await ReportPageChrome.PrintPdfAsync(_printer, _cache, _brand, _toaster, doc, $"Statement_{ledgerTab}");
                }
            }
            finally { setPrinting(false); }
        }

        printActiveRef.Current = PrintPdfAsync;

        UseEffect(() =>
        {
            mountedRef.Current = true;
            var reg = _printCoordinator.Register(() => printActiveRef.Current(), "Statement Report");
            return () =>
            {
                mountedRef.Current = false;
                reg.Dispose();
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
                var summary = $"{_brand.StoreName} · Stock Ledger ({stockReport.ProductName})\n" +
                    $"Period: {ReportPageChrome.PeriodLabel(period, customStart, customEnd)}\n" +
                    $"Opening: {stockReport.OpeningQuantity:0.##} · In: +{stockReport.InQuantity:0.##} · Out: -{stockReport.OutQuantity:0.##}\n" +
                    $"Closing: {stockReport.ClosingQuantity:0.##} {stockReport.Unit}" +
                    (canViewCost ? $"\nClosing Value: {UiHelpers.Money(stockReport.ClosingValue, currency)}" : "");
                var shared = await _essentials.ShareTextAsync($"{_brand.StoreName} Stock Ledger", summary);
                if (_toaster is not null) await _toaster.InfoAsync(shared ? "Statement shared" : "Statement copied to clipboard");
                return;
            }

            if (balanceReport is not null)
            {
                var accTitle = ledgerTab == "bank" ? "Bank Ledger" : "Cash Ledger";
                var summary = $"{_brand.StoreName} · {accTitle} ({ReportPageChrome.PeriodLabel(period, customStart, customEnd)})\n" +
                    $"Opening: {UiHelpers.Money(balanceReport.Opening, currency)}\n" +
                    $"Money In: {UiHelpers.Money(balanceReport.MoneyIn, currency)}\n" +
                    $"Money Out: {UiHelpers.Money(balanceReport.MoneyOut, currency)}\n" +
                    $"Closing: {UiHelpers.Money(balanceReport.Closing, currency)}";
                var shared = await _essentials.ShareTextAsync($"{_brand.StoreName} {accTitle}", summary);
                if (_toaster is not null) await _toaster.InfoAsync(shared ? "Statement shared" : "Statement copied to clipboard");
                return;
            }

            if (_toaster is not null) await _toaster.InfoAsync("No statement loaded yet");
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
        var stockRows = stockReport?.Rows ?? [];
        var balanceRows = balanceReport?.Rows ?? [];

        return ScrollView(
            VStack(10,
                ReportPageChrome.Header(
                    "Account & Stock Statements",
                    $"{subtitle} · {ReportPageChrome.PeriodLabel(period, customStart, customEnd)}",
                    () => _onBack?.Invoke(),
                    LoadAsync,
                    ShareAsync,
                    loading,
                    tier: _tier,
                    onPrintPdf: PrintPdfAsync,
                    printing: printing),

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
                        : null,

                ledgerTab == "stock"
                    ? new ShinyDataGrid<StockStatementRow>()
                        .ItemsSource(stockRows)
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
                                    cols.Add(new() { Title = "Unit Cost", Width = new GridLength(0.9, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((StockStatementRow)x).UnitCost, TextFormatter = v => v is decimal uc ? UiHelpers.Money(uc, currency) : "—" });
                                    cols.Add(new() { Title = "Value Impact", Width = new GridLength(1.0, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((StockStatementRow)x).ValueChange, TextFormatter = v => v is decimal vc ? UiHelpers.Money(vc, currency) : "—" });
                                }
                                cols.Add(new() { Title = "Notes", Width = new GridLength(1.15, GridUnitType.Star), NullText = "—", ValueGetter = x => ((StockStatementRow)x).Notes });
                            }
                            return cols;
                        })
                        .RowHeight(54)
                        .ServerPaginated()
                        .HorizontalScroll(true)
                        .Striped(true)
                        .Bordered(true)
                        .Dense(_tier == LayoutTier.Phone)
                        .HeightRequest(ReportPageChrome.EstimateDataGridHeight(stockRows.Count, dense: _tier == LayoutTier.Phone))
                        .IsLoading(loading)
                        .EmptyText("No stock ledger movements in this period")
                    : new ShinyDataGrid<StatementRow>()
                        .ItemsSource(balanceRows)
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
                        .RowHeight(54)
                        .ServerPaginated()
                        .HorizontalScroll(true)
                        .Striped(true)
                        .Bordered(true)
                        .Dense(_tier == LayoutTier.Phone)
                        .HeightRequest(ReportPageChrome.EstimateDataGridHeight(balanceRows.Count, dense: _tier == LayoutTier.Phone))
                        .IsLoading(loading)
                        .EmptyText($"No {ledgerTab} ledger entries in this period"),

                ReportPageChrome.PaginationFooter(page, totalRows, activePageSize, setPage, loading)
            )
            .Padding(0, 0, 0, 16)
        );
    }
}
