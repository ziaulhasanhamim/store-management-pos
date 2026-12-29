using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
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
using NativeBorder = Microsoft.Maui.Controls.Border;
using NativeGrid = Microsoft.Maui.Controls.Grid;
using NativeLabel = Microsoft.Maui.Controls.Label;
using NativeRoundRectangle = Microsoft.Maui.Controls.Shapes.RoundRectangle;
using NativeVStack = Microsoft.Maui.Controls.VerticalStackLayout;
using NativeView = Microsoft.Maui.Controls.View;
using NativeColDef = Microsoft.Maui.Controls.ColumnDefinition;
using NativeLayoutOptions = Microsoft.Maui.Controls.LayoutOptions;

namespace POSApp.Maui.Components;

public sealed class StockAdjustmentView : HookComponent
{
    private sealed record AdjLine(StockAdjustmentProduct Product, string QtyText);

    private sealed class AdjProductCellRefs
    {
        public required NativeBorder Root;
        public required NativeLabel NameLabel;
        public required NativeLabel MetaLabel;
        public required NativeLabel CostLabel;
    }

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
        var catalogClient = Component.Services.GetRequiredService<ICatalogClient>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var dialogs = Component.Services.GetService<IDialogService>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var pad = _tier == LayoutTier.Phone ? 14 : 20;
        var splitDesktop = _tier == LayoutTier.Desktop;

        var (pane, setPane) = UseState("new"); // used on Tablet/Phone
        var (locations, setLocations) = UseState<IReadOnlyList<Lookup>>([]);
        var (locationId, setLocationId) = UseState<int?>(null);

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

        var queryRef = UseRef(string.Empty);
        var mountedRef = UseRef(true);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);

        void SafeSet(Action update)
        {
            if (!mountedRef.Current) return;
            UiHelpers.OnMainThread(() =>
            {
                if (mountedRef.Current) update();
            });
        }

        void CancelSearch()
        {
            var prev = searchCtsRef.Current;
            searchCtsRef.Current = null;
            if (prev is not null)
            {
                prev.Cancel();
                prev.Dispose();
            }
        }

        async Task LoadLocationsAsync()
        {
            try
            {
                var opts = await catalogClient.GetLocationsAsync();
                SafeSet(() =>
                {
                    setLocations(opts.Locations);
                    if (!locationId.HasValue)
                    {
                        setLocationId(opts.SelectedLocationId ?? opts.Locations.FirstOrDefault()?.Id);
                    }
                });
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Unable to load locations. {ex.Message}"));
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
                var found = await adjClient.SearchAsync(locId, q.Trim(), ct);
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setSearchResults(found));
                }
            }
            catch (OperationCanceledException) { }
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
            CancelSearch();
            var cts = new CancellationTokenSource();
            searchCtsRef.Current = cts;
            try
            {
                await Task.Delay(220, cts.Token);
                await SearchProductsAsync(locId, q, cts.Token);
            }
            catch (OperationCanceledException) { }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            _ = LoadLocationsAsync();
            _ = LoadHistoryAsync();
            return () =>
            {
                mountedRef.Current = false;
                CancelSearch();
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
                next.Add(new AdjLine(product, "1"));
            }
            setLines(next);
            essentials.HapticClick();
        }

        var sign = isNegative ? -1m : 1m;
        var totalImpact = lines.Sum(l => sign * ParseAbsDecimal(l.QtyText) * l.Product.Cost);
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
                    l.Product.Cost)
                {
                    Reason = reason
                }).ToList();

                var cmd = new StockAdjustmentCommand(
                    RequestId: Guid.NewGuid(),
                    LocationId: locationId.Value,
                    Date: DateOnly.FromDateTime(DateTime.Today),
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

        NativeView CreateProductCell()
        {
            var nameLabel = new NativeLabel { FontSize = 13, FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.TailTruncation };
            var metaLabel = new NativeLabel { FontSize = 11, LineBreakMode = LineBreakMode.TailTruncation };
            var costLabel = new NativeLabel { FontSize = 12, FontAttributes = FontAttributes.Bold, HorizontalTextAlignment = TextAlignment.End, VerticalOptions = NativeLayoutOptions.Center };

            var left = new NativeVStack { Spacing = 2, VerticalOptions = NativeLayoutOptions.Center, Children = { nameLabel, metaLabel } };
            var grid = new NativeGrid
            {
                ColumnDefinitions =
                {
                    new NativeColDef(GridLength.Star),
                    new NativeColDef(GridLength.Auto)
                },
                ColumnSpacing = 10,
                Padding = new Thickness(12, 8)
            };
            NativeGrid.SetColumn(left, 0);
            grid.Children.Add(left);
            NativeGrid.SetColumn(costLabel, 1);
            grid.Children.Add(costLabel);

            var root = new NativeBorder
            {
                StrokeThickness = 1,
                StrokeShape = new NativeRoundRectangle { CornerRadius = new CornerRadius(BrandTheme.TileRadius) },
                Content = grid
            };
            root.Resources["refs"] = new AdjProductCellRefs
            {
                Root = root,
                NameLabel = nameLabel,
                MetaLabel = metaLabel,
                CostLabel = costLabel
            };
            return root;
        }

        void BindProductCell(NativeView view, StockAdjustmentProduct p)
        {
            if (view is not NativeBorder border
                || !border.Resources.TryGetValue("refs", out var obj)
                || obj is not AdjProductCellRefs r)
            {
                return;
            }
            r.Root.BackgroundColor = BrandTheme.CardSurface;
            r.Root.Stroke = BrandTheme.CardBorder;
            r.NameLabel.Text = p.Name;
            r.NameLabel.TextColor = BrandTheme.TextPrimary;
            r.MetaLabel.Text = string.IsNullOrWhiteSpace(p.Barcode) ? p.Unit : $"{p.Barcode} · {p.Unit}";
            r.MetaLabel.TextColor = BrandTheme.TextMuted;
            r.CostLabel.Text = $"{UiHelpers.Money(p.Cost, currency)} · +Add";
            r.CostLabel.TextColor = BrandTheme.PrimaryText;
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

                    HScrollView(
                        HStack(6,
                            availableReasons.Select(r =>
                                UiHelpers.Chip(ReasonLabel(r), reason == r, () => setReason(r)))
                        )
                    )
                )
                .GridRow(0),

                // Row 1: Location chips
                HScrollView(
                    HStack(6,
                        locations.Select(loc =>
                            UiHelpers.Chip(loc.Name, locationId == loc.Id, () => setLocationId(loc.Id)))
                    )
                )
                .GridRow(1),

                // Row 2: Product search + error banner
                VStack(6,
                    new TextEntry()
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
                    .ItemCell(CreateProductCell, BindProductCell)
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
                                var impact = signedQty * line.Product.Cost;
                                return Border(
                                    Grid("Auto", "*,Auto,Auto,Auto",
                                        VStack(1,
                                            Label(line.Product.Name)
                                                .TextColor(BrandTheme.TextPrimary)
                                                .FontSize(12)
                                                .FontAttributes(FontAttributes.Bold)
                                                .LineBreakMode(LineBreakMode.TailTruncation),
                                            Label($"Impact: {UiHelpers.Money(impact, currency)}")
                                                .TextColor(isNegative ? BrandTheme.DangerSoftFg : BrandTheme.SuccessSoftFg)
                                                .FontSize(10)
                                        )
                                        .GridColumn(0),
                                        new PillView()
                                            .Text($"{signedQty:+0.##;-0.##;0}")
                                            .Type(isNegative ? PillType.Critical : PillType.Success)
                                            .FontSize(10)
                                            .VCenter()
                                            .GridColumn(1),
                                        new TextEntry()
                                            .Placeholder("Qty")
                                            .Text(line.QtyText)
                                            .OnTextChanged((_, e) =>
                                            {
                                                var v = e.NewTextValue ?? string.Empty;
                                                setLines(lines.Select(l => l.Product.Id == line.Product.Id ? l with { QtyText = v } : l).ToList());
                                            })
                                            .WidthRequest(68)
                                            .HeightRequest(34)
                                            .GridColumn(2),
                                        Label("×")
                                            .TextColor(BrandTheme.Danger)
                                            .FontSize(15)
                                            .FontAttributes(FontAttributes.Bold)
                                            .VCenter()
                                            .Padding(6, 0)
                                            .OnTapped(() => setLines(lines.Where(l => l.Product.Id != line.Product.Id).ToList()))
                                            .GridColumn(3)
                                    )
                                    .ColumnSpacing(6)
                                    .Padding(8, 6)
                                )
                                .BackgroundColor(BrandTheme.CardElevated)
                                .Stroke(BrandTheme.CardBorder)
                                .StrokeThickness(1)
                                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius));
                            })
                        )
                    )
                    .HeightRequest(Math.Min(165, lines.Count * 54 + 8))
                    .GridRow(4)
                    : null,

                // Row 5: Notes + Post Adjustment footer
                VStack(8,
                    new TextEntry()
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

        VisualNode RenderHistory() =>
            Grid("Auto,*", "*",
                Label("Recent Adjustments")
                    .TextColor(BrandTheme.TextPrimary)
                    .FontSize(15)
                    .FontAttributes(FontAttributes.Bold)
                    .GridRow(0),
                new ShinyDataGrid<StockAdjustmentHistory>()
                    .ItemsSource(history)
                    .Columns($"stock-adj:{_tier}:{currency}:{BrandTheme.IsDark}", BuildHistoryColumns)
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Toolbar)
                    .SelectionMode(DataGridSelectionMode.None)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(_tier == LayoutTier.Phone)
                    .IsLoading(loadingHistory)
                    .EmptyText("No adjustments posted yet")
                    .GridRow(1)
            )
            .RowSpacing(10);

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
