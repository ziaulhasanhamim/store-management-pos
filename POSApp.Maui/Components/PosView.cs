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
using Shiny.Maui.Controls.Toast;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed class PosView : HookComponent
{
    private sealed record CartItem(SalesProduct Product, decimal Quantity, decimal UnitPrice);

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

        UseEffect(() =>
        {
            mountedRef.Current = true;
            _ = LoadOptionsAsync();

            return () =>
            {
                mountedRef.Current = false;
                CancelAndDispose(searchCtsRef);
                CancelAndDispose(customerCtsRef);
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

        VisualNode RenderCatalogPane() =>
            new VStack(spacing: 12)
            {
                // Location selector chips
                options is { Locations.Length: > 0 }
                    ? new ScrollView
                    {
                        new HStack(spacing: 8)
                        {
                            options.Locations.Select(loc =>
                                UiHelpers.Chip(loc.Name, locationId == loc.Id, () => setLocationId(loc.Id)))
                        }
                    }
                    .Orientation(ScrollOrientation.Horizontal)
                    : null,

                // Search & Barcode Quick-Add row
                new Grid("Auto", "*,Auto")
                {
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
                },

                lastReceipt is not null
                    ? UiHelpers.SuccessBanner($"Sale completed · Receipt #{lastReceipt.Number} · Total {UiHelpers.Money(lastReceipt.Total, currency)} (Paid {UiHelpers.Money(lastReceipt.Paid, currency)})")
                    : null,

                error is not null ? UiHelpers.ErrorBanner(error) : null,

                searching && products.Count == 0
                    ? UiHelpers.EmptyState("Searching catalog…", "Fetching products for selected location.")
                    : products.Count == 0
                        ? UiHelpers.EmptyState("No matching items", "Try another search term or scan a barcode.")
                        : new VStack(spacing: 8)
                        {
                            products.Take(25).Select(p =>
                                new Border
                                {
                                    new Grid("Auto", "*,Auto")
                                    {
                                        new VStack(spacing: 3)
                                        {
                                            new Label(p.Name)
                                                .TextColor(BrandTheme.TextPrimary)
                                                .FontSize(13)
                                                .FontAttributes(FontAttributes.Bold)
                                                .LineBreakMode(LineBreakMode.TailTruncation),
                                            new HStack(spacing: 8)
                                            {
                                                new Label(string.IsNullOrWhiteSpace(p.Barcode) ? p.Unit : $"{p.Barcode} · {p.Unit}")
                                                    .TextColor(BrandTheme.TextMuted)
                                                    .FontSize(11)
                                                    .LineBreakMode(LineBreakMode.TailTruncation),
                                                new PillView()
                                                    .Text(UiHelpers.StockLabel(p.Available, p.Unit, p.IsNonStocked))
                                                    .Type(UiHelpers.PillForStock(p.Available, 0, p.IsNonStocked))
                                                    .FontSize(10)
                                            }
                                        }
                                        .GridColumn(0),

                                        new VStack(spacing: 2)
                                        {
                                            new Label(UiHelpers.Money(p.Price, currency))
                                                .TextColor(BrandTheme.PrimaryText)
                                                .FontSize(13)
                                                .FontAttributes(FontAttributes.Bold)
                                                .HorizontalTextAlignment(TextAlignment.End),
                                            new Label("+ Add")
                                                .TextColor(BrandTheme.Success)
                                                .FontSize(11)
                                                .FontAttributes(FontAttributes.Bold)
                                                .HorizontalTextAlignment(TextAlignment.End)
                                        }
                                        .VCenter()
                                        .Margin(10, 0, 0, 0)
                                        .GridColumn(1)
                                    }
                                    .Padding(12, 10)
                                }
                                .BackgroundColor(BrandTheme.CardSurface)
                                .Stroke(BrandTheme.CardBorder)
                                .StrokeThickness(1)
                                .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.TileRadius))
                                .OnTapped(() => AddToCart(p)))
                        }
            };

        Border RenderCartPane() =>
            UiHelpers.Card(
                new VStack(spacing: 12)
                {
                    new Grid("Auto", "*,Auto")
                    {
                        new Label($"Cart ({cart.Count} lines · {totalUnits:0.##} qty)")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(15)
                            .FontAttributes(FontAttributes.Bold)
                            .GridColumn(0),
                        cart.Count > 0
                            ? new Label("Clear")
                                .TextColor(BrandTheme.Danger)
                                .FontSize(12)
                                .FontAttributes(FontAttributes.Bold)
                                .OnTapped(() => setCart([]))
                                .GridColumn(1)
                            : null
                    },

                    // Customer lookup
                    selectedCustomer is not null
                        ? new Border
                        {
                            new Grid("Auto", "*,Auto")
                            {
                                new VStack(spacing: 1)
                                {
                                    new Label(selectedCustomer.Name)
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(13)
                                        .FontAttributes(FontAttributes.Bold),
                                    new Label($"{selectedCustomer.Phone ?? "No phone"} · Bal {UiHelpers.Money(selectedCustomer.Balance, currency)}")
                                        .TextColor(BrandTheme.TextMuted)
                                        .FontSize(11)
                                }
                                .GridColumn(0),
                                new Label("Remove")
                                    .TextColor(BrandTheme.Danger)
                                    .FontSize(11)
                                    .FontAttributes(FontAttributes.Bold)
                                    .VCenter()
                                    .OnTapped(() => setSelectedCustomer(null))
                                    .GridColumn(1)
                            }
                            .Padding(10, 8)
                        }
                        .BackgroundColor(BrandTheme.PrimarySoft)
                        .Stroke(BrandTheme.Primary)
                        .StrokeThickness(1)
                        .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                        : new VStack(spacing: 6)
                        {
                            new TextEntry()
                                .Placeholder("Customer phone or name (optional)…")
                                .Text(customerQueryRef.Current)
                                .OnTextChanged((_, e) =>
                                {
                                    customerQueryRef.Current = e.NewTextValue ?? string.Empty;
                                    _ = DebouncedCustomerSearchAsync(customerQueryRef.Current);
                                })
                                .HeightRequest(42),
                            customerResults.Count > 0
                                ? new VStack(spacing: 4)
                                {
                                    customerResults.Take(4).Select(c =>
                                        new Border
                                        {
                                            new HStack(spacing: 8)
                                            {
                                                new Label(c.Name).TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold),
                                                new Label(c.Phone ?? "").TextColor(BrandTheme.TextMuted).FontSize(11)
                                            }
                                            .Padding(10, 6)
                                        }
                                        .BackgroundColor(BrandTheme.CardElevated)
                                        .Stroke(BrandTheme.CardBorder)
                                        .StrokeThickness(1)
                                        .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                                        .OnTapped(() =>
                                        {
                                            customerQueryRef.Current = string.Empty;
                                            setSelectedCustomer(c);
                                            setCustomerResults([]);
                                        }))
                                }
                                : null
                        },

                    // Cart lines
                    cart.Count == 0
                        ? UiHelpers.EmptyState("Cart is empty", "Tap any product from the catalog or scan a barcode.")
                        : new VStack(spacing: 8)
                        {
                            cart.Select(item =>
                                new Border
                                {
                                    new Grid("Auto", "*,Auto")
                                    {
                                        new VStack(spacing: 2)
                                        {
                                            new Label(item.Product.Name)
                                                .TextColor(BrandTheme.TextPrimary)
                                                .FontSize(13)
                                                .FontAttributes(FontAttributes.Bold)
                                                .LineBreakMode(LineBreakMode.TailTruncation),
                                            new Label($"{UiHelpers.Money(item.UnitPrice, currency)} × {item.Quantity:0.##} = {UiHelpers.Money(item.Quantity * item.UnitPrice, currency)}")
                                                .TextColor(BrandTheme.TextSecondary)
                                                .FontSize(11)
                                        }
                                        .GridColumn(0),

                                        new HStack(spacing: 6)
                                        {
                                            StepperBtn("-", () => UpdateQty(item.Product.Id, -1)),
                                            new Label($"{item.Quantity:0.##}")
                                                .TextColor(BrandTheme.TextPrimary)
                                                .FontSize(13)
                                                .FontAttributes(FontAttributes.Bold)
                                                .WidthRequest(26)
                                                .HorizontalTextAlignment(TextAlignment.Center)
                                                .VCenter(),
                                            StepperBtn("+", () => UpdateQty(item.Product.Id, 1))
                                        }
                                        .VCenter()
                                        .GridColumn(1)
                                    }
                                    .Padding(10, 8)
                                }
                                .BackgroundColor(BrandTheme.CardElevated)
                                .Stroke(BrandTheme.CardBorder)
                                .StrokeThickness(1)
                                .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ControlRadius)))
                        },

                    // Discount & Payment
                    new Grid("Auto", "*,*")
                    {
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
                    }
                    .ColumnSpacing(8),

                    // Payment method chips
                    new ScrollView
                    {
                        new HStack(spacing: 6)
                        {
                            PaymentChip("Cash", PaymentMethod.Cash, paymentMethod, setPaymentMethod),
                            PaymentChip("Card", PaymentMethod.Card, paymentMethod, setPaymentMethod),
                            PaymentChip("Wallet", PaymentMethod.MobileWallet, paymentMethod, setPaymentMethod),
                            PaymentChip("Bank", PaymentMethod.BankTransfer, paymentMethod, setPaymentMethod),
                            PaymentChip("COD", PaymentMethod.CashOnDelivery, paymentMethod, setPaymentMethod)
                        }
                    }
                    .Orientation(ScrollOrientation.Horizontal),

                    // Quick-Tender Cash Chips
                    new ScrollView
                    {
                        new HStack(spacing: 6)
                        {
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
                        }
                    }
                    .Orientation(ScrollOrientation.Horizontal),

                    // Totals summary
                    new Border
                    {
                        new VStack(spacing: 5)
                        {
                            SummaryRow("Subtotal", UiHelpers.Money(subtotal, currency), BrandTheme.TextSecondary),
                            discount > 0 ? SummaryRow("Discount", $"-{UiHelpers.Money(discount, currency)}", BrandTheme.WarningSoftFg) : null,
                            SummaryRow("Total", UiHelpers.Money(grandTotal, currency), BrandTheme.TextPrimary, bold: true, size: 16)
                        }
                        .Padding(12)
                    }
                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                    .StrokeThickness(0)
                    .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ControlRadius)),

                    // Live Change-Due / Balance-Due Inset Panel
                    new Border
                    {
                        new Grid("Auto", "*,Auto")
                        {
                            new Label(balance >= 0 ? "CHANGE DUE" : "BALANCE DUE")
                                .TextColor(balance >= 0 ? BrandTheme.SuccessSoftFg : BrandTheme.WarningSoftFg)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(0),
                            new Label(UiHelpers.Money(Math.Abs(balance), currency))
                                .TextColor(balance >= 0 ? BrandTheme.SuccessSoftFg : BrandTheme.WarningSoftFg)
                                .FontSize(18)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(1)
                        }
                        .Padding(14, 11)
                    }
                    .BackgroundColor(balance >= 0 ? BrandTheme.SuccessSoft : BrandTheme.WarningSoft)
                    .Stroke(balance >= 0 ? BrandTheme.SuccessSoftBorder : BrandTheme.WarningSoftBorder)
                    .StrokeThickness(1)
                    .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.ControlRadius)),

                    new ShinyButton()
                        .Text(checkingOut ? "Completing…" : $"Complete Sale · {currency} {grandTotal:N2}")
                        .Type(ButtonType.Primary)
                        .Appearance(ButtonAppearance.Filled)
                        .IsBusy(checkingOut)
                        .HeightRequest(50)
                        .HFill()
                        .OnClicked(CheckoutAsync)
                },
                padding: 16);

        if (splitLayout)
        {
            var cartWidth = _tier == LayoutTier.Desktop ? 368 : 320;
            return new Grid("*", $"*,{cartWidth}")
            {
                new ScrollView
                {
                    new VStack { RenderCatalogPane() }.Padding(20, 20, 8, 20)
                }
                .GridColumn(0),

                new ScrollView
                {
                    new VStack { RenderCartPane() }.VStart().Padding(8, 20, 20, 20)
                }
                .GridColumn(1)
            };
        }

        // Phone layout: pinned segmented tabs + scrollable active pane + sticky checkout bar
        return new Grid("Auto,*,Auto", "*")
        {
            UiHelpers.SegmentedTabs(
                [("catalog", "Catalog"), ("cart", $"Cart ({cart.Count})")],
                phonePane,
                setPhonePane)
            .Margin(14, 14, 14, 8)
            .GridRow(0),

            new ScrollView
            {
                new VStack
                {
                    phonePane == "cart"
                        ? RenderCartPane()
                        : RenderCatalogPane()
                }
                .Padding(14, 4, 14, 14)
            }
            .GridRow(1),

            cart.Count > 0 && phonePane == "catalog"
                ? new Border
                {
                    new Grid("Auto", "*,Auto")
                    {
                        new VStack(spacing: 1)
                        {
                            new Label($"{cart.Count} items · {totalUnits:0.##} qty")
                                .TextColor(Colors.White)
                                .FontSize(11),
                            new Label(UiHelpers.Money(grandTotal, currency))
                                .TextColor(Colors.White)
                                .FontSize(15)
                                .FontAttributes(FontAttributes.Bold)
                        }
                        .VCenter()
                        .GridColumn(0),

                        new ShinyButton()
                            .Text("View Cart →")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .HeightRequest(40)
                            .OnClicked(() => setPhonePane("cart"))
                            .GridColumn(1)
                    }
                    .Padding(14, 12)
                }
                .BackgroundColor(BrandTheme.IsDark ? BrandTheme.CardSurfaceElevated : Color.FromArgb("#0F172A"))
                .Stroke(BrandTheme.IsDark ? BrandTheme.CardBorder : Color.FromArgb("#1E293B"))
                .StrokeThickness(1)
                .StrokeShape(new RoundRectangle().CornerRadius(BrandTheme.TileRadius))
                .Margin(14, 0, 14, 12)
                .GridRow(2)
                : null
        };
    }

    private static VisualNode StepperBtn(string text, Action onTap) =>
        new Border
        {
            new Label(text)
                .TextColor(BrandTheme.TextPrimary)
                .FontSize(15)
                .FontAttributes(FontAttributes.Bold)
                .HCenter()
                .VCenter()
        }
        .BackgroundColor(BrandTheme.SurfaceSubtle)
        .Stroke(BrandTheme.CardBorder)
        .StrokeThickness(1)
        .StrokeShape(new RoundRectangle().CornerRadius(8))
        .WidthRequest(30)
        .HeightRequest(30)
        .OnTapped(onTap);

    private static VisualNode PaymentChip(string label, PaymentMethod method, PaymentMethod current, Action<PaymentMethod> onSelect) =>
        UiHelpers.Chip(label, method == current, () => onSelect(method));

    private static VisualNode SummaryRow(string label, string value, Color valueColor, bool bold = false, double size = 13) =>
        new Grid("Auto", "*,Auto")
        {
            new Label(label)
                .TextColor(bold ? BrandTheme.TextPrimary : BrandTheme.TextSecondary)
                .FontSize(size)
                .FontAttributes(bold ? FontAttributes.Bold : FontAttributes.None)
                .GridColumn(0),
            new Label(value)
                .TextColor(valueColor)
                .FontSize(size)
                .FontAttributes(FontAttributes.Bold)
                .GridColumn(1)
        };
}
