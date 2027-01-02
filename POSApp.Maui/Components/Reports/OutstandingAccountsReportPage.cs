using MauiReactor;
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

public sealed partial class OutstandingAccountsReportPage : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IReportsClient _reportsClient;
    [Inject] AppNavigationState _navState;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] NativePrintService _printer;
    [Inject] PrintCoordinator _printCoordinator;
    [Inject] IToaster? _toaster;

    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onBack;

    public OutstandingAccountsReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public OutstandingAccountsReportPage OnBack(Action onBack)
    {
        _onBack = onBack;
        return this;
    }

    public override VisualNode Render()
    {

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        static string CacheKey(bool sup, bool cred, string q, int pg) => $"reports:outstanding:{sup}:{cred}:{q}:{pg}";

        var (isSuppliers, setIsSuppliers) = UseState(false);
        var (isCredits, setIsCredits) = UseState(false);
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);
        var (page, setPage) = UseState(1);

        var (report, setReport) = UseState<OutstandingAccountsReport?>(_cache.Get<OutstandingAccountsReport>(CacheKey(false, false, "", 1)));
        var (loading, setLoading) = UseState(false);
        var (printing, setPrinting) = UseState(false);
        var (selectedRow, setSelectedRow) = UseState<OutstandingAccount?>(null);
        var (error, setError) = UseState<string?>(null);

        var mountedRef = UseRef(true);
        var ctsRef = UseRef<CancellationTokenSource?>(null);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);
        var printActiveRef = UseRef<Func<Task>>(() => Task.CompletedTask);

        async Task DebounceSearchAsync(string next)
        {
            var cts = RequestCancellation.Replace(searchCtsRef, out var token);
            if (await RequestCancellation.DelayAsync(220, token) && mountedRef.Current && !token.IsCancellationRequested)
            {
                setPage(1);
                setAppliedSearch(next.Trim());
            }
            RequestCancellation.ReleaseOwned(searchCtsRef, cts);
        }

        async Task LoadAsync(bool useCache = true)
        {
            var key = CacheKey(isSuppliers, isCredits, appliedSearch, page);
            if (useCache && _cache.Get<OutstandingAccountsReport>(key) is { } cached)
            {
                setReport(cached);
            }

            var cts = RequestCancellation.Replace(ctsRef, out var token);
            setLoading(true);
            setError(null);
            var loadRes = await ResultTaskExtensions.TryAsync(async () =>
            {
                var data = await _reportsClient.GetOutstandingAccountsAsync(
                    suppliers: isSuppliers,
                    credits: isCredits,
                    search: string.IsNullOrWhiteSpace(appliedSearch) ? null : appliedSearch,
                    page: page,
                    ct: CancellationToken.None);
                if (mountedRef.Current && !token.IsCancellationRequested)
                {
                    _cache.Set(key, data);
                    setReport(data);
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
        }, [isSuppliers, isCredits, appliedSearch, page]);

        async Task PrintPdfAsync()
        {
            if (report is null || printing) return;
            setPrinting(true);
            try
            {
                var pLabel = isSuppliers ? "Suppliers" : "Customers";
                var mLabel = isCredits ? "Credits" : "Dues";
                var doc = new ReportPrintDocument(
                    Title: $"Outstanding Accounts ({pLabel})",
                    Subtitle: $"{mLabel} · {report.Rows.Pagination.Total} accounts",
                    FilterStrip: $"Party: {pLabel} · Mode: {mLabel}",
                    Kpis: [new("Total Dues", UiHelpers.ShortMoney(report.Due, currency)), new("Total Credits", UiHelpers.ShortMoney(report.Credit, currency)), new("Accounts", $"{report.Rows.Pagination.Total}")],
                    Headers: [isSuppliers ? "Supplier" : "Customer", isCredits ? "Credit Balance" : "Due Balance"],
                    Rows: report.Rows.Items.Select(a => (IReadOnlyList<string>)[a.Name, UiHelpers.Money(Math.Abs(a.Balance), currency)]).ToList(),
                    RightAlign: [false, true],
                    Landscape: false);
                await ReportPageChrome.PrintPdfAsync(_printer, _cache, _brand, _toaster, doc, $"Outstanding_{pLabel}");
            }
            finally { setPrinting(false); }
        }

        printActiveRef.Current = PrintPdfAsync;

        UseEffect(() =>
        {
            mountedRef.Current = true;
            var reg = _printCoordinator.Register(() => printActiveRef.Current(), "Outstanding Accounts Report");
            return () =>
            {
                mountedRef.Current = false;
                reg.Dispose();
                RequestCancellation.CancelSlot(ctsRef);
                RequestCancellation.CancelSlot(searchCtsRef);
            };
        }, []);

        var partyLabel = isSuppliers ? "Suppliers" : "Customers";
        var modeLabel = isCredits ? "Credits" : "Dues";

        async Task ShareAsync()
        {
            if (report is null)
            {
                if (_toaster is not null) await _toaster.InfoAsync("No outstanding accounts loaded yet");
                return;
            }
            var summary = $"{_brand.StoreName} · Outstanding Accounts ({partyLabel} · {modeLabel})\n" +
                $"Accounts: {report.Rows.Pagination.Total}\n" +
                $"Total Dues: {UiHelpers.Money(report.Due, currency)}\n" +
                $"Total Credits: {UiHelpers.Money(report.Credit, currency)}";
            var shared = await _essentials.ShareTextAsync($"{_brand.StoreName} Outstanding Accounts", summary);
            if (_toaster is not null) await _toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var pageSize = report?.Rows.Pagination.Size ?? ReportPageChrome.DefaultPageSize;
        var totalRows = report?.Rows.Pagination.Total ?? 0;
        var pageRows = report?.Rows.Items ?? [];

        return ScrollView(
            VStack(10,
                ReportPageChrome.Header(
                    "Outstanding Accounts",
                    $"{partyLabel} · {modeLabel} balances",
                    () => _onBack?.Invoke(),
                    () => LoadAsync(useCache: false),
                    ShareAsync,
                    loading,
                    tier: _tier,
                    onPrintPdf: PrintPdfAsync,
                    printing: printing),

                new ShinyFlexLayout([
                    UiHelpers.Chip("Customers", !isSuppliers, () => { setPage(1); setIsSuppliers(false); }),
                    UiHelpers.Chip("Suppliers", isSuppliers, () => { setPage(1); setIsSuppliers(true); }),
                    UiHelpers.Chip("Dues", !isCredits, () => { setPage(1); setIsCredits(false); }),
                    UiHelpers.Chip("Credits", isCredits, () => { setPage(1); setIsCredits(true); })
                ])
                .Wrap(FlexWrap.Wrap)
                .ColumnSpacing(6)
                .RowSpacing(6),

                ReportPageChrome.SearchBar(searchText, $"Search {partyLabel.ToLowerInvariant()}…", val =>
                {
                    setSearchText(val);
                    _ = DebounceSearchAsync(val);
                }),

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(useCache: false))
                    : null,

                report is not null
                    ? ReportPageChrome.KpiGrid(_tier,
                        UiHelpers.KpiTile("Total Dues", UiHelpers.ShortMoney(report.Due, currency), isSuppliers ? "Payable to suppliers" : "Receivable from customers", BrandTheme.Warning, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Total Credits", UiHelpers.ShortMoney(report.Credit, currency), isSuppliers ? "Advance with suppliers" : "Customer credit balances", BrandTheme.Info, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Matching Accounts", $"{totalRows:N0}", $"{partyLabel} · {modeLabel}", BrandTheme.Primary, _tier == LayoutTier.Phone))
                    : null,

                selectedRow is not null && !isCredits
                    ? UiHelpers.Card(
                        Grid("Auto", "*,Auto",
                            Label($"{selectedRow.Name} · {UiHelpers.Money(Math.Abs(selectedRow.Balance), currency)}")
                                .TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold).VCenter().GridColumn(0),
                            new ShinyButton()
                                .Text(isSuppliers ? "Pay Supplier" : "Collect Due")
                                .Type(Shiny.Maui.Controls.ButtonType.Primary)
                                .Appearance(Shiny.Maui.Controls.ButtonAppearance.Filled)
                                .HeightRequest(34)
                                .OnClicked(() => _navState.OpenPartyPayment(isSuppliers ? "supplier" : "customer", selectedRow.Id, selectedRow.Name, Math.Abs(selectedRow.Balance)))
                                .GridColumn(1)
                        ),
                        padding: 10)
                    : null,

                new ShinyDataGrid<OutstandingAccount>()
                    .ItemsSource(pageRows)
                    .Columns($"report:outstanding:{BrandTheme.IsDark}:{currency}:{isSuppliers}:{isCredits}", () =>
                    [
                        new DataGridColumn { Title = "ID", Width = new GridLength(68, GridUnitType.Absolute), Alignment = DataGridCellAlignment.Center, ValueGetter = x => $"#{((OutstandingAccount)x).Id}" },
                        new DataGridColumn { Title = isSuppliers ? "Supplier" : "Customer", Width = new GridLength(240, GridUnitType.Absolute), Wrap = true, ValueGetter = x => ((OutstandingAccount)x).Name },
                        new DataGridColumn
                        {
                            Title = isCredits ? "Credit Balance" : "Due Balance",
                            Width = new GridLength(145, GridUnitType.Absolute),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x => Math.Abs(((OutstandingAccount)x).Balance),
                            TextFormatter = v => v is decimal b ? UiHelpers.Money(b, currency) : "—",
                            CellStyle = _ => new DataGridCellStyle
                            {
                                TextColor = isCredits ? BrandTheme.Info : BrandTheme.Warning,
                                FontAttributes = FontAttributes.Bold
                            }
                        }
                    ])
                    .RowHeight(54)
                    .ServerPaginated()
                    .HorizontalScroll(true)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(_tier == LayoutTier.Phone)
                    .HeightRequest(ReportPageChrome.EstimateDataGridHeight(pageRows.Count, dense: _tier == LayoutTier.Phone))
                    .IsLoading(loading)
                    .EmptyText($"No {partyLabel.ToLowerInvariant()} with {modeLabel.ToLowerInvariant()}")
                    .OnItemSelected(setSelectedRow),

                ReportPageChrome.PaginationFooter(page, totalRows, pageSize, setPage, loading)
            )
            .Padding(0, 0, 0, 16)
        );
    }
}
