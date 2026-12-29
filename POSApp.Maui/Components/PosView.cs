using System.Globalization;
using MauiReactor;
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
using BadgePosition = Shiny.Maui.Controls.BadgePosition;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using IKeyboardShortcutService = Shiny.Maui.Controls.IKeyboardShortcutService;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed class PosView : HookComponent
{
    private sealed record CartItem(SalesProduct Product, decimal Quantity, decimal UnitPrice);

    private sealed class ProductCellRefs
    {
        public required Microsoft.Maui.Controls.Border Root;
        public required Microsoft.Maui.Controls.Label NameLabel;
        public required Microsoft.Maui.Controls.Label MetaLabel;
        public required Microsoft.Maui.Controls.Border StockPill;
        public required Microsoft.Maui.Controls.Label StockLabel;
        public required Microsoft.Maui.Controls.Label PriceLabel;
        public required Microsoft.Maui.Controls.Label AddLabel;
    }

    private LayoutTier _tier = LayoutTier.Desktop;

    public PosView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    private static int? ResolveDefaultLocation(SalesOptions? opts)
    {
        if (opts is null) return null;
        return opts.DefaultLocationId
            ?? opts.OpenLocationIds.FirstOrDefault()
            switch { > 0 and var id => id, _ => opts.Locations.FirstOrDefault()?.Id };
    }

    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var salesClient = Component.Services.GetRequiredService<ISalesClient>();
        var catalogClient = Component.Services.GetRequiredService<ICatalogClient>();
        var cache = Component.Services.GetRequiredService<AppDataCache>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var dialogs = Component.Services.GetService<IDialogService>();
        var shortcuts = Component.Services.GetService<IKeyboardShortcutService>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var splitLayout = _tier != LayoutTier.Phone;

        var cachedOptions = cache.Get<SalesOptions>("pos:options");
        var initialLocId = ResolveDefaultLocation(cachedOptions);
        var cachedProducts = initialLocId.HasValue
            ? cache.Get<IReadOnlyList<SalesProduct>>($"pos:items:{initialLocId.Value}") ?? []
            : [];

        var (options, setOptions) = UseState<SalesOptions?>(cachedOptions);
        var (locationId, setLocationId) = UseState<int?>(initialLocId);
        var (products, setProducts) = UseState<IReadOnlyList<SalesProduct>>(cachedProducts);
        var (searching, setSearching) = UseState(false);

        var (customerResults, setCustomerResults) = UseState<IReadOnlyList<CustomerOption>>([]);
        var (selectedCustomer, setSelectedCustomer) = UseState<CustomerOption?>(null);

        var (cart, setCart) = UseState<List<CartItem>>([]);
        var (discountText, setDiscountText) = UseState(string.Empty);
        var (paymentText, setPaymentText) = UseState(string.Empty);
        var (paymentMethod, setPaymentMethod) = UseState(PaymentMethod.Cash);
        var (phonePane, setPhonePane) = UseState("catalog");

        var (checkingOut, setCheckingOut) = UseState(false);
        var (error, setError) = UseState<string?>(null);
        var (lastReceipt, setLastReceipt) = UseState<SalesResult?>(null);

        var queryRef = UseRef(string.Empty);
        var customerQueryRef = UseRef(string.Empty);
        var mountedRef = UseRef(true);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);
        var customerCtsRef = UseRef<CancellationTokenSource?>(null);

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

        async Task LoadProductsAsync(int locId, string query, CancellationToken ct)
        {
            SafeSet(() => setSearching(true));
            try
            {
                var found = await salesClient.SearchAsync(locId, string.IsNullOrWhiteSpace(query) ? null : query.Trim(), ct);
                if (ct.IsCancellationRequested) return;
                if (string.IsNullOrWhiteSpace(query))
                {
                    cache.Set($"pos:items:{locId}", found);
                }
                SafeSet(() => setProducts(found));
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

        async Task DebouncedProductSearchAsync(int locId, string query)
        {
            CancelAndDispose(searchCtsRef);
            var cts = new CancellationTokenSource();
            searchCtsRef.Current = cts;
            try
            {
                await Task.Delay(220, cts.Token);
                await LoadProductsAsync(locId, query, cts.Token);
            }
            catch (OperationCanceledException) { }
        }

        async Task DebouncedCustomerSearchAsync(string query)
        {
            CancelAndDispose(customerCtsRef);
            if (string.IsNullOrWhiteSpace(query))
            {
                SafeSet(() => setCustomerResults([]));
                return;
            }
            var cts = new CancellationTokenSource();
            customerCtsRef.Current = cts;
            try
            {
                await Task.Delay(250, cts.Token);
                var list = await salesClient.SearchCustomersAsync(query.Trim(), cts.Token);
                if (!cts.Token.IsCancellationRequested)
                {
                    SafeSet(() => setCustomerResults(list));
                }
            }
            catch (OperationCanceledException) { }
            catch { }
        }

        async Task LoadOptionsAsync()
        {
            SafeSet(() => setError(null));
            try
            {
                var opts = await salesClient.OptionsAsync();
                cache.Set("pos:options", opts);
                var defaultLoc = ResolveDefaultLocation(opts);

                SafeSet(() =>
                {
                    setOptions(opts);
                    if (defaultLoc.HasValue && !locationId.HasValue)
                    {
                        setLocationId(defaultLoc.Value);
                    }
                });
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Unable to load POS options. {ex.Message}"));
            }
        }

        void RefreshProducts()
        {
            if (!locationId.HasValue)
            {
                _ = LoadOptionsAsync();
                return;
            }
            CancelAndDispose(searchCtsRef);
            var cts = new CancellationTokenSource();
            searchCtsRef.Current = cts;
            _ = LoadProductsAsync(locationId.Value, queryRef.Current, cts.Token);
        }

        void AddToCart(SalesProduct product)
        {
            setError(null);
            setLastReceipt(null);
            var next = new List<CartItem>(cart);
            var idx = next.FindIndex(c => c.Product.Id == product.Id);
            if (idx >= 0)
            {
                var current = next[idx];
                next[idx] = current with { Quantity = current.Quantity + 1 };
            }
            else
            {
                next.Add(new CartItem(product, 1, product.Price));
            }
            setCart(next);
        }

        void UpdateQty(int productId, decimal delta)
        {
            var next = new List<CartItem>(cart);
            var idx = next.FindIndex(c => c.Product.Id == productId);
            if (idx < 0) return;

            var qty = next[idx].Quantity + delta;
            if (qty <= 0)
            {
                next.RemoveAt(idx);
            }
            else
            {
                next[idx] = next[idx] with { Quantity = qty };
            }
            setCart(next);
        }

        async Task ConfirmClearCartAsync()
        {
            if (cart.Count == 0) return;
            if (dialogs is not null)
            {
                var ok = await dialogs.Confirm("Clear cart?", "Remove all items from the current cart?", "Clear", "Keep");
                if (!ok) return;
            }
            SafeSet(() => setCart([]));
        }

        async Task QuickBarcodeAddAsync()
        {
            var code = queryRef.Current.Trim();
            if (string.IsNullOrEmpty(code) || !locationId.HasValue) return;
            SafeSet(() => setError(null));

            var exact = products.FirstOrDefault(p =>
                string.Equals(p.Barcode, code, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                queryRef.Current = string.Empty;
                essentials.HapticClick();
                SafeSet(() => AddToCart(exact));
                if (toaster is not null) await toaster.SuccessAsync($"Added {exact.Name}");
                return;
            }

            try
            {
                var row = await catalogClient.FindByBarcodeAsync(code);
                if (row is not null)
                {
                    var salesItem = new SalesProduct(row.Id, row.Name, row.Barcode, row.Unit, row.Price, row.Stock, row.AllowFractionUnit, row.IsNonStocked);
                    queryRef.Current = string.Empty;
                    essentials.HapticClick();
                    SafeSet(() => AddToCart(salesItem));
                    if (toaster is not null) await toaster.SuccessAsync($"Added {row.Name}");
                }
                else
                {
                    SafeSet(() => setError($"No item matched barcode '{code}'."));
                }
            }
            catch (Exception ex)
            {
                SafeSet(() => setError(ex.Message));
            }
        }

        var subtotal = cart.Sum(c => c.Quantity * c.UnitPrice);
        var discount = decimal.TryParse(discountText, NumberStyles.Any, CultureInfo.InvariantCulture, out var dVal) && dVal > 0 ? dVal : 0m;
        var grandTotal = Math.Max(0m, subtotal - discount);
        var tendered = string.IsNullOrWhiteSpace(paymentText)
            ? grandTotal
            : (decimal.TryParse(paymentText, NumberStyles.Any, CultureInfo.InvariantCulture, out var pVal) && pVal >= 0 ? pVal : 0m);
        var balance = tendered - grandTotal;
        var totalUnits = cart.Sum(c => c.Quantity);
        var badgeText = totalUnits > 0 ? ((int)Math.Ceiling(totalUnits)).ToString() : string.Empty;

        async Task CheckoutAsync()
        {
            if (checkingOut || !locationId.HasValue) return;
            if (cart.Count == 0)
            {
                SafeSet(() => setError("Add at least one item to complete the sale."));
                return;
            }

            SafeSet(() =>
            {
                setCheckingOut(true);
                setError(null);
            });
            try
            {
                var cmd = new SalesCommand(
                    RequestId: Guid.NewGuid(),
                    LocationId: locationId.Value,
                    CustomerId: selectedCustomer?.Id,
                    Lines: cart.Select(c => new SalesLine(c.Product.Id, c.Quantity, c.UnitPrice)).ToArray(),
                    Discount: discount,
                    Payment: Math.Min(tendered, grandTotal),
                    Method: paymentMethod,
                    Notes: null)
                {
                    WorkingDate = options?.WorkingDate
                };

                var result = await salesClient.SaveAsync(cmd, complete: true);
                customerQueryRef.Current = string.Empty;
                essentials.HapticLongPress();
                SafeSet(() =>
                {
                    setLastReceipt(result);
                    setCart([]);
                    setDiscountText(string.Empty);
                    setPaymentText(string.Empty);
                    setSelectedCustomer(null);
                    setCustomerResults([]);
                    if (!splitLayout) setPhonePane("catalog");
                });
                if (toaster is not null)
                {
                    await toaster.SuccessAsync($"Receipt {result.Number} completed · {UiHelpers.Money(result.Total, currency)}");
                }
            }
            catch (InventoryRequestException ex)
            {
                SafeSet(() => setError(ex.Message));
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Checkout failed. {ex.Message}"));
            }
            finally
            {
                SafeSet(() => setCheckingOut(false));
            }
        }

        // Latest callback refs for POS keyboard shortcuts
        var refreshRef = UseRef<Action>(RefreshProducts);
        var checkoutRef = UseRef<Action>(() =>
        {
            if (cart.Count > 0 && !checkingOut)
            {
                _ = CheckoutAsync();
            }
        });
        var dismissReceiptRef = UseRef<Action>(() =>
        {
            if (lastReceipt is not null)
            {
                setLastReceipt(null);
            }
        });

        refreshRef.Current = RefreshProducts;
        checkoutRef.Current = () =>
        {
            if (cart.Count > 0 && !checkingOut)
            {
                _ = CheckoutAsync();
            }
        };
        dismissReceiptRef.Current = () =>
        {
            if (lastReceipt is not null)
            {
                setLastReceipt(null);
            }
        };

        UseEffect(() =>
        {
            mountedRef.Current = true;
            _ = LoadOptionsAsync();

            var shortcutHandles = new List<IDisposable>();
            if (shortcuts is not null)
            {
                try
                {
                    if (shortcuts.IsSupported)
                    {
                        void Reg(string gesture, Action action)
                        {
                            shortcutHandles.Add(shortcuts.Register(
                                gesture,
                                _ =>
                                {
                                    if (!mountedRef.Current) return;
                                    UiHelpers.OnMainThread(() =>
                                    {
                                        if (mountedRef.Current)
                                        {
                                            action();
                                        }
                                    });
                                },
                                configure: null,
                                window: null));
                        }

                        Reg("Primary+R", () => refreshRef.Current());
                        Reg("Primary+Enter", () => checkoutRef.Current());
                        Reg("Escape", () => dismissReceiptRef.Current());
                    }
                }
                catch
                {
                    // Keyboard shortcuts optional on non-desktop hosts.
                }
            }

            return () =>
            {
                mountedRef.Current = false;
                CancelAndDispose(searchCtsRef);
                CancelAndDispose(customerCtsRef);
                foreach (var handle in shortcutHandles)
                {
                    try { handle.Dispose(); } catch { }
                }
            };
        }, []);

        UseEffect(() =>
        {
            if (!locationId.HasValue) return;
            var cached = cache.Get<IReadOnlyList<SalesProduct>>($"pos:items:{locationId.Value}");
            if (cached is not null && string.IsNullOrWhiteSpace(queryRef.Current))
            {
                SafeSet(() => setProducts(cached));
            }
            _ = DebouncedProductSearchAsync(locationId.Value, queryRef.Current);
        }, [locationId ?? 0]);

        Microsoft.Maui.Controls.View CreateProductCell()
        {
            var nameLabel = new Microsoft.Maui.Controls.Label
            {
                FontSize = 13,
                FontAttributes = FontAttributes.Bold,
                LineBreakMode = LineBreakMode.TailTruncation
            };

            var metaLabel = new Microsoft.Maui.Controls.Label
            {
                FontSize = 11,
                LineBreakMode = LineBreakMode.TailTruncation,
                VerticalOptions = Microsoft.Maui.Controls.LayoutOptions.Center
            };

            var stockLabel = new Microsoft.Maui.Controls.Label
            {
                FontSize = 10,
                FontAttributes = FontAttributes.Bold
            };

            var stockPill = new Microsoft.Maui.Controls.Border
            {
                Padding = new Thickness(7, 2),
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = new CornerRadius(99) },
                VerticalOptions = Microsoft.Maui.Controls.LayoutOptions.Center,
                Content = stockLabel
            };

            var priceLabel = new Microsoft.Maui.Controls.Label
            {
                FontSize = 13,
                FontAttributes = FontAttributes.Bold,
                HorizontalTextAlignment = TextAlignment.End
            };

            var addLabel = new Microsoft.Maui.Controls.Label
            {
                Text = "+ Add",
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                HorizontalTextAlignment = TextAlignment.End
            };

            var metaRow = new Microsoft.Maui.Controls.HorizontalStackLayout
            {
                Spacing = 8,
                Children = { metaLabel, stockPill }
            };

            var leftCol = new Microsoft.Maui.Controls.VerticalStackLayout
            {
                Spacing = 3,
                VerticalOptions = Microsoft.Maui.Controls.LayoutOptions.Center,
                Children = { nameLabel, metaRow }
            };

            var rightCol = new Microsoft.Maui.Controls.VerticalStackLayout
            {
                Spacing = 2,
                VerticalOptions = Microsoft.Maui.Controls.LayoutOptions.Center,
                Margin = new Thickness(10, 0, 0, 0),
                Children = { priceLabel, addLabel }
            };

            var layout = new Microsoft.Maui.Controls.Grid
            {
                ColumnDefinitions =
                {
                    new Microsoft.Maui.Controls.ColumnDefinition(GridLength.Star),
                    new Microsoft.Maui.Controls.ColumnDefinition(GridLength.Auto)
                },
                Padding = new Thickness(12, 10)
            };
            Microsoft.Maui.Controls.Grid.SetColumn(leftCol, 0);
            layout.Children.Add(leftCol);
            Microsoft.Maui.Controls.Grid.SetColumn(rightCol, 1);
            layout.Children.Add(rightCol);

            var root = new Microsoft.Maui.Controls.Border
            {
                StrokeThickness = 1,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = new CornerRadius(BrandTheme.TileRadius) },
                Content = layout
            };

            root.AutomationId = nameof(ProductCellRefs);
            root.StyleId = string.Empty;
            // Stash typed references via Resources to avoid reflection or wrapper allocations.
            root.Resources["refs"] = new ProductCellRefs
            {
                Root = root,
                NameLabel = nameLabel,
                MetaLabel = metaLabel,
                StockPill = stockPill,
                StockLabel = stockLabel,
                PriceLabel = priceLabel,
                AddLabel = addLabel
            };

            return root;
        }

        void BindProductCell(Microsoft.Maui.Controls.View view, SalesProduct p)
        {
            if (view is not Microsoft.Maui.Controls.Border border
                || !border.Resources.TryGetValue("refs", out var obj)
                || obj is not ProductCellRefs r)
            {
                return;
            }

            r.Root.BackgroundColor = BrandTheme.CardSurface;
            r.Root.Stroke = BrandTheme.CardBorder;
            r.NameLabel.Text = p.Name;
            r.NameLabel.TextColor = BrandTheme.TextPrimary;
            r.MetaLabel.Text = string.IsNullOrWhiteSpace(p.Barcode) ? p.Unit : $"{p.Barcode} · {p.Unit}";
            r.MetaLabel.TextColor = BrandTheme.TextMuted;

            r.StockLabel.Text = UiHelpers.StockLabel(p.Available, p.Unit, p.IsNonStocked);
            if (p.IsNonStocked)
            {
                r.StockPill.BackgroundColor = BrandTheme.SkySoft;
                r.StockPill.Stroke = BrandTheme.SkySoftBorder;
                r.StockLabel.TextColor = BrandTheme.SkySoftFg;
            }
            else if (p.Available <= 0)
            {
                r.StockPill.BackgroundColor = BrandTheme.DangerSoft;
                r.StockPill.Stroke = BrandTheme.DangerSoftBorder;
                r.StockLabel.TextColor = BrandTheme.DangerSoftFg;
            }
            else if (p.Available <= 5)
            {
                r.StockPill.BackgroundColor = BrandTheme.WarningSoft;
                r.StockPill.Stroke = BrandTheme.WarningSoftBorder;
                r.StockLabel.TextColor = BrandTheme.WarningSoftFg;
            }
            else
            {
                r.StockPill.BackgroundColor = BrandTheme.SuccessSoft;
                r.StockPill.Stroke = BrandTheme.SuccessSoftBorder;
                r.StockLabel.TextColor = BrandTheme.SuccessSoftFg;
            }

            r.PriceLabel.Text = UiHelpers.Money(p.Price, currency);
            r.PriceLabel.TextColor = BrandTheme.PrimaryText;
            r.AddLabel.TextColor = BrandTheme.Success;
        }

        VisualNode RenderReceiptCard(SalesResult receipt) =>
            Border(
                VStack(8,
                    HStack(8,
                        BoxView()
                            .WidthRequest(4)
                            .CornerRadius(2)
                            .Color(BrandTheme.SuccessSoftFg)
                            .VFill(),
                        VStack(2,
                            Label($"Sale completed · Receipt #{receipt.Number}")
                                .TextColor(BrandTheme.SuccessSoftFg)
                                .FontSize(13)
                                .FontAttributes(FontAttributes.Bold),
                            Label($"Total {UiHelpers.Money(receipt.Total, currency)} · Paid {UiHelpers.Money(receipt.Paid, currency)}")
                                .TextColor(BrandTheme.SuccessSoftFg)
                                .FontSize(11)
                        )
                        .VCenter()
                    ),

                    HStack(8,
                        new ShinyButton()
                            .Text("Copy #")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(32)
                            .OnClicked(async () =>
                            {
                                await essentials.CopyTextAsync(receipt.Number);
                                if (toaster is not null)
                                {
                                    await toaster.InfoAsync($"Copied {receipt.Number}");
                                }
                            }),

                        new ShinyButton()
                            .Text("Share Receipt")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Tonal)
                            .HeightRequest(32)
                            .OnClicked(async () =>
                            {
                                var summary = $"{brand.StoreName}\nReceipt #{receipt.Number}\nTotal: {UiHelpers.Money(receipt.Total, currency)}\nPaid: {UiHelpers.Money(receipt.Paid, currency)}\nDue: {UiHelpers.Money(receipt.Due, currency)}";
                                var shared = await essentials.ShareTextAsync($"Receipt {receipt.Number}", summary);
                                if (toaster is not null)
                                {
                                    await toaster.InfoAsync(shared ? "Receipt shared" : "Receipt copied to clipboard");
                                }
                            }),

                        new ShinyButton()
                            .Text("Dismiss")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Text)
                            .HeightRequest(32)
                            .OnClicked(() => setLastReceipt(null))
                    )
                )
                .Padding(12, 10)
            )
            .BackgroundColor(BrandTheme.SuccessSoft)
            .Stroke(BrandTheme.SuccessSoftBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));

        VisualNode RenderCatalogPane(Thickness padding) =>
            Grid("Auto,Auto,Auto,*", "*",
                // Row 0: Location selector chips
                options is { Locations.Length: > 0 }
                    ? HScrollView(
                        HStack(8,
                            options.Locations.Select(loc =>
                                UiHelpers.Chip(loc.Name, locationId == loc.Id, () => setLocationId(loc.Id)))
                        )
                    )
                    .GridRow(0)
                    : null,

                // Row 1: Search & Barcode Quick-Add row
                Grid("Auto", "*,Auto",
                    new TextEntry()
                        .Placeholder("Search product or scan barcode…")
                        .Text(queryRef.Current)
                        .OnTextChanged((_, e) =>
                        {
                            queryRef.Current = e.NewTextValue ?? string.Empty;
                            if (locationId.HasValue)
                            {
                                _ = DebouncedProductSearchAsync(locationId.Value, queryRef.Current);
                            }
                        })
                        .HeightRequest(46)
                        .GridColumn(0),
                    new ShinyButton()
                        .Text("Add Code")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Tonal)
                        .HeightRequest(46)
                        .Margin(8, 0, 0, 0)
                        .OnClicked(QuickBarcodeAddAsync)
                        .GridColumn(1)
                )
                .GridRow(1),

                // Row 2: Banners (receipt / error)
                lastReceipt is not null || error is not null
                    ? VStack(8,
                        lastReceipt is not null ? RenderReceiptCard(lastReceipt) : null,
                        error is not null ? UiHelpers.ErrorBanner(error) : null
                    )
                    .GridRow(2)
                    : null,

                // Row 3: Virtualized product catalog (NO .Take cap, bounded '*' height)
                new ShinyVirtualizedGrid<SalesProduct>()
                    .ItemsSource(products)
                    .ColumnCount(splitLayout ? 2 : 1)
                    .ItemSpacing(8)
                    .CellPadding(new Thickness(0))
                    .EmptyText(searching ? "Searching catalog…" : "No matching items")
                    .ItemCell(CreateProductCell, BindProductCell)
                    .OnItemSelected(product =>
                    {
                        essentials.HapticClick();
                        AddToCart(product);
                    })
                    .GridRow(3)
            )
            .RowSpacing(10)
            .Padding(padding);

        Border RenderCartPane() =>
            UiHelpers.Card(
                VStack(12,
                    Grid("Auto", "*,Auto",
                        HStack(8,
                            Label($"Cart ({cart.Count} lines)")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(15)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter(),
                            new BadgeView(
                            [
                                new PillView()
                                    .Text($"{totalUnits:0.##} qty")
                                    .Type(PillType.Info)
                                    .FontSize(10)
                            ])
                            .Text(badgeText)
                            .MaxCount(99)
                            .BadgeColor(BrandTheme.Primary)
                            .Position(BadgePosition.TopRight)
                            .VCenter()
                        )
                        .GridColumn(0),
                        cart.Count > 0
                            ? Label("Clear")
                                .TextColor(BrandTheme.Danger)
                                .FontSize(12)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .OnTapped(() => _ = ConfirmClearCartAsync())
                                .GridColumn(1)
                            : null
                    ),

                    // Customer lookup
                    selectedCustomer is not null
                        ? Border(
                            Grid("Auto", "*,Auto",
                                VStack(1,
                                    Label(selectedCustomer.Name)
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(13)
                                        .FontAttributes(FontAttributes.Bold),
                                    Label($"{selectedCustomer.Phone ?? "No phone"} · Bal {UiHelpers.Money(selectedCustomer.Balance, currency)}")
                                        .TextColor(BrandTheme.TextMuted)
                                        .FontSize(11)
                                )
                                .GridColumn(0),
                                Label("Remove")
                                    .TextColor(BrandTheme.Danger)
                                    .FontSize(11)
                                    .FontAttributes(FontAttributes.Bold)
                                    .VCenter()
                                    .OnTapped(() => setSelectedCustomer(null))
                                    .GridColumn(1)
                            )
                            .Padding(10, 8)
                        )
                        .BackgroundColor(BrandTheme.PrimarySoft)
                        .Stroke(BrandTheme.Primary)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                        : VStack(6,
                            new TextEntry()
                                .Placeholder("Customer name or phone…")
                                .Text(customerQueryRef.Current)
                                .OnTextChanged((_, e) =>
                                {
                                    customerQueryRef.Current = e.NewTextValue ?? string.Empty;
                                    _ = DebouncedCustomerSearchAsync(customerQueryRef.Current);
                                })
                                .HeightRequest(42),
                            customerResults.Count > 0
                                ? VStack(4,
                                    customerResults.Take(4).Select(c =>
                                        Border(
                                            HStack(8,
                                                Label(c.Name).TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold),
                                                Label(c.Phone ?? "").TextColor(BrandTheme.TextMuted).FontSize(11)
                                            )
                                            .Padding(10, 6)
                                        )
                                        .BackgroundColor(BrandTheme.CardElevated)
                                        .Stroke(BrandTheme.CardBorder)
                                        .StrokeThickness(1)
                                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                                        .OnTapped(() =>
                                        {
                                            customerQueryRef.Current = string.Empty;
                                            setSelectedCustomer(c);
                                            setCustomerResults([]);
                                        }))
                                )
                                : null
                        ),

                    // Cart lines
                    cart.Count == 0
                        ? UiHelpers.EmptyState("Cart is empty", "Tap any product from the catalog or scan a barcode.")
                        : VStack(8,
                            cart.Select(item =>
                                Border(
                                    Grid("Auto", "*,Auto",
                                        VStack(2,
                                            Label(item.Product.Name)
                                                .TextColor(BrandTheme.TextPrimary)
                                                .FontSize(13)
                                                .FontAttributes(FontAttributes.Bold)
                                                .LineBreakMode(LineBreakMode.TailTruncation),
                                            Label($"{UiHelpers.Money(item.UnitPrice, currency)} × {item.Quantity:0.##} = {UiHelpers.Money(item.Quantity * item.UnitPrice, currency)}")
                                                .TextColor(BrandTheme.TextSecondary)
                                                .FontSize(11)
                                        )
                                        .GridColumn(0),

                                        HStack(6,
                                            StepperBtn("-", () => UpdateQty(item.Product.Id, -1)),
                                            Label($"{item.Quantity:0.##}")
                                                .TextColor(BrandTheme.TextPrimary)
                                                .FontSize(13)
                                                .FontAttributes(FontAttributes.Bold)
                                                .WidthRequest(26)
                                                .HorizontalTextAlignment(TextAlignment.Center)
                                                .VCenter(),
                                            StepperBtn("+", () => UpdateQty(item.Product.Id, 1))
                                        )
                                        .VCenter()
                                        .GridColumn(1)
                                    )
                                    .Padding(10, 8)
                                )
                                .BackgroundColor(BrandTheme.CardElevated)
                                .Stroke(BrandTheme.CardBorder)
                                .StrokeThickness(1)
                                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius)))
                        ),

                    // Discount & Payment
                    Grid("Auto", "*,*",
                        new TextEntry()
                            .Placeholder("Discount")
                            .Text(discountText)
                            .OnTextChanged((_, e) => setDiscountText(e.NewTextValue ?? string.Empty))
                            .HeightRequest(42)
                            .GridColumn(0),
                        new TextEntry()
                            .Placeholder($"Tendered ({grandTotal:0.##})")
                            .Text(paymentText)
                            .OnTextChanged((_, e) => setPaymentText(e.NewTextValue ?? string.Empty))
                            .HeightRequest(42)
                            .GridColumn(1)
                    )
                    .ColumnSpacing(8),

                    // Payment method chips
                    HScrollView(
                        HStack(6,
                            PaymentChip("Cash", PaymentMethod.Cash, paymentMethod, setPaymentMethod),
                            PaymentChip("Card", PaymentMethod.Card, paymentMethod, setPaymentMethod),
                            PaymentChip("Wallet", PaymentMethod.MobileWallet, paymentMethod, setPaymentMethod),
                            PaymentChip("Bank", PaymentMethod.BankTransfer, paymentMethod, setPaymentMethod),
                            PaymentChip("COD", PaymentMethod.CashOnDelivery, paymentMethod, setPaymentMethod)
                        )
                    ),

                    // Quick-Tender Cash Chips
                    HScrollView(
                        HStack(6,
                            UiHelpers.Chip("Exact", string.IsNullOrWhiteSpace(paymentText) || tendered == grandTotal, () => setPaymentText(grandTotal.ToString("0.##", CultureInfo.InvariantCulture))),
                            UiHelpers.Chip("+100", false, () =>
                            {
                                var baseAmt = string.IsNullOrWhiteSpace(paymentText) ? 0m : tendered;
                                setPaymentText((baseAmt + 100m).ToString("0.##", CultureInfo.InvariantCulture));
                            }),
                            UiHelpers.Chip("+500", false, () =>
                            {
                                var baseAmt = string.IsNullOrWhiteSpace(paymentText) ? 0m : tendered;
                                setPaymentText((baseAmt + 500m).ToString("0.##", CultureInfo.InvariantCulture));
                            }),
                            UiHelpers.Chip("+1000", false, () =>
                            {
                                var baseAmt = string.IsNullOrWhiteSpace(paymentText) ? 0m : tendered;
                                setPaymentText((baseAmt + 1000m).ToString("0.##", CultureInfo.InvariantCulture));
                            }),
                            !string.IsNullOrWhiteSpace(paymentText) && tendered > 0
                                ? UiHelpers.Chip("Clear", false, () => setPaymentText(string.Empty))
                                : null
                        )
                    ),

                    // Totals summary
                    Border(
                        VStack(5,
                            SummaryRow("Subtotal", UiHelpers.Money(subtotal, currency), BrandTheme.TextSecondary),
                            discount > 0 ? SummaryRow("Discount", $"-{UiHelpers.Money(discount, currency)}", BrandTheme.WarningSoftFg) : null,
                            SummaryRow("Total", UiHelpers.Money(grandTotal, currency), BrandTheme.TextPrimary, bold: true, size: 16)
                        )
                        .Padding(12)
                    )
                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                    .StrokeThickness(0)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius)),

                    // Live Change-Due / Balance-Due Inset Panel
                    Border(
                        Grid("Auto", "*,Auto",
                            Label(balance >= 0 ? "CHANGE DUE" : "BALANCE DUE")
                                .TextColor(balance >= 0 ? BrandTheme.SuccessSoftFg : BrandTheme.WarningSoftFg)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(0),
                            Label(UiHelpers.Money(Math.Abs(balance), currency))
                                .TextColor(balance >= 0 ? BrandTheme.SuccessSoftFg : BrandTheme.WarningSoftFg)
                                .FontSize(18)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(1)
                        )
                        .Padding(14, 11)
                    )
                    .BackgroundColor(balance >= 0 ? BrandTheme.SuccessSoft : BrandTheme.WarningSoft)
                    .Stroke(balance >= 0 ? BrandTheme.SuccessSoftBorder : BrandTheme.WarningSoftBorder)
                    .StrokeThickness(1)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius)),

                    new ShinyButton()
                        .Text(checkingOut ? "Completing…" : $"Complete Sale · {currency} {grandTotal:N2}")
                        .Type(ButtonType.Primary)
                        .Appearance(ButtonAppearance.Filled)
                        .IsBusy(checkingOut)
                        .HeightRequest(50)
                        .HFill()
                        .OnClicked(CheckoutAsync)
                ),
                padding: 16);

        if (splitLayout)
        {
            var cartWidth = _tier == LayoutTier.Desktop ? 368 : 320;
            return Grid("*", $"*,{cartWidth}",
                RenderCatalogPane(new Thickness(20, 20, 8, 20))
                    .GridColumn(0),

                ScrollView(
                    VStack(RenderCartPane()).VStart().Padding(8, 20, 20, 20)
                )
                .GridColumn(1)
            );
        }

        // Phone layout: pinned segmented tabs (Cart wrapped in Shiny BadgeView) + active pane + sticky checkout bar
        return Grid("Auto,*,Auto", "*",
            Border(
                Grid("Auto", "*,*",
                    Border(
                        Label("Catalog")
                            .TextColor(phonePane == "catalog" ? Colors.White : BrandTheme.TextSecondary)
                            .FontSize(12)
                            .FontAttributes(phonePane == "catalog" ? FontAttributes.Bold : FontAttributes.None)
                            .Padding(12, 8)
                            .HCenter()
                    )
                    .BackgroundColor(phonePane == "catalog" ? BrandTheme.Primary : Colors.Transparent)
                    .StrokeThickness(0)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                    .OnTapped(() => setPhonePane("catalog"))
                    .GridColumn(0),

                    new BadgeView(
                    [
                        Border(
                            Label("Cart")
                                .TextColor(phonePane == "cart" ? Colors.White : BrandTheme.TextSecondary)
                                .FontSize(12)
                                .FontAttributes(phonePane == "cart" ? FontAttributes.Bold : FontAttributes.None)
                                .Padding(12, 8)
                                .HCenter()
                        )
                        .BackgroundColor(phonePane == "cart" ? BrandTheme.Primary : Colors.Transparent)
                        .StrokeThickness(0)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                        .OnTapped(() => setPhonePane("cart"))
                    ])
                    .Text(badgeText)
                    .MaxCount(99)
                    .BadgeColor(BrandTheme.Primary)
                    .Position(BadgePosition.TopRight)
                    .GridColumn(1)
                )
                .ColumnSpacing(4)
                .Padding(4)
            )
            .BackgroundColor(BrandTheme.SurfaceSubtle)
            .Stroke(BrandTheme.CardBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
            .Margin(14, 14, 14, 8)
            .GridRow(0),

            (phonePane == "cart"
                ? ScrollView(
                    VStack(RenderCartPane()).Padding(14, 4, 14, 14)
                )
                : RenderCatalogPane(new Thickness(14, 4, 14, 14)))
                .GridRow(1),

            cart.Count > 0 && phonePane == "catalog"
                ? Border(
                    Grid("Auto", "*,Auto",
                        VStack(1,
                            Label($"{cart.Count} items · {totalUnits:0.##} qty")
                                .TextColor(Colors.White)
                                .FontSize(11),
                            Label(UiHelpers.Money(grandTotal, currency))
                                .TextColor(Colors.White)
                                .FontSize(15)
                                .FontAttributes(FontAttributes.Bold)
                        )
                        .VCenter()
                        .GridColumn(0),

                        new ShinyButton()
                            .Text("View Cart →")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .HeightRequest(40)
                            .OnClicked(() => setPhonePane("cart"))
                            .GridColumn(1)
                    )
                    .Padding(14, 12)
                )
                .BackgroundColor(BrandTheme.IsDark ? BrandTheme.CardSurfaceElevated : Color.FromArgb("#0F172A"))
                .Stroke(BrandTheme.IsDark ? BrandTheme.CardBorder : Color.FromArgb("#1E293B"))
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius))
                .Margin(14, 0, 14, 12)
                .GridRow(2)
                : null
        );
    }

    private static VisualNode StepperBtn(string text, Action onTap) =>
        Border(
            Label(text)
                .TextColor(BrandTheme.TextPrimary)
                .FontSize(15)
                .FontAttributes(FontAttributes.Bold)
                .HCenter()
                .VCenter()
        )
        .BackgroundColor(BrandTheme.SurfaceSubtle)
        .Stroke(BrandTheme.CardBorder)
        .StrokeThickness(1)
        .StrokeShape(RoundRectangle().CornerRadius(8))
        .WidthRequest(30)
        .HeightRequest(30)
        .OnTapped(onTap);

    private static VisualNode PaymentChip(string label, PaymentMethod method, PaymentMethod current, Action<PaymentMethod> onSelect) =>
        UiHelpers.Chip(label, method == current, () => onSelect(method));

    private static VisualNode SummaryRow(string label, string value, Color valueColor, bool bold = false, double size = 13) =>
        Grid("Auto", "*,Auto",
            Label(label)
                .TextColor(bold ? BrandTheme.TextPrimary : BrandTheme.TextSecondary)
                .FontSize(size)
                .FontAttributes(bold ? FontAttributes.Bold : FontAttributes.None)
                .GridColumn(0),
            Label(value)
                .TextColor(valueColor)
                .FontSize(size)
                .FontAttributes(FontAttributes.Bold)
                .GridColumn(1)
        );
}
