using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Layouts;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Toast;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed class FinanceSummaryView : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;

    public FinanceSummaryView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var financeClient = Component.Services.GetRequiredService<IFinanceBookClient>();
        var cache = Component.Services.GetRequiredService<AppDataCache>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var compact = _tier == LayoutTier.Phone;
        var pad = new Thickness(compact ? 14 : 20);
        var today = DateOnly.FromDateTime(DateTime.Today);

        var (period, setPeriod) = UseState("day");
        var (dateText, setDateText) = UseState(today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var (locationId, setLocationId) = UseState<int?>(null);
        var (tab, setTab) = UseState("profit");
        var (summary, setSummary) = UseState<ClosingTotals?>(cache.Get<ClosingTotals>("money:summary"));
        var (loading, setLoading) = UseState(false);
        var (exporting, setExporting) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var mountedRef = UseRef(true);
        var loadCtsRef = UseRef<CancellationTokenSource?>(null);

        void SafeSet(Action update)
        {
            if (!mountedRef.Current) return;
            UiHelpers.OnMainThread(() =>
            {
                if (mountedRef.Current) update();
            });
        }

        DateOnly ParseDate() =>
            DateOnly.TryParseExact(dateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                ? d
                : today;

        async Task LoadAsync(DateOnly? overrideDate = null, string? overridePeriod = null, int? overrideLoc = null, bool useExplicitLoc = false)
        {
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);
            var targetDate = overrideDate ?? ParseDate();
            var targetPeriod = overridePeriod ?? period;
            var targetLoc = useExplicitLoc ? overrideLoc : locationId;

            SafeSet(() =>
            {
                setLoading(true);
                setError(null);
            });
            try
            {
                var res = await financeClient.GetSummaryAsync(
                    date: targetDate,
                    period: targetPeriod,
                    locationId: targetLoc,
                    includeForecast: targetPeriod == "month",
                    ct: CancellationToken.None);
                if (ct.IsCancellationRequested) return;
                cache.Set("money:summary", res);
                SafeSet(() => setSummary(res));
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (InventoryRequestException ex)
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setError(ex.Message));
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setError($"Unable to load summary. {ex.Message}"));
            }
            finally
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setLoading(false));
                RequestCancellation.ReleaseOwned(loadCtsRef, cts);
            }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            _ = LoadAsync();
            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(loadCtsRef);
            };
        }, []);

        void ShiftDate(int delta)
        {
            var d = ParseDate();
            var next = period == "month" ? d.AddMonths(delta) : d.AddDays(delta);
            var str = next.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            setDateText(str);
            _ = LoadAsync(overrideDate: next);
        }

        async Task ExportExcelAsync()
        {
            if (exporting) return;
            SafeSet(() =>
            {
                setExporting(true);
                setError(null);
            });
            try
            {
                var d = ParseDate();
                var path = $"api/finance/summary.xlsx?date={d:yyyy-MM-dd}&period={period}{(locationId.HasValue ? $"&locationId={locationId.Value}" : "")}";
                var (bytes, fileName) = await financeClient.DownloadExcelAsync(path, CancellationToken.None);
                var shared = await essentials.SaveAndShareFileAsync(fileName, bytes, $"Finance Summary ({period})");
                if (toaster is not null)
                {
                    await toaster.SuccessAsync(shared ? $"Exported {fileName}" : $"Saved {fileName} to cache");
                }
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Export failed. {ex.Message}"));
            }
            finally
            {
                SafeSet(() => setExporting(false));
            }
        }

        var grossProfit = (summary?.Revenue ?? 0m) - (summary?.Cogs ?? 0m);
        var totalSpend = (summary?.Expenses ?? 0m) + (summary?.Salaries ?? 0m);
        var netProfit = grossProfit
            + (summary?.DeliveryIncome ?? 0m)
            + (summary?.DeliveryFines ?? 0m)
            - totalSpend
            + (summary?.StockVariance ?? 0m)
            + (summary?.CashVariance ?? 0m);

        var forecast = period == "month" ? summary?.Monthly?.Forecast : null;

        return ScrollView(
            VStack(14,
                // Filter & export toolbar
                UiHelpers.Card(
                    VStack(10,
                        new ShinyFlexLayout([
                            UiHelpers.Chip("Day", period == "day", () => { setPeriod("day"); _ = LoadAsync(overridePeriod: "day"); }),
                            UiHelpers.Chip("Month", period == "month", () => { setPeriod("month"); _ = LoadAsync(overridePeriod: "month"); }),
                            new ShinyButton().Text("‹").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).WidthRequest(38).OnClicked(() => ShiftDate(-1)),
                            new ShinyTextEntry().Placeholder("YYYY-MM-DD").Text(dateText).OnTextChanged((_, e) => setDateText(e.NewTextValue ?? string.Empty)).WidthRequest(126).HeightRequest(34),
                            new ShinyButton().Text("›").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(34).WidthRequest(38).OnClicked(() => ShiftDate(1)),
                            new ShinyButton().Text("Today").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Tonal).HeightRequest(34).OnClicked(() =>
                            {
                                var str = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                                setDateText(str);
                                _ = LoadAsync(overrideDate: today);
                            }),
                            new ShinyButton().Text(loading ? "Loading…" : "Apply").Type(ButtonType.Primary).Appearance(ButtonAppearance.Tonal).IsBusy(loading).HeightRequest(34).OnClicked(() => _ = LoadAsync()),
                            new ShinyButton().Text(exporting ? "Exporting…" : "Export Excel").Type(ButtonType.Primary).Appearance(ButtonAppearance.Filled).IsBusy(exporting).HeightRequest(34).OnClicked(ExportExcelAsync)
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                        summary?.AvailableLocations.Count > 1
                            ? new ShinyFlexLayout([
                                UiHelpers.Chip("All Locations", !locationId.HasValue, () => { setLocationId(null); _ = LoadAsync(overrideLoc: null, useExplicitLoc: true); }),
                                ..summary.AvailableLocations.Select(loc => (VisualNode)UiHelpers.Chip(
                                    loc.Name,
                                    locationId == loc.Id,
                                    () => { setLocationId(loc.Id); _ = LoadAsync(overrideLoc: loc.Id, useExplicitLoc: true); }))
                            ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
                            : null
                    ),
                    padding: 12),

                error is not null ? UiHelpers.ErrorBanner(error) : null,

                summary is null
                    ? UiHelpers.EmptyState(loading ? "Loading summary…" : "No summary loaded", "Pick a date and period to view financials.")
                    : VStack(14,
                        // KPI strip
                        compact
                            ? Grid("Auto,Auto,Auto", "*,*",
                                UiHelpers.KpiTile("Revenue", UiHelpers.ShortMoney(summary.Revenue, currency), $"{summary.Start:MMM d} – {summary.End:MMM d}", BrandTheme.Primary, true).GridRow(0).GridColumn(0),
                                UiHelpers.KpiTile("Gross Profit", UiHelpers.ShortMoney(grossProfit, currency), $"COGS {UiHelpers.ShortMoney(summary.Cogs, currency)}", BrandTheme.Info, true).GridRow(0).GridColumn(1),
                                UiHelpers.KpiTile("Expenses & Payroll", UiHelpers.ShortMoney(totalSpend, currency), $"Exp {UiHelpers.ShortMoney(summary.Expenses, currency)}", BrandTheme.Warning, true).GridRow(1).GridColumn(0),
                                UiHelpers.KpiTile("Net Profit", UiHelpers.ShortMoney(netProfit, currency), netProfit >= 0 ? "Profitable" : "Net loss", netProfit >= 0 ? BrandTheme.Success : BrandTheme.Danger, true).GridRow(1).GridColumn(1),
                                UiHelpers.KpiTile("Closing Cash", UiHelpers.ShortMoney(summary.ClosingCash, currency), $"Open {UiHelpers.ShortMoney(summary.OpeningCash, currency)}", BrandTheme.Success, true).GridRow(2).GridColumn(0),
                                UiHelpers.KpiTile("Closing Bank", UiHelpers.ShortMoney(summary.ClosingBank, currency), $"Open {UiHelpers.ShortMoney(summary.OpeningBank, currency)}", BrandTheme.Primary, true).GridRow(2).GridColumn(1)
                            ).RowSpacing(8).ColumnSpacing(8)
                            : Grid("Auto,Auto", "*,*,*,*",
                                UiHelpers.KpiTile("Revenue", UiHelpers.ShortMoney(summary.Revenue, currency), $"{summary.Start:MMM d} – {summary.End:MMM d}", BrandTheme.Primary).GridRow(0).GridColumn(0),
                                UiHelpers.KpiTile("Gross Profit", UiHelpers.ShortMoney(grossProfit, currency), $"COGS {UiHelpers.ShortMoney(summary.Cogs, currency)}", BrandTheme.Info).GridRow(0).GridColumn(1),
                                UiHelpers.KpiTile("Expenses & Payroll", UiHelpers.ShortMoney(totalSpend, currency), $"Exp {UiHelpers.ShortMoney(summary.Expenses, currency)} · Pay {UiHelpers.ShortMoney(summary.Salaries, currency)}", BrandTheme.Warning).GridRow(0).GridColumn(2),
                                UiHelpers.KpiTile("Net Profit", UiHelpers.ShortMoney(netProfit, currency), netProfit >= 0 ? "Positive bottom line" : "Loss for period", netProfit >= 0 ? BrandTheme.Success : BrandTheme.Danger).GridRow(0).GridColumn(3),
                                UiHelpers.KpiTile("Closing Cash", UiHelpers.ShortMoney(summary.ClosingCash, currency), $"In {UiHelpers.ShortMoney(summary.CashIn, currency)} · Out {UiHelpers.ShortMoney(summary.CashOut, currency)}", BrandTheme.Success).GridRow(1).GridColumn(0),
                                UiHelpers.KpiTile("Closing Bank", UiHelpers.ShortMoney(summary.ClosingBank, currency), $"In {UiHelpers.ShortMoney(summary.BankIn, currency)} · Out {UiHelpers.ShortMoney(summary.BankOut, currency)}", BrandTheme.Primary).GridRow(1).GridColumn(1),
                                UiHelpers.KpiTile("Customer Due", UiHelpers.ShortMoney(summary.CustomerDue, currency), "Receivables", BrandTheme.Warning).GridRow(1).GridColumn(2),
                                UiHelpers.KpiTile("Supplier Due", UiHelpers.ShortMoney(summary.SupplierDue, currency), "Payables", BrandTheme.Danger).GridRow(1).GridColumn(3)
                            ).RowSpacing(10).ColumnSpacing(12),

                        // ML Forecast & Break-even Card (month view when available)
                        forecast is not null ? RenderForecastCard(forecast, currency, compact) : null,

                        // Tab selector
                        new ShinyFlexLayout([
                            UiHelpers.Chip("Profit", tab == "profit", () => setTab("profit")),
                            UiHelpers.Chip("Payments", tab == "payments", () => setTab("payments")),
                            UiHelpers.Chip("Balances", tab == "balances", () => setTab("balances")),
                            UiHelpers.Chip("Suppliers", tab == "suppliers", () => setTab("suppliers")),
                            UiHelpers.Chip("Activity", tab == "activity", () => setTab("activity"))
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                        tab switch
                        {
                            "payments" => RenderPaymentsTab(summary, currency),
                            "balances" => RenderBalancesTab(summary, currency),
                            "suppliers" => RenderSuppliersTab(summary, currency),
                            "activity" => RenderActivityTab(summary, currency),
                            _ => RenderProfitTab(summary, grossProfit, totalSpend, netProfit, currency)
                        }
                    )
            ).Padding(pad)
        );
    }

    private static VisualNode RenderForecastCard(MonthlyProjectionSummary f, string currency, bool compact)
    {
        var bePct = Math.Clamp((double)(f.BreakEvenCoveragePercent / 100m), 0d, 1d);
        var healthPill = f.HealthStatus switch
        {
            "Ahead" or "Strong" => PillType.Success,
            "Behind" or "AtRisk" => PillType.Critical,
            _ => PillType.Info
        };

        return UiHelpers.Card(
            VStack(10,
                new ShinyFlexLayout([
                    Label("Forecast & Break-even")
                        .TextColor(BrandTheme.TextPrimary).FontSize(15).FontAttributes(FontAttributes.Bold).VCenter(),
                    new PillView().Text(f.HealthLabel).Type(healthPill).FontSize(10).VCenter(),
                    new PillView().Text(f.ConfidenceLabel).Type(PillType.Info).FontSize(10).VCenter()
                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6),

                Label($"{f.ForecastMethod} · {f.ElapsedTradingDays} trading days elapsed, {f.RemainingTradingDays} remaining")
                    .TextColor(BrandTheme.TextMuted).FontSize(11),

                compact
                    ? Grid("Auto,Auto", "*,*",
                        UiHelpers.KpiTile("Projected Sales", UiHelpers.ShortMoney(f.ProjectedSales, currency), $"Band {UiHelpers.ShortMoney(f.ProjectedSalesLow, currency)} – {UiHelpers.ShortMoney(f.ProjectedSalesHigh, currency)}", BrandTheme.Primary, true).GridRow(0).GridColumn(0),
                        UiHelpers.KpiTile("Projected Net Profit", UiHelpers.ShortMoney(f.ProjectedNetProfit, currency), $"Band {UiHelpers.ShortMoney(f.ProjectedNetProfitLow, currency)} – {UiHelpers.ShortMoney(f.ProjectedNetProfitHigh, currency)}", f.ProjectedNetProfit >= 0 ? BrandTheme.Success : BrandTheme.Danger, true).GridRow(0).GridColumn(1),
                        UiHelpers.KpiTile("Break-even", $"{f.BreakEvenCoveragePercent:0.#}%", f.BreakEvenReached ? "Reached" : (f.EstimatedBreakEvenDate?.ToString("MMM d") ?? "In progress"), f.BreakEvenReached ? BrandTheme.Success : BrandTheme.Warning, true).GridRow(1).GridColumnSpan(2)
                    ).RowSpacing(8).ColumnSpacing(8)
                    : Grid("Auto", "*,*,*",
                        UiHelpers.KpiTile("Projected Sales", UiHelpers.ShortMoney(f.ProjectedSales, currency), $"Range {UiHelpers.ShortMoney(f.ProjectedSalesLow, currency)} – {UiHelpers.ShortMoney(f.ProjectedSalesHigh, currency)}", BrandTheme.Primary).GridColumn(0),
                        UiHelpers.KpiTile("Projected Net Profit", UiHelpers.ShortMoney(f.ProjectedNetProfit, currency), $"Range {UiHelpers.ShortMoney(f.ProjectedNetProfitLow, currency)} – {UiHelpers.ShortMoney(f.ProjectedNetProfitHigh, currency)}", f.ProjectedNetProfit >= 0 ? BrandTheme.Success : BrandTheme.Danger).GridColumn(1),
                        UiHelpers.KpiTile("Break-even Coverage", $"{f.BreakEvenCoveragePercent:0.#}%", f.BreakEvenReached ? "Break-even reached!" : (f.EstimatedBreakEvenDate.HasValue ? $"Est. {f.EstimatedBreakEvenDate:MMM d}" : $"Need {UiHelpers.ShortMoney(f.FixedCostsEstimate, currency)}"), f.BreakEvenReached ? BrandTheme.Success : BrandTheme.Warning).GridColumn(2)
                    ).ColumnSpacing(10),

                VStack(4,
                    Grid("Auto", "*,Auto",
                        Label($"Contribution {UiHelpers.Money(f.ContributionToDate, currency)} vs fixed {UiHelpers.Money(f.FixedCostsEstimate, currency)}")
                            .TextColor(BrandTheme.TextSecondary).FontSize(11).GridColumn(0),
                        Label($"Avg daily {UiHelpers.ShortMoney(f.AverageDailySales, currency)}")
                            .TextColor(BrandTheme.TextMuted).FontSize(11).GridColumn(1)
                    ),
                    new ShinyProgressBar()
                        .Value(bePct)
                        .Minimum(0)
                        .Maximum(1)
                        .TrackHeight(8)
                        .CornerRadius(4)
                        .BarColor(f.BreakEvenReached ? BrandTheme.Success : BrandTheme.Primary)
                        .TrackColor(BrandTheme.SurfaceSubtle)
                ),

                f.Insights.Count > 0
                    ? VStack(3,
                        f.Insights.Take(4).Select(line =>
                            Label($"• {line}").TextColor(BrandTheme.TextSecondary).FontSize(12).LineBreakMode(LineBreakMode.WordWrap))
                    )
                    : null
            ),
            padding: 16,
            background: BrandTheme.CardSurface,
            border: BrandTheme.PrimarySoftBorder);
    }

    private static VisualNode RenderProfitTab(ClosingTotals s, decimal grossProfit, decimal totalSpend, decimal netProfit, string currency) =>
        VStack(12,
            UiHelpers.Card(
                VStack(8,
                    Label("Profit & Loss Breakdown").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                    UiHelpers.InfoRow("Revenue", UiHelpers.Money(s.Revenue, currency), BrandTheme.Primary),
                    UiHelpers.InfoRow("COGS", UiHelpers.Money(-s.Cogs, currency), BrandTheme.TextSecondary),
                    UiHelpers.InfoRow("Gross Profit", UiHelpers.Money(grossProfit, currency), grossProfit >= 0 ? BrandTheme.Success : BrandTheme.Danger),
                    s.DeliveryIncome != 0 || s.DeliveryFines != 0
                        ? UiHelpers.InfoRow("Delivery Net", UiHelpers.Money(s.DeliveryIncome + s.DeliveryFines, currency))
                        : null,
                    UiHelpers.InfoRow("Expenses", UiHelpers.Money(-s.Expenses, currency), BrandTheme.Danger),
                    UiHelpers.InfoRow("Payroll", UiHelpers.Money(-s.Salaries, currency), BrandTheme.Danger),
                    UiHelpers.InfoRow("Stock Variance", UiHelpers.Money(s.StockVariance, currency), s.StockVariance >= 0 ? BrandTheme.Success : BrandTheme.Danger),
                    UiHelpers.InfoRow("Cash Variance", UiHelpers.Money(s.CashVariance, currency), s.CashVariance >= 0 ? BrandTheme.Success : BrandTheme.Danger),
                    BoxView().HeightRequest(1).Color(BrandTheme.CardBorder).HFill(),
                    UiHelpers.InfoRow("Net Profit", UiHelpers.Money(netProfit, currency), netProfit >= 0 ? BrandTheme.Success : BrandTheme.Danger)
                ),
                padding: 16),

            s.LocationBreakdown.Count > 1
                ? UiHelpers.Card(
                    VStack(6,
                        [
                            Label("Location Breakdown").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                            ..s.LocationBreakdown.Select(loc =>
                                Border(
                                    Grid("Auto", "*,Auto,Auto",
                                        Label(loc.LocationName).TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold).GridColumn(0),
                                        Label($"Sales {UiHelpers.ShortMoney(loc.Sales, currency)}").TextColor(BrandTheme.TextSecondary).FontSize(12).Margin(8, 0).GridColumn(1),
                                        Label($"GP {UiHelpers.ShortMoney(loc.SalesProfit, currency)}").TextColor(loc.SalesProfit >= 0 ? BrandTheme.Success : BrandTheme.Danger).FontSize(12).FontAttributes(FontAttributes.Bold).GridColumn(2)
                                    ).Padding(10, 7)
                                ).BackgroundColor(BrandTheme.CardElevated).Stroke(BrandTheme.CardBorder).StrokeThickness(1).StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                        ]
                    ),
                    padding: 16)
                : null
        );

    private static VisualNode RenderPaymentsTab(ClosingTotals s, string currency)
    {
        var dayPayments = s.Daily?.Payments ?? [];
        var categories = s.Daily?.Categories ?? s.Monthly?.Categories ?? [];

        return VStack(12,
            UiHelpers.Card(
                VStack(8,
                    Label("Cash & Bank Flows").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                    UiHelpers.InfoRow("Cash In / Out", $"{UiHelpers.Money(s.CashIn, currency)} / {UiHelpers.Money(s.CashOut, currency)}"),
                    UiHelpers.InfoRow("Bank In / Out", $"{UiHelpers.Money(s.BankIn, currency)} / {UiHelpers.Money(s.BankOut, currency)}"),
                    UiHelpers.InfoRow("Sales Receipts", UiHelpers.Money(s.SalesReceipts, currency)),
                    UiHelpers.InfoRow("Customer Collections", UiHelpers.Money(s.CustomerCollections, currency)),
                    UiHelpers.InfoRow("Supplier Paid", UiHelpers.Money(s.SupplierPaid, currency)),
                    UiHelpers.InfoRow("Payroll Paid", UiHelpers.Money(s.PayrollPaid, currency)),
                    s.AwaitingPayout is not null
                        ? UiHelpers.InfoRow("Awaiting Clearing", UiHelpers.Money(s.AwaitingPayout.TotalAmount, currency), BrandTheme.Warning)
                        : null
                ),
                padding: 16),

            categories.Count > 0
                ? UiHelpers.Card(
                    VStack(6,
                        [
                            Label($"Expense Categories ({categories.Count})").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                            ..categories.OrderByDescending(c => c.Amount).Select(c =>
                                UiHelpers.InfoRow(c.Name, UiHelpers.Money(c.Amount, currency), BrandTheme.Danger))
                        ]
                    ),
                    padding: 16)
                : null,

            dayPayments.Count > 0
                ? UiHelpers.Card(
                    VStack(6,
                        [
                            Label($"Day Payments ({dayPayments.Count})").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                            ..dayPayments.Take(40).Select(p =>
                                Border(
                                    Grid("Auto", "*,Auto",
                                        VStack(1,
                                            Label($"{p.Type} · {p.Party}").TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold),
                                            Label($"{p.At.ToLocalTime():HH:mm} · {p.Account} · {p.Method} {(string.IsNullOrWhiteSpace(p.Notes) ? "" : $"· {p.Notes}")}")
                                                .TextColor(BrandTheme.TextMuted).FontSize(11).LineBreakMode(LineBreakMode.TailTruncation)
                                        ).GridColumn(0),
                                        Label(UiHelpers.Money(p.Amount, currency)).TextColor(p.Amount >= 0 ? BrandTheme.Success : BrandTheme.Danger).FontSize(12).FontAttributes(FontAttributes.Bold).VCenter().GridColumn(1)
                                    ).Padding(10, 7)
                                ).BackgroundColor(BrandTheme.CardElevated).Stroke(BrandTheme.CardBorder).StrokeThickness(1).StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                        ]
                    ),
                    padding: 16)
                : null
        );
    }

    private static VisualNode RenderBalancesTab(ClosingTotals s, string currency)
    {
        var openA = s.Monthly?.OpeningAssets;
        var closeA = s.Monthly?.ClosingAssets;

        return VStack(12,
            UiHelpers.Card(
                VStack(8,
                    Label("Position Summary").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                    UiHelpers.InfoRow("Opening Cash", UiHelpers.Money(s.OpeningCash, currency)),
                    UiHelpers.InfoRow("Closing Cash", UiHelpers.Money(s.ClosingCash, currency), BrandTheme.Success),
                    UiHelpers.InfoRow("Opening Bank", UiHelpers.Money(s.OpeningBank, currency)),
                    UiHelpers.InfoRow("Closing Bank", UiHelpers.Money(s.ClosingBank, currency), BrandTheme.Primary),
                    UiHelpers.InfoRow("Stock Value", UiHelpers.Money(s.StockValue, currency)),
                    UiHelpers.InfoRow("Customer Due", UiHelpers.Money(s.CustomerDue, currency), BrandTheme.Warning),
                    UiHelpers.InfoRow("Supplier Due", UiHelpers.Money(s.SupplierDue, currency), BrandTheme.Danger),
                    UiHelpers.InfoRow("Outstanding Debt", UiHelpers.Money(s.OutstandingDebt, currency), BrandTheme.Danger)
                ),
                padding: 16),

            openA is not null && closeA is not null
                ? UiHelpers.Card(
                    VStack(8,
                        Label("Monthly Net Asset Movement").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                        UiHelpers.InfoRow("Opening Net Assets", UiHelpers.Money(openA.NetAssets, currency)),
                        UiHelpers.InfoRow("Closing Net Assets", UiHelpers.Money(closeA.NetAssets, currency), BrandTheme.Primary),
                        UiHelpers.InfoRow("Asset Growth", UiHelpers.Money(closeA.NetAssets - openA.NetAssets, currency), closeA.NetAssets >= openA.NetAssets ? BrandTheme.Success : BrandTheme.Danger),
                        UiHelpers.InfoRow("In-Transit Stock", UiHelpers.Money(closeA.InTransitStock, currency)),
                        UiHelpers.InfoRow("Awaiting Clearing", UiHelpers.Money(closeA.AwaitingClearing, currency))
                    ),
                    padding: 16)
                : null
        );
    }

    private static VisualNode RenderSuppliersTab(ClosingTotals s, string currency)
    {
        var suppliers = s.Monthly?.Suppliers ?? [];
        return UiHelpers.Card(
            VStack(8,
                Label($"Supplier Summary ({suppliers.Count})").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                suppliers.Count == 0
                    ? UiHelpers.EmptyState("No monthly supplier breakdown", "Switch to Month view to inspect per-supplier purchases and payments.")
                    : VStack(6,
                        suppliers.Select(sup =>
                            Border(
                                Grid("Auto", "*,Auto",
                                    VStack(1,
                                        Label(sup.SupplierName).TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                                        Label($"Received {UiHelpers.Money(sup.StockReceived, currency)} · Paid {UiHelpers.Money(sup.PaymentsMade, currency)}")
                                            .TextColor(BrandTheme.TextMuted).FontSize(11)
                                    ).GridColumn(0),
                                    Label(UiHelpers.Money(sup.CurrentDue, currency))
                                        .TextColor(sup.CurrentDue > 0 ? BrandTheme.Warning : BrandTheme.Success)
                                        .FontSize(13).FontAttributes(FontAttributes.Bold).VCenter().GridColumn(1)
                                ).Padding(10, 7)
                            ).BackgroundColor(BrandTheme.CardElevated).Stroke(BrandTheme.CardBorder).StrokeThickness(1).StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                    )
            ),
            padding: 16);
    }

    private static VisualNode RenderActivityTab(ClosingTotals s, string currency)
    {
        var stock = s.Daily?.StockActivity;
        var days = s.Monthly?.Days ?? [];

        if (stock is not null)
        {
            return VStack(12,
                UiHelpers.Card(
                    VStack(8,
                        Label("Daily Stock Activity").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                        UiHelpers.InfoRow("Stock In", $"{stock.TotalStockInUnits:0.##} units · {UiHelpers.Money(stock.TotalStockInValue, currency)}", BrandTheme.Success),
                        UiHelpers.InfoRow("Stock Out", $"{stock.TotalStockOutUnits:0.##} units · {UiHelpers.Money(stock.TotalStockOutValue, currency)}", BrandTheme.Warning),
                        UiHelpers.InfoRow("Net Value Change", UiHelpers.Money(stock.NetStockValueChange, currency))
                    ),
                    padding: 16),
                stock.Inward.Count > 0
                    ? UiHelpers.Card(
                        VStack(6,
                            [
                                Label($"Inward Purchases ({stock.Inward.Count})").TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                                ..stock.Inward.Take(20).Select(item =>
                                    UiHelpers.InfoRow($"{item.PurchaseNumber} · {item.SupplierName}", UiHelpers.Money(item.TotalAmount, currency)))
                            ]
                        ),
                        padding: 14)
                    : null,
                stock.Outward.Count > 0
                    ? UiHelpers.Card(
                        VStack(6,
                            [
                                Label($"Outward Movements ({stock.Outward.Count})").TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                                ..stock.Outward.Take(20).Select(item =>
                                    UiHelpers.InfoRow($"{item.Type} · {item.Description}", UiHelpers.Money(item.TotalCostValue, currency)))
                            ]
                        ),
                        padding: 14)
                    : null
            );
        }

        return UiHelpers.Card(
            VStack(6,
                Label($"Daily Results ({days.Count})").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                days.Count == 0
                    ? UiHelpers.EmptyState("No daily activity", "Select another date or switch to Day view.")
                    : VStack(6,
                        days.Take(31).Select(day =>
                            Border(
                                Grid("Auto", "*,Auto,Auto",
                                    Label($"{day.Date:MMM d} ({day.Date:ddd})").TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold).GridColumn(0),
                                    Label($"Sales {UiHelpers.ShortMoney(day.Sales, currency)}").TextColor(BrandTheme.TextSecondary).FontSize(11).Margin(8, 0).GridColumn(1),
                                    Label($"Net {UiHelpers.ShortMoney(day.NetProfit, currency)}").TextColor(day.NetProfit >= 0 ? BrandTheme.Success : BrandTheme.Danger).FontSize(12).FontAttributes(FontAttributes.Bold).GridColumn(2)
                                ).Padding(10, 6)
                            ).BackgroundColor(BrandTheme.CardElevated).Stroke(BrandTheme.CardBorder).StrokeThickness(1).StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                    )
            ),
            padding: 16);
    }
}
