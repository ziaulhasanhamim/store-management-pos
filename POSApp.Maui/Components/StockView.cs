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

public sealed class StockView : HookComponent
{
    private double _width = 1100;
    private CancellationTokenSource? _searchCts;

    public StockView AvailableWidth(double width)
    {
        _width = width;
        return this;
    }

    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var catalogClient = Component.Services.GetRequiredService<ICatalogClient>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var splitInspector = _width >= 900;

        var (search, setSearch) = UseState(string.Empty);
        var (stockedOnly, setStockedOnly) = UseState(false);
        var (categoryId, setCategoryId) = UseState<int?>(null);
        var (page, setPage) = UseState(1);

        var (categories, setCategories) = UseState<IReadOnlyList<Lookup>>([]);
        var (itemsPage, setItemsPage) = UseState<CatalogPageDto?>(null);
        var (loading, setLoading) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var (selectedDetail, setSelectedDetail) = UseState<ItemDetail?>(null);
        var (detailLoading, setDetailLoading) = UseState(false);

        const int pageSize = 20;

        async Task LoadCategoriesAsync()
        {
            try
            {
                var cats = await catalogClient.GetCategoriesAsync();
                setCategories(cats);
            }
            catch { }
        }

        async Task LoadItemsAsync(CancellationToken ct)
        {
            setLoading(true);
            setError(null);
            try
            {
                var result = await catalogClient.GetItemsAsync(
                    search: string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
                    page: page,
                    pageSize: pageSize,
                    categoryId: categoryId,
                    stockedOnly: stockedOnly,
                    ct: ct);
                if (!ct.IsCancellationRequested)
                {
                    setItemsPage(result);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    setError($"Unable to load catalog. {ex.Message}");
                }
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    setLoading(false);
                }
            }
        }

        async Task InspectItemAsync(int id)
        {
            setDetailLoading(true);
            setError(null);
            try
            {
                var detail = await catalogClient.GetItemAsync(id);
                setSelectedDetail(detail);
            }
            catch (Exception ex)
            {
                setError($"Unable to load item details. {ex.Message}");
            }
            finally
            {
                setDetailLoading(false);
            }
        }

        UseEffect(() =>
        {
            _ = LoadCategoriesAsync();
        }, []);

        UseEffect(() =>
        {
            _searchCts?.Cancel();
            var cts = new CancellationTokenSource();
            _searchCts = cts;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(220, cts.Token);
                    await LoadItemsAsync(cts.Token);
                }
                catch (OperationCanceledException) { }
            });
        }, [search, stockedOnly, categoryId ?? 0, page]);

        var totalPages = itemsPage is null ? 1 : Math.Max(1, (int)Math.Ceiling(itemsPage.TotalCount / (double)pageSize));

        Border RenderInspector()
        {
            if (detailLoading)
            {
                return UiHelpers.EmptyState("Loading product…", "Fetching stock locations and barcode preview.");
            }

            if (selectedDetail is null)
            {
                return UiHelpers.EmptyState("Select a product", "Tap any SKU to inspect per-location stock and drawn barcode labels.");
            }

            var item = selectedDetail.Item;
            var codeValue = string.IsNullOrWhiteSpace(item.Barcode) ? $"SKU-{item.Id}" : item.Barcode.Trim();

            return UiHelpers.Card(
                new VStack(spacing: 14)
                {
                    new Grid("Auto", "*,Auto")
                    {
                        new VStack(spacing: 2)
                        {
                            new Label(item.Name)
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(16)
                                .FontAttributes(FontAttributes.Bold),
                            new Label($"{item.Category ?? "Uncategorized"} · {item.Supplier}")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(12)
                        }
                        .GridColumn(0),

                        new PillView()
                            .Text(UiHelpers.StockLabel(item.Stock, item.Unit, item.IsNonStocked))
                            .Type(UiHelpers.PillForStock(item.Stock, item.ReorderLevel, item.IsNonStocked))
                            .FontSize(11)
                            .VCenter()
                            .GridColumn(1)
                    },

                    !splitInspector
                        ? new ShinyButton()
                            .Text("← Back to Catalog")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(36)
                            .OnClicked(() => setSelectedDetail(null))
                        : null,

                    new VStack(spacing: 6)
                    {
                        UiHelpers.InfoRow("Selling Price", UiHelpers.Money(item.Price, currency), BrandTheme.PrimaryText),
                        item.Cost.HasValue ? UiHelpers.InfoRow("Cost Price", UiHelpers.Money(item.Cost.Value, currency)) : null,
                        UiHelpers.InfoRow("Barcode / SKU", codeValue),
                        UiHelpers.InfoRow("Unit", item.Unit),
                        UiHelpers.InfoRow("Reorder Level", item.ReorderLevel.ToString())
                    },

                    !string.IsNullOrWhiteSpace(selectedDetail.Description)
                        ? new Label(selectedDetail.Description)
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(12)
                            .LineBreakMode(LineBreakMode.WordWrap)
                        : null,

                    // Drawn Barcode & QR Label Preview (always pure white for reliable laser/camera scanning)
                    new Border
                    {
                        new VStack(spacing: 12)
                        {
                            new Label(item.Name)
                                .TextColor(Color.FromArgb("#0F172A"))
                                .FontSize(13)
                                .FontAttributes(FontAttributes.Bold)
                                .HCenter()
                                .LineBreakMode(LineBreakMode.TailTruncation),

                            new BarcodeView()
                                .Value(codeValue)
                                .PixelWidth(380)
                                .PixelHeight(108)
                                .WidthRequest(248)
                                .HeightRequest(70)
                                .HCenter(),

                            new HStack(spacing: 16)
                            {
                                new QRCodeView()
                                    .Value(codeValue)
                                    .Size(176)
                                    .WidthRequest(68)
                                    .HeightRequest(68),
                                new VStack(spacing: 3)
                                {
                                    new Label(codeValue)
                                        .TextColor(Color.FromArgb("#0F172A"))
                                        .FontSize(12)
                                        .FontAttributes(FontAttributes.Bold),
                                    new Label(UiHelpers.Money(item.Price, currency))
                                        .TextColor(Color.FromArgb("#1D4ED8"))
                                        .FontSize(14)
                                        .FontAttributes(FontAttributes.Bold)
                                }
                                .VCenter()
                            }
                            .HCenter()
                        }
                        .Padding(20)
                    }
                    .BackgroundColor(Color.FromArgb("#FFFFFF"))
                    .Stroke(BrandTheme.ImageOutline)
                    .StrokeThickness(1)
                    .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.TileRadius)),

                    // Per-location breakdown
                    new VStack(spacing: 6)
                    {
                        new Label("Stock by Location")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(13)
                            .FontAttributes(FontAttributes.Bold),
                        selectedDetail.Locations.Count == 0
                            ? UiHelpers.EmptyState("No location rows", "This item has no active location balances.")
                            : new VStack(spacing: 5)
                            {
                                selectedDetail.Locations.Select(loc =>
                                    new Border
                                    {
                                        new Grid("Auto", "*,Auto")
                                        {
                                            new Label(loc.Name)
                                                .TextColor(BrandTheme.TextPrimary)
                                                .FontSize(12)
                                                .GridColumn(0),
                                            new Label($"{loc.Quantity:0.##} {item.Unit}")
                                                .TextColor(loc.Quantity > 0 ? BrandTheme.Success : BrandTheme.Danger)
                                                .FontSize(12)
                                                .FontAttributes(FontAttributes.Bold)
                                                .GridColumn(1)
                                        }
                                        .Padding(10, 7)
                                    }
                                    .BackgroundColor(BrandTheme.CardElevated)
                                    .Stroke(BrandTheme.CardBorder)
                                    .StrokeThickness(1)
                                    .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                            }
                    }
                },
                padding: 18);
        }

        VisualNode RenderListPane() =>
            new VStack(spacing: 12)
            {
                new TextEntry()
                    .Placeholder("Search name, barcode, or supplier…")
                    .Text(search)
                    .OnTextChanged((_, e) =>
                    {
                        setSearch(e.NewTextValue ?? string.Empty);
                        setPage(1);
                    })
                    .HeightRequest(46),

                new ScrollView
                {
                    new HStack(spacing: 8)
                    {
                        UiHelpers.Chip("All Stock", !stockedOnly, () => { setStockedOnly(false); setPage(1); }),
                        UiHelpers.Chip("In Stock Only", stockedOnly, () => { setStockedOnly(true); setPage(1); }),
                        UiHelpers.Chip("All Categories", !categoryId.HasValue, () => { setCategoryId(null); setPage(1); }),
                        categories.Take(12).Select(cat =>
                            UiHelpers.Chip(cat.Name, categoryId == cat.Id, () => { setCategoryId(cat.Id); setPage(1); }))
                    }
                }
                .Orientation(ScrollOrientation.Horizontal),

                error is not null ? UiHelpers.ErrorBanner(error) : null,

                loading && itemsPage is null
                    ? UiHelpers.EmptyState("Loading inventory…", "Querying catalog items from server.")
                    : itemsPage is null || itemsPage.Items.Count == 0
                        ? UiHelpers.EmptyState("No items found", "Adjust your search or category filter.")
                        : new VStack(spacing: 8)
                        {
                            itemsPage.Items.Select(item =>
                            {
                                var isSelected = selectedDetail?.Item.Id == item.Id;
                                return new Border
                                {
                                    new Grid("Auto", "*,Auto")
                                    {
                                        new VStack(spacing: 3)
                                        {
                                            new Label(item.Name)
                                                .TextColor(BrandTheme.TextPrimary)
                                                .FontSize(13)
                                                .FontAttributes(FontAttributes.Bold)
                                                .LineBreakMode(LineBreakMode.TailTruncation),
                                            new Label($"{item.Category ?? "General"} · {(string.IsNullOrWhiteSpace(item.Barcode) ? "No barcode" : item.Barcode)} · {item.Supplier}")
                                                .TextColor(BrandTheme.TextMuted)
                                                .FontSize(11)
                                                .LineBreakMode(LineBreakMode.TailTruncation)
                                        }
                                        .GridColumn(0),

                                        new VStack(spacing: 4)
                                        {
                                            new Label(UiHelpers.Money(item.Price, currency))
                                                .TextColor(BrandTheme.TextPrimary)
                                                .FontSize(13)
                                                .FontAttributes(FontAttributes.Bold)
                                                .HorizontalTextAlignment(TextAlignment.End),
                                            new PillView()
                                                .Text(UiHelpers.StockLabel(item.Stock, item.Unit, item.IsNonStocked))
                                                .Type(UiHelpers.PillForStock(item.Stock, item.ReorderLevel, item.IsNonStocked))
                                                .FontSize(10)
                                        }
                                        .Margin(10, 0, 0, 0)
                                        .VCenter()
                                        .GridColumn(1)
                                    }
                                    .Padding(12, 10)
                                }
                                .BackgroundColor(isSelected ? BrandTheme.PrimarySoft : BrandTheme.CardSurface)
                                .Stroke(isSelected ? BrandTheme.Primary : BrandTheme.CardBorder)
                                .StrokeThickness(1)
                                .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.TileRadius))
                                .OnTapped(() => _ = InspectItemAsync(item.Id));
                            })
                        },

                // Pagination footer
                itemsPage is not null
                    ? new Grid("Auto", "Auto,*,Auto")
                    {
                        new ShinyButton()
                            .Text("Prev")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .IsEnabled(page > 1)
                            .HeightRequest(36)
                            .OnClicked(() => setPage(Math.Max(1, page - 1)))
                            .GridColumn(0),
                        new Label($"Page {page} of {totalPages} · {itemsPage.TotalCount} items")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(12)
                            .HCenter()
                            .VCenter()
                            .GridColumn(1),
                        new ShinyButton()
                            .Text("Next")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .IsEnabled(page < totalPages)
                            .HeightRequest(36)
                            .OnClicked(() => setPage(Math.Min(totalPages, page + 1)))
                            .GridColumn(2)
                    }
                    : null
            };

        if (splitInspector)
        {
            return new Grid("Auto", "*,380")
            {
                RenderListPane().GridColumn(0),
                RenderInspector().Margin(16, 0, 0, 0).VStart().GridColumn(1)
            }
            .Padding(20);
        }

        return new VStack(spacing: 12)
        {
            selectedDetail is not null || detailLoading
                ? RenderInspector()
                : RenderListPane()
        }
        .Padding(14);
    }
}
