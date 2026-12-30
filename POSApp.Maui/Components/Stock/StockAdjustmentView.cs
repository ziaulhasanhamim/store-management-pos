using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Layouts;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Enums;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Dialogs;
using Shiny.Maui.Controls.Toast;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonGroupSelectionMode = Shiny.Maui.Controls.ButtonGroupSelectionMode;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using DataGridCellAlignment = Shiny.Maui.Controls.DataGrid.DataGridCellAlignment;
using DataGridCellStyle = Shiny.Maui.Controls.DataGrid.DataGridCellStyle;
using DataGridColumn = Shiny.Maui.Controls.DataGrid.DataGridColumn;
using DataGridFilterMode = Shiny.Maui.Controls.DataGrid.DataGridFilterMode;
using DataGridSelectionMode = Shiny.Maui.Controls.DataGrid.DataGridSelectionMode;
using DataGridSortMode = Shiny.Maui.Controls.DataGrid.DataGridSortMode;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed class StockAdjustmentView : HookComponent
{
    private sealed record AdjLine(StockAdjustmentProduct Product, string QtyText, string CostText);

    private static readonly StockAdjustmentReason[] NegativeReasons =
    [
        StockAdjustmentReason.Damaged,
        StockAdjustmentReason.Expired,
        StockAdjustmentReason.PromotionalGift,
        StockAdjustmentReason.StoreUse,
        StockAdjustmentReason.LossShrinkage
    ];

    private static readonly StockAdjustmentReason[] PositiveReasons =
    [
        StockAdjustmentReason.OpeningOrFound
    ];

    private LayoutTier _tier = LayoutTier.Desktop;

    public StockAdjustmentView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    private static decimal ParseAbsDecimal(string? text) =>
        decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var val) && val > 0m ? val : 0m;

    private static string ReasonLabel(StockAdjustmentReason reason) => reason switch
    {
        StockAdjustmentReason.Damaged => "Damaged",
        StockAdjustmentReason.Expired => "Expired",
        StockAdjustmentReason.PromotionalGift => "Promo / Gift",
        StockAdjustmentReason.StoreUse => "Store Use",
        StockAdjustmentReason.LossShrinkage => "Shrinkage",
        StockAdjustmentReason.OpeningOrFound => "Found / Opening",
        _ => reason.ToString()
    };

    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var adjClient = Component.Services.GetRequiredService<IStockAdjustmentClient>();
        var receivingClient = Component.Services.GetRequiredService<IReceivingClient>();
        var catalogClient = Component.Services.GetRequiredService<ICatalogClient>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var dialogs = Component.Services.GetService<IDialogService>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var canViewCost = session.CurrentSession?.HasPermission("ViewCostPrice") == true;
        var pad = _tier == LayoutTier.Phone ? 14 : 20;
        var splitDesktop = _tier == LayoutTier.Desktop;

        var (pane, setPane) = UseState("new"); // used on Tablet/Phone
        var (locations, setLocations) = UseState<IReadOnlyList<Lookup>>([]);
        var (locationId, setLocationId) = UseState<int?>(null);
        var (workingDate, setWorkingDate) = UseState(DateOnly.FromDateTime(DateTime.Today));

        var (isNegative, setIsNegative) = UseState(true);
        var (reason, setReason) = UseState(StockAdjustmentReason.Damaged);
        var (searchResults, setSearchResults) = UseState<IReadOnlyList<StockAdjustmentProduct>>([]);
        var (searching, setSearching) = UseState(false);

        var (lines, setLines) = UseState<List<AdjLine>>([]);
        var (notes, setNotes) = UseState(string.Empty);
        var (submitting, setSubmitting) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var (history, setHistory) = UseState<IReadOnlyList<StockAdjustmentHistory>>([]);
        var (loadingHistory, setLoadingHistory) = UseState(false);
        var (selectedDetail, setSelectedDetail) = UseState<StockAdjustmentDetail?>(null);
        var (loadingDetail, setLoadingDetail) = UseState(false);

        var queryRef = UseRef(string.Empty);
        var mountedRef = UseRef(true);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);
        var detailCtsRef = UseRef<CancellationTokenSource?>(null);

        void SafeSet(Action update)
        {
            if (!mountedRef.Current) return;
            UiHelpers.OnMainThread(() =>
            {
                if (mountedRef.Current) update();
            });
        }

        async Task LoadLocationsAsync()
        {
            try
            {
                var locsTask = catalogClient.GetLocationsAsync(CancellationToken.None);
                Task<ReceivingOptions?> optsTask = FetchOptsAsync(receivingClient);

                static async Task<ReceivingOptions?> FetchOptsAsync(IReceivingClient client)
                {
                    try { return await client.OptionsAsync(); }
                    catch { return null; }
                }

                await Task.WhenAll(locsTask, optsTask);
                var opts = await locsTask;
                var recvOpts = await optsTask;
                SafeSet(() =>
                {
                    setLocations(opts.Locations);
                    if (!locationId.HasValue)
                    {
                        setLocationId(opts.SelectedLocationId ?? opts.Locations.FirstOrDefault()?.Id);
                    }
                    if (recvOpts?.WorkingDate is { } wd)
                    {
                        setWorkingDate(wd);
                    }
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Unable to load locations. {ex.Message}"));
            }
        }

        async Task InspectAdjustmentAsync(int id)
        {
            var cts = RequestCancellation.Replace(detailCtsRef, out var ct);
            SafeSet(() =>
            {
                setLoadingDetail(true);
                setError(null);
            });
            try
            {
                var detail = await adjClient.ReadAsync(id, CancellationToken.None);
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setSelectedDetail(detail));
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setError($"Unable to load adjustment #{id}. {ex.Message}"));
                }
            }
            finally
            {
                if (!ct.IsCancellationRequested) SafeSet(() => setLoadingDetail(false));
                RequestCancellation.ReleaseOwned(detailCtsRef, cts);
            }
        }

        async Task LoadHistoryAsync()
        {
            SafeSet(() => setLoadingHistory(true));
            try
            {
                var paged = await adjClient.HistoryAsync(1, 50);
                SafeSet(() => setHistory(paged.Items));
            }
            catch { }
            finally
            {
                SafeSet(() => setLoadingHistory(false));
            }
        }

        async Task SearchProductsAsync(int locId, string q, CancellationToken ct)
        {
            SafeSet(() => setSearching(true));
            try
            {
                var found = await adjClient.SearchAsync(locId, q.Trim(), CancellationToken.None);
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setSearchResults(found));
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setError(ex.Message));
                }
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setSearching(false));
                }
            }
        }

        async Task DebouncedSearchAsync(int locId, string q)
        {
            var cts = RequestCancellation.Replace(searchCtsRef, out var ct);
            try
            {
                if (!await RequestCancellation.DelayAsync(220, ct)) return;
                await SearchProductsAsync(locId, q, ct);
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                RequestCancellation.ReleaseOwned(searchCtsRef, cts);
            }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            _ = LoadLocationsAsync();
            _ = LoadHistoryAsync();
            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(searchCtsRef);
                RequestCancellation.CancelSlot(detailCtsRef);
            };
        }, []);

        UseEffect(() =>
        {
            if (!locationId.HasValue) return;
            _ = DebouncedSearchAsync(locationId.Value, queryRef.Current);
        }, [locationId ?? 0]);

        void AddLine(StockAdjustmentProduct product)
        {
            setError(null);
            var next = new List<AdjLine>(lines);
            var idx = next.FindIndex(l => l.Product.Id == product.Id);
            if (idx >= 0)
            {
                var nextQty = ParseAbsDecimal(next[idx].QtyText) + 1m;
                next[idx] = next[idx] with { QtyText = nextQty.ToString("0.##", CultureInfo.InvariantCulture) };
            }
            else
            {
                next.Add(new AdjLine(product, "1", product.Cost.ToString("0.##", CultureInfo.InvariantCulture)));
            }
            setLines(next);
            essentials.HapticClick();
        }

        static decimal ParseNonNegCost(string? text) =>
            decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var val) && val >= 0m ? val : 0m;

        var sign = isNegative ? -1m : 1m;
        var totalImpact = lines.Sum(l => sign * ParseAbsDecimal(l.QtyText) * ParseNonNegCost(l.CostText));
        var availableReasons = isNegative ? NegativeReasons : PositiveReasons;

        async Task PostAdjustmentAsync()
        {
            if (submitting || !locationId.HasValue) return;
            if (lines.Count == 0 || lines.Any(l => ParseAbsDecimal(l.QtyText) <= 0m))
            {
                SafeSet(() => setError("Add at least one item with a positive quantity."));
                return;
            }

            var locName = locations.FirstOrDefault(l => l.Id == locationId.Value)?.Name ?? "Location";
            if (dialogs is not null)
            {
                var ok = await dialogs.Confirm(
                    "Post Stock Adjustment",
                    $"Post {ReasonLabel(reason)} adjustment ({lines.Count} line(s)) at {locName}?\nFinancial Impact: {UiHelpers.Money(totalImpact, currency)}",
                    "Post Adjustment",
                    "Cancel");
                if (!ok) return;
            }

            SafeSet(() =>
            {
                setSubmitting(true);
                setError(null);
            });
            try
            {
                var entries = lines.Select(l => new StockAdjustmentEntry(
                    l.Product.Id,
                    sign * ParseAbsDecimal(l.QtyText),
                    ParseNonNegCost(l.CostText))
                {
                    Reason = reason
                }).ToList();

                var cmd = new StockAdjustmentCommand(
                    RequestId: Guid.NewGuid(),
                    LocationId: locationId.Value,
                    Date: workingDate,
                    Notes: notes.Trim(),
                    Items: entries)
                {
                    Reason = reason
                };

                var result = await adjClient.CreateAsync(cmd);
                essentials.HapticLongPress();
                SafeSet(() =>
                {
                    setLines([]);
                    setNotes(string.Empty);
                });
                _ = LoadHistoryAsync();
                if (toaster is not null)
                {
                    await toaster.SuccessAsync($"Adjustment #{result.Id} posted ({result.ItemCount} items)");
                }
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Adjustment failed. {ex.Message}"));
            }
            finally
            {
                SafeSet(() => setSubmitting(false));
            }
        }

        IReadOnlyList<DataGridColumn> BuildHistoryColumns() =>
        [
            new()
            {
                Title = "#",
                PropertyName = nameof(StockAdjustmentHistory.Id),
                Width = new GridLength(0.6, GridUnitType.Star),
                ValueGetter = x => $"#{((StockAdjustmentHistory)x).Id}"
            },
            new()
            {
                Title = "Location",
                PropertyName = nameof(StockAdjustmentHistory.Location),
                Width = new GridLength(1.2, GridUnitType.Star),
                ValueGetter = x => ((StockAdjustmentHistory)x).Location
            },
            new()
            {
                Title = "Reason",
                PropertyName = nameof(StockAdjustmentHistory.Reason),
                Width = new GridLength(1.2, GridUnitType.Star),
                ValueGetter = x => ReasonLabel(((StockAdjustmentHistory)x).Reason)
            },
            new()
            {
                Title = "Date",
                PropertyName = nameof(StockAdjustmentHistory.Date),
                Width = new GridLength(1.0, GridUnitType.Star),
                ValueGetter = x => ((StockAdjustmentHistory)x).Date.ToString("yyyy-MM-dd")
            },
            new()
            {
                Title = "Value",
                PropertyName = nameof(StockAdjustmentHistory.Value),
                Width = new GridLength(1.1, GridUnitType.Star),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((StockAdjustmentHistory)x).Value,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                CellStyle = x => x is StockAdjustmentHistory h
                    ? new DataGridCellStyle
                    {
                        TextColor = h.Value < 0m ? BrandTheme.Danger : BrandTheme.Success,
                        FontAttributes = FontAttributes.Bold
                    }
                    : null
            }
        ];

        VisualNode RenderBuilder() =>
            Grid("Auto,Auto,Auto,*,Auto,Auto", "*",
                // Row 0: Direction + Reason chips
                VStack(8,
                    new ButtonGroup(
                    [
                        new ShinyButton().Text("Damage / Write-off (−)").HeightRequest(34),
                        new ShinyButton().Text("Found / Opening (+)").HeightRequest(34)
                    ])
                    .SelectionMode(ButtonGroupSelectionMode.Single)
                    .SelectedIndex(isNegative ? 0 : 1)
                    .OnSelectionChanged((_, e) =>
                    {
                        var neg = e.SelectedIndex != 1;
                        if (neg != isNegative)
                        {
                            setIsNegative(neg);
                            setReason(neg ? StockAdjustmentReason.Damaged : StockAdjustmentReason.OpeningOrFound);
                        }
                    }),

                    new ShinyFlexLayout([
                        ..availableReasons.Select(r =>
                            UiHelpers.Chip(ReasonLabel(r), reason == r, () => setReason(r)))
                    ])
                    .Wrap(FlexWrap.Wrap)
                    .ColumnSpacing(6)
                    .RowSpacing(6)
                )
                .GridRow(0),

                // Row 1: Location chips + working date pill
                new ShinyFlexLayout([
                    new PillView().Text(workingDate.ToString("yyyy-MM-dd")).Type(PillType.Info).FontSize(10),
                    ..locations.Select(loc =>
                        UiHelpers.Chip(loc.Name, locationId == loc.Id, () => setLocationId(loc.Id)))
                ])
                .Wrap(FlexWrap.Wrap)
                .ColumnSpacing(6)
                .RowSpacing(6)
                .GridRow(1),

                // Row 2: Product search + error banner
                VStack(6,
                    new ShinyTextEntry()
                        .Placeholder("Search product to adjust…")
                        .Text(queryRef.Current)
                        .OnTextChanged((_, e) =>
                        {
                            queryRef.Current = e.NewTextValue ?? string.Empty;
                            if (locationId.HasValue)
                            {
                                _ = DebouncedSearchAsync(locationId.Value, queryRef.Current);
                            }
                        })
                        .HeightRequest(42),
                    error is not null ? UiHelpers.ErrorBanner(error) : null
                )
                .GridRow(2),

                // Row 3: Bounded '*' virtualized product search results
                new ShinyVirtualizedGrid<StockAdjustmentProduct>()
                    .ItemsSource(searchResults)
                    .ColumnCount(1)
                    .ItemSpacing(6)
                    .CellPadding(new Thickness(0))
                    .EmptyText(searching ? "Searching…" : "No matching products")
                    .RenderItem(p =>
                    {
                        var meta = string.IsNullOrWhiteSpace(p.Barcode) ? p.Unit : $"{p.Barcode} · {p.Unit}";
                        return Border(
                            Grid("Auto", "*,Auto",
                                VStack(2,
                                    Label(p.Name)
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(13)
                                        .FontAttributes(FontAttributes.Bold)
                                        .LineBreakMode(LineBreakMode.TailTruncation),
                                    Label(meta)
                                        .TextColor(BrandTheme.TextMuted)
                                        .FontSize(11)
                                        .LineBreakMode(LineBreakMode.TailTruncation)
                                )
                                .VCenter()
                                .GridColumn(0),
                                Label($"{UiHelpers.Money(p.Cost, currency)} · +Add")
                                    .TextColor(BrandTheme.PrimaryText)
                                    .FontSize(12)
                                    .FontAttributes(FontAttributes.Bold)
                                    .HorizontalTextAlignment(TextAlignment.End)
                                    .VCenter()
                                    .GridColumn(1)
                            )
                            .ColumnSpacing(10)
                            .Padding(12, 8)
                        )
                        .BackgroundColor(BrandTheme.CardSurface)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius));
                    }, renderKey: currency)
                    .OnItemSelected(AddLine)
                    .GridRow(3),

                // Row 4: Selected lines preview + Notes (compact bounded scroll)
                lines.Count > 0
                    ? ScrollView(
                        VStack(6,
                            lines.Select(line =>
                            {
                                var absQty = ParseAbsDecimal(line.QtyText);
                                var signedQty = sign * absQty;
                                var lineCost = ParseNonNegCost(line.CostText);
                                var impact = signedQty * lineCost;
                                return Border(
                                    VStack(6,
                                        Grid("Auto", "*,Auto,Auto",
                                            VStack(1,
                                                Label(line.Product.Name)
                                                    .TextColor(BrandTheme.TextPrimary)
                                                    .FontSize(12)
                                                    .FontAttributes(FontAttributes.Bold)
                                                    .LineBreakMode(LineBreakMode.TailTruncation),
                                                canViewCost
                                                    ? Label($"Impact: {UiHelpers.Money(impact, currency)}")
                                                        .TextColor(isNegative ? BrandTheme.DangerSoftFg : BrandTheme.SuccessSoftFg)
                                                        .FontSize(10)
                                                    : null
                                            )
                                            .GridColumn(0),
                                            new PillView()
                                                .Text($"{signedQty:+0.##;-0.##;0}")
                                                .Type(isNegative ? PillType.Critical : PillType.Success)
                                                .FontSize(10)
                                                .VCenter()
                                                .GridColumn(1),
                                            Label("×")
                                                .TextColor(BrandTheme.Danger)
                                                .FontSize(15)
                                                .FontAttributes(FontAttributes.Bold)
                                                .VCenter()
                                                .Padding(6, 0)
                                                .OnTapped(() => setLines(lines.Where(l => l.Product.Id != line.Product.Id).ToList()))
                                                .GridColumn(2)
                                        ).ColumnSpacing(6),
                                        Grid("Auto", canViewCost ? "*,*" : "*",
                                            new ShinyTextEntry()
                                                .Placeholder("Qty")
                                                .Text(line.QtyText)
                                                .OnTextChanged((_, e) =>
                                                {
                                                    var v = e.NewTextValue ?? string.Empty;
                                                    setLines(lines.Select(l => l.Product.Id == line.Product.Id ? l with { QtyText = v } : l).ToList());
                                                })
                                                .HeightRequest(40)
                                                .GridColumn(0),
                                            canViewCost
                                                ? new ShinyTextEntry()
                                                    .Placeholder("Unit Cost")
                                                    .Text(line.CostText)
                                                    .OnTextChanged((_, e) =>
                                                    {
                                                        var v = e.NewTextValue ?? string.Empty;
                                                        setLines(lines.Select(l => l.Product.Id == line.Product.Id ? l with { CostText = v } : l).ToList());
                                                    })
                                                    .HeightRequest(40)
                                                    .GridColumn(1)
                                                : null
                                        ).ColumnSpacing(6)
                                    ).Padding(8, 6)
                                )
                                .BackgroundColor(BrandTheme.CardElevated)
                                .Stroke(BrandTheme.CardBorder)
                                .StrokeThickness(1)
                                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius));
                            })
                        )
                    )
                    .HeightRequest(Math.Min(220, lines.Count * 92 + 8))
                    .GridRow(4)
                    : null,

                // Row 5: Notes + Post Adjustment footer
                VStack(8,
                    new ShinyTextEntry()
                        .Placeholder("Adjustment notes (optional)…")
                        .Text(notes)
                        .OnTextChanged((_, e) => setNotes(e.NewTextValue ?? string.Empty))
                        .HeightRequest(40),
                    Grid("Auto", "*,Auto",
                        VStack(0,
                            Label($"{lines.Count} line(s)")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(10),
                            Label(UiHelpers.Money(totalImpact, currency))
                                .TextColor(totalImpact < 0m ? BrandTheme.DangerSoftFg : totalImpact > 0m ? BrandTheme.SuccessSoftFg : BrandTheme.TextPrimary)
                                .FontSize(14)
                                .FontAttributes(FontAttributes.Bold)
                        )
                        .VCenter()
                        .GridColumn(0),
                        new ShinyButton()
                            .Text(submitting ? "Posting…" : "Post Adjustment")
                            .Type(isNegative ? ButtonType.Critical : ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .IsBusy(submitting)
                            .HeightRequest(42)
                            .OnClicked(PostAdjustmentAsync)
                            .GridColumn(1)
                    )
                )
                .GridRow(5)
            )
            .RowSpacing(10);

        VisualNode RenderHistory()
        {
            if (selectedDetail is not null)
            {
                var d = selectedDetail;
                var totalVal = d.Items.Sum(i => i.Quantity * i.UnitCost);
                return UiHelpers.Card(
                    Grid("Auto,*,Auto", "*",
                        VStack(6,
                            Grid("Auto", "*,Auto",
                                VStack(1,
                                    Label($"Adjustment #{d.Id} · {d.Location}")
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(15)
                                        .FontAttributes(FontAttributes.Bold),
                                    Label($"{d.Date:yyyy-MM-dd} · {ReasonLabel(d.Reason)} · By {d.CreatedBy}")
                                        .TextColor(BrandTheme.TextSecondary)
                                        .FontSize(11)
                                ).GridColumn(0),
                                new ShinyButton()
                                    .Text("← History")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .HeightRequest(34)
                                    .OnClicked(() => setSelectedDetail(null))
                                    .GridColumn(1)
                            ),
                            !string.IsNullOrWhiteSpace(d.Notes)
                                ? Label(d.Notes).TextColor(BrandTheme.TextSecondary).FontSize(12)
                                : null
                        ).GridRow(0),

                        ScrollView(
                            VStack(6,
                                d.Items.Select(item =>
                                    Border(
                                        Grid("Auto", "*,Auto",
                                            VStack(1,
                                                Label(item.Product.Name)
                                                    .TextColor(BrandTheme.TextPrimary)
                                                    .FontSize(12)
                                                    .FontAttributes(FontAttributes.Bold),
                                                Label($"{ReasonLabel(item.Reason)} · {item.Product.Unit}")
                                                    .TextColor(BrandTheme.TextMuted)
                                                    .FontSize(10)
                                            ).GridColumn(0),
                                            VStack(1,
                                                Label($"{item.Quantity:+0.##;-0.##;0}")
                                                    .TextColor(item.Quantity < 0 ? BrandTheme.Danger : BrandTheme.Success)
                                                    .FontSize(12)
                                                    .FontAttributes(FontAttributes.Bold)
                                                    .HorizontalTextAlignment(TextAlignment.End),
                                                canViewCost
                                                    ? Label($"@{item.UnitCost:N2} = {item.Quantity * item.UnitCost:N2}")
                                                        .TextColor(BrandTheme.TextMuted)
                                                        .FontSize(10)
                                                        .HorizontalTextAlignment(TextAlignment.End)
                                                    : null
                                            ).VCenter().GridColumn(1)
                                        ).Padding(10, 7)
                                    )
                                    .BackgroundColor(BrandTheme.CardElevated)
                                    .Stroke(BrandTheme.CardBorder)
                                    .StrokeThickness(1)
                                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                            )
                        ).GridRow(1),

                        UiHelpers.InfoRow(
                            "Net Value Impact",
                            canViewCost ? UiHelpers.Money(totalVal, currency) : $"{d.Items.Count} item(s)",
                            totalVal < 0 ? BrandTheme.DangerSoftFg : BrandTheme.SuccessSoftFg)
                            .GridRow(2)
                    ).RowSpacing(10),
                    padding: 14);
            }

            return Grid("Auto,*", "*",
                Grid("Auto", "*,Auto",
                    Label("Recent Adjustments (tap row for details)")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(14)
                        .FontAttributes(FontAttributes.Bold)
                        .VCenter()
                        .GridColumn(0),
                    loadingDetail
                        ? new PillView().Text("Loading…").Type(PillType.Info).FontSize(10).VCenter().GridColumn(1)
                        : null
                ).GridRow(0),
                new ShinyDataGrid<StockAdjustmentHistory>()
                    .ItemsSource(history)
                    .Columns($"stock-adj:{_tier}:{currency}:{BrandTheme.IsDark}", BuildHistoryColumns)
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Toolbar)
                    .SelectionMode(DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(_tier == LayoutTier.Phone)
                    .IsLoading(loadingHistory)
                    .EmptyText("No adjustments posted yet")
                    .OnItemSelected(row =>
                    {
                        if (row is not null) _ = InspectAdjustmentAsync(row.Id);
                    })
                    .GridRow(1)
            )
            .RowSpacing(10);
        }

        if (splitDesktop)
        {
            return Grid("*", "1.15*,1*",
                RenderBuilder().GridColumn(0),
                RenderHistory().GridColumn(1)
            )
            .ColumnSpacing(16)
            .Padding(pad);
        }

        return Grid("Auto,*", "*",
            new ButtonGroup(
            [
                new ShinyButton().Text("New Adjustment").HeightRequest(34),
                new ShinyButton().Text($"History ({history.Count})").HeightRequest(34)
            ])
            .SelectionMode(ButtonGroupSelectionMode.Single)
            .SelectedIndex(pane == "history" ? 1 : 0)
            .OnSelectionChanged((_, e) => setPane(e.SelectedIndex == 1 ? "history" : "new"))
            .HStart()
            .GridRow(0),

            (pane == "history" ? RenderHistory() : RenderBuilder())
                .GridRow(1)
        )
        .RowSpacing(12)
        .Padding(pad);
    }
}
