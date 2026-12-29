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
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed class PulseView : HookComponent
{
    private LayoutTier _tier = LayoutTier.Desktop;
    private Action<string>? _onNavigate;

    public PulseView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public PulseView OnNavigate(Action<string> onNavigate)
    {
        _onNavigate = onNavigate;
        return this;
    }

    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var dashboardClient = Component.Services.GetRequiredService<IDashboardClient>();
        var cache = Component.Services.GetRequiredService<AppDataCache>();

        var (data, setData) = UseState<DashboardData?>(cache.Get<DashboardData>("dashboard"));
        var (pace, setPace) = UseState<DashboardMonthPaceResult?>(cache.Get<DashboardMonthPaceResult>("month_pace"));
        var (loading, setLoading) = UseState(cache.Get<DashboardData>("dashboard") is null);
        var (paceLoading, setPaceLoading) = UseState(false);
        var (error, setError) = UseState<string?>(null);
        var (feedTab, setFeedTab) = UseState("sales");

        var mountedRef = UseRef(true);
        var loadCtsRef = UseRef<CancellationTokenSource?>(null);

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

        async Task LoadAsync()
        {
            var prev = loadCtsRef.Current;
            loadCtsRef.Current = null;
            if (prev is not null)
            {
                prev.Cancel();
                prev.Dispose();
            }

            var cts = new CancellationTokenSource();
            loadCtsRef.Current = cts;
            var ct = cts.Token;

            SafeSet(() =>
            {
                setLoading(true);
                setError(null);
            });
            try
            {
                var fresh = await dashboardClient.GetDashboardAsync(ct);
                if (ct.IsCancellationRequested) return;
                cache.Set("dashboard", fresh);
                SafeSet(() => setData(fresh));
            }
            catch (OperationCanceledException)
            {
                return;
            }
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
                    SafeSet(() => setError($"Unable to load store pulse. {ex.Message}"));
                }
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setLoading(false));
                }
            }

            if (ct.IsCancellationRequested) return;

            SafeSet(() => setPaceLoading(true));
            try
            {
                var paceResult = await dashboardClient.GetMonthPaceAsync(ct);
                if (ct.IsCancellationRequested) return;
                cache.Set("month_pace", paceResult);
                SafeSet(() => setPace(paceResult));
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                // Month pace is secondary; keep pulse responsive if unavailable.
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setPaceLoading(false));
                }
            }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            _ = LoadAsync();

            return () =>
            {
                mountedRef.Current = false;
                var cts = loadCtsRef.Current;
                loadCtsRef.Current = null;
                if (cts is not null)
                {
                    cts.Cancel();
                    cts.Dispose();
                }
            };
        }, []);

        var compact = _tier == LayoutTier.Phone;
        var wide = _tier == LayoutTier.Desktop;
        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var username = session.CurrentSession?.Username ?? "Operator";
        var openDrawers = data?.OpenDrawersCount ?? 0;
        var totalDrawers = data?.TotalDrawersCount ?? 0;

        var alerts = new List<BusinessAlertItem>();
        if (data?.BusinessAlerts is { Count: > 0 }) alerts.AddRange(data.BusinessAlerts);
        if (pace?.Alerts is { Count: > 0 })
        {
            foreach (var a in pace.Alerts)
            {
                if (!alerts.Any(x => x.Title == a.Title && x.Detail == a.Detail))
                {
                    alerts.Add(a);
                }
            }
        }

        return new ScrollView
        {
            new VStack(spacing: compact ? 14 : 20)
        {
            // Greeting & Command Header
            UiHelpers.Card(
                new Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "*,Auto")
                {
                    new VStack(spacing: 6)
                    {
                        new HStack(spacing: 8)
                        {
                            new PillView()
                                .Text(data is not null ? data.BusinessDate.ToString("ddd, MMM d") : DateTime.Today.ToString("ddd, MMM d"))
                                .Type(PillType.Info)
                                .FontSize(10),
                            new Border
                            {
                                new HStack(spacing: 5)
                                {
                                    new BoxView()
                                        .WidthRequest(7)
                                        .HeightRequest(7)
                                        .CornerRadius(4)
                                        .Color(openDrawers > 0 ? BrandTheme.Success : BrandTheme.Warning)
                                        .VCenter(),
                                    new Label(totalDrawers > 0 ? $"{openDrawers}/{totalDrawers} drawers open" : "Drawer status ready")
                                        .TextColor(BrandTheme.TextSecondary)
                                        .FontSize(11)
                                        .VCenter()
                                }
                                .Padding(8, 3)
                            }
                            .BackgroundColor(BrandTheme.SurfaceSubtle)
                            .Stroke(BrandTheme.CardBorder)
                            .StrokeThickness(1)
                            .StrokeShape(new RoundRectangle().CornerRadius(99))
                        },
                        new Label($"{UiHelpers.GreetingForNow()}, {username}")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(compact ? 19 : 23)
                            .FontAttributes(FontAttributes.Bold),
                        new Label(data?.LocationName is { Length: > 0 } loc
                                ? $"Live store pulse for {loc}"
                                : "Real-time sales, cash drawer, stock, and business alerts.")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(13)
                    }
                    .GridColumn(0),

                    new HStack(spacing: 8)
                    {
                        new ShinyButton()
                            .Text(loading ? "Refreshing…" : "Refresh")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .IsBusy(loading)
                            .HeightRequest(38)
                            .OnClicked(LoadAsync),
                        new ShinyButton()
                            .Text("New Sale")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .HeightRequest(38)
                            .OnClicked(() => _onNavigate?.Invoke("pos"))
                    }
                    .VCenter()
                    .Margin(compact ? 0 : 12, compact ? 12 : 0, 0, 0)
                    .GridRow(compact ? 1 : 0)
                    .GridColumn(compact ? 0 : 1)
                },
                padding: compact ? 16 : 20),

            error is not null ? UiHelpers.ErrorBanner(error) : null,

            // Live KPI Strip (4-across on wide, 2x2 on compact/tablet)
            wide
                ? new Grid("Auto", "*,*,*,*")
                {
                    UiHelpers.KpiTile("Today's Sales", data is null ? "—" : UiHelpers.ShortMoney(data.TodaySales, currency), data is null ? "Loading…" : $"{data.TodayOrdersCount} orders completed", BrandTheme.Primary).GridColumn(0),
                    UiHelpers.KpiTile("Office Cash", data is null ? "—" : UiHelpers.ShortMoney(data.OfficeCash, currency), data?.BankBalance is { } bank ? $"Bank: {UiHelpers.ShortMoney(bank, currency)}" : "Cash drawer balance", BrandTheme.Success).GridColumn(1),
                    UiHelpers.KpiTile("Stock Alerts", data is null ? "—" : $"{data.OutOfStock} out", data is null ? "Checking levels…" : $"{data.StockAlertsCount} items need restock", data?.OutOfStock > 0 ? BrandTheme.Danger : BrandTheme.Warning).GridColumn(2),
                    UiHelpers.KpiTile(data?.StockValue is not null ? "Stock Value" : "Supplier Due",
                        data is null ? "—"
                            : data.StockValue is { } sv ? UiHelpers.ShortMoney(sv, currency)
                            : data.SupplierDue is { } sd ? UiHelpers.ShortMoney(sd, currency)
                            : $"{data.Items} SKUs",
                        data is null ? "Loading…" : $"{data.Items} items · {data.Stock:0.##} units",
                        BrandTheme.Info).GridColumn(3)
                }
                .ColumnSpacing(12)
                : new Grid("Auto,Auto", "*,*")
                {
                    UiHelpers.KpiTile("Today's Sales", data is null ? "—" : UiHelpers.ShortMoney(data.TodaySales, currency), data is null ? "Loading…" : $"{data.TodayOrdersCount} orders", BrandTheme.Primary, compact).GridRow(0).GridColumn(0),
                    UiHelpers.KpiTile("Office Cash", data is null ? "—" : UiHelpers.ShortMoney(data.OfficeCash, currency), data?.BankBalance is { } bank2 ? $"Bank {UiHelpers.ShortMoney(bank2, currency)}" : "Cash on hand", BrandTheme.Success, compact).GridRow(0).GridColumn(1),
                    UiHelpers.KpiTile("Stock Alerts", data is null ? "—" : $"{data.OutOfStock} out", data is null ? "Checking…" : $"{data.StockAlertsCount} low stock", data?.OutOfStock > 0 ? BrandTheme.Danger : BrandTheme.Warning, compact).GridRow(1).GridColumn(0),
                    UiHelpers.KpiTile(data?.StockValue is not null ? "Stock Value" : "Catalog",
                        data is null ? "—" : data.StockValue is { } sv2 ? UiHelpers.ShortMoney(sv2, currency) : $"{data.Items} SKUs",
                        data is null ? "Loading…" : $"{data.Stock:0.##} units",
                        BrandTheme.Info, compact).GridRow(1).GridColumn(1)
                }
                .RowSpacing(10)
                .ColumnSpacing(10),

            // Lazy Month Pace Card + Quick Actions Launchpad
            wide
                ? new Grid("Auto", "1.3*,1*")
                {
                    RenderMonthPaceCard(pace?.MonthPace, paceLoading, currency).GridColumn(0),
                    RenderQuickActions(compact).GridColumn(1)
                }
                .ColumnSpacing(14)
                : new VStack(spacing: 14)
                {
                    RenderMonthPaceCard(pace?.MonthPace, paceLoading, currency),
                    RenderQuickActions(compact)
                },

            // Segmented Feed Card (Recent Sales | Stock Alerts | Alerts)
            UiHelpers.Card(
                new VStack(spacing: 14)
                {
                    new Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "*,Auto")
                    {
                        new VStack(spacing: 2)
                        {
                            new Label("Store Activity Feed")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(16)
                                .FontAttributes(FontAttributes.Bold),
                            new Label("Recent transactions, low-stock items, and operational alerts.")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(12)
                        }
                        .GridColumn(0),

                        UiHelpers.SegmentedTabs(
                            [
                                ("sales", $"Sales ({data?.RecentSales.Count ?? 0})"),
                                ("stock", $"Stock ({data?.StockAlerts.Count ?? 0})"),
                                ("alerts", $"Alerts ({alerts.Count})")
                            ],
                            feedTab,
                            setFeedTab)
                        .Margin(0, compact ? 10 : 0, 0, 0)
                        .GridRow(compact ? 1 : 0)
                        .GridColumn(compact ? 0 : 1)
                    },

                    feedTab switch
                    {
                        "stock" => RenderStockAlertsFeed(data?.StockAlerts ?? []),
                        "alerts" => RenderBusinessAlertsFeed(alerts),
                        _ => RenderRecentSalesFeed(data?.RecentSales ?? [], currency)
                    }
                },
                padding: compact ? 14 : 20)
        }
        .Padding(compact ? 14 : 24)
        };
    }

    private VisualNode RenderMonthPaceCard(DashboardMonthPace? pace, bool loading, string currency)
    {
        var coverage = pace is null ? 0 : Math.Clamp((double)pace.BreakEvenCoveragePercent, 0, 100);
        var ratio = coverage / 100.0;

        return UiHelpers.Card(
            new VStack(spacing: 12)
            {
                new Grid("Auto", "*,Auto")
                {
                    new VStack(spacing: 2)
                    {
                        new Label("Month Pace")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(15)
                            .FontAttributes(FontAttributes.Bold),
                        new Label(pace is null
                                ? (loading ? "Calculating projection…" : "Month projection unavailable")
                                : $"Day {pace.ElapsedCalendarDays} of {pace.TotalCalendarDays} · Avg {UiHelpers.ShortMoney(pace.AverageDailySales, currency)}/day")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(12)
                    }
                    .GridColumn(0),

                    pace is not null
                        ? new PillView()
                            .Text(pace.HealthLabel)
                            .Type(pace.BreakEvenReached ? PillType.Success : PillType.Warning)
                            .FontSize(10)
                            .VCenter()
                            .GridColumn(1)
                        : null
                },

                pace is not null
                    ? new VStack(spacing: 10)
                    {
                        new Grid("Auto", "*,*")
                        {
                            new VStack(spacing: 2)
                            {
                                new Label("MTD Sales").TextColor(BrandTheme.TextMuted).FontSize(11),
                                new Label(UiHelpers.ShortMoney(pace.MtdSales, currency))
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(18)
                                    .FontAttributes(FontAttributes.Bold)
                            }.GridColumn(0),
                            new VStack(spacing: 2)
                            {
                                new Label("Projected Month").TextColor(BrandTheme.TextMuted).FontSize(11),
                                new Label(UiHelpers.ShortMoney(pace.ProjectedSales, currency))
                                    .TextColor(BrandTheme.PrimaryText)
                                    .FontSize(18)
                                    .FontAttributes(FontAttributes.Bold)
                            }.GridColumn(1)
                        },

                        new VStack(spacing: 5)
                        {
                            new Grid("Auto", "*,Auto")
                            {
                                new Label("Break-even coverage").TextColor(BrandTheme.TextSecondary).FontSize(12).GridColumn(0),
                                new Label($"{pace.BreakEvenCoveragePercent:0.#}%").TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold).GridColumn(1)
                            },
                            new Grid("8", $"{Math.Max(ratio, 0.02):0.###}*,{Math.Max(1.0 - ratio, 0.001):0.###}*")
                            {
                                new BoxView()
                                    .Color(pace.BreakEvenReached ? BrandTheme.Success : BrandTheme.Primary)
                                    .CornerRadius(4)
                                    .GridColumn(0),
                                new BoxView()
                                    .Color(BrandTheme.SurfaceSubtle)
                                    .CornerRadius(4)
                                    .GridColumn(1)
                            }
                        }
                    }
                    : UiHelpers.EmptyState(
                        loading ? "Crunching month pace…" : "No pace snapshot yet",
                        "Sales pace updates automatically once sales are recorded.")
            },
            padding: 18);
    }

    private VisualNode RenderQuickActions(bool compact)
    {
        var actions = new (string Key, string Title, string Hint, Color Accent)[]
        {
            ("pos", "Express POS", "Barcode & checkout", BrandTheme.Primary),
            ("stock", "Stock & Barcodes", "Inventory inspector", BrandTheme.Success),
            ("money", "Cash Drawer", "Count & expenses", BrandTheme.Warning),
            ("customers", "Customers", "Dues & ledgers", BrandTheme.Info),
            ("suppliers", "Suppliers", "Payables & accounts", BrandTheme.Primary),
            ("reports", "Reports", "Sales & loss stats", BrandTheme.Success)
        };

        return UiHelpers.Card(
            new VStack(spacing: 12)
            {
                new Label("Quick Actions")
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(15)
                    .FontAttributes(FontAttributes.Bold),

                new Grid("Auto,Auto,Auto", "*,*")
                {
                    actions.Select((a, idx) =>
                        new Border
                        {
                            new HStack(spacing: 10)
                            {
                                new BoxView()
                                    .WidthRequest(8)
                                    .HeightRequest(28)
                                    .CornerRadius(4)
                                    .Color(a.Accent)
                                    .VCenter(),
                                new VStack(spacing: 1)
                                {
                                    new Label(a.Title)
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(compact ? 12 : 13)
                                        .FontAttributes(FontAttributes.Bold)
                                        .LineBreakMode(LineBreakMode.TailTruncation),
                                    new Label(a.Hint)
                                        .TextColor(BrandTheme.TextMuted)
                                        .FontSize(10)
                                        .LineBreakMode(LineBreakMode.TailTruncation)
                                }
                                .VCenter()
                            }
                            .Padding(10, 9)
                        }
                        .BackgroundColor(BrandTheme.CardElevated)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                        .GridRow(idx / 2)
                        .GridColumn(idx % 2)
                        .OnTapped(() => _onNavigate?.Invoke(a.Key)))
                }
                .RowSpacing(8)
                .ColumnSpacing(8)
            },
            padding: 18);
    }

    private static VisualNode RenderRecentSalesFeed(IReadOnlyList<RecentSaleRow> sales, string currency)
    {
        if (sales.Count == 0)
        {
            return UiHelpers.EmptyState("No recent sales", "Completed POS receipts will appear here live.");
        }

        return new VStack(spacing: 8)
        {
            sales.Take(10).Select(row =>
                new Border
                {
                    new Grid("Auto", "*,Auto")
                    {
                        new VStack(spacing: 2)
                        {
                            new HStack(spacing: 8)
                            {
                                new Label(row.ReceiptNumber)
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(13)
                                    .FontAttributes(FontAttributes.Bold),
                                new PillView()
                                    .Text(row.PaymentMethod.ToString())
                                    .Type(PillType.Info)
                                    .FontSize(10)
                            },
                            new Label($"{row.Customer} · {row.ItemCount} items · {row.Cashier} · {row.SoldAt.ToLocalTime():HH:mm}")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                                .LineBreakMode(LineBreakMode.TailTruncation)
                        }
                        .GridColumn(0),

                        new Label(UiHelpers.Money(row.Total, currency))
                            .TextColor(BrandTheme.Success)
                            .FontSize(13)
                            .FontAttributes(FontAttributes.Bold)
                            .VCenter()
                            .GridColumn(1)
                    }
                    .Padding(12, 10)
                }
                .BackgroundColor(BrandTheme.CardElevated)
                .Stroke(BrandTheme.CardBorder)
                .StrokeThickness(1)
                .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ControlRadius)))
        };
    }

    private static VisualNode RenderStockAlertsFeed(IReadOnlyList<StockAlertItem> items)
    {
        if (items.Count == 0)
        {
            return UiHelpers.EmptyState("Stock levels healthy", "No items are currently below reorder threshold.");
        }

        return new VStack(spacing: 8)
        {
            items.Take(12).Select(item =>
                new Border
                {
                    new Grid("Auto", "*,Auto")
                    {
                        new VStack(spacing: 2)
                        {
                            new Label(item.Name)
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(13)
                                .FontAttributes(FontAttributes.Bold)
                                .LineBreakMode(LineBreakMode.TailTruncation),
                            new Label($"{item.Supplier} · {(string.IsNullOrWhiteSpace(item.Barcode) ? "No barcode" : item.Barcode)} · Reorder {item.ReorderLevel}")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                                .LineBreakMode(LineBreakMode.TailTruncation)
                        }
                        .GridColumn(0),

                        new PillView()
                            .Text($"{item.Stock:0.##} {item.Unit}")
                            .Type(item.Stock <= 0 ? PillType.Critical : PillType.Warning)
                            .FontSize(11)
                            .VCenter()
                            .GridColumn(1)
                    }
                    .Padding(12, 10)
                }
                .BackgroundColor(BrandTheme.CardElevated)
                .Stroke(BrandTheme.CardBorder)
                .StrokeThickness(1)
                .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ControlRadius)))
        };
    }

    private static VisualNode RenderBusinessAlertsFeed(IReadOnlyList<BusinessAlertItem> alerts)
    {
        if (alerts.Count == 0)
        {
            return UiHelpers.EmptyState("All clear", "No operational alerts require attention right now.");
        }

        return new VStack(spacing: 8)
        {
            alerts.Take(25).Select(alert =>
                new Border
                {
                    new Grid("Auto", "*,Auto")
                    {
                        new VStack(spacing: 2)
                        {
                            new Label(alert.Title)
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(13)
                                .FontAttributes(FontAttributes.Bold),
                            new Label(alert.Detail)
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(12)
                                .LineBreakMode(LineBreakMode.WordWrap)
                        }
                        .GridColumn(0),

                        new PillView()
                            .Text(alert.Severity.ToUpperInvariant())
                            .Type(alert.Severity.Equals("danger", StringComparison.OrdinalIgnoreCase) || alert.Severity.Equals("error", StringComparison.OrdinalIgnoreCase)
                                ? PillType.Critical
                                : alert.Severity.Equals("warning", StringComparison.OrdinalIgnoreCase)
                                    ? PillType.Warning
                                    : PillType.Info)
                            .FontSize(10)
                            .VCenter()
                            .GridColumn(1)
                    }
                    .Padding(12, 10)
                }
                .BackgroundColor(BrandTheme.CardElevated)
                .Stroke(BrandTheme.CardBorder)
                .StrokeThickness(1)
                .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ControlRadius)))
        };
    }
}
