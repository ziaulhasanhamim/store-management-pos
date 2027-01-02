using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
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

namespace POSApp.Maui.Components;

public sealed partial class FinanceReportView : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IFinanceBookClient _financeClient;
    [Inject] ISalesClient _salesClient;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] IToaster? _toaster;

    private LayoutTier _tier = LayoutTier.Desktop;

    public FinanceReportView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public override VisualNode Render()
    {

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var compact = _tier == LayoutTier.Phone;
        var pad = new Thickness(compact ? 14 : 20);
        var thisMonth = new DateOnly(DateTime.Today.Year, DateTime.Today.Month, 1);

        var (fromMonth, setFromMonth) = UseState(thisMonth.AddMonths(-2));
        var (toMonth, setToMonth) = UseState(thisMonth);
        var (locationId, setLocationId) = UseState<int?>(null);
        var (locations, setLocations) = UseState<IReadOnlyList<Lookup>>(_cache.Get<SalesOptions>("pos:options")?.Locations ?? []);
        var (tab, setTab) = UseState("profit");
        var (report, setReport) = UseState<FinancialMonthRange?>(_cache.Get<FinancialMonthRange>("money:report"));
        var (loading, setLoading) = UseState(false);
        var (exporting, setExporting) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var loadCtsRef = UseRef<CancellationTokenSource?>(null);

        async Task LoadAsync(DateOnly? overrideFrom = null, DateOnly? overrideTo = null, int? overrideLocId = -1)
        {
            var f = (overrideFrom ?? fromMonth).ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var t = (overrideTo ?? toMonth).ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var effectiveLoc = overrideLocId == -1 ? locationId : overrideLocId;
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);
            setLoading(true);
            setError(null);
            var res = await _financeClient.GetMonthRangeAsync(f, t, locationId: effectiveLoc, ct: CancellationToken.None).ToResultAsync(ct);
            if (!ct.IsCancellationRequested)
            {
                if (res.IsFailure)
                {
                    if (!res.IsCanceled()) setError(res.UserMessage("Unable to load finance report."));
                }
                else if (res.TryGetOk(out var data) && data is not null)
                {
                    if (!effectiveLoc.HasValue) _cache.Set("money:report", data);
                    setReport(data);
                }
                setLoading(false);
            }
            RequestCancellation.ReleaseOwned(loadCtsRef, cts);
        }

        UseEffect(() =>
        {
            _ = LoadAsync();
            if (locations.Count == 0)
            {
                _ = ResultTaskExtensions.TryAsync(async () =>
                {
                    var opts = await _salesClient.OptionsAsync();
                    if (opts.Locations.Length > 0) setLocations(opts.Locations);
                    return true;
                });
            }
            return () =>
            {
                RequestCancellation.CancelSlot(loadCtsRef);
            };
        }, []);

        void ApplyPreset(DateOnly from, DateOnly to)
        {
            setFromMonth(from);
            setToMonth(to);
            _ = LoadAsync(from, to);
        }

        void ShiftFromMonth(int delta)
        {
            var next = fromMonth.AddMonths(delta);
            setFromMonth(next);
            if (next > toMonth)
            {
                setToMonth(next);
                _ = LoadAsync(next, next);
            }
            else
            {
                _ = LoadAsync(next, toMonth);
            }
        }

        void ShiftToMonth(int delta)
        {
            var next = toMonth.AddMonths(delta);
            setToMonth(next);
            if (next < fromMonth)
            {
                setFromMonth(next);
                _ = LoadAsync(next, next);
            }
            else
            {
                _ = LoadAsync(fromMonth, next);
            }
        }

        async Task ExportExcelAsync()
        {
            if (exporting) return;
            var f = fromMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var t = toMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            setExporting(true);
            setError(null);
            var res = await ResultTaskExtensions.TryAsync(async () =>
            {
                var locQuery = locationId.HasValue ? $"&locationId={locationId.Value.ToString(CultureInfo.InvariantCulture)}" : string.Empty;
                var path = $"api/finance/report.xlsx?from={Uri.EscapeDataString(f)}&to={Uri.EscapeDataString(t)}{locQuery}";
                var (bytes, fileName) = await _financeClient.DownloadExcelAsync(path, CancellationToken.None);
                var shared = await _essentials.SaveAndShareFileAsync(fileName, bytes, "Finance Report");
                return (fileName, shared);
            });
            setExporting(false);
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError($"Export failed. {res.UserMessage()}");
                return;
            }
            if (_toaster is not null && res.TryGetOk(out var info))
            {
                await _toaster.SuccessAsync(info.shared ? $"Exported {info.fileName}" : $"Saved {info.fileName} to cache");
            }
        }

        var actual = report?.Actual;

        return ScrollView(
            VStack(14,
                UiHelpers.Card(
                    VStack(10,
                        new ShinyFlexLayout([
                            UiHelpers.Chip("This Month", fromMonth == thisMonth && toMonth == thisMonth,
                                () => ApplyPreset(thisMonth, thisMonth)),
                            UiHelpers.Chip("Last 3M", fromMonth == thisMonth.AddMonths(-2) && toMonth == thisMonth,
                                () => ApplyPreset(thisMonth.AddMonths(-2), thisMonth)),
                            UiHelpers.Chip("Last 6M", fromMonth == thisMonth.AddMonths(-5) && toMonth == thisMonth,
                                () => ApplyPreset(thisMonth.AddMonths(-5), thisMonth)),
                            UiHelpers.Chip("This Year", fromMonth == new DateOnly(thisMonth.Year, 1, 1) && toMonth == thisMonth,
                                () => ApplyPreset(new DateOnly(thisMonth.Year, 1, 1), thisMonth))
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                        locations.Count > 0
                            ? new ShinyFlexLayout([
                                UiHelpers.Chip("All Locations", !locationId.HasValue, () => { setLocationId(null); _ = LoadAsync(overrideLocId: null); }),
                                ..locations.Select(l => UiHelpers.Chip(l.Name, locationId == l.Id, () => { setLocationId(l.Id); _ = LoadAsync(overrideLocId: l.Id); }))
                            ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
                            : null,

                        new ShinyFlexLayout([
                            Border(
                                HStack(4,
                                    new ShinyButton().Text("←").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(32).WidthRequest(34).OnClicked(() => ShiftFromMonth(-1)),
                                    Label(fromMonth.ToString("MMM yyyy", CultureInfo.InvariantCulture))
                                        .TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold).WidthRequest(78).HorizontalTextAlignment(TextAlignment.Center).VCenter(),
                                    new ShinyButton().Text("→").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(32).WidthRequest(34).OnClicked(() => ShiftFromMonth(1))
                                ).Padding(4, 2)
                            ).BackgroundColor(BrandTheme.SurfaceSubtle).Stroke(BrandTheme.CardBorder).StrokeThickness(1).StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius)),
                            Label("to").TextColor(BrandTheme.TextMuted).FontSize(12).VCenter(),
                            Border(
                                HStack(4,
                                    new ShinyButton().Text("←").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(32).WidthRequest(34).OnClicked(() => ShiftToMonth(-1)),
                                    Label(toMonth.ToString("MMM yyyy", CultureInfo.InvariantCulture))
                                        .TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold).WidthRequest(78).HorizontalTextAlignment(TextAlignment.Center).VCenter(),
                                    new ShinyButton().Text("→").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(32).WidthRequest(34).OnClicked(() => ShiftToMonth(1))
                                ).Padding(4, 2)
                            ).BackgroundColor(BrandTheme.SurfaceSubtle).Stroke(BrandTheme.CardBorder).StrokeThickness(1).StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius)),
                            new ShinyButton().Text(loading ? "Loading…" : "Run Report").Type(ButtonType.Primary).Appearance(ButtonAppearance.Tonal).IsBusy(loading).HeightRequest(36).OnClicked(() => _ = LoadAsync()),
                            new ShinyButton().Text(exporting ? "Exporting…" : "Export Excel").Type(ButtonType.Primary).Appearance(ButtonAppearance.Filled).IsBusy(exporting).HeightRequest(36).OnClicked(ExportExcelAsync)
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(8).RowSpacing(6)
                    ),
                    padding: 12),

                error is not null ? UiHelpers.ErrorBanner(error) : null,

                report is null || actual is null
                    ? UiHelpers.EmptyState(loading ? "Loading finance report…" : "No report data", "Select a month range to analyze multi-month performance.")
                    : VStack(14,
                        compact
                            ? Grid("Auto,Auto,Auto", "*,*",
                                UiHelpers.KpiTile("Sales", UiHelpers.ShortMoney(actual.Sales, currency), $"{report.Months.Count} months", BrandTheme.Primary, true).GridRow(0).GridColumn(0),
                                UiHelpers.KpiTile("Gross Profit", UiHelpers.ShortMoney(actual.GrossProfit, currency), $"COGS {UiHelpers.ShortMoney(actual.Cogs, currency)}", BrandTheme.Info, true).GridRow(0).GridColumn(1),
                                UiHelpers.KpiTile("Expenses & Payroll", UiHelpers.ShortMoney(actual.Expenses + actual.Payroll, currency), $"Exp {UiHelpers.ShortMoney(actual.Expenses, currency)}", BrandTheme.Warning, true).GridRow(1).GridColumn(0),
                                UiHelpers.KpiTile("Net Profit", UiHelpers.ShortMoney(actual.NetProfit, currency), actual.NetProfit >= 0 ? "Profitable" : "Net loss", actual.NetProfit >= 0 ? BrandTheme.Success : BrandTheme.Danger, true).GridRow(1).GridColumn(1),
                                UiHelpers.KpiTile("Stock Var", UiHelpers.ShortMoney(actual.StockVariance, currency), "Inventory adj", BrandTheme.Info, true).GridRow(2).GridColumn(0),
                                UiHelpers.KpiTile("Cash Var", UiHelpers.ShortMoney(actual.CashVariance, currency), "Count variances", actual.CashVariance >= 0 ? BrandTheme.Success : BrandTheme.Danger, true).GridRow(2).GridColumn(1)
                            ).RowSpacing(8).ColumnSpacing(8)
                            : Grid("Auto", "*,*,*,*,*",
                                UiHelpers.KpiTile("Total Sales", UiHelpers.ShortMoney(actual.Sales, currency), $"{report.First:MMM yyyy} – {report.Last:MMM yyyy}", BrandTheme.Primary).GridColumn(0),
                                UiHelpers.KpiTile("Gross Profit", UiHelpers.ShortMoney(actual.GrossProfit, currency), $"COGS {UiHelpers.ShortMoney(actual.Cogs, currency)}", BrandTheme.Info).GridColumn(1),
                                UiHelpers.KpiTile("Expenses & Payroll", UiHelpers.ShortMoney(actual.Expenses + actual.Payroll, currency), $"Exp {UiHelpers.ShortMoney(actual.Expenses, currency)} · Pay {UiHelpers.ShortMoney(actual.Payroll, currency)}", BrandTheme.Warning).GridColumn(2),
                                UiHelpers.KpiTile("Net Profit", UiHelpers.ShortMoney(actual.NetProfit, currency), actual.NetProfit >= 0 ? "Positive" : "Loss", actual.NetProfit >= 0 ? BrandTheme.Success : BrandTheme.Danger).GridColumn(3),
                                UiHelpers.KpiTile("Variances", UiHelpers.ShortMoney(actual.StockVariance + actual.CashVariance, currency), $"Stk {UiHelpers.ShortMoney(actual.StockVariance, currency)} · Csh {UiHelpers.ShortMoney(actual.CashVariance, currency)}", (actual.StockVariance + actual.CashVariance) >= 0 ? BrandTheme.Success : BrandTheme.Danger).GridColumn(4)
                            ).ColumnSpacing(10),

                        new ShinyFlexLayout([
                            UiHelpers.Chip("Profit", tab == "profit", () => setTab("profit")),
                            UiHelpers.Chip("Expenses", tab == "expenses", () => setTab("expenses")),
                            UiHelpers.Chip("Stock", tab == "stock", () => setTab("stock")),
                            UiHelpers.Chip("Deliveries", tab == "deliveries", () => setTab("deliveries")),
                            UiHelpers.Chip("Cash", tab == "cash", () => setTab("cash")),
                            UiHelpers.Chip("Accounts", tab == "accounts", () => setTab("accounts"))
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                        tab switch
                        {
                            "expenses" => RenderExpensesSection(report.Activity.Expenses, currency),
                            "stock" => RenderStockSection(report.Activity, currency),
                            "deliveries" => RenderDeliveriesSection(report.Activity.Delivery, currency),
                            "cash" => RenderCashSection(report.Activity, currency),
                            "accounts" => RenderAccountsSection(report.Activity, currency),
                            _ => RenderProfitSection(report, currency)
                        }
                    )
            ).Padding(pad)
        );
    }

    private static VisualNode RenderProfitSection(FinancialMonthRange report, string currency) =>
        UiHelpers.Card(
            VStack(8,
                Label($"Monthly Profit Summary ({report.Months.Count} months)")
                    .TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                report.Months.Count == 0
                    ? UiHelpers.EmptyState("No months in range", "Choose a different range.")
                    : VStack(6,
                        report.Months.Select(m =>
                            Border(
                                Grid("Auto", "*,Auto,Auto,Auto",
                                    Label(m.Month.ToString("MMM yyyy")).TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold).GridColumn(0),
                                    Label($"Sales {UiHelpers.ShortMoney(m.Actual.Sales, currency)}").TextColor(BrandTheme.TextSecondary).FontSize(11).Margin(8, 0).GridColumn(1),
                                    Label($"Exp {UiHelpers.ShortMoney(m.Actual.Expenses + m.Actual.Payroll, currency)}").TextColor(BrandTheme.Warning).FontSize(11).Margin(8, 0).GridColumn(2),
                                    Label($"Net {UiHelpers.ShortMoney(m.Actual.NetProfit, currency)}").TextColor(m.Actual.NetProfit >= 0 ? BrandTheme.Success : BrandTheme.Danger).FontSize(12).FontAttributes(FontAttributes.Bold).GridColumn(3)
                                ).Padding(10, 7)
                            ).BackgroundColor(BrandTheme.CardElevated).Stroke(BrandTheme.CardBorder).StrokeThickness(1).StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                    )
            ),
            padding: 16);

    private static VisualNode RenderExpensesSection(IReadOnlyList<FinanceExpenseLine> lines, string currency) =>
        UiHelpers.Card(
            VStack(8,
                Label($"Expense Lines ({lines.Count}) · Total {UiHelpers.Money(lines.Sum(l => l.Amount), currency)}")
                    .TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                lines.Count == 0
                    ? UiHelpers.EmptyState("No expenses in range", "Logged expenses will appear here.")
                    : VStack(6,
                        lines.Take(60).Select(l =>
                            Border(
                                Grid("Auto", "*,Auto",
                                    VStack(1,
                                        Label($"{l.Category} · {l.Location}").TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold),
                                        Label($"{l.Date:MMM d, yyyy} · {l.Method} {(string.IsNullOrWhiteSpace(l.Notes) ? "" : $"· {l.Notes}")}")
                                            .TextColor(BrandTheme.TextMuted).FontSize(11).LineBreakMode(LineBreakMode.TailTruncation)
                                    ).GridColumn(0),
                                    Label(UiHelpers.Money(l.Amount, currency)).TextColor(BrandTheme.Danger).FontSize(12).FontAttributes(FontAttributes.Bold).VCenter().GridColumn(1)
                                ).Padding(10, 6)
                            ).BackgroundColor(BrandTheme.CardElevated).Stroke(BrandTheme.CardBorder).StrokeThickness(1).StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                    )
            ),
            padding: 16);

    private static VisualNode RenderStockSection(FinanceReportActivity activity, string currency) =>
        VStack(12,
            UiHelpers.Card(
                VStack(8,
                    Label("Stock Variance Summary").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                    UiHelpers.InfoRow("Damage & Waste", UiHelpers.Money(activity.DamageAndWaste, currency), BrandTheme.Danger),
                    UiHelpers.InfoRow("Stocktake Shortages", UiHelpers.Money(activity.StocktakeShortages, currency), BrandTheme.Warning),
                    UiHelpers.InfoRow("Stocktake Overages", UiHelpers.Money(activity.StocktakeOverages, currency), BrandTheme.Success),
                    UiHelpers.InfoRow("Other Stock Variance", UiHelpers.Money(activity.OtherStockVariance, currency)),
                    UiHelpers.InfoRow("Transfers / Stocktakes", $"{activity.StockTransfers.Count} transfers · {activity.Stocktakes.Count} takes")
                ),
                padding: 16),
            activity.StockMovements.Count > 0
                ? UiHelpers.Card(
                    VStack(6,
                        [
                            Label($"Stock Movements ({activity.StockMovements.Count})").TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                            ..activity.StockMovements.Take(40).Select(m =>
                                Border(
                                    Grid("Auto", "*,Auto",
                                        VStack(1,
                                            Label($"{m.Product} · {m.Reason}").TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold),
                                            Label($"{m.Date:MMM d} · {m.Location} · {m.Quantity:0.##} {m.Unit}").TextColor(BrandTheme.TextMuted).FontSize(11)
                                        ).GridColumn(0),
                                        Label(UiHelpers.Money(m.Value, currency)).TextColor(m.Value >= 0 ? BrandTheme.Success : BrandTheme.Danger).FontSize(12).FontAttributes(FontAttributes.Bold).VCenter().GridColumn(1)
                                    ).Padding(10, 6)
                                ).BackgroundColor(BrandTheme.CardElevated).Stroke(BrandTheme.CardBorder).StrokeThickness(1).StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                        ]
                    ),
                    padding: 14)
                : null
        );

    private static VisualNode RenderDeliveriesSection(FinanceDeliveryActivity? delivery, string currency)
    {
        if (delivery is null)
        {
            return UiHelpers.EmptyState("No delivery activity", "Online delivery orders are disabled or none occurred in this period.");
        }

        return VStack(12,
            UiHelpers.Card(
                VStack(8,
                    Label("Delivery Contribution Summary").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                    UiHelpers.InfoRow("Orders", $"{delivery.Orders.Count} orders"),
                    UiHelpers.InfoRow("Product Sales", UiHelpers.Money(delivery.ProductSales, currency)),
                    UiHelpers.InfoRow("Product Cost", UiHelpers.Money(delivery.ProductCost, currency)),
                    UiHelpers.InfoRow("Delivery Charges", UiHelpers.Money(delivery.DeliveryCharges, currency)),
                    UiHelpers.InfoRow("Return Fines", UiHelpers.Money(delivery.ReturnFines, currency)),
                    UiHelpers.InfoRow("Shipping Result", UiHelpers.Money(delivery.ShippingResult, currency)),
                    UiHelpers.InfoRow("Net Contribution", UiHelpers.Money(delivery.NetContribution, currency), delivery.NetContribution >= 0 ? BrandTheme.Success : BrandTheme.Danger)
                ),
                padding: 16),
            delivery.Orders.Count > 0
                ? UiHelpers.Card(
                    VStack(6,
                        [
                            Label($"Delivery Orders ({delivery.Orders.Count})").TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                            ..delivery.Orders.Take(40).Select(o =>
                                UiHelpers.InfoRow($"{o.Date:MMM d} · {o.Receipt} ({o.Courier ?? "Direct"})", UiHelpers.Money(o.ProductSales, currency)))
                        ]
                    ),
                    padding: 14)
                : null
        );
    }

    private static VisualNode RenderCashSection(FinanceReportActivity activity, string currency) =>
        VStack(12,
            UiHelpers.Card(
                VStack(8,
                    Label("Cash Count & Variance Summary").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                    UiHelpers.InfoRow("Cash Counts", $"{activity.CashCounts.Count} counts"),
                    UiHelpers.InfoRow("Cash Shortages", UiHelpers.Money(activity.CashShortages, currency), BrandTheme.Danger),
                    UiHelpers.InfoRow("Cash Overages", UiHelpers.Money(activity.CashOverages, currency), BrandTheme.Success)
                ),
                padding: 16),
            activity.CashCounts.Count > 0
                ? UiHelpers.Card(
                    VStack(6,
                        [
                            Label("Recent Counts").TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                            ..activity.CashCounts.Take(40).Select(c =>
                                Border(
                                    Grid("Auto", "*,Auto",
                                        VStack(1,
                                            Label($"{c.Location} · {c.Status}").TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold),
                                            Label($"{c.Date:MMM d, yyyy} · Exp {UiHelpers.ShortMoney(c.Expected, currency)} · Cnt {UiHelpers.ShortMoney(c.Counted, currency)}")
                                                .TextColor(BrandTheme.TextMuted).FontSize(11)
                                        ).GridColumn(0),
                                        Label(UiHelpers.Money(c.Difference, currency)).TextColor(c.Difference < 0 ? BrandTheme.Danger : c.Difference > 0 ? BrandTheme.Success : BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold).VCenter().GridColumn(1)
                                    ).Padding(10, 6)
                                ).BackgroundColor(BrandTheme.CardElevated).Stroke(BrandTheme.CardBorder).StrokeThickness(1).StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                        ]
                    ),
                    padding: 14)
                : null
        );

    private static VisualNode RenderAccountsSection(FinanceReportActivity activity, string currency) =>
        VStack(12,
            activity.MoneyFlows.Count > 0
                ? UiHelpers.Card(
                    VStack(6,
                        [
                            Label($"Money Flows ({activity.MoneyFlows.Count})").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                            ..activity.MoneyFlows.Select(f =>
                                Border(
                                    Grid("Auto", "*,Auto",
                                        VStack(1,
                                            Label($"{f.Account} · {f.Activity}").TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold),
                                            Label($"In {UiHelpers.Money(f.In, currency)} · Out {UiHelpers.Money(f.Out, currency)}")
                                                .TextColor(BrandTheme.TextMuted).FontSize(11)
                                        ).GridColumn(0),
                                        Label(UiHelpers.Money(f.Net, currency)).TextColor(f.Net >= 0 ? BrandTheme.Success : BrandTheme.Danger).FontSize(12).FontAttributes(FontAttributes.Bold).VCenter().GridColumn(1)
                                    ).Padding(10, 6)
                                ).BackgroundColor(BrandTheme.CardElevated).Stroke(BrandTheme.CardBorder).StrokeThickness(1).StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                        ]
                    ),
                    padding: 16)
                : null,

            activity.PartyBalances.Count > 0
                ? UiHelpers.Card(
                    VStack(6,
                        [
                            Label($"Party Balances ({activity.PartyBalances.Count})").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                            ..activity.PartyBalances.Take(50).Select(p =>
                                UiHelpers.InfoRow($"{(p.IsSupplier ? "[Sup]" : "[Cust]")} {p.Name}", $"{UiHelpers.ShortMoney(p.Opening, currency)} → {UiHelpers.ShortMoney(p.Closing, currency)}"))
                        ]
                    ),
                    padding: 16)
                : UiHelpers.EmptyState("No account balances", "Account flows and balances will appear when data exists.")
        );
}
