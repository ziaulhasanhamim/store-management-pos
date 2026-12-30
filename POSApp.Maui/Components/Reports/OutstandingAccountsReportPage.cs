using MauiReactor;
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

public sealed class OutstandingAccountsReportPage : HookComponent
{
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
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var reportsClient = Component.Services.GetRequiredService<IReportsClient>();
        var cache = Component.Services.GetRequiredService<AppDataCache>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        static string CacheKey(bool sup, bool cred, string q, int pg) => $"reports:outstanding:{sup}:{cred}:{q}:{pg}";

        var (isSuppliers, setIsSuppliers) = UseState(false);
        var (isCredits, setIsCredits) = UseState(false);
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);
        var (page, setPage) = UseState(1);

        var (report, setReport) = UseState<OutstandingAccountsReport?>(cache.Get<OutstandingAccountsReport>(CacheKey(false, false, "", 1)));
        var (loading, setLoading) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var mountedRef = UseRef(true);
        var ctsRef = UseRef<CancellationTokenSource?>(null);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);

        void SafeSet(Action update)
        {
            if (!mountedRef.Current) return;
            UiHelpers.OnMainThread(() =>
            {
                if (mountedRef.Current) update();
            });
        }

        async Task DebounceSearchAsync(string next)
        {
            var cts = RequestCancellation.Replace(searchCtsRef, out var token);
            try
            {
                if (!await RequestCancellation.DelayAsync(220, token)) return;
                if (!mountedRef.Current || token.IsCancellationRequested) return;
                SafeSet(() =>
                {
                    setPage(1);
                    setAppliedSearch(next.Trim());
                });
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                RequestCancellation.ReleaseOwned(searchCtsRef, cts);
            }
        }

        async Task LoadAsync(bool useCache = true)
        {
            var key = CacheKey(isSuppliers, isCredits, appliedSearch, page);
            if (useCache && cache.Get<OutstandingAccountsReport>(key) is { } cached)
            {
                SafeSet(() => setReport(cached));
            }

            var cts = RequestCancellation.Replace(ctsRef, out var token);
            SafeSet(() =>
            {
                setLoading(true);
                setError(null);
            });
            try
            {
                var data = await reportsClient.GetOutstandingAccountsAsync(
                    suppliers: isSuppliers,
                    credits: isCredits,
                    search: string.IsNullOrWhiteSpace(appliedSearch) ? null : appliedSearch,
                    page: page,
                    ct: CancellationToken.None);
                if (mountedRef.Current && !token.IsCancellationRequested)
                {
                    cache.Set(key, data);
                    SafeSet(() => setReport(data));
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
        }, [isSuppliers, isCredits, appliedSearch, page]);

        UseEffect(() =>
        {
            mountedRef.Current = true;
            return () =>
            {
                mountedRef.Current = false;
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
                if (toaster is not null) await toaster.InfoAsync("No outstanding accounts loaded yet");
                return;
            }
            var summary = $"{brand.StoreName} · Outstanding Accounts ({partyLabel} · {modeLabel})\n" +
                $"Accounts: {report.Rows.Pagination.Total}\n" +
                $"Total Dues: {UiHelpers.Money(report.Due, currency)}\n" +
                $"Total Credits: {UiHelpers.Money(report.Credit, currency)}";
            var shared = await essentials.ShareTextAsync($"{brand.StoreName} Outstanding Accounts", summary);
            if (toaster is not null) await toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var pageSize = report?.Rows.Pagination.Size ?? ReportPageChrome.DefaultPageSize;
        var totalRows = report?.Rows.Pagination.Total ?? 0;

        return Grid("Auto,*,Auto", "*",
            VStack(10,
                ReportPageChrome.Header(
                    "Outstanding Accounts",
                    $"{partyLabel} · {modeLabel} balances",
                    () => _onBack?.Invoke(),
                    () => LoadAsync(useCache: false),
                    ShareAsync,
                    loading,
                    tier: _tier),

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
                    : null
            )
            .Margin(0, 0, 0, 10)
            .GridRow(0),

            new ShinyDataGrid<OutstandingAccount>()
                .ItemsSource(report?.Rows.Items ?? [])
                .Columns($"report:outstanding:{BrandTheme.IsDark}:{currency}:{isSuppliers}:{isCredits}", () =>
                [
                    new DataGridColumn { Title = isSuppliers ? "Supplier" : "Customer", Width = new GridLength(2.2, GridUnitType.Star), ValueGetter = x => ((OutstandingAccount)x).Name },
                    new DataGridColumn
                    {
                        Title = isCredits ? "Credit Balance" : "Due Balance",
                        Width = new GridLength(1.2, GridUnitType.Star),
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
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Menu)
                .Striped(true)
                .Bordered(true)
                .Dense(_tier == LayoutTier.Phone)
                .IsLoading(loading)
                .EmptyText($"No {partyLabel.ToLowerInvariant()} with {modeLabel.ToLowerInvariant()}")
                .GridRow(1),

            ReportPageChrome.PaginationFooter(page, totalRows, pageSize, setPage, loading)
                .Margin(0, 8, 0, 0)
                .GridRow(2)
        );
    }
}
