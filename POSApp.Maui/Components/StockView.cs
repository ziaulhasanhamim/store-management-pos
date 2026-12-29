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
    private LayoutTier _tier = LayoutTier.Desktop;

    public StockView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    private static string SanitizeBarcode(string? raw, int itemId)
    {
        if (string.IsNullOrWhiteSpace(raw)) return $"SKU-{itemId}";
        var cleaned = new string(raw.Trim().Where(c => c >= 32 && c <= 126).ToArray());
        if (cleaned.Length == 0) return $"SKU-{itemId}";
        return cleaned.Length > 32 ? cleaned[..32] : cleaned;
    }

    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var catalogClient = Component.Services.GetRequiredService<ICatalogClient>();
        var cache = Component.Services.GetRequiredService<AppDataCache>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var splitInspector = _tier == LayoutTier.Desktop;

        var cachedCats = cache.Get<IReadOnlyList<Lookup>>("stock:categories") ?? [];
        var cachedPage = cache.Get<CatalogPageDto>("stock:page1");

        var (stockedOnly, setStockedOnly) = UseState(false);
        var (categoryId, setCategoryId) = UseState<int?>(null);
        var (page, setPage) = UseState(1);

        var (categories, setCategories) = UseState<IReadOnlyList<Lookup>>(cachedCats);
        var (itemsPage, setItemsPage) = UseState<CatalogPageDto?>(cachedPage);
        var (loading, setLoading) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var (selectedDetail, setSelectedDetail) = UseState<ItemDetail?>(null);
        var (detailLoading, setDetailLoading) = UseState(false);

        var queryRef = UseRef(string.Empty);
        var mountedRef = UseRef(true);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);
        var detailCtsRef = UseRef<CancellationTokenSource?>(null);
        var categoriesCtsRef = UseRef<CancellationTokenSource?>(null);

        const int pageSize = 20;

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

        void CancelAndDispose(Ref<CancellationTokenSource?> refBox)
        {
            var prev = refBox.Current;
            refBox.Current = null;
            if (prev is not null)
            {
                prev.Cancel();
                prev.Dispose();
            }
        }

        async Task LoadCategoriesAsync()
        {
            CancelAndDispose(categoriesCtsRef);
            var cts = new CancellationTokenSource();
            categoriesCtsRef.Current = cts;
            try
            {
                var cats = await catalogClient.GetCategoriesAsync(cts.Token);
                if (cts.Token.IsCancellationRequested) return;
                cache.Set("stock:categories", cats);
                SafeSet(() => setCategories(cats));
            }
            catch (OperationCanceledException) { }
            catch { }
        }

        async Task LoadItemsAsync(string q, int targetPage, int? targetCatId, bool targetStockedOnly, CancellationToken ct)
        {
            SafeSet(() =>
            {
                setLoading(true);
                setError(null);
            });
            try
            {
                var trimmed = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
                var result = await catalogClient.GetItemsAsync(
                    search: trimmed,
                    page: targetPage,
                    pageSize: pageSize,
                    categoryId: targetCatId,
                    stockedOnly: targetStockedOnly,
                    ct: ct);
                if (ct.IsCancellationRequested) return;
                if (trimmed is null && targetPage == 1 && !targetCatId.HasValue && !targetStockedOnly)
                {
                    cache.Set("stock:page1", result);
                }
                SafeSet(() =>
                {
                    setPage(targetPage);
                    setItemsPage(result);
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setError($"Unable to load catalog. {ex.Message}"));
                }
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setLoading(false));
                }
            }
        }

        async Task DebouncedLoadItemsAsync(string q, int targetPage, int? targetCatId, bool targetStockedOnly)
        {
            CancelAndDispose(searchCtsRef);
            var cts = new CancellationTokenSource();
            searchCtsRef.Current = cts;
            try
            {
                await Task.Delay(220, cts.Token);
                await LoadItemsAsync(q, targetPage, targetCatId, targetStockedOnly, cts.Token);
            }
            catch (OperationCanceledException) { }
        }

        void ApplyFilter(int targetPage, int? targetCatId, bool targetStockedOnly)
        {
            setCategoryId(targetCatId);
            setStockedOnly(targetStockedOnly);
            setPage(targetPage);
            CancelAndDispose(searchCtsRef);
            var cts = new CancellationTokenSource();
            searchCtsRef.Current = cts;
            _ = LoadItemsAsync(queryRef.Current, targetPage, targetCatId, targetStockedOnly, cts.Token);
        }

        async Task InspectItemAsync(int id)
        {
            CancelAndDispose(detailCtsRef);
            var cts = new CancellationTokenSource();
            detailCtsRef.Current = cts;

            SafeSet(() =>
            {
                setDetailLoading(true);
                setError(null);
            });
            try
            {
                var detail = await catalogClient.GetItemAsync(id, cts.Token);
                if (!cts.Token.IsCancellationRequested)
                {
                    SafeSet(() => setSelectedDetail(detail));
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!cts.Token.IsCancellationRequested)
                {
                    SafeSet(() => setError($"Unable to load item details. {ex.Message}"));
                }
            }
            finally
            {
                if (!cts.Token.IsCancellationRequested)
                {
                    SafeSet(() => setDetailLoading(false));
                }
            }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            _ = LoadCategoriesAsync();
            var cts = new CancellationTokenSource();
            searchCtsRef.Current = cts;
            _ = LoadItemsAsync(queryRef.Current, 1, null, false, cts.Token);

            return () =>
            {
                mountedRef.Current = false;
                CancelAndDispose(searchCtsRef);
                CancelAndDispose(detailCtsRef);
                CancelAndDispose(categoriesCtsRef);
            };
        }, []);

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
            var codeValue = SanitizeBarcode(item.Barcode, item.Id);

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
                    .Text(queryRef.Current)
                    .OnTextChanged((_, e) =>
                    {
                        queryRef.Current = e.NewTextValue ?? string.Empty;
                        _ = DebouncedLoadItemsAsync(queryRef.Current, 1, categoryId, stockedOnly);
                    })
                    .HeightRequest(46),

                new ScrollView
                {
                    new HStack(spacing: 8)
                    {
                        UiHelpers.Chip("All Stock", !stockedOnly, () => ApplyFilter(1, categoryId, false)),
                        UiHelpers.Chip("In Stock Only", stockedOnly, () => ApplyFilter(1, categoryId, true)),
                        UiHelpers.Chip("All Categories", !categoryId.HasValue, () => ApplyFilter(1, null, stockedOnly)),
                        categories.Take(12).Select(cat =>
                            UiHelpers.Chip(cat.Name, categoryId == cat.Id, () => ApplyFilter(1, cat.Id, stockedOnly)))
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
                            .OnClicked(() => ApplyFilter(Math.Max(1, page - 1), categoryId, stockedOnly))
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
                            .OnClicked(() => ApplyFilter(Math.Min(totalPages, page + 1), categoryId, stockedOnly))
                            .GridColumn(2)
                    }
                    : null
            };

        if (splitInspector)
        {
            return new Grid("*", "*,380")
            {
                new ScrollView
                {
                    new VStack { RenderListPane() }.Padding(20, 20, 8, 20)
                }
                .GridColumn(0),

                new ScrollView
                {
                    new VStack { RenderInspector() }.VStart().Padding(8, 20, 20, 20)
                }
                .GridColumn(1)
            };
        }

        return new ScrollView
        {
            new VStack(spacing: 12)
            {
                selectedDetail is not null || detailLoading
                    ? RenderInspector()
                    : RenderListPane()
            }
            .Padding(14)
        };
    }
}
