using MauiReactor;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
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

namespace POSApp.Maui.Components.Reports;

public sealed class ProfitLossReportPage : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;
    private Action? _onBack;

    public ProfitLossReportPage Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public ProfitLossReportPage OnBack(Action onBack)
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
        var defaultRange = ReportPageChrome.ResolveDateRange("month");

        string CacheKey(string p, DateOnly? s, DateOnly? e) => $"reports:pnl:{p}:{s}:{e}";

        var (period, setPeriod) = UseState("month");
        var (startInput, setStartInput) = UseState(defaultRange.Start.ToString("yyyy-MM-dd"));
        var (endInput, setEndInput) = UseState(defaultRange.End.ToString("yyyy-MM-dd"));
        var (customStart, setCustomStart) = UseState<DateOnly?>(defaultRange.Start);
        var (customEnd, setCustomEnd) = UseState<DateOnly?>(defaultRange.End);
        var (dateError, setDateError) = UseState<string?>(null);

        var (report, setReport) = UseState<ProfitReport?>(cache.Get<ProfitReport>(CacheKey("month", null, null)));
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

        async Task LoadAsync(bool useCache = true)
        {
            var isCustom = period == "custom";
            var s = isCustom ? customStart : null;
            var e = isCustom ? customEnd : null;
            var key = CacheKey(period, s, e);

            if (useCache && cache.Get<ProfitReport>(key) is { } cached)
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
                var data = await reportsClient.GetProfitLossAsync(
                    period: isCustom ? null : period,
                    start: s,
                    end: e,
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
        }, [period, customStart, customEnd]);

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
            setCustomStart(s);
            setCustomEnd(e);
        }

        var grossProfit = report is null ? 0m : report.Revenue - report.Cogs;
        var netProfit = report is null
            ? 0m
            : grossProfit + report.DeliveryIncome - report.DeliveryFines + report.StockVariance - report.Expenses - report.Salaries;
        var netMarginPct = report is not null && report.Revenue > 0m ? (netProfit / report.Revenue) * 100m : 0m;

        async Task ShareAsync()
        {
            if (report is null)
            {
                if (toaster is not null) await toaster.InfoAsync("No P&L data loaded yet");
                return;
            }
            var summary = $"{brand.StoreName} · Profit & Loss ({ReportPageChrome.PeriodLabel(period, customStart, customEnd)})\n" +
                $"Gross Sales: {UiHelpers.Money(report.GrossSales, currency)}\n" +
                $"Returns: -{UiHelpers.Money(Math.Abs(report.Returns), currency)}\n" +
                $"Discounts: -{UiHelpers.Money(Math.Abs(report.Discount), currency)}\n" +
                $"Net Revenue: {UiHelpers.Money(report.Revenue, currency)}\n" +
                $"COGS: -{UiHelpers.Money(Math.Abs(report.Cogs), currency)}\n" +
                $"Gross Profit: {UiHelpers.Money(grossProfit, currency)}\n" +
                $"Operating Expenses: -{UiHelpers.Money(Math.Abs(report.Expenses), currency)}\n" +
                $"Salaries: -{UiHelpers.Money(Math.Abs(report.Salaries), currency)}\n" +
                $"Net Profit: {UiHelpers.Money(netProfit, currency)} ({netMarginPct:0.0}%)";
            var shared = await essentials.ShareTextAsync($"{brand.StoreName} Profit & Loss", summary);
            if (toaster is not null) await toaster.InfoAsync(shared ? "Report shared" : "Report copied to clipboard");
        }

        VisualNode WaterfallRow(string title, decimal amount, bool isTotal = false, bool emphasizeNegative = false, Color? accent = null)
        {
            var color = accent ?? (amount < 0m || emphasizeNegative ? BrandTheme.Danger : isTotal ? BrandTheme.Success : BrandTheme.TextPrimary);
            return Grid("Auto", "*,Auto",
                Label(title)
                    .TextColor(isTotal ? BrandTheme.TextPrimary : BrandTheme.TextSecondary)
                    .FontSize(isTotal ? 13 : 12)
                    .FontAttributes(isTotal ? FontAttributes.Bold : FontAttributes.None)
                    .GridColumn(0),
                Label(UiHelpers.Money(amount, currency))
                    .TextColor(color)
                    .FontSize(isTotal ? 14 : 12)
                    .FontAttributes(isTotal ? FontAttributes.Bold : FontAttributes.None)
                    .GridColumn(1)
            ).Padding(0, isTotal ? 6 : 2);
        }

        VisualNode Divider() =>
            BoxView()
                .HeightRequest(1)
                .Color(BrandTheme.CardBorder)
                .Margin(0, 4);

        var label = ReportPageChrome.PeriodLabel(period, customStart, customEnd);

        return ScrollView(
            VStack(12,
                ReportPageChrome.Header(
                    "Profit & Loss (P&L)",
                    $"Structured income statement & period breakdown · {label}",
                    () => _onBack?.Invoke(),
                    () => LoadAsync(useCache: false),
                    ShareAsync,
                    loading,
                    tier: _tier),

                ReportPageChrome.PeriodBar(period, next =>
                {
                    setDateError(null);
                    setPeriod(next);
                }),

                period == "custom"
                    ? ReportPageChrome.CustomDateBar(startInput, endInput, setStartInput, setEndInput, ApplyCustomDates, dateError, _tier)
                    : null,

                error is not null
                    ? ReportPageChrome.ErrorBanner(error, () => _ = LoadAsync(useCache: false))
                    : null,

                report is not null
                    ? ReportPageChrome.KpiGrid(_tier,
                        UiHelpers.KpiTile("Net Revenue", UiHelpers.ShortMoney(report.Revenue, currency), $"Gross {UiHelpers.ShortMoney(report.GrossSales, currency)}", BrandTheme.Primary, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Gross Profit", UiHelpers.ShortMoney(grossProfit, currency), $"COGS {UiHelpers.ShortMoney(report.Cogs, currency)}", BrandTheme.Info, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("OpEx & Salaries", UiHelpers.ShortMoney(report.Expenses + report.Salaries, currency), $"Adv. paid {UiHelpers.ShortMoney(report.AdvancesPaid, currency)}", BrandTheme.Warning, _tier == LayoutTier.Phone),
                        UiHelpers.KpiTile("Net Profit", UiHelpers.ShortMoney(netProfit, currency), $"{netMarginPct:0.0}% net margin", netProfit >= 0m ? BrandTheme.Success : BrandTheme.Danger, _tier == LayoutTier.Phone))
                    : null,

                report is not null
                    ? UiHelpers.Card(
                        VStack(4,
                            Label("P&L Waterfall")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(15)
                                .FontAttributes(FontAttributes.Bold)
                                .Margin(0, 0, 0, 6),
                            WaterfallRow("Gross Sales", report.GrossSales, accent: BrandTheme.TextPrimary),
                            WaterfallRow("Less: Returns", -Math.Abs(report.Returns), emphasizeNegative: true),
                            WaterfallRow("Less: Discounts", -Math.Abs(report.Discount), emphasizeNegative: true),
                            Divider(),
                            WaterfallRow("Net Revenue", report.Revenue, isTotal: true, accent: BrandTheme.PrimaryText),
                            WaterfallRow("Less: Cost of Goods Sold (COGS)", -Math.Abs(report.Cogs), emphasizeNegative: true),
                            Divider(),
                            WaterfallRow("Gross Profit", grossProfit, isTotal: true, accent: grossProfit >= 0m ? BrandTheme.Success : BrandTheme.Danger),
                            report.DeliveryIncome != 0m ? WaterfallRow("Add: Delivery Income", report.DeliveryIncome, accent: BrandTheme.Success) : null,
                            report.DeliveryFines != 0m ? WaterfallRow("Less: Delivery Fines", -Math.Abs(report.DeliveryFines), emphasizeNegative: true) : null,
                            report.StockVariance != 0m ? WaterfallRow("Stock Variance", report.StockVariance, accent: report.StockVariance >= 0m ? BrandTheme.Info : BrandTheme.Danger) : null,
                            WaterfallRow("Less: Operating Expenses", -Math.Abs(report.Expenses), emphasizeNegative: true),
                            WaterfallRow("Less: Salaries & Payroll", -Math.Abs(report.Salaries), emphasizeNegative: true),
                            Divider(),
                            WaterfallRow("Net Profit", netProfit, isTotal: true, accent: netProfit >= 0m ? BrandTheme.Success : BrandTheme.Danger),
                            report.AdvancesPaid != 0m
                                ? Label($"Note: Cash advances paid in period ({UiHelpers.Money(report.AdvancesPaid, currency)}) are tracked separately from salary expense.")
                                    .TextColor(BrandTheme.TextMuted)
                                    .FontSize(11)
                                    .Margin(0, 6, 0, 0)
                                : null
                        ),
                        padding: 18)
                    : null,

                VStack(6,
                    Label("Period Breakdown")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(14)
                        .FontAttributes(FontAttributes.Bold),
                    ContentView(
                        new ShinyDataGrid<ProfitPeriod>()
                            .ItemsSource(report?.Periods ?? [])
                            .Columns($"report:pnl:{_tier}:{BrandTheme.IsDark}:{currency}", () =>
                            {
                                var cols = new List<DataGridColumn>
                                {
                                    new() { Title = "Period", Width = new GridLength(1.2, GridUnitType.Star), ValueGetter = x => ((ProfitPeriod)x).Label },
                                    new() { Title = "Revenue", Width = new GridLength(1.05, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((ProfitPeriod)x).Revenue, TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—" }
                                };
                                if (_tier != LayoutTier.Phone)
                                {
                                    cols.Add(new() { Title = "COGS", Width = new GridLength(1.0, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((ProfitPeriod)x).Cogs, TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—" });
                                    cols.Add(new() { Title = "Expenses", Width = new GridLength(1.0, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((ProfitPeriod)x).Expenses, TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—" });
                                    cols.Add(new() { Title = "Salaries", Width = new GridLength(1.0, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((ProfitPeriod)x).Salaries, TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—" });
                                }
                                cols.Add(new()
                                {
                                    Title = "Net Profit",
                                    Width = new GridLength(1.1, GridUnitType.Star),
                                    Alignment = DataGridCellAlignment.End,
                                    ValueGetter = x =>
                                    {
                                        var p = (ProfitPeriod)x;
                                        return p.Revenue - p.Cogs + p.DeliveryIncome - p.DeliveryFines + p.StockVariance - p.Expenses - p.Salaries;
                                    },
                                    TextFormatter = v => v is decimal np ? UiHelpers.Money(np, currency) : "—",
                                    CellStyle = x =>
                                    {
                                        var p = (ProfitPeriod)x;
                                        var np = p.Revenue - p.Cogs + p.DeliveryIncome - p.DeliveryFines + p.StockVariance - p.Expenses - p.Salaries;
                                        return new DataGridCellStyle
                                        {
                                            TextColor = np >= 0m ? BrandTheme.Success : BrandTheme.Danger,
                                            FontAttributes = FontAttributes.Bold
                                        };
                                    }
                                });
                                return cols;
                            })
                            .SortMode(DataGridSortMode.Single)
                            .FilterMode(DataGridFilterMode.Menu)
                            .Striped(true)
                            .Bordered(true)
                            .Dense(_tier == LayoutTier.Phone)
                            .IsLoading(loading)
                            .EmptyText("No period breakdown available")
                    )
                    .HeightRequest(280)
                )
            )
            .Padding(0, 0, 0, 24)
        );
    }
}
