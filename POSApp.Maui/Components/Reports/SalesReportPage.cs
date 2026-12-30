using MauiReactor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Toast;
using DataGridAggregateType = Shiny.Maui.Controls.DataGrid.DataGridAggregateType;
using DataGridCellAlignment = Shiny.Maui.Controls.DataGrid.DataGridCellAlignment;
using DataGridColumn = Shiny.Maui.Controls.DataGrid.DataGridColumn;
using DataGridFilterMode = Shiny.Maui.Controls.DataGrid.DataGridFilterMode;
using DataGridSelectionMode = Shiny.Maui.Controls.DataGrid.DataGridSelectionMode;
using DataGridSortMode = Shiny.Maui.Controls.DataGrid.DataGridSortMode;
using DataGridSummaryCell = Shiny.Maui.Controls.DataGrid.DataGridSummaryCell;
using DataGridSummaryRow = Shiny.Maui.Controls.DataGrid.DataGridSummaryRow;

namespace POSApp.Maui.Components.Reports;

public sealed class SalesReportPage : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onBack;

    public SalesReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public SalesReportPage OnBack(Action onBack)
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
        var canViewCost = session.CurrentSession?.HasPermission("ViewCostPrice") == true;
        var defaultRange = ReportPageChrome.ResolveDateRange("month");
        const int PageSize = ReportPageChrome.DefaultPageSize;

        string CacheKey(string p, DateOnly? s, DateOnly? e, int? loc, string q, int pg) =>
            $"reports:sales:{p}:{s}:{e}:{loc}:{q}:{pg}";

        var (period, setPeriod) = UseState("month");
        var (startInput, setStartInput) = UseState(defaultRange.Start.ToString("yyyy-MM-dd"));
        var (endInput, setEndInput) = UseState(defaultRange.End.ToString("yyyy-MM-dd"));
        var (customStart, setCustomStart) = UseState<DateOnly?>(defaultRange.Start);
        var (customEnd, setCustomEnd) = UseState<DateOnly?>(defaultRange.End);
        var (dateError, setDateError) = UseState<string?>(null);

        var (locationId, setLocationId) = UseState<int?>(null);
        var (searchText, setSearchText) = UseState(string.Empty);
        var (appliedSearch, setAppliedSearch) = UseState(string.Empty);
        var (page, setPage) = UseState(1);

        var (report, setReport) = UseState<ReportPage?>(cache.Get<ReportPage>(CacheKey("month", null, null, null, "", 1)));
        var (loading, setLoading) = UseState(false);
        var (exporting, setExporting) = UseState(false);
        var (error, setError) = UseState<string?>(null);
        var (viewingSaleId, setViewingSaleId) = UseState<int?>(null);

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
            var isCustom = period == "custom";
            var s = isCustom ? customStart : null;
            var e = isCustom ? customEnd : null;
            var key = CacheKey(period, s, e, locationId, appliedSearch, page);

            if (useCache && cache.Get<ReportPage>(key) is { } cached)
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
                var data = await reportsClient.GetSalesReportAsync(
                    period: isCustom ? null : period,
                    start: s,
                    end: e,
                    page: page,
                    pageSize: PageSize,
                    search: string.IsNullOrWhiteSpace(appliedSearch) ? null : appliedSearch,
                    locationId: locationId,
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
        }, [period, customStart, customEnd, locationId, appliedSearch, page]);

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

        if (viewingSaleId is { } saleId)
        {
            return new SaleBillPanel()
                .Tier(_tier)
                .SaleId(saleId)
                .OnClose(() => setViewingSaleId(null))
                .OnVoided(_voided =>
                {
                    setViewingSaleId(null);
                    _ = LoadAsync(useCache: false);
                });
        }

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

        async Task ExportAsync(string format)
        {
            SafeSet(() => setExporting(true));
            try
            {
                DateOnly? s = null, e = null;
                if (period == "custom") (s, e) = ReportPageChrome.ResolveDateRange("custom", customStart, customEnd);
                await ReportPageChrome.ExportAsync(
                    reportsClient, essentials, toaster,
                    kind: "sales", format: format,
                    period: period, start: s, end: e,
                    locationId: locationId, search: appliedSearch);
            }
            finally
            {
                SafeSet(() => setExporting(false));
            }
        }

        async Task ShareAsync()
        {
            if (report is null)
            {
                if (toaster is not null) await toaster.InfoAsync("No sales data loaded yet");
                return;
            }
            var summary = $"{brand.StoreName} · Sales Report ({ReportPageChrome.PeriodLabel(period, customStart, customEnd)})\n" +
                $"Receipts: {report.Count}\n" +
                $"Total: {UiHelpers.Money(report.Total, currency)}\n" +
                $"Paid: {UiHelpers.Money(report.Paid, currency)}";
            if (canViewCost && report.CanViewCosts && report.Profit is { } profit)
            {
                summary += $"\nProfit: {UiHelpers.Money(profit, currency)}";
            }
            var shared = await essentials.ShareTextAsync($"{brand.StoreName} Sales Report", summary);
            if (toaster is not null) await toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        var showProfit = canViewCost && report?.CanViewCosts == true && report.Profit.HasValue;
        var label = ReportPageChrome.PeriodLabel(period, customStart, customEnd);

        return Grid("Auto,*,Auto", "*",
            VStack(10,
                ReportPageChrome.Header(
                    "Sales Report",
                    $"Receipts, collections & gross profit · {label}",
                    () => _onBack?.Invoke(),
                    () => LoadAsync(useCache: false),
                    ShareAsync,
                    loading,
                    onExportCsv: () => ExportAsync("csv"),
                    onExportJson: () => ExportAsync("json"),
                    exporting: exporting,
                    tier: _tier),

                ReportPageChrome.PeriodBar(period, next =>
                {
                    setDateError(null);
                    setPage(1);
                    setPeriod(next);
                }),

                period == "custom"
                    ? ReportPageChrome.CustomDateBar(startInput, endInput, setStartInput, setEndInput, ApplyCustomDates, dateError, _tier)
                    : null,

                ReportPageChrome.LocationChips(report?.Locations ?? [], locationId, loc =>
                {
                    setPage(1);
                    setLocationId(loc);
                }),

                ReportPageChrome.SearchBar(searchText, "Search receipt #, customer or item…", val =>
                {
                    setSearchText(val);
                    _ = DebounceSearchAsync(val);
                }),

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(useCache: false))
                    : null,

                report is not null
                    ? ReportPageChrome.KpiGrid(_tier,
                        UiHelpers.KpiTile("Total Sales", UiHelpers.ShortMoney(report.Total, currency), $"{report.Count} receipts", BrandTheme.Primary, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Paid", UiHelpers.ShortMoney(report.Paid, currency), $"{report.Range.Start:MMM d} – {report.Range.End:MMM d}", BrandTheme.Success, _tier == LayoutTier.Phone),
                        showProfit
                            ? UiHelpers.KpiTile("Gross Profit", UiHelpers.ShortMoney(report!.Profit!.Value, currency), report.Cost.HasValue ? $"Cost {UiHelpers.ShortMoney(report.Cost.Value, currency)}" : "After COGS", BrandTheme.Info, _tier == LayoutTier.Phone)
                            : UiHelpers.KpiTile("Due", UiHelpers.ShortMoney(Math.Max(0m, report.Total - report.Paid), currency), "Unpaid balance", BrandTheme.Warning, _tier == LayoutTier.Phone))
                    : null
            )
            .Margin(0, 0, 0, 10)
            .GridRow(0),

            new ShinyDataGrid<ReportRow>()
                .ItemsSource(report?.Rows ?? [])
                .Columns($"report:sales:{_tier}:{BrandTheme.IsDark}:{currency}:{canViewCost && report?.CanViewCosts == true}", () =>
                {
                    var cols = new List<DataGridColumn>
                    {
                        new() { Title = "Receipt #", Width = new GridLength(1.2, GridUnitType.Star), ValueGetter = x => ((ReportRow)x).Number },
                        new() { Title = "Customer", Width = new GridLength(1.5, GridUnitType.Star), ValueGetter = x => ((ReportRow)x).Party }
                    };
                    if (_tier != LayoutTier.Phone)
                    {
                        cols.Add(new()
                        {
                            Title = "Date",
                            Width = new GridLength(1.0, GridUnitType.Star),
                            ValueGetter = x => ((ReportRow)x).At,
                            TextFormatter = v => v is DateTimeOffset dt ? dt.LocalDateTime.ToString("dd MMM") : v?.ToString() ?? "—"
                        });
                    }
                    cols.Add(new()
                    {
                        Title = "Total",
                        Width = new GridLength(1.1, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((ReportRow)x).Total,
                        TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                    });
                    cols.Add(new()
                    {
                        Title = "Paid",
                        Width = new GridLength(1.1, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => ((ReportRow)x).Paid,
                        TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                    });
                    if (_tier != LayoutTier.Phone && canViewCost && report?.CanViewCosts == true)
                    {
                        cols.Add(new()
                        {
                            Title = "Profit",
                            Width = new GridLength(1.0, GridUnitType.Star),
                            Alignment = DataGridCellAlignment.End,
                            ValueGetter = x => ((ReportRow)x).Profit,
                            TextFormatter = v => v is decimal p ? UiHelpers.Money(p, currency) : "—"
                        });
                    }
                    return cols;
                })
                .SummaryRows(() =>
                [
                    new DataGridSummaryRow
                    {
                        Cells =
                        {
                            new DataGridSummaryCell { Column = "Receipt #", Text = "Page Total" },
                            new DataGridSummaryCell { Column = "Total", Aggregate = DataGridAggregateType.Sum },
                            new DataGridSummaryCell { Column = "Paid", Aggregate = DataGridAggregateType.Sum }
                        }
                    }
                ])
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Menu)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(_tier == LayoutTier.Phone)
                .IsLoading(loading)
                .EmptyText("No sales in this period")
                .OnItemSelected(row =>
                {
                    if (row is not null && row.Id > 0)
                    {
                        setViewingSaleId(row.Id);
                    }
                })
                .GridRow(1),

            ReportPageChrome.PaginationFooter(page, report?.Count ?? 0, PageSize, setPage, loading)
                .Margin(0, 8, 0, 0)
                .GridRow(2)
        );
    }
}
