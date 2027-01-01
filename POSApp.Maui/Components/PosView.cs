using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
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
using BadgePosition = Shiny.Maui.Controls.BadgePosition;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
using ButtonType = Shiny.Maui.Controls.ButtonType;
using FontAttributes = Microsoft.Maui.Controls.FontAttributes;
using IKeyboardShortcutService = Shiny.Maui.Controls.IKeyboardShortcutService;
using LineBreakMode = Microsoft.Maui.LineBreakMode;
using PillType = Shiny.Maui.Controls.PillType;

namespace POSApp.Maui.Components;

public sealed partial class PosView : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] ISalesClient _salesClient;
    [Inject] ICatalogClient _catalogClient;
    [Inject] AppDataCache _cache;
    [Inject] AppNavigationState _navState;
    [Inject] DeviceEssentials _essentials;
    [Inject] SoundFeedbackService _sound;
    [Inject] WhatsAppShareService _whatsApp;
    [Inject] IDialogService? _dialogs;
    [Inject] IKeyboardShortcutService? _shortcuts;
    [Inject] PosPreferences _posPrefs;
    [Inject] IToaster? _toaster;

    private sealed record CartItem(
        SalesProduct Product,
        decimal Quantity,
        decimal UnitPrice,
        string PriceText,
        string QtyText,
        decimal? MaxReturnQty = null,
        decimal BasePrice = 0m,
        decimal LineDiscount = 0m,
        bool LineDiscountIsPercent = false,
        string LineDiscountText = "");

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

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var splitLayout = _tier != LayoutTier.Phone;

        var cachedOptions = _cache.Get<SalesOptions>("pos:options");
        var initialLocId = ResolveDefaultLocation(cachedOptions);
        var cachedProducts = initialLocId.HasValue
            ? _cache.Get<IReadOnlyList<SalesProduct>>($"pos:items:{initialLocId.Value}") ?? []
            : [];

        var (options, setOptions) = UseState<SalesOptions?>(cachedOptions);
        var (locationId, setLocationId) = UseState<int?>(initialLocId);
        var (products, setProducts) = UseState<IReadOnlyList<SalesProduct>>(cachedProducts);
        var (searching, setSearching) = UseState(false);

        var (customerResults, setCustomerResults) = UseState<IReadOnlyList<CustomerOption>>([]);
        var (selectedCustomer, setSelectedCustomer) = UseState<CustomerOption?>(null);
        var (showNewCustomer, setShowNewCustomer) = UseState(false);
        var (newCustName, setNewCustName) = UseState(string.Empty);
        var (newCustPhone, setNewCustPhone) = UseState(string.Empty);
        var (newCustAddress, setNewCustAddress) = UseState(string.Empty);
        var (newCustOpeningBalance, setNewCustOpeningBalance) = UseState(string.Empty);
        var (creatingCustomer, setCreatingCustomer) = UseState(false);

        var (cart, setCart) = UseState<List<CartItem>>([]);
        var (saleNotes, setSaleNotes) = UseState(string.Empty);
        var (blindReturnMode, setBlindReturnMode) = UseState(false);
        var (discountText, setDiscountText) = UseState(string.Empty);
        var (discountIsPercent, setDiscountIsPercent) = UseState(false);
        var (paymentText, setPaymentText) = UseState(string.Empty);
        var (paymentMethod, setPaymentMethod) = UseState(PaymentMethod.Cash);
        var (isSplitPayment, setIsSplitPayment) = UseState(false);
        var (splitRows, setSplitRows) = UseState<List<SplitTenderRow>>([]);

        var (requiresDelivery, setRequiresDelivery) = UseState(false);
        var (deliveryChargeText, setDeliveryChargeText) = UseState(string.Empty);
        var (deliveryCourier, setDeliveryCourier) = UseState(string.Empty);
        var (trackingNumber, setTrackingNumber) = UseState(string.Empty);

        var (activeDraftRequestId, setActiveDraftRequestId) = UseState<Guid?>(null);
        var (draftRevision, setDraftRevision) = UseState(0L);
        var (showParked, setShowParked) = UseState(false);
        var (showParkPrompt, setShowParkPrompt) = UseState(false);
        var (parkNoteDraft, setParkNoteDraft) = UseState(string.Empty);
        var (draftMeta, setDraftMeta) = UseState<Dictionary<Guid, ParkedDraftMeta>>([]);
        var (draftBusy, setDraftBusy) = UseState(false);
        var (parking, setParking) = UseState(false);

        var (showReturnLookup, setShowReturnLookup) = UseState(false);
        var (receiptLookupText, setReceiptLookupText) = UseState(string.Empty);
        var (lookupBusy, setLookupBusy) = UseState(false);
        var (foundBill, setFoundBill) = UseState<SaleBill?>(null);
        var (originalSaleId, setOriginalSaleId) = UseState<int?>(null);

        var (phonePane, setPhonePane) = UseState("catalog");
        var (checkingOut, setCheckingOut) = UseState(false);
        var (showCheckout, setShowCheckout) = UseState(false);
        var (showCustomerPicker, setShowCustomerPicker) = UseState(false);
        var (error, setError) = UseState<string?>(null);
        var (lastReceipt, setLastReceipt) = UseState<SalesResult?>(null);
        var (lastSaleId, setLastSaleId) = UseState<int?>(null);
        var (viewingBillId, setViewingBillId) = UseState<int?>(null);
        var (backdateEnabled, setBackdateEnabled) = UseState(false);
        var (backdateText, setBackdateText) = UseState(string.Empty);
        var (searchFocused, setSearchFocused) = UseState(false);
        var (searchText, setSearchText) = UseState(string.Empty);
        var (showCameraScanner, setShowCameraScanner) = UseState(false);
        var (unknownBarcode, setUnknownBarcode) = UseState<string?>(null);
        var (removedUndo, setRemovedUndo) = UseState<(CartItem Item, int Index)?>(null);
        var (costByProductId, setCostByProductId) = UseState<Dictionary<int, decimal>>([]);
        var (searchFocusToken, setSearchFocusToken) = UseState(0);
        var (customerFocusToken, setCustomerFocusToken) = UseState(0);
        var (prefTick, setPrefTick) = UseState(0);
        _ = prefTick;

        var queryRef = UseRef(string.Empty);
        var customerQueryRef = UseRef(string.Empty);
        var mountedRef = UseRef(true);
        var prefTickRef = UseRef(0);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);
        var customerCtsRef = UseRef<CancellationTokenSource?>(null);
        var blurCtsRef = UseRef<CancellationTokenSource?>(null);
        var undoCtsRef = UseRef<CancellationTokenSource?>(null);
        var fetchedCostIdsRef = UseRef<HashSet<int>>([]);
        var searchFocusTickRef = UseRef(0);
        var customerFocusTickRef = UseRef(0);
        var canViewCost = _session.CurrentSession?.HasPermission("ViewCostPrice") == true;

        void HandleSearchFocus()
        {
            RequestCancellation.CancelSlot(blurCtsRef);
            setSearchFocused(true);
        }

        async Task HandleSearchUnfocusAsync()
        {
            var cts = RequestCancellation.Replace(blurCtsRef, out var token);
            var ok = await RequestCancellation.DelayAsync(180, token);
            RequestCancellation.ReleaseOwned(blurCtsRef, cts);
            if (ok && !token.IsCancellationRequested)
            {
                setSearchFocused(false);
            }
        }

        void ResetEditor()
        {
            queryRef.Current = string.Empty;
            setSearchText(string.Empty);
            customerQueryRef.Current = string.Empty;
            setCart([]);
            setSaleNotes(string.Empty);
            setBlindReturnMode(false);
            setDiscountText(string.Empty);
            setDiscountIsPercent(false);
            setUnknownBarcode(null);
            setRemovedUndo(null);
            setPaymentText(string.Empty);
            setPaymentMethod(PaymentMethod.Cash);
            setIsSplitPayment(false);
            setSplitRows([]);
            setSelectedCustomer(null);
            setCustomerResults([]);
            setShowCustomerPicker(false);
            setShowCheckout(false);
            setRequiresDelivery(false);
            setDeliveryChargeText(string.Empty);
            setDeliveryCourier(string.Empty);
            setTrackingNumber(string.Empty);
            setActiveDraftRequestId(null);
            setDraftRevision(0L);
            setOriginalSaleId(null);
            setFoundBill(null);
            setReceiptLookupText(string.Empty);
            setShowParkPrompt(false);
            setParkNoteDraft(string.Empty);
            setBackdateEnabled(false);
            setBackdateText(string.Empty);
        }

        async Task LoadProductsAsync(int locId, string query, CancellationToken ct)
        {
            setSearching(true);
            var res = await _salesClient.SearchAsync(locId, string.IsNullOrWhiteSpace(query) ? null : query.Trim(), ct).ToResultAsync(ct);
            if (mountedRef.Current && !ct.IsCancellationRequested)
            {
                if (res.IsFailure)
                {
                    if (!res.IsCanceled()) setError(res.UserMessage());
                }
                else if (res.TryGetOk(out var found) && found is not null)
                {
                    if (string.IsNullOrWhiteSpace(query))
                    {
                        _cache.Set($"pos:items:{locId}", found);
                    }
                    setProducts(found);
                }
                setSearching(false);
            }
        }

        async Task DebouncedProductSearchAsync(int locId, string query)
        {
            var cts = RequestCancellation.Replace(searchCtsRef, out var ct);
            if (await RequestCancellation.DelayAsync(220, ct))
            {
                await LoadProductsAsync(locId, query, ct);
            }
            RequestCancellation.ReleaseOwned(searchCtsRef, cts);
        }

        async Task LoadProductsNowAsync(int locId, string query)
        {
            var cts = RequestCancellation.Replace(searchCtsRef, out var ct);
            await LoadProductsAsync(locId, query, ct);
            RequestCancellation.ReleaseOwned(searchCtsRef, cts);
        }

        async Task DebouncedCustomerSearchAsync(string query)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                RequestCancellation.CancelSlot(customerCtsRef);
                setCustomerResults([]);
                return;
            }
            var cts = RequestCancellation.Replace(customerCtsRef, out var ct);
            if (await RequestCancellation.DelayAsync(250, ct))
            {
                var res = await _salesClient.SearchCustomersAsync(query.Trim(), ct).ToResultAsync(ct);
                if (mountedRef.Current && !ct.IsCancellationRequested && res.TryGetOk(out var list) && list is not null)
                {
                    setCustomerResults(list);
                }
            }
            RequestCancellation.ReleaseOwned(customerCtsRef, cts);
        }

        async Task LoadOptionsAsync()
        {
            var res = await _salesClient.OptionsAsync().ToResultAsync();
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError($"Unable to load POS options. {res.UserMessage()}");
                return;
            }
            if (res.TryGetOk(out var opts) && opts is not null)
            {
                _cache.Set("pos:options", opts);
                var defaultLoc = ResolveDefaultLocation(opts);

                setOptions(opts);
                if (defaultLoc.HasValue && !locationId.HasValue)
                {
                    setLocationId(defaultLoc.Value);
                }
            }
        }

        void RefreshProducts()
        {
            if (!locationId.HasValue)
            {
                _ = LoadOptionsAsync();
                return;
            }
            _ = LoadProductsNowAsync(locationId.Value, queryRef.Current);
        }

        void EnsureProductCostLoaded(int productId)
        {
            if (!canViewCost || productId <= 0) return;
            if (!fetchedCostIdsRef.Current.Add(productId)) return;
            _ = ResultTaskExtensions.TryAsync(async () =>
            {
                var detail = await _catalogClient.GetItemAsync(productId, locationId);
                if (!mountedRef.Current || detail?.Item.Cost is not { } cost || cost <= 0m) return false;
                var next = new Dictionary<int, decimal>(costByProductId) { [productId] = cost };
                setCostByProductId(next);
                return true;
            });
        }

        void AddToCart(SalesProduct product, decimal qty = 1m, decimal? priceOverride = null, decimal? maxReturnQty = null)
        {
            setError(null);
            setLastReceipt(null);
            setUnknownBarcode(null);
            EnsureProductCostLoaded(product.Id);
            var effectiveQty = maxReturnQty.HasValue
                ? qty
                : (blindReturnMode && qty > 0m ? -qty : qty);
            var unitPrice = priceOverride ?? product.Price;
            var next = new List<CartItem>(cart);
            var idx = next.FindIndex(c => c.Product.Id == product.Id && c.UnitPrice == unitPrice);
            if (idx >= 0)
            {
                var current = next[idx];
                var updatedQty = current.Quantity + effectiveQty;
                var effectiveMax = current.MaxReturnQty ?? maxReturnQty;
                if (effectiveMax.HasValue && updatedQty < -Math.Abs(effectiveMax.Value))
                {
                    updatedQty = -Math.Abs(effectiveMax.Value);
                    setError($"Return quantity for {product.Name} cannot exceed sold qty ({Math.Abs(effectiveMax.Value):0.###}).");
                }
                if (updatedQty == 0m)
                {
                    next.RemoveAt(idx);
                }
                else
                {
                    next[idx] = current with
                    {
                        Quantity = updatedQty,
                        QtyText = updatedQty.ToString("0.###", CultureInfo.InvariantCulture),
                        MaxReturnQty = effectiveMax
                    };
                }
            }
            else
            {
                var clampedQty = maxReturnQty.HasValue
                    ? Math.Max(effectiveQty, -Math.Abs(maxReturnQty.Value))
                    : effectiveQty;
                next.Add(new CartItem(
                    product,
                    clampedQty,
                    unitPrice,
                    unitPrice.ToString("0.##", CultureInfo.InvariantCulture),
                    clampedQty.ToString("0.###", CultureInfo.InvariantCulture),
                    maxReturnQty,
                    BasePrice: unitPrice));
            }
            setCart(next);
        }

        void UpdateQty(int lineIndex, decimal delta)
        {
            if (lineIndex < 0 || lineIndex >= cart.Count) return;
            var next = new List<CartItem>(cart);
            var item = next[lineIndex];
            var qty = item.Quantity + delta;
            if (item.MaxReturnQty.HasValue)
            {
                var maxAbs = Math.Abs(item.MaxReturnQty.Value);
                if (qty < -maxAbs)
                {
                    qty = -maxAbs;
                    setError($"Return quantity for {item.Product.Name} cannot exceed sold qty ({maxAbs:0.###}).");
                }
                else if (qty > 0m)
                {
                    qty = 0m;
                }
            }
            if (qty == 0m)
            {
                next.RemoveAt(lineIndex);
            }
            else
            {
                next[lineIndex] = item with
                {
                    Quantity = qty,
                    QtyText = qty.ToString("0.###", CultureInfo.InvariantCulture)
                };
            }
            setCart(next);
        }

        void UpdateQtyText(int lineIndex, string rawText)
        {
            if (lineIndex < 0 || lineIndex >= cart.Count) return;
            var next = new List<CartItem>(cart);
            var item = next[lineIndex];
            if (string.IsNullOrWhiteSpace(rawText) || rawText == "-")
            {
                next[lineIndex] = item with { QtyText = rawText };
                setCart(next);
                return;
            }
            if (decimal.TryParse(rawText.Trim(), NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
            {
                if (!item.Product.AllowFractionUnit && parsed % 1m != 0m)
                {
                    parsed = Math.Truncate(parsed);
                }
                if (item.MaxReturnQty.HasValue)
                {
                    var maxAbs = Math.Abs(item.MaxReturnQty.Value);
                    if (parsed < -maxAbs)
                    {
                        parsed = -maxAbs;
                        setError($"Return quantity for {item.Product.Name} cannot exceed sold qty ({maxAbs:0.###}).");
                    }
                    else if (parsed > 0m)
                    {
                        parsed = -Math.Min(parsed, maxAbs);
                    }
                }
                next[lineIndex] = item with { QtyText = rawText, Quantity = parsed };
            }
            else
            {
                next[lineIndex] = item with { QtyText = rawText };
            }
            setCart(next);
        }

        void UpdateUnitPrice(int lineIndex, string rawText)
        {
            if (lineIndex < 0 || lineIndex >= cart.Count) return;
            var next = new List<CartItem>(cart);
            var item = next[lineIndex];
            var parsedPrice = item.UnitPrice;
            if (string.IsNullOrWhiteSpace(rawText))
            {
                parsedPrice = 0m;
            }
            else if (decimal.TryParse(rawText, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) && parsed >= 0m)
            {
                parsedPrice = parsed;
            }
            next[lineIndex] = item with { PriceText = rawText, UnitPrice = parsedPrice };
            setCart(next);
        }

        void UpdateLineDiscount(int lineIndex, string rawText, bool isPercent)
        {
            if (lineIndex < 0 || lineIndex >= cart.Count) return;
            var next = new List<CartItem>(cart);
            var item = next[lineIndex];
            var basePrice = item.BasePrice > 0m ? item.BasePrice : item.Product.Price;
            var discVal = decimal.TryParse(rawText.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) && parsed >= 0m ? parsed : 0m;
            var effectivePrice = isPercent
                ? Math.Max(0m, basePrice * (1m - Math.Min(100m, discVal) / 100m))
                : Math.Max(0m, basePrice - discVal);
            next[lineIndex] = item with
            {
                BasePrice = basePrice,
                LineDiscount = discVal,
                LineDiscountIsPercent = isPercent,
                LineDiscountText = rawText,
                UnitPrice = effectivePrice,
                PriceText = effectivePrice.ToString("0.##", CultureInfo.InvariantCulture)
            };
            setCart(next);
        }

        void RemoveLineAt(int lineIndex)
        {
            if (lineIndex < 0 || lineIndex >= cart.Count) return;
            var removed = cart[lineIndex];
            var next = new List<CartItem>(cart);
            next.RemoveAt(lineIndex);
            setCart(next);
            setRemovedUndo((removed, lineIndex));
            var cts = RequestCancellation.Replace(undoCtsRef, out var ct);
            _ = Task.Run(async () =>
            {
                var ok = await RequestCancellation.DelayAsync(5000, ct);
                RequestCancellation.ReleaseOwned(undoCtsRef, cts);
                if (ok && mountedRef.Current)
                {
                    UiHelpers.OnMainThread(() =>
                    {
                        if (mountedRef.Current) setRemovedUndo(null);
                    });
                }
            });
        }

        void UndoRemoveLine()
        {
            if (removedUndo is not { } undo) return;
            RequestCancellation.CancelSlot(undoCtsRef);
            var next = new List<CartItem>(cart);
            var insertIdx = Math.Clamp(undo.Index, 0, next.Count);
            next.Insert(insertIdx, undo.Item);
            setCart(next);
            setRemovedUndo(null);
            _essentials.HapticClick();
        }

        async Task ConfirmClearCartAsync()
        {
            if (cart.Count == 0 && !originalSaleId.HasValue && !activeDraftRequestId.HasValue) return;
            if (_dialogs is not null)
            {
                var ok = await _dialogs.Confirm("Clear cart?", "Remove all items from the current cart?", "Clear", "Keep");
                if (!ok) return;
            }
            ResetEditor();
        }

        async Task CreateCustomerAsync()
        {
            var name = newCustName.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                setError("Enter a customer name.");
                return;
            }
            if (creatingCustomer) return;
            setCreatingCustomer(true);
            setError(null);
            var phone = string.IsNullOrWhiteSpace(newCustPhone) ? null : newCustPhone.Trim();
            var addr = string.IsNullOrWhiteSpace(newCustAddress) ? null : newCustAddress.Trim();
            var opening = 0m;
            if (options?.CanSetOpeningBalance == true && !string.IsNullOrWhiteSpace(newCustOpeningBalance))
            {
                if (!decimal.TryParse(newCustOpeningBalance.Trim(), NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out opening))
                {
                    setError("Enter a valid numeric opening balance.");
                    setCreatingCustomer(false);
                    return;
                }
            }
            var idRes = await _salesClient.AddCustomerAsync(new CustomerInput(name, phone, opening) { Address = addr }).ToResultAsync();
            if (idRes.IsFailure)
            {
                if (!idRes.IsCanceled()) setError($"Could not create customer. {idRes.UserMessage()}");
                setCreatingCustomer(false);
                return;
            }
            var id = idRes.TryGetOk(out var newId) ? newId : 0;
            var created = new CustomerOption(id, name, opening) { Phone = phone, Address = addr };
            _essentials.HapticClick();
            setSelectedCustomer(created);
            setShowNewCustomer(false);
            setNewCustName(string.Empty);
            setNewCustPhone(string.Empty);
            setNewCustAddress(string.Empty);
            setNewCustOpeningBalance(string.Empty);
            setCustomerResults([]);
            customerQueryRef.Current = string.Empty;
            setCreatingCustomer(false);
            if (_toaster is not null)
            {
                await _toaster.SuccessAsync($"Customer '{name}' created");
            }
        }

        async Task LookupReceiptAsync()
        {
            var num = receiptLookupText.Trim();
            if (string.IsNullOrWhiteSpace(num) || lookupBusy) return;
            setLookupBusy(true);
            setError(null);
            var billRes = await _salesClient.FindReceiptAsync(num).ToResultAsync();
            if (billRes.IsFailure)
            {
                setLookupBusy(false);
                if (!billRes.IsCanceled()) setError($"Receipt lookup failed. {billRes.UserMessage()}");
                return;
            }
            if (!billRes.TryGetOk(out var bill) || bill is null)
            {
                setFoundBill(null);
                setError($"Receipt '{num}' was not found.");
            }
            else
            {
                setFoundBill(bill);
                if (bill.CustomerId.HasValue)
                {
                    var custRes = await _salesClient.GetCustomerAsync(bill.CustomerId.Value).ToResultAsync();
                    if (custRes.TryGetOk(out var cust) && cust is not null)
                    {
                        setSelectedCustomer(cust);
                    }
                    else if (!string.IsNullOrWhiteSpace(bill.Customer))
                    {
                        setSelectedCustomer(new CustomerOption(bill.CustomerId.Value, bill.Customer, bill.PreviousDue) { Phone = bill.CustomerPhone, Address = bill.CustomerAddress });
                    }
                }
            }
            setLookupBusy(false);
        }

        void AddReturnLine(SaleBill bill, BillLine line)
        {
            var soldQty = Math.Abs(line.Quantity);
            var product = new SalesProduct(
                Id: line.ProductId,
                Name: line.Name,
                Barcode: line.Barcode,
                Unit: line.Unit,
                Price: line.UnitPrice,
                Available: 0m,
                AllowFractionUnit: soldQty % 1m != 0m);
            _essentials.HapticClick();
            setOriginalSaleId(bill.Id);
            AddToCart(product, qty: -soldQty, priceOverride: line.UnitPrice, maxReturnQty: soldQty);
        }

        void ReturnAllLines(SaleBill bill)
        {
            if (bill.Lines.Length == 0) return;
            _essentials.HapticClick();
            setError(null);
            setLastReceipt(null);
            setOriginalSaleId(bill.Id);
            var returnItems = bill.Lines
                .Where(l => l.Quantity > 0m)
                .Select(l =>
                {
                    var soldQty = Math.Abs(l.Quantity);
                    var prod = new SalesProduct(
                        Id: l.ProductId,
                        Name: l.Name,
                        Barcode: l.Barcode,
                        Unit: l.Unit,
                        Price: l.UnitPrice,
                        Available: 0m,
                        AllowFractionUnit: soldQty % 1m != 0m);
                    return new CartItem(
                        prod,
                        -soldQty,
                        l.UnitPrice,
                        l.UnitPrice.ToString("0.##", CultureInfo.InvariantCulture),
                        (-soldQty).ToString("0.###", CultureInfo.InvariantCulture),
                        MaxReturnQty: soldQty);
                })
                .ToList();
            setCart(returnItems);
            if (_toaster is not null)
            {
                _ = _toaster.InfoAsync($"Loaded {returnItems.Count} return line(s) from #{bill.Number}");
            }
        }

        async Task HandleBarcodeInputAsync(string? rawOverride = null)
        {
            var rawInput = (rawOverride ?? queryRef.Current).Trim();
            if (string.IsNullOrEmpty(rawInput) || !locationId.HasValue) return;
            setError(null);
            setUnknownBarcode(null);

            var parsed = BarcodeWedgeParser.Parse(rawInput);
            if (parsed is null) return;

            if (parsed.Kind == BarcodeScanKind.Receipt && parsed.ReceiptId is { } receiptId)
            {
                _sound.PlaySuccess();
                _essentials.HapticClick();
                queryRef.Current = string.Empty;
                setSearchText(string.Empty);
                setShowReturnLookup(true);
                setReceiptLookupText(receiptId.ToString(CultureInfo.InvariantCulture));
                setLookupBusy(true);
                var lookupRes = await _salesClient.FindReceiptAsync(receiptId.ToString(CultureInfo.InvariantCulture)).ToResultAsync();
                if (!mountedRef.Current) return;
                setLookupBusy(false);
                if (lookupRes.TryGetOk(out var found) && found is not null)
                {
                    setFoundBill(found);
                    if (found.CustomerId.HasValue && !string.IsNullOrWhiteSpace(found.Customer))
                    {
                        setSelectedCustomer(new CustomerOption(found.CustomerId.Value, found.Customer, found.PreviousDue) { Phone = found.CustomerPhone, Address = found.CustomerAddress });
                    }
                    if (_toaster is not null) await _toaster.SuccessAsync($"Opened receipt #{found.Number}");
                }
                else
                {
                    _sound.PlayError();
                    setFoundBill(null);
                    setError($"Receipt '{receiptId}' was not found.");
                }
                return;
            }

            var code = parsed.Code;
            var qty = parsed.Quantity;

            var exact = products.FirstOrDefault(p =>
                string.Equals(p.Barcode, code, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                queryRef.Current = string.Empty;
                setSearchText(string.Empty);
                setSearchFocused(false);
                _essentials.HapticClick();
                if (!exact.IsNonStocked && exact.Available <= 0m && !blindReturnMode)
                {
                    _sound.PlayError();
                }
                else
                {
                    _sound.PlaySuccess();
                }
                AddToCart(exact, qty: qty);
                if (_toaster is not null) await _toaster.SuccessAsync(qty == 1m ? $"Added {exact.Name}" : $"Added {qty:0.###}× {exact.Name}");
                return;
            }

            var findRes = await _catalogClient.FindByBarcodeAsync(code).ToResultAsync();
            if (!mountedRef.Current) return;
            if (findRes.IsFailure)
            {
                _sound.PlayError();
                setError(findRes.UserMessage());
                return;
            }
            if (findRes.TryGetOk(out var row) && row is not null)
            {
                if (row.Cost is > 0m)
                {
                    var nextCosts = new Dictionary<int, decimal>(costByProductId) { [row.Id] = row.Cost.Value };
                    setCostByProductId(nextCosts);
                    fetchedCostIdsRef.Current.Add(row.Id);
                }
                var salesItem = new SalesProduct(row.Id, row.Name, row.Barcode, row.Unit, row.Price, row.Stock, row.AllowFractionUnit, row.IsNonStocked);
                queryRef.Current = string.Empty;
                setSearchText(string.Empty);
                setSearchFocused(false);
                _essentials.HapticClick();
                if (!salesItem.IsNonStocked && salesItem.Available <= 0m && !blindReturnMode)
                {
                    _sound.PlayError();
                }
                else
                {
                    _sound.PlaySuccess();
                }
                AddToCart(salesItem, qty: qty);
                if (_toaster is not null) await _toaster.SuccessAsync(qty == 1m ? $"Added {row.Name}" : $"Added {qty:0.###}× {row.Name}");
            }
            else
            {
                _sound.PlayError();
                setUnknownBarcode(code);
                setError($"No item matched barcode '{code}'.");
            }
        }

        Task QuickBarcodeAddAsync() => HandleBarcodeInputAsync();

        var subtotal = cart.Sum(c => c.Quantity * c.UnitPrice);
        var rawDiscountInput = decimal.TryParse(discountText, NumberStyles.Any, CultureInfo.InvariantCulture, out var dVal) && dVal > 0 ? dVal : 0m;
        var discount = discountIsPercent
            ? Math.Round(Math.Max(0m, subtotal) * Math.Min(100m, rawDiscountInput) / 100m, 2)
            : rawDiscountInput;
        var deliveryCharge = requiresDelivery ? PosPaymentPanel.ParseAmount(deliveryChargeText) : 0m;
        var rawTotal = subtotal - discount + deliveryCharge;
        var grandTotal = originalSaleId.HasValue && rawTotal < 0m ? rawTotal : Math.Max(0m, rawTotal);

        var belowCostLines = canViewCost
            ? cart.Where(c => c.Quantity > 0m && costByProductId.TryGetValue(c.Product.Id, out var cost) && cost > 0m && c.UnitPrice < cost)
                .Select(c => (Name: c.Product.Name, Cost: costByProductId[c.Product.Id], Price: c.UnitPrice))
                .ToArray()
            : [];

        var previousDue = selectedCustomer?.Balance ?? 0m;
        var payableTotal = grandTotal < 0m
            ? Math.Abs(grandTotal)
            : Math.Max(0m, grandTotal + Math.Max(0m, previousDue));
        var singleTendered = string.IsNullOrWhiteSpace(paymentText)
            ? 0m
            : PosPaymentPanel.ParseAmount(paymentText);
        var totalUnits = cart.Sum(c => Math.Abs(c.Quantity));
        var badgeText = totalUnits > 0 ? ((int)Math.Ceiling(totalUnits)).ToString(CultureInfo.InvariantCulture) : string.Empty;
        var parkedCount = options?.Drafts.Length ?? 0;
        var parkedBadgeText = parkedCount > 0 ? parkedCount.ToString(CultureInfo.InvariantCulture) : string.Empty;

        bool TryResolveBackdate(out DateTimeOffset? transactionTime, out string? validationError)
        {
            transactionTime = null;
            validationError = null;
            if (options?.CanBackdate != true || !backdateEnabled) return true;
            var raw = backdateText.Trim();
            if (string.IsNullOrWhiteSpace(raw))
            {
                validationError = "Enter a valid backdate in YYYY-MM-DD HH:mm format.";
                return false;
            }
            if (DateTime.TryParseExact(raw, ["yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var localDt))
            {
                transactionTime = new DateTimeOffset(localDt, TimeZoneInfo.Local.GetUtcOffset(localDt));
                return true;
            }
            if (DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var onlyDate))
            {
                var combined = onlyDate.ToDateTime(TimeOnly.FromDateTime(DateTime.Now));
                transactionTime = new DateTimeOffset(combined, TimeZoneInfo.Local.GetUtcOffset(combined));
                return true;
            }
            validationError = "Backdate must be in YYYY-MM-DD HH:mm format.";
            return false;
        }

        SalesCommand BuildCommand(int locId, DateTimeOffset? transactionTime)
        {
            var isRefund = grandTotal < 0m;
            var deliveryAllowed = (options?.OnlineDeliveryEnabled ?? false) && requiresDelivery && !isRefund;
            PaymentInput[]? splitInputs = null;
            decimal cmdPayment;
            PaymentMethod cmdMethod;

            if (isSplitPayment)
            {
                splitInputs = splitRows
                    .Select(r =>
                    {
                        var amt = PosPaymentPanel.ParseAmount(r.AmountText);
                        var method = r.Method == PaymentMethod.CashOnDelivery && !deliveryAllowed
                            ? PaymentMethod.Cash
                            : r.Method;
                        return new PaymentInput(method, isRefund ? -Math.Abs(amt) : amt);
                    })
                    .Where(p => p.Amount != 0m)
                    .ToArray();
                cmdPayment = splitInputs.Sum(p => p.Amount);
                cmdMethod = splitInputs.FirstOrDefault()?.Method ?? PaymentMethod.Cash;
            }
            else
            {
                var effectiveMethod = paymentMethod == PaymentMethod.CashOnDelivery && !deliveryAllowed
                    ? PaymentMethod.Cash
                    : paymentMethod;
                cmdMethod = effectiveMethod;
                if (isRefund)
                {
                    var absRefund = string.IsNullOrWhiteSpace(paymentText)
                        ? 0m
                        : Math.Min(singleTendered, Math.Abs(grandTotal));
                    cmdPayment = -absRefund;
                }
                else if (effectiveMethod == PaymentMethod.Cash)
                {
                    // Pass full tendered cash so bill.Tendered > bill.Paid prints Change Due.
                    cmdPayment = singleTendered;
                }
                else
                {
                    cmdPayment = Math.Min(singleTendered, payableTotal);
                }
            }

            return new SalesCommand(
                RequestId: activeDraftRequestId ?? Guid.NewGuid(),
                LocationId: locId,
                CustomerId: selectedCustomer?.Id,
                Lines: cart.Select(c => new SalesLine(c.Product.Id, c.Quantity, c.UnitPrice)).ToArray(),
                Discount: discount,
                Payment: cmdPayment,
                Method: cmdMethod,
                Notes: string.IsNullOrWhiteSpace(saleNotes) ? null : saleNotes.Trim())
            {
                WorkingDate = options?.WorkingDate,
                TransactionTime = transactionTime,
                Revision = draftRevision,
                Payments = splitInputs is { Length: > 0 } ? splitInputs : null,
                OriginalSaleId = originalSaleId,
                RequiresDelivery = deliveryAllowed,
                DeliveryCharge = deliveryAllowed ? deliveryCharge : 0m,
                DeliveryCourier = deliveryAllowed && !string.IsNullOrWhiteSpace(deliveryCourier) ? deliveryCourier.Trim() : null,
                TrackingNumber = deliveryAllowed && !string.IsNullOrWhiteSpace(trackingNumber) ? trackingNumber.Trim() : null
            };
        }

        async Task HydrateDraftMetaAsync(IReadOnlyList<SalesDraftRow> drafts)
        {
            if (drafts.Count == 0) return;
            var next = new Dictionary<Guid, ParkedDraftMeta>(draftMeta);
            foreach (var row in drafts)
            {
                var dRes = await _salesClient.DraftAsync(row.RequestId).ToResultAsync();
                if (!dRes.TryGetOk(out var d) || d is null) continue;
                var preview = string.Join(", ", d.Lines.Take(3).Select(l => $"{l.Quantity:0.##}× {l.Product.Name}"));
                if (d.Lines.Length > 3) preview += $" +{d.Lines.Length - 3} more";
                var existingAt = next.TryGetValue(row.RequestId, out var prev) ? prev.ParkedAt : null;
                next[row.RequestId] = new ParkedDraftMeta(
                    Note: d.Notes,
                    ItemCount: d.Lines.Length,
                    TotalUnits: d.Lines.Sum(l => Math.Abs(l.Quantity)),
                    LinePreview: preview,
                    ParkedAt: existingAt);
            }
            if (mountedRef.Current)
            {
                setDraftMeta(next);
            }
        }

        void OpenParkPrompt()
        {
            if (parking || checkingOut || !locationId.HasValue) return;
            if (cart.Count == 0)
            {
                setError("Add at least one item before parking a cart.");
                return;
            }
            setParkNoteDraft(saleNotes);
            setShowParkPrompt(true);
        }

        async Task ParkCartAsync(string? noteOverride = null)
        {
            if (parking || checkingOut || !locationId.HasValue) return;
            if (cart.Count == 0)
            {
                setError("Add at least one item before parking a cart.");
                return;
            }

            if (!TryResolveBackdate(out var txTime, out var backdateErr))
            {
                setError(backdateErr);
                return;
            }

            var reqId = activeDraftRequestId ?? Guid.NewGuid();
            var effectiveNote = noteOverride is not null ? noteOverride.Trim() : saleNotes.Trim();
            var preview = string.Join(", ", cart.Take(3).Select(l => $"{l.Quantity:0.##}× {l.Product.Name}"));
            if (cart.Count > 3) preview += $" +{cart.Count - 3} more";
            var itemCount = cart.Count;
            var totalU = cart.Sum(l => Math.Abs(l.Quantity));

            setParking(true);
            setError(null);
            try
            {
                var baseCmd = BuildCommand(locationId.Value, txTime);
                var cmd = baseCmd with
                {
                    RequestId = reqId,
                    Notes = string.IsNullOrWhiteSpace(effectiveNote) ? null : effectiveNote
                };
                var parkResult = await _salesClient.SaveAsync(cmd, complete: false).ToResultAsync();
                if (!parkResult.IsSuccess)
                {
                    setError(parkResult.UserMessage("Unable to park cart."));
                    return;
                }
                var updatedMeta = new Dictionary<Guid, ParkedDraftMeta>(draftMeta)
                {
                    [reqId] = new ParkedDraftMeta(
                        Note: string.IsNullOrWhiteSpace(effectiveNote) ? null : effectiveNote,
                        ItemCount: itemCount,
                        TotalUnits: totalU,
                        LinePreview: preview,
                        ParkedAt: DateTimeOffset.UtcNow)
                };
                setDraftMeta(updatedMeta);
                _essentials.HapticClick();
                ResetEditor();
                await LoadOptionsAsync();
                if (_toaster is not null)
                {
                    await _toaster.SuccessAsync("Cart parked");
                }
            }
            finally
            {
                setParking(false);
            }
        }

        async Task ResumeDraftAsync(SalesDraftRow row)
        {
            if (draftBusy) return;
            if (cart.Count > 0 && _dialogs is not null)
            {
                var ok = await _dialogs.Confirm("Replace current cart?", $"Load parked cart #{row.Number} and replace the current items?", "Replace", "Cancel");
                if (!ok) return;
            }

            setDraftBusy(true);
            setError(null);
            var draftRes = await _salesClient.DraftAsync(row.RequestId).ToResultAsync();
            if (draftRes.IsFailure)
            {
                setDraftBusy(false);
                if (!draftRes.IsCanceled()) setError($"Unable to resume draft. {draftRes.UserMessage()}");
                return;
            }
            if (!draftRes.TryGetOk(out var draft) || draft is null)
            {
                setError($"Parked cart #{row.Number} is no longer available.");
                setDraftBusy(false);
                await LoadOptionsAsync();
                return;
            }

            CustomerOption? cust = draft.Customer;
            if (cust is null && draft.CustomerId.HasValue)
            {
                var cRes = await _salesClient.GetCustomerAsync(draft.CustomerId.Value).ToResultAsync();
                if (cRes.TryGetOk(out var fetchedCust)) cust = fetchedCust;
            }

            setLocationId(draft.LocationId);
            setCart(draft.Lines.Select(l => new CartItem(
                l.Product,
                l.Quantity,
                l.UnitPrice,
                l.UnitPrice.ToString("0.##", CultureInfo.InvariantCulture),
                l.Quantity.ToString("0.###", CultureInfo.InvariantCulture))).ToList());
            setSaleNotes(draft.Notes ?? string.Empty);
            setSelectedCustomer(cust);
            setDiscountText(draft.Discount > 0m ? draft.Discount.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty);
            setPaymentMethod(draft.Method);

            if (draft.Payments is { Length: > 1 } || (draft.Payments is { Length: 1 } && draft.Payments[0].Amount != draft.Payment))
            {
                setIsSplitPayment(true);
                setSplitRows(draft.Payments.Select(p => new SplitTenderRow(Guid.NewGuid(), p.Method, p.Amount.ToString("0.##", CultureInfo.InvariantCulture))).ToList());
                setPaymentText(string.Empty);
            }
            else
            {
                setIsSplitPayment(false);
                setSplitRows([]);
                setPaymentText(draft.Payment > 0m ? draft.Payment.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty);
            }

            setRequiresDelivery(draft.RequiresDelivery);
            setDeliveryChargeText(draft.DeliveryCharge > 0m ? draft.DeliveryCharge.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty);
            setDeliveryCourier(draft.DeliveryCourier ?? string.Empty);
            setTrackingNumber(draft.TrackingNumber ?? string.Empty);
            setOriginalSaleId(draft.OriginalSaleId);
            setActiveDraftRequestId(draft.RequestId);
            setDraftRevision(draft.Revision);
            setShowParked(false);
            if (!splitLayout) setPhonePane("cart");
            _essentials.HapticClick();
            setDraftBusy(false);
            if (_toaster is not null)
            {
                await _toaster.InfoAsync($"Resumed draft #{row.Number}");
            }
        }

        async Task DiscardDraftAsync(SalesDraftRow row)
        {
            if (draftBusy) return;
            if (_dialogs is not null)
            {
                var ok = await _dialogs.Confirm("Discard parked cart?", $"Permanently discard parked cart #{row.Number}?", "Discard", "Keep");
                if (!ok) return;
            }

            setDraftBusy(true);
            setError(null);
            var res = await _salesClient.DiscardDraftAsync(row.RequestId).ToResultAsync();
            setDraftBusy(false);
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError($"Unable to discard draft. {res.UserMessage()}");
                return;
            }
            if (activeDraftRequestId == row.RequestId)
            {
                setActiveDraftRequestId(null);
                setDraftRevision(0L);
            }
            await LoadOptionsAsync();
            if (_toaster is not null)
            {
                await _toaster.InfoAsync($"Discarded draft #{row.Number}");
            }
        }

        async Task CheckoutAsync()
        {
            if (checkingOut || !locationId.HasValue) return;
            if (cart.Count == 0)
            {
                setError("Add at least one item to complete the sale.");
                return;
            }
            var invalidPriceLine = cart.FirstOrDefault(l =>
                !string.IsNullOrWhiteSpace(l.PriceText)
                && (!decimal.TryParse(l.PriceText, NumberStyles.Number, CultureInfo.InvariantCulture, out var p) || p < 0m));
            if (invalidPriceLine is not null)
            {
                setError($"Enter a valid unit price for {invalidPriceLine.Product.Name}.");
                return;
            }

            if (cart.Any(c => c.Quantity == 0m))
            {
                setError("Remove or enter a non-zero quantity for every cart line.");
                return;
            }

            var hasCodTender = isSplitPayment
                ? splitRows.Any(r => r.Method == PaymentMethod.CashOnDelivery && PosPaymentPanel.ParseAmount(r.AmountText) > 0m)
                : paymentMethod == PaymentMethod.CashOnDelivery;
            if (requiresDelivery && hasCodTender)
            {
                var missing = new List<string>();
                if (selectedCustomer is null || string.IsNullOrWhiteSpace(selectedCustomer.Name)) missing.Add("Customer Name");
                if (string.IsNullOrWhiteSpace(selectedCustomer?.Phone)) missing.Add("Phone");
                if (string.IsNullOrWhiteSpace(selectedCustomer?.Address)) missing.Add("Address");
                if (missing.Count > 0)
                {
                    setError($"COD delivery requires: {string.Join(", ", missing)}.");
                    return;
                }
            }

            if (!TryResolveBackdate(out var txTime, out var backdateErr))
            {
                setError(backdateErr);
                return;
            }

            setCheckingOut(true);
            setError(null);
            var cmd = BuildCommand(locationId.Value, txTime);
            var res = await _salesClient.SaveAsync(cmd, complete: true).ToResultAsync();
            setCheckingOut(false);
            if (res.IsFailure)
            {
                if (!res.IsCanceled())
                {
                    var prefix = res.TryGetError(out var fault) && fault is BetterErrors.UnexpectedError or BetterErrors.UnavailableError or BetterErrors.TimeoutError
                        ? "Checkout failed. "
                        : string.Empty;
                    setError($"{prefix}{res.UserMessage()}");
                }
                return;
            }
            if (res.TryGetOk(out var result) && result is not null)
            {
                CacheInvalidator.InvalidateSale(_cache);
                _essentials.HapticLongPress();
                setLastReceipt(result);
                setLastSaleId(result.Id);
                var soldLocId = locationId.Value;
                ResetEditor();
                if (_posPrefs.AutoOpenBillOnSale)
                {
                    setViewingBillId(result.Id);
                }
                if (!splitLayout) setPhonePane("catalog");
                _ = LoadOptionsAsync();
                _ = LoadProductsNowAsync(soldLocId, string.Empty);
                if (_toaster is not null)
                {
                    await _toaster.SuccessAsync($"Receipt {result.Number} completed · {UiHelpers.Money(result.Total, currency)}");
                }
            }
        }

        // Latest callback refs for POS keyboard shortcuts
        var refreshRef = UseRef<Action>(RefreshProducts);
        var checkoutRef = UseRef<Action>(() => { });
        var dismissRef = UseRef<Action>(() => { });
        var parkRef = UseRef<Action>(() => { });
        var toggleParkedRef = UseRef<Action>(() => { });
        var toggleSplitRef = UseRef<Action>(() => { });

        refreshRef.Current = RefreshProducts;
        checkoutRef.Current = () =>
        {
            if (cart.Count > 0 && !checkingOut) _ = CheckoutAsync();
        };
        dismissRef.Current = () =>
        {
            if (viewingBillId.HasValue) setViewingBillId(null);
            else if (showReturnLookup) setShowReturnLookup(false);
            else if (showParked) setShowParked(false);
            else if (lastReceipt is not null) setLastReceipt(null);
        };
        parkRef.Current = () =>
        {
            if (cart.Count > 0 && !parking) OpenParkPrompt();
        };
        toggleParkedRef.Current = () =>
        {
            var nextOpen = !showParked;
            setShowParked(nextOpen);
            if (nextOpen && options?.Drafts is { Length: > 0 } drafts)
            {
                _ = HydrateDraftMetaAsync(drafts);
            }
        };
        toggleSplitRef.Current = () =>
        {
            var nextSplit = !isSplitPayment;
            setIsSplitPayment(nextSplit);
            if (nextSplit && splitRows.Count == 0 && grandTotal > 0m)
            {
                setSplitRows([new SplitTenderRow(Guid.NewGuid(), paymentMethod, grandTotal.ToString("0.##", CultureInfo.InvariantCulture))]);
            }
        };

        UseEffect(() =>
        {
            mountedRef.Current = true;
            void OnPosPrefsChanged()
            {
                if (!mountedRef.Current) return;
                UiHelpers.OnMainThread(() =>
                {
                    if (mountedRef.Current)
                    {
                        setPrefTick(++prefTickRef.Current);
                    }
                });
            }
            _posPrefs.Changed += OnPosPrefsChanged;
            _ = LoadOptionsAsync();

            var shortcutHandles = new List<IDisposable>();
            if (_shortcuts is not null)
            {
                _ = ResultTaskExtensions.TryAsync(() =>
                {
                    if (_shortcuts.IsSupported)
                    {
                        void Reg(string gesture, Action action)
                        {
                            shortcutHandles.Add(_shortcuts.Register(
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
                        Reg("Escape", () => dismissRef.Current());
                        Reg("Primary+S", () => parkRef.Current());
                        Reg("Primary+Shift+P", () => toggleParkedRef.Current());
                        Reg("Primary+F2", () => toggleSplitRef.Current());
                        Reg("Primary+F", () =>
                        {
                            HandleSearchFocus();
                            setSearchFocusToken(++searchFocusTickRef.Current);
                        });
                        Reg("Primary+U", () =>
                        {
                            setShowCustomerPicker(true);
                            setCustomerFocusToken(++customerFocusTickRef.Current);
                        });
                    }
                    return Task.CompletedTask;
                });
            }

            return () =>
            {
                mountedRef.Current = false;
                _posPrefs.Changed -= OnPosPrefsChanged;
                RequestCancellation.CancelSlot(searchCtsRef);
                RequestCancellation.CancelSlot(customerCtsRef);
                RequestCancellation.CancelSlot(blurCtsRef);
                RequestCancellation.CancelSlot(undoCtsRef);
                foreach (var handle in shortcutHandles)
                {
                    UiDispatch.SafeDispose(handle);
                }
            };
        }, []);

        UseEffect(() =>
        {
            if (!locationId.HasValue) return;
            var cached = _cache.Get<IReadOnlyList<SalesProduct>>($"pos:items:{locationId.Value}");
            if (cached is not null && string.IsNullOrWhiteSpace(queryRef.Current))
            {
                setProducts(cached);
            }
            _ = DebouncedProductSearchAsync(locationId.Value, queryRef.Current);
        }, [locationId ?? 0]);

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
                            .Text("View Bill")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .HeightRequest(32)
                            .OnClicked(() => setViewingBillId(receipt.Id)),

                        new ShinyButton()
                            .Text("Copy #")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(32)
                            .OnClicked(async () =>
                            {
                                await _essentials.CopyTextAsync(receipt.Number);
                                if (_toaster is not null)
                                {
                                    await _toaster.InfoAsync($"Copied {receipt.Number}");
                                }
                            }),

                        new ShinyButton()
                            .Text("Share Receipt")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Tonal)
                            .HeightRequest(32)
                            .OnClicked(async () =>
                            {
                                var summary = $"{_brand.StoreName}\nReceipt #{receipt.Number}\nTotal: {UiHelpers.Money(receipt.Total, currency)}\nPaid: {UiHelpers.Money(receipt.Paid, currency)}\nDue: {UiHelpers.Money(receipt.Due, currency)}";
                                var shared = await _essentials.ShareTextAsync($"Receipt {receipt.Number}", summary);
                                if (_toaster is not null)
                                {
                                    await _toaster.InfoAsync(shared ? "Receipt shared" : "Receipt copied to clipboard");
                                }
                            }),

                        new ShinyButton()
                            .Text("WhatsApp")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Tonal)
                            .HeightRequest(32)
                            .OnClicked(async () =>
                            {
                                var summary = $"{_brand.StoreName}\nReceipt #{receipt.Number}\nTotal: {UiHelpers.Money(receipt.Total, currency)}\nPaid: {UiHelpers.Money(receipt.Paid, currency)}\nDue: {UiHelpers.Money(receipt.Due, currency)}";
                                var res = await _whatsApp.OpenWhatsAppAsync(selectedCustomer?.Phone, summary);
                                if (res.IsFailure && _toaster is not null)
                                {
                                    await _toaster.DangerAsync($"WhatsApp failed: {res.UserMessage()}");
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

        VisualNode RenderReturnLookupCard() =>
            Border(
                VStack(8,
                    Grid("Auto", "*,Auto",
                        new ShinyTextEntry()
                            .Placeholder("Original receipt #…")
                            .Text(receiptLookupText)
                            .OnCompleted(() => _ = LookupReceiptAsync())
                            .OnTextChanged((_, e) => setReceiptLookupText(e.NewTextValue ?? string.Empty))
                            .HeightRequest(40)
                            .GridColumn(0),
                        new ShinyButton()
                            .Text(lookupBusy ? "…" : "Find")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Tonal)
                            .HeightRequest(40)
                            .IsBusy(lookupBusy)
                            .Margin(8, 0, 0, 0)
                            .OnClicked(LookupReceiptAsync)
                            .GridColumn(1)
                    ),
                    foundBill is not null
                        ? VStack(6,
                            [
                                Grid("Auto", "*,Auto",
                                    HStack(8,
                                        new PillView()
                                            .Text($"Receipt #{foundBill.Number}")
                                            .Type(PillType.Info)
                                            .FontSize(10)
                                            .VCenter(),
                                        Label($"{foundBill.Customer ?? "Walk-in"} · {UiHelpers.Money(foundBill.Total, currency)} · {foundBill.Lines.Length} line(s)")
                                            .TextColor(BrandTheme.TextSecondary)
                                            .FontSize(11)
                                            .VCenter()
                                    ).GridColumn(0),
                                    new ShinyButton()
                                        .Text("Return All")
                                        .Type(ButtonType.Critical)
                                        .Appearance(ButtonAppearance.Filled)
                                        .HeightRequest(30)
                                        .OnClicked(() => ReturnAllLines(foundBill))
                                        .VCenter()
                                        .GridColumn(1)
                                ),
                                ..foundBill.Lines.Select(line =>
                                    Border(
                                        Grid("Auto", "*,Auto",
                                            VStack(1,
                                                Label(line.Name)
                                                    .TextColor(BrandTheme.TextPrimary)
                                                    .FontSize(12)
                                                    .FontAttributes(FontAttributes.Bold)
                                                    .LineBreakMode(LineBreakMode.TailTruncation),
                                                Label($"{line.Quantity:0.###} {line.Unit} × {UiHelpers.Money(line.UnitPrice, currency)}")
                                                    .TextColor(BrandTheme.TextMuted)
                                                    .FontSize(10)
                                            )
                                            .GridColumn(0),
                                            new ShinyButton()
                                                .Text("Return Line")
                                                .Type(ButtonType.Critical)
                                                .Appearance(ButtonAppearance.Tonal)
                                                .HeightRequest(30)
                                                .OnClicked(() => AddReturnLine(foundBill, line))
                                                .VCenter()
                                                .GridColumn(1)
                                        )
                                        .Padding(10, 6)
                                    )
                                    .BackgroundColor(BrandTheme.CardElevated)
                                    .Stroke(BrandTheme.CardBorder)
                                    .StrokeThickness(1)
                                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                            ]
                        )
                        : null
                )
                .Padding(10)
            )
            .BackgroundColor(BrandTheme.WarningSoft)
            .Stroke(BrandTheme.WarningSoftBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));

        VisualNode RenderLocationChipsRow() =>
            new ShinyFlexLayout([
                ..(options?.Locations ?? []).Select(loc =>
                    (VisualNode)UiHelpers.Chip(loc.Name, locationId == loc.Id, () =>
                    {
                        if (locationId == loc.Id) return;
                        if (cart.Count > 0)
                        {
                            _ = _toaster?.WarningAsync("Clear or complete the current sale before switching locations.");
                            return;
                        }
                        setLocationId(loc.Id);
                    })),
                cart.Count > 0
                    ? new PillView().Text("Location locked").Type(PillType.Warning).FontSize(9).VCenter()
                    : null,
                lastSaleId.HasValue
                    ? new ShinyButton()
                        .Text($"Last Bill #{lastSaleId.Value}")
                        .Type(ButtonType.Primary)
                        .Appearance(ButtonAppearance.Tonal)
                        .HeightRequest(32)
                        .OnClicked(() => setViewingBillId(lastSaleId.Value))
                    : null,
                UiHelpers.Chip(blindReturnMode ? "Blind Return ON (−1)" : "Blind Return", blindReturnMode, () => setBlindReturnMode(!blindReturnMode)),
                UiHelpers.Chip(showReturnLookup ? "Hide Return" : "Return / Receipt", showReturnLookup, () => setShowReturnLookup(!showReturnLookup))
            ])
            .Wrap(FlexWrap.Wrap)
            .ColumnSpacing(6)
            .RowSpacing(6);

        VisualNode RenderStatusBadgesBar() =>
            options is not null
                ? Border(
                    new ShinyFlexLayout([
                        new PillView()
                            .Text(_posPrefs.IsExpressMode ? "Mode: Express" : "Mode: Web Standard")
                            .Type(PillType.Info)
                            .FontSize(10)
                            .VCenter(),
                        options.WorkingDate.HasValue
                            ? new PillView()
                                .Text($"Working Date: {options.WorkingDate.Value:yyyy-MM-dd}")
                                .Type(backdateEnabled ? PillType.Warning : PillType.Info)
                                .FontSize(10)
                                .VCenter()
                            : null,
                        new PillView()
                            .Text($"{options.OpenLocationIds.Length} drawer(s) open")
                            .Type(options.OpenLocationIds.Length > 0 ? PillType.Success : PillType.Warning)
                            .FontSize(10)
                            .VCenter(),
                        options.CanBackdate
                            ? UiHelpers.Chip(backdateEnabled ? "Backdating ON" : "Backdate", backdateEnabled, () =>
                            {
                                var next = !backdateEnabled;
                                setBackdateEnabled(next);
                                if (next && string.IsNullOrWhiteSpace(backdateText) && options.WorkingDate.HasValue)
                                {
                                    setBackdateText($"{options.WorkingDate.Value:yyyy-MM-dd} {DateTime.Now:HH:mm}");
                                }
                            })
                            : null,
                        options.CanBackdate && backdateEnabled
                            ? new ShinyTextEntry()
                                .Placeholder("YYYY-MM-DD HH:mm")
                                .Text(backdateText)
                                .OnTextChanged((_, e) => setBackdateText(e.NewTextValue ?? string.Empty))
                                .WidthRequest(154)
                                .HeightRequest(40)
                            : null
                    ])
                    .Wrap(FlexWrap.Wrap)
                    .ColumnSpacing(8)
                    .RowSpacing(6)
                    .Padding(8, 6)
                )
                .BackgroundColor(BrandTheme.CardElevated)
                .Stroke(BrandTheme.CardBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                : BoxView().HeightRequest(0);

        VisualNode RenderSearchBarRow(string addButtonText = "Add Code") =>
            Grid("Auto", "*,Auto,Auto",
                new ShinyTextEntry()
                    .Placeholder("Search, scan, 5*BARCODE, or POS 1234…")
                    .Text(searchText)
                    .FocusToken(searchFocusToken)
                    .OnFocused(HandleSearchFocus)
                    .OnUnfocused(() => _ = HandleSearchUnfocusAsync())
                    .OnCompleted(() => _ = HandleBarcodeInputAsync())
                    .OnTextChanged((_, e) =>
                    {
                        var q = e.NewTextValue ?? string.Empty;
                        queryRef.Current = q;
                        setSearchText(q);
                        if (!string.IsNullOrEmpty(q))
                        {
                            HandleSearchFocus();
                        }
                        if (locationId.HasValue)
                        {
                            _ = DebouncedProductSearchAsync(locationId.Value, q);
                        }
                    })
                    .HeightRequest(46)
                    .GridColumn(0),
                new ShinyButton()
                    .Text("Scan")
                    .Type(ButtonType.Secondary)
                    .Appearance(ButtonAppearance.Outlined)
                    .HeightRequest(46)
                    .Margin(8, 0, 0, 0)
                    .OnClicked(() => setShowCameraScanner(true))
                    .GridColumn(1),
                new ShinyButton()
                    .Text(addButtonText)
                    .Type(ButtonType.Secondary)
                    .Appearance(ButtonAppearance.Tonal)
                    .HeightRequest(46)
                    .Margin(8, 0, 0, 0)
                    .OnClicked(QuickBarcodeAddAsync)
                    .GridColumn(2)
            );

        VisualNode? RenderBannersSection() =>
            showParkPrompt || blindReturnMode || showReturnLookup || lastReceipt is not null || removedUndo is not null || unknownBarcode is not null || belowCostLines.Length > 0 || error is not null
                ? VStack(8,
                    removedUndo is { } undoItem
                        ? Border(
                            Grid("Auto", "*,Auto",
                                Label($"Removed {undoItem.Item.Product.Name} from cart.")
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(12)
                                    .FontAttributes(FontAttributes.Bold)
                                    .VCenter()
                                    .GridColumn(0),
                                new ShinyButton()
                                    .Text("Undo")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Filled)
                                    .HeightRequest(30)
                                    .OnClicked(UndoRemoveLine)
                                    .GridColumn(1)
                            ).Padding(12, 8)
                        )
                        .BackgroundColor(BrandTheme.PrimarySoft)
                        .Stroke(BrandTheme.PrimarySoftBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                        : null,
                    unknownBarcode is { } missingCode
                        ? Border(
                            Grid("Auto", "*,Auto",
                                Label($"Barcode '{missingCode}' not found in catalog.")
                                    .TextColor(BrandTheme.WarningSoftFg)
                                    .FontSize(12)
                                    .FontAttributes(FontAttributes.Bold)
                                    .VCenter()
                                    .GridColumn(0),
                                HStack(6,
                                    new ShinyButton()
                                        .Text("Create Item")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Filled)
                                        .HeightRequest(30)
                                        .OnClicked(() =>
                                        {
                                            setUnknownBarcode(null);
                                            _navState.OpenCatalogNewItem(missingCode);
                                        }),
                                    Button("×", () => setUnknownBarcode(null))
                                        .BackgroundColor(Colors.Transparent)
                                        .TextColor(BrandTheme.WarningSoftFg)
                                        .WidthRequest(28)
                                        .HeightRequest(30)
                                ).GridColumn(1)
                            ).Padding(12, 8)
                        )
                        .BackgroundColor(BrandTheme.WarningSoft)
                        .Stroke(BrandTheme.WarningSoftBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                        : null,
                    belowCostLines.Length > 0
                        ? Border(
                            Label($"Below-cost warning: {string.Join(", ", belowCostLines.Take(3).Select(l => $"{l.Name} (cost {UiHelpers.Money(l.Cost, currency)} > sell {UiHelpers.Money(l.Price, currency)})"))}")
                                .TextColor(BrandTheme.WarningSoftFg)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold)
                                .LineBreakMode(LineBreakMode.WordWrap)
                                .Padding(12, 8)
                        )
                        .BackgroundColor(BrandTheme.WarningSoft)
                        .Stroke(BrandTheme.WarningSoftBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                        : null,
                    showParkPrompt
                        ? Border(
                            VStack(8,
                                Label("Park Current Cart")
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(13)
                                    .FontAttributes(FontAttributes.Bold),
                                new ShinyTextEntry()
                                    .Placeholder("Optional label or note (e.g. Waiting for wallet transfer)…")
                                    .Text(parkNoteDraft)
                                    .OnTextChanged((_, e) => setParkNoteDraft(e.NewTextValue ?? string.Empty))
                                    .HeightRequest(40),
                                HStack(8,
                                    new ShinyButton()
                                        .Text(parking ? "Parking…" : "Confirm Park")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Filled)
                                        .IsBusy(parking)
                                        .HeightRequest(36)
                                        .OnClicked(() => _ = ParkCartAsync(parkNoteDraft)),
                                    new ShinyButton()
                                        .Text("Cancel")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Outlined)
                                        .HeightRequest(36)
                                        .OnClicked(() => setShowParkPrompt(false))
                                )
                            )
                            .Padding(12)
                        )
                        .BackgroundColor(BrandTheme.CardElevated)
                        .Stroke(BrandTheme.Primary)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                        : null,
                    blindReturnMode
                        ? Border(
                            Label("Blind Return Mode active — scanned and selected items will be added as −1 quantity.")
                                .TextColor(BrandTheme.DangerSoftFg)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold)
                                .Padding(12, 8)
                        )
                        .BackgroundColor(BrandTheme.DangerSoft)
                        .Stroke(BrandTheme.DangerSoftBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                        : null,
                    showReturnLookup ? RenderReturnLookupCard() : null,
                    lastReceipt is not null ? RenderReceiptCard(lastReceipt) : null,
                    error is not null ? UiHelpers.ErrorBanner(error) : null
                )
                : null;

        Border BuildProductCard(SalesProduct p)
        {
            var meta = string.IsNullOrWhiteSpace(p.Barcode) ? p.Unit : $"{p.Barcode} · {p.Unit}";
            var salesAttrs = p.Attributes.Where(a => a.ShowInSales && !string.IsNullOrWhiteSpace(a.Value)).Take(3).ToArray();
            var (pillBg, pillBorder, pillFg) = p.IsNonStocked
                ? (BrandTheme.SkySoft, BrandTheme.SkySoftBorder, BrandTheme.SkySoftFg)
                : p.Available <= 0
                    ? (BrandTheme.DangerSoft, BrandTheme.DangerSoftBorder, BrandTheme.DangerSoftFg)
                    : p.Available <= 5
                        ? (BrandTheme.WarningSoft, BrandTheme.WarningSoftBorder, BrandTheme.WarningSoftFg)
                        : (BrandTheme.SuccessSoft, BrandTheme.SuccessSoftBorder, BrandTheme.SuccessSoftFg);

            return Border(
                VStack(5,
                    Grid("Auto", "*,Auto",
                        Label(p.Name)
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(13)
                            .FontAttributes(FontAttributes.Bold)
                            .LineBreakMode(LineBreakMode.TailTruncation)
                            .MaxLines(1)
                            .VCenter()
                            .GridColumn(0),
                        Label(UiHelpers.Money(p.Price, currency))
                            .TextColor(BrandTheme.PrimaryText)
                            .FontSize(13)
                            .FontAttributes(FontAttributes.Bold)
                            .HorizontalTextAlignment(TextAlignment.End)
                            .VCenter()
                            .GridColumn(1)
                    ).ColumnSpacing(8),
                    Grid("Auto", "*,Auto,Auto",
                        Label(meta)
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(11)
                            .LineBreakMode(LineBreakMode.TailTruncation)
                            .MaxLines(1)
                            .VCenter()
                            .GridColumn(0),
                        Border(
                            Label(UiHelpers.StockLabel(p.Available, p.Unit, p.IsNonStocked))
                                .TextColor(pillFg)
                                .FontSize(10)
                                .FontAttributes(FontAttributes.Bold)
                        )
                        .Padding(7, 2)
                        .BackgroundColor(pillBg)
                        .Stroke(pillBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(99))
                        .VCenter()
                        .GridColumn(1),
                        Label("+ Add")
                            .TextColor(BrandTheme.Success)
                            .FontSize(11)
                            .FontAttributes(FontAttributes.Bold)
                            .HorizontalTextAlignment(TextAlignment.End)
                            .VCenter()
                            .GridColumn(2)
                    ).ColumnSpacing(8),
                    salesAttrs.Length > 0
                        ? new ShinyFlexLayout([
                            ..salesAttrs.Select(a =>
                                Border(
                                    Label($"{a.DisplayName}: {a.Value}")
                                        .TextColor(BrandTheme.TextSecondary)
                                        .FontSize(9)
                                        .Padding(5, 1)
                                )
                                .BackgroundColor(BrandTheme.SurfaceSubtle)
                                .Stroke(BrandTheme.CardBorder)
                                .StrokeThickness(1)
                                .StrokeShape(RoundRectangle().CornerRadius(4)))
                        ])
                        .Wrap(FlexWrap.Wrap)
                        .ColumnSpacing(4)
                        .RowSpacing(3)
                        : null
                )
                .Padding(12, 10)
            )
            .BackgroundColor(BrandTheme.CardSurface)
            .WithContextMenu(
                new ContextMenuAction("Add to Cart", () => { _essentials.HapticClick(); AddToCart(p); }),
                new ContextMenuAction("Add 5 to Cart", () => { _essentials.HapticClick(); AddToCart(p, 5m); }),
                new ContextMenuAction(
                    string.IsNullOrWhiteSpace(p.Barcode) ? "Copy SKU / Name" : $"Copy Barcode ({p.Barcode})",
                    () => _ = _essentials.CopyTextAsync(string.IsNullOrWhiteSpace(p.Barcode) ? p.Name : p.Barcode),
                    IsSeparatorBefore: true),
                new ContextMenuAction("Copy Product Name", () => _ = _essentials.CopyTextAsync(p.Name))
            )
            .Stroke(BrandTheme.CardBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius));
        }

        VisualNode RenderCartLineCard(CartItem item, int idx)
        {
            var isReturnLine = item.Quantity < 0m;
            var overStock = !isReturnLine && !item.Product.IsNonStocked && item.Quantity > item.Product.Available;
            var compactLine = _tier != LayoutTier.Desktop;
            return Border(
                VStack(compactLine ? 8 : 6,
                    // Row 0: Name, badges, line total & safely separated Remove '×' button
                    Grid("Auto", "*,Auto,Auto",
                        HStack(6,
                            isReturnLine
                                ? Border(
                                    Label("RET")
                                        .TextColor(BrandTheme.DangerSoftFg)
                                        .FontSize(9)
                                        .FontAttributes(FontAttributes.Bold)
                                        .Padding(5, 2))
                                    .BackgroundColor(BrandTheme.DangerSoft)
                                    .Stroke(BrandTheme.DangerSoftBorder)
                                    .StrokeThickness(1)
                                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                                : null,
                            Label(item.Product.Name)
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(compactLine ? 14 : 13)
                                .FontAttributes(FontAttributes.Bold)
                                .LineBreakMode(LineBreakMode.TailTruncation)
                                .VCenter(),
                            overStock
                                ? new PillView()
                                    .Text($"Stock {item.Product.Available:0.##}!")
                                    .Type(PillType.Critical)
                                    .FontSize(9)
                                    .VCenter()
                                : null
                        )
                        .GridColumn(0),
                        Label(UiHelpers.Money(item.Quantity * item.UnitPrice, currency))
                            .TextColor(isReturnLine ? BrandTheme.DangerSoftFg : BrandTheme.TextPrimary)
                            .FontSize(compactLine ? 14 : 13)
                            .FontAttributes(FontAttributes.Bold)
                            .Margin(8, 0, 8, 0)
                            .VCenter()
                            .GridColumn(1),
                        Button("×", () => RemoveLineAt(idx))
                            .BackgroundColor(BrandTheme.DangerSoft)
                            .TextColor(BrandTheme.DangerSoftFg)
                            .FontSize(15)
                            .FontAttributes(FontAttributes.Bold)
                            .CornerRadius(8)
                            .WidthRequest(compactLine ? 40 : 34)
                            .HeightRequest(40)
                            .VCenter()
                            .GridColumn(2)
                    ),
                    // Row 1: Quantity steppers + Unit price input (>= 40px touch targets)
                    compactLine
                        ? Grid("Auto", "Auto,Auto,Auto,Auto,*",
                            StepperBtn("-", () => UpdateQty(idx, -1)).GridColumn(0),
                            new ShinyTextEntry()
                                .Placeholder(item.Product.AllowFractionUnit ? "0.5" : "1")
                                .Text(item.QtyText)
                                .OnTextChanged((_, e) => UpdateQtyText(idx, e.NewTextValue ?? string.Empty))
                                .WidthRequest(item.Product.AllowFractionUnit ? 64 : 54)
                                .HeightRequest(40)
                                .HorizontalTextAlignment(TextAlignment.Center)
                                .VCenter()
                                .GridColumn(1),
                            StepperBtn("+", () => UpdateQty(idx, 1)).GridColumn(2),
                            Label("@")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(12)
                                .Margin(6, 0, 2, 0)
                                .VCenter()
                                .GridColumn(3),
                            new ShinyTextEntry()
                                .Placeholder("Unit price")
                                .Text(item.PriceText)
                                .OnTextChanged((_, e) => UpdateUnitPrice(idx, e.NewTextValue ?? string.Empty))
                                .HeightRequest(40)
                                .VCenter()
                                .GridColumn(4)
                        )
                        .ColumnSpacing(6)
                        : Grid("Auto", "Auto,Auto,Auto,Auto,*",
                            StepperBtn("-", () => UpdateQty(idx, -1)).GridColumn(0),
                            new ShinyTextEntry()
                                .Placeholder(item.Product.AllowFractionUnit ? "0.5" : "1")
                                .Text(item.QtyText)
                                .OnTextChanged((_, e) => UpdateQtyText(idx, e.NewTextValue ?? string.Empty))
                                .WidthRequest(item.Product.AllowFractionUnit ? 62 : 52)
                                .HeightRequest(40)
                                .HorizontalTextAlignment(TextAlignment.Center)
                                .VCenter()
                                .GridColumn(1),
                            StepperBtn("+", () => UpdateQty(idx, 1)).GridColumn(2),
                            Label("@")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                                .Margin(4, 0, 0, 0)
                                .VCenter()
                                .GridColumn(3),
                            new ShinyTextEntry()
                                .Placeholder("Unit price")
                                .Text(item.PriceText)
                                .OnTextChanged((_, e) => UpdateUnitPrice(idx, e.NewTextValue ?? string.Empty))
                                .HeightRequest(40)
                                .VCenter()
                                .GridColumn(4)
                        )
                        .ColumnSpacing(6),
                    !isReturnLine
                        ? Grid("Auto", "Auto,*,Auto,Auto",
                            Label("Disc")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(10)
                                .VCenter()
                                .GridColumn(0),
                            new ShinyTextEntry()
                                .Placeholder(item.LineDiscountIsPercent ? "0%" : "0")
                                .Text(item.LineDiscountText)
                                .Keyboard(Keyboard.Numeric)
                                .OnTextChanged((_, e) => UpdateLineDiscount(idx, e.NewTextValue ?? string.Empty, item.LineDiscountIsPercent))
                                .HeightRequest(40)
                                .VCenter()
                                .GridColumn(1),
                            UiHelpers.Chip("৳", !item.LineDiscountIsPercent, () => UpdateLineDiscount(idx, item.LineDiscountText, false))
                                .VCenter()
                                .GridColumn(2),
                            UiHelpers.Chip("%", item.LineDiscountIsPercent, () => UpdateLineDiscount(idx, item.LineDiscountText, true))
                                .VCenter()
                                .GridColumn(3)
                        ).ColumnSpacing(4)
                        : null
                )
                .Padding(compactLine ? 12 : 10, compactLine ? 10 : 8)
            )
            .BackgroundColor(isReturnLine ? BrandTheme.DangerSoft : BrandTheme.CardElevated)
            .Stroke(isReturnLine ? BrandTheme.DangerSoftBorder : BrandTheme.CardBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
        }

        VisualNode RenderCartLinesList(string emptyTitle, string emptySubtitle) =>
            cart.Count == 0
                ? UiHelpers.EmptyState(emptyTitle, emptySubtitle)
                : VStack(6, cart.Select((item, idx) => RenderCartLineCard(item, idx)));

        VisualNode RenderCheckoutSummaryBox() =>
            Border(
                VStack(5,
                    SummaryRow("Subtotal", UiHelpers.Money(subtotal, currency), BrandTheme.TextSecondary),
                    discount > 0 ? SummaryRow("Discount", $"-{UiHelpers.Money(discount, currency)}", BrandTheme.WarningSoftFg) : null,
                    requiresDelivery && deliveryCharge > 0 ? SummaryRow("Delivery", UiHelpers.Money(deliveryCharge, currency), BrandTheme.SkySoftFg) : null,
                    SummaryRow(grandTotal < 0m ? "Refund Total" : "Invoice Total", UiHelpers.Money(grandTotal, currency), BrandTheme.TextPrimary, bold: true, size: 15),
                    selectedCustomer is not null && selectedCustomer.Balance != 0m
                        ? SummaryRow(
                            selectedCustomer.Balance > 0m ? "Previous Due" : "Previous Credit",
                            UiHelpers.Money(selectedCustomer.Balance, currency),
                            selectedCustomer.Balance > 0m ? BrandTheme.WarningSoftFg : BrandTheme.Info)
                        : null,
                    selectedCustomer is not null && selectedCustomer.Balance != 0m
                        ? SummaryRow(
                            "Grand Total",
                            UiHelpers.Money(grandTotal + selectedCustomer.Balance, currency),
                            BrandTheme.PrimaryText, bold: true, size: 16)
                        : null
                )
                .Padding(12)
            )
            .BackgroundColor(BrandTheme.SurfaceSubtle)
            .StrokeThickness(0)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));

        VisualNode RenderPaymentControls() =>
            VStack(10,
                Grid("Auto", "*,Auto,Auto",
                    new ShinyTextEntry()
                        .Placeholder(discountIsPercent ? "Order Discount (%)" : "Order Discount (৳)")
                        .Text(discountText)
                        .Keyboard(Keyboard.Numeric)
                        .OnTextChanged((_, e) => setDiscountText(e.NewTextValue ?? string.Empty))
                        .HeightRequest(40)
                        .GridColumn(0),
                    UiHelpers.Chip("৳", !discountIsPercent, () => setDiscountIsPercent(false))
                        .Margin(6, 0, 0, 0)
                        .VCenter()
                        .GridColumn(1),
                    UiHelpers.Chip("%", discountIsPercent, () => setDiscountIsPercent(true))
                        .Margin(4, 0, 0, 0)
                        .VCenter()
                        .GridColumn(2)
                ),

                PosPaymentPanel.Render(
                    currency: currency,
                    grandTotal: grandTotal,
                    isSplit: isSplitPayment,
                    onSetSplit: setIsSplitPayment,
                    paymentMethod: paymentMethod,
                    onSetPaymentMethod: setPaymentMethod,
                    paymentText: paymentText,
                    onSetPaymentText: setPaymentText,
                    splitRows: splitRows,
                    onSetSplitRows: setSplitRows,
                    onlineDeliveryEnabled: options?.OnlineDeliveryEnabled ?? false,
                    requiresDelivery: requiresDelivery,
                    onToggleDelivery: enable =>
                    {
                        setRequiresDelivery(enable);
                        if (!enable && paymentMethod == PaymentMethod.CashOnDelivery)
                        {
                            setPaymentMethod(PaymentMethod.Cash);
                        }
                        if (enable && string.IsNullOrWhiteSpace(deliveryChargeText) && (options?.DefaultDeliveryCharge ?? 0m) > 0m)
                        {
                            setDeliveryChargeText(options!.DefaultDeliveryCharge.ToString("0.##", CultureInfo.InvariantCulture));
                        }
                    },
                    deliveryChargeText: deliveryChargeText,
                    onSetDeliveryChargeText: setDeliveryChargeText,
                    deliveryCourier: deliveryCourier,
                    onSetDeliveryCourier: setDeliveryCourier,
                    trackingNumber: trackingNumber,
                    onSetTrackingNumber: setTrackingNumber,
                    previousDue: previousDue),

                RenderCheckoutSummaryBox(),

                new ShinyTextEntry()
                    .Placeholder("Sale notes (optional, saved on receipt)…")
                    .Text(saleNotes)
                    .OnTextChanged((_, e) => setSaleNotes(e.NewTextValue ?? string.Empty))
                    .HeightRequest(40)
            );

        VisualNode RenderCatalogPane(Thickness padding)
        {
            if (showParked)
            {
                return Grid("*", "*",
                    PosParkedDraftsSheet.Render(
                        options?.Drafts ?? [],
                        currency,
                        draftBusy,
                        onClose: () => setShowParked(false),
                        onResume: row => _ = ResumeDraftAsync(row),
                        onDiscard: row => _ = DiscardDraftAsync(row),
                        metadata: draftMeta)
                )
                .Padding(padding);
            }

            return Grid("Auto,Auto,Auto,Auto,*", "*",
                // Row 0: Location selector chips + Return / Receipt + Last Bill
                RenderLocationChipsRow().GridRow(0),

                // Row 1: Working date, open drawers badge & admin backdating bar
                RenderStatusBadgesBar().GridRow(1),

                // Row 2: Search & Barcode Quick-Add row
                RenderSearchBarRow("Add Code").GridRow(2),

                // Row 3: Banners (return lookup / receipt / error)
                RenderBannersSection()?.GridRow(3),

                // Row 4: Virtualized product catalog with matched SkeletonView loading state (NO .Take cap, bounded '*' height)
                (searching && products.Count == 0
                    ? new SkeletonView(
                    [
                        VStack(8,
                            BoxView().HeightRequest(76).Color(BrandTheme.SurfaceSubtle),
                            BoxView().HeightRequest(76).Color(BrandTheme.SurfaceSubtle),
                            BoxView().HeightRequest(76).Color(BrandTheme.SurfaceSubtle),
                            BoxView().HeightRequest(76).Color(BrandTheme.SurfaceSubtle)
                        )
                    ])
                    .IsBusy(true)
                    .ItemCount(4)
                    .BaseColor(BrandTheme.SurfaceSubtle)
                    : (VisualNode)new ShinyVirtualizedGrid<SalesProduct>()
                        .ItemsSource(products)
                        .ColumnCount(_tier == LayoutTier.Desktop && _posPrefs.IsExpressMode ? 2 : 1)
                        .ItemSpacing(8)
                        .CellPadding(new Thickness(0))
                        .EmptyText("No matching items")
                        .RenderItem(BuildProductCard, renderKey: $"{currency}:{_tier}:{_posPrefs.IsExpressMode}")
                        .OnItemSelected(product =>
                        {
                            _essentials.HapticClick();
                            AddToCart(product);
                        }))
                    .GridRow(4)
            )
            .RowSpacing(8)
            .Padding(padding);
        }

        VisualNode RenderCustomerSection()
        {
            if (selectedCustomer is not null)
            {
                var bal = selectedCustomer.Balance;
                var pillText = bal > 0m
                    ? $"Prev Due {UiHelpers.Money(bal, currency)}"
                    : bal < 0m
                        ? $"Credit {UiHelpers.Money(Math.Abs(bal), currency)}"
                        : "Settled";
                var pillType = bal > 0m ? PillType.Warning : bal < 0m ? PillType.Info : PillType.Success;

                return Border(
                    VStack(6,
                        Grid("Auto", "*,Auto",
                            VStack(1,
                                Label(selectedCustomer.Name)
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(13)
                                    .FontAttributes(FontAttributes.Bold),
                                Label(selectedCustomer.Phone ?? selectedCustomer.Address ?? "No phone")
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
                        ),
                        HStack(6,
                            new PillView()
                                .Text(pillText)
                                .Type(pillType)
                                .FontSize(10)
                        )
                    )
                    .Padding(10, 8)
                )
                .BackgroundColor(BrandTheme.PrimarySoft)
                .Stroke(BrandTheme.Primary)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
            }

            if (!showCustomerPicker)
            {
                return Border(
                    Grid("Auto", "*,Auto",
                        Label("Walk-in customer")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(12)
                            .VCenter()
                            .GridColumn(0),
                        Label("Select / + New")
                            .TextColor(BrandTheme.Primary)
                            .FontSize(11)
                            .FontAttributes(FontAttributes.Bold)
                            .VCenter()
                            .GridColumn(1)
                    )
                    .Padding(10, 7)
                )
                .BackgroundColor(BrandTheme.CardElevated)
                .Stroke(BrandTheme.CardBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                .OnTapped(() => setShowCustomerPicker(true));
            }

            return VStack(6,
                Grid("Auto", "*,Auto,Auto",
                    new ShinyTextEntry()
                        .Placeholder("Customer name or phone…")
                        .Text(customerQueryRef.Current)
                        .FocusToken(customerFocusToken)
                        .OnTextChanged((_, e) =>
                        {
                            customerQueryRef.Current = e.NewTextValue ?? string.Empty;
                            _ = DebouncedCustomerSearchAsync(customerQueryRef.Current);
                        })
                        .HeightRequest(38)
                        .GridColumn(0),
                    new ShinyButton()
                        .Text(showNewCustomer ? "Cancel" : "+ New")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Tonal)
                        .HeightRequest(38)
                        .Margin(6, 0, 0, 0)
                        .OnClicked(() => setShowNewCustomer(!showNewCustomer))
                        .GridColumn(1),
                    Button("Done", () =>
                    {
                        setShowCustomerPicker(false);
                        setShowNewCustomer(false);
                        setCustomerResults([]);
                    })
                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                    .TextColor(BrandTheme.TextSecondary)
                    .FontSize(11)
                    .CornerRadius(8)
                    .HeightRequest(38)
                    .Margin(6, 0, 0, 0)
                    .GridColumn(2)
                ),

                showNewCustomer
                    ? Border(
                        VStack(7,
                            Label("Quick-Create Customer")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(12)
                                .FontAttributes(FontAttributes.Bold),
                            new ShinyTextEntry()
                                .Placeholder("Full Name *")
                                .Text(newCustName)
                                .OnTextChanged((_, e) => setNewCustName(e.NewTextValue ?? string.Empty))
                                .HeightRequest(40),
                            new ShinyTextEntry()
                                .Placeholder("Phone (optional)")
                                .Text(newCustPhone)
                                .OnTextChanged((_, e) => setNewCustPhone(e.NewTextValue ?? string.Empty))
                                .HeightRequest(40),
                            new ShinyTextEntry()
                                .Placeholder("Address (optional)")
                                .Text(newCustAddress)
                                .OnTextChanged((_, e) => setNewCustAddress(e.NewTextValue ?? string.Empty))
                                .HeightRequest(40),
                            options?.CanSetOpeningBalance == true
                                ? new ShinyTextEntry()
                                    .Placeholder("Opening Balance (optional, 0 for none)")
                                    .Text(newCustOpeningBalance)
                                    .OnTextChanged((_, e) => setNewCustOpeningBalance(e.NewTextValue ?? string.Empty))
                                    .HeightRequest(40)
                                : null,
                            new ShinyButton()
                                .Text(creatingCustomer ? "Saving…" : "Create & Select")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(creatingCustomer)
                                .HeightRequest(36)
                                .OnClicked(CreateCustomerAsync)
                        )
                        .Padding(10)
                    )
                    .BackgroundColor(BrandTheme.CardElevated)
                    .Stroke(BrandTheme.CardBorder)
                    .StrokeThickness(1)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                    : null,

                !showNewCustomer && customerResults.Count > 0
                    ? VStack(4,
                        customerResults.Take(4).Select(c =>
                            Border(
                                Grid("Auto", "*,Auto",
                                    HStack(6,
                                        Label(c.Name).TextColor(BrandTheme.TextPrimary).FontSize(12).FontAttributes(FontAttributes.Bold),
                                        Label(c.Phone ?? "").TextColor(BrandTheme.TextMuted).FontSize(11)
                                    )
                                    .GridColumn(0),
                                    c.Balance != 0m
                                        ? Label(UiHelpers.Money(c.Balance, currency))
                                            .TextColor(c.Balance > 0m ? BrandTheme.WarningSoftFg : BrandTheme.Info)
                                            .FontSize(10)
                                            .FontAttributes(FontAttributes.Bold)
                                            .VCenter()
                                            .GridColumn(1)
                                        : null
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
                                setShowCustomerPicker(false);
                            }))
                    )
                    : null
            );
        }

        Border RenderCartPane()
        {
            if (showCheckout)
            {
                return UiHelpers.Card(
                    Grid("Auto,*,Auto", "*",
                        Grid("Auto", "Auto,*",
                            new ShinyButton()
                                .Text($"← Cart ({cart.Count})")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Tonal)
                                .HeightRequest(34)
                                .FontSize(11)
                                .OnClicked(() => setShowCheckout(false))
                                .GridColumn(0),
                            Label("Payment & Discount")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(14)
                                .FontAttributes(FontAttributes.Bold)
                                .HorizontalTextAlignment(TextAlignment.End)
                                .VCenter()
                                .GridColumn(1)
                        )
                        .Margin(0, 0, 0, 8)
                        .GridRow(0),

                        ScrollView(
                            RenderPaymentControls()
                        )
                        .GridRow(1),

                        VStack(8,
                            BoxView().HeightRequest(1).Color(BrandTheme.CardBorder),
                            new ShinyButton()
                                .Text(checkingOut
                                    ? "Completing…"
                                    : grandTotal < 0m
                                        ? $"Complete Return · {UiHelpers.Money(Math.Abs(grandTotal), currency)}"
                                        : $"Complete Sale · {UiHelpers.Money(grandTotal, currency)}")
                                .Type(grandTotal < 0m ? ButtonType.Critical : ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(checkingOut)
                                .HeightRequest(48)
                                .HFill()
                                .OnClicked(CheckoutAsync)
                        )
                        .Margin(0, 8, 0, 0)
                        .GridRow(2)
                    ),
                    padding: 14);
            }

            var subSummary = discount > 0m
                ? $"Sub {UiHelpers.Money(subtotal, currency)} · Disc −{UiHelpers.Money(discount, currency)}"
                : requiresDelivery && deliveryCharge > 0m
                    ? $"Sub {UiHelpers.Money(subtotal, currency)} · Del +{UiHelpers.Money(deliveryCharge, currency)}"
                    : $"Subtotal {UiHelpers.Money(subtotal, currency)}";

            return UiHelpers.Card(
                Grid("Auto,*,Auto", "*",
                    // Header + Park / Parked / Clear + Compact Customer strip
                    VStack(8,
                        Grid("Auto", "*,Auto",
                            HStack(6,
                                Label($"Cart ({cart.Count})")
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
                                .VCenter(),
                                originalSaleId.HasValue
                                    ? new PillView().Text("Return").Type(PillType.Warning).FontSize(9).VCenter()
                                    : null
                            )
                            .GridColumn(0),

                            HStack(6,
                                new ShinyButton()
                                    .Text(parking ? "…" : "Park")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(30)
                                    .IsBusy(parking)
                                    .IsEnabled(cart.Count > 0)
                                    .OnClicked(OpenParkPrompt),

                                new BadgeView(
                                [
                                    new ShinyButton()
                                        .Text("Parked")
                                        .Type(showParked ? ButtonType.Primary : ButtonType.Secondary)
                                        .Appearance(showParked ? ButtonAppearance.Filled : ButtonAppearance.Outlined)
                                        .HeightRequest(30)
                                        .OnClicked(() =>
                                        {
                                            var nextOpen = !showParked;
                                            setShowParked(nextOpen);
                                            if (nextOpen && options?.Drafts is { Length: > 0 } drafts)
                                                _ = HydrateDraftMetaAsync(drafts);
                                        })
                                ])
                                .Text(parkedBadgeText)
                                .MaxCount(99)
                                .BadgeColor(BrandTheme.Warning)
                                .Position(BadgePosition.TopRight),

                                cart.Count > 0
                                    ? Label("Clear")
                                        .TextColor(BrandTheme.Danger)
                                        .FontSize(11)
                                        .FontAttributes(FontAttributes.Bold)
                                        .VCenter()
                                        .OnTapped(() => _ = ConfirmClearCartAsync())
                                    : null
                            )
                            .VCenter()
                            .GridColumn(1)
                        ),

                        activeDraftRequestId.HasValue
                            ? HStack(6,
                                new PillView()
                                    .Text($"Editing Draft · Rev {draftRevision}")
                                    .Type(PillType.Info)
                                    .FontSize(10)
                            )
                            : null,

                        RenderCustomerSection()
                    )
                    .Margin(0, 0, 0, 8)
                    .GridRow(0),

                    // Spacious scrollable cart lines
                    ScrollView(
                        RenderCartLinesList("Cart is empty", "Tap any product from the catalog or scan a barcode.")
                    )
                    .GridRow(1),

                    // Compact pinned checkout footer (keeps cart items roomy & visible!)
                    VStack(8,
                        BoxView().HeightRequest(1).Color(BrandTheme.CardBorder),

                        !isSplitPayment
                            ? new ShinyFlexLayout([
                                ..new (string Label, PaymentMethod Method)[]
                                {
                                    ("Cash", PaymentMethod.Cash),
                                    ("Card", PaymentMethod.Card),
                                    ("Wallet", PaymentMethod.MobileWallet),
                                    ("Bank", PaymentMethod.BankTransfer),
                                    ("COD", PaymentMethod.CashOnDelivery)
                                }.Select(m =>
                                    UiHelpers.Chip(m.Label, paymentMethod == m.Method, () => setPaymentMethod(m.Method)))
                            ])
                            .Wrap(FlexWrap.Wrap)
                            .ColumnSpacing(6)
                            .RowSpacing(6)
                            : Border(
                                Label($"Split · {splitRows.Count} tenders · Paid {UiHelpers.Money(splitRows.Sum(r => PosPaymentPanel.ParseAmount(r.AmountText)), currency)}")
                                    .TextColor(BrandTheme.PrimarySoftFg)
                                    .FontSize(11)
                                    .FontAttributes(FontAttributes.Bold)
                                    .Padding(10, 5)
                            )
                            .BackgroundColor(BrandTheme.PrimarySoft)
                            .Stroke(BrandTheme.PrimarySoftBorder)
                            .StrokeThickness(1)
                            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                            .HStart(),

                        Grid("Auto", "*,Auto",
                            VStack(1,
                                Label(grandTotal < 0m ? $"Refund {UiHelpers.Money(Math.Abs(grandTotal), currency)}" : UiHelpers.Money(grandTotal, currency))
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(18)
                                    .FontAttributes(FontAttributes.Bold),
                                Label(selectedCustomer is not null && selectedCustomer.Balance != 0m
                                    ? $"{subSummary} · Bal {UiHelpers.Money(grandTotal + selectedCustomer.Balance, currency)}"
                                    : subSummary)
                                    .TextColor(BrandTheme.TextMuted)
                                    .FontSize(11)
                                    .LineBreakMode(LineBreakMode.TailTruncation)
                            )
                            .VCenter()
                            .GridColumn(0),

                            new ShinyButton()
                                .Text(isSplitPayment ? "Edit Split ▸" : "Pay & Discount ▸")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Tonal)
                                .HeightRequest(34)
                                .FontSize(11)
                                .OnClicked(() => setShowCheckout(true))
                                .VCenter()
                                .GridColumn(1)
                        ),

                        new ShinyButton()
                            .Text(checkingOut
                                ? "Completing…"
                                : grandTotal < 0m
                                    ? $"Complete Return · {UiHelpers.Money(Math.Abs(grandTotal), currency)}"
                                    : $"Complete Sale · {UiHelpers.Money(grandTotal, currency)}")
                            .Type(grandTotal < 0m ? ButtonType.Critical : ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .IsBusy(checkingOut)
                            .HeightRequest(46)
                            .HFill()
                            .OnClicked(CheckoutAsync)
                    )
                    .Margin(0, 8, 0, 0)
                    .GridRow(2)
                ),
                padding: 14);
        }

        VisualNode RenderWebStandardMode()
        {
            var sidebarWidth = _tier == LayoutTier.Desktop ? 380 : 336;
            var showSearchResults = searchFocused
                && (searching || products.Count > 0 || !string.IsNullOrWhiteSpace(queryRef.Current));

            VisualNode leftPane = showParked
                ? Grid("*", "*",
                    PosParkedDraftsSheet.Render(
                        options?.Drafts ?? [],
                        currency,
                        draftBusy,
                        onClose: () => setShowParked(false),
                        onResume: row => _ = ResumeDraftAsync(row),
                        onDiscard: row => _ = DiscardDraftAsync(row),
                        metadata: draftMeta)
                )
                .Padding(new Thickness(20, 20, 8, 20))
                : Grid("Auto,Auto,Auto,*", "*",
                    // Row 0: Location chips + Last Bill + Return / Receipt + Status badges
                    VStack(8,
                        RenderLocationChipsRow(),
                        RenderStatusBadgesBar()
                    )
                    .GridRow(0),

                    // Row 1: Optional return lookup / receipt / error banners
                    RenderBannersSection()?.GridRow(1),

                    // Row 2: Search / scan bar + Quick Add
                    RenderSearchBarRow("Quick Add").GridRow(2),

                    // Row 3: Sale Items + floating Search Results modal anchored directly under Search Bar
                    Grid("*", "*",
                        ScrollView(
                            Border(
                                VStack(10,
                                    Grid("Auto", "*,Auto",
                                        HStack(6,
                                            Label($"Sale Items ({cart.Count})")
                                                .TextColor(BrandTheme.TextPrimary)
                                                .FontSize(15)
                                                .FontAttributes(FontAttributes.Bold)
                                                .VCenter(),
                                            cart.Count > 0
                                                ? new PillView()
                                                    .Text($"{totalUnits:0.##} qty")
                                                    .Type(PillType.Info)
                                                    .FontSize(10)
                                                    .VCenter()
                                                : null,
                                            originalSaleId.HasValue
                                                ? new PillView()
                                                    .Text("Return")
                                                    .Type(PillType.Warning)
                                                    .FontSize(9)
                                                    .VCenter()
                                                : null
                                        )
                                        .GridColumn(0),
                                        cart.Count > 0
                                            ? Label("Clear")
                                                .TextColor(BrandTheme.Danger)
                                                .FontSize(11)
                                                .FontAttributes(FontAttributes.Bold)
                                                .VCenter()
                                                .OnTapped(() => _ = ConfirmClearCartAsync())
                                                .GridColumn(1)
                                            : null
                                    ),
                                    RenderCartLinesList("No items added", "Search or scan a product above to add items.")
                                )
                                .Padding(12)
                            )
                            .BackgroundColor(BrandTheme.CardSurface)
                            .Stroke(BrandTheme.CardBorder)
                            .StrokeThickness(1)
                            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius))
                            .Margin(0, 0, 0, 8)
                        ),

                        showSearchResults
                            ? Grid("*", "*",
                                BoxView()
                                    .Color(Colors.Transparent)
                                    .OnTapped(() => setSearchFocused(false)),
                                Border(
                                    Grid("Auto,*", "*",
                                        Grid("Auto", "*,Auto",
                                            HStack(6,
                                                Label("Search Results")
                                                    .TextColor(BrandTheme.TextPrimary)
                                                    .FontSize(13)
                                                    .FontAttributes(FontAttributes.Bold)
                                                    .VCenter(),
                                                new PillView()
                                                    .Text(searching ? "Searching…" : $"{products.Count} found")
                                                    .Type(PillType.Info)
                                                    .FontSize(10)
                                                    .VCenter()
                                            )
                                            .GridColumn(0),
                                            HStack(8,
                                                Label("Tap item to add")
                                                    .TextColor(BrandTheme.TextMuted)
                                                    .FontSize(11)
                                                    .VCenter(),
                                                Button("×", () => setSearchFocused(false))
                                                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                                                    .TextColor(BrandTheme.TextSecondary)
                                                    .WidthRequest(26)
                                                    .HeightRequest(26)
                                                    .CornerRadius(6)
                                            )
                                            .GridColumn(1)
                                        )
                                        .Padding(12, 10, 12, 8)
                                        .GridRow(0),

                                        ContentView(
                                            new ShinyVirtualizedGrid<SalesProduct>()
                                                .ItemsSource(products)
                                                .ColumnCount(1)
                                                .ItemSpacing(6)
                                                .CellPadding(new Thickness(12, 0, 12, 12))
                                                .EmptyText(searching ? "Searching catalog…" : "No matching products.")
                                                .RenderItem(BuildProductCard, renderKey: $"std-modal:{currency}:{_tier}")
                                                .OnItemSelected(p =>
                                                {
                                                    _essentials.HapticClick();
                                                    AddToCart(p);
                                                })
                                        )
                                        .HeightRequest(products.Count == 0 ? 72 : Math.Min(320, Math.Max(120, products.Count * 86)))
                                        .GridRow(1)
                                    )
                                )
                                .VStart()
                                .Margin(0, 2, 0, 0)
                                .BackgroundColor(BrandTheme.CardElevated)
                                .Stroke(BrandTheme.Primary)
                                .StrokeThickness(1.2)
                                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius))
                            )
                            : null
                    )
                    .GridRow(3)
                )
                .RowSpacing(8)
                .Padding(new Thickness(20, 20, 8, 20));

            var rightSidebar = UiHelpers.Card(
                Grid("Auto,*,Auto", "*",
                    // Header: Checkout + Park / Parked (N) / Clear
                    VStack(6,
                        Grid("Auto", "*,Auto",
                            HStack(6,
                                Label("Checkout")
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(15)
                                    .FontAttributes(FontAttributes.Bold)
                                    .VCenter(),
                                originalSaleId.HasValue
                                    ? new PillView().Text("Return").Type(PillType.Warning).FontSize(9).VCenter()
                                    : null
                            )
                            .GridColumn(0),

                            HStack(6,
                                new ShinyButton()
                                    .Text(parking ? "…" : "Park")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(30)
                                    .IsBusy(parking)
                                    .IsEnabled(cart.Count > 0)
                                    .OnClicked(OpenParkPrompt),

                                new ShinyButton()
                                    .Text(parkedCount > 0 ? $"Parked ({parkedCount})" : "Parked")
                                    .Type(showParked ? ButtonType.Primary : ButtonType.Secondary)
                                    .Appearance(showParked ? ButtonAppearance.Filled : ButtonAppearance.Outlined)
                                    .HeightRequest(30)
                                    .OnClicked(() =>
                                    {
                                        var nextOpen = !showParked;
                                        setShowParked(nextOpen);
                                        if (nextOpen && options?.Drafts is { Length: > 0 } drafts)
                                            _ = HydrateDraftMetaAsync(drafts);
                                    }),

                                cart.Count > 0
                                    ? Label("Clear")
                                        .TextColor(BrandTheme.Danger)
                                        .FontSize(11)
                                        .FontAttributes(FontAttributes.Bold)
                                        .VCenter()
                                        .OnTapped(() => _ = ConfirmClearCartAsync())
                                    : null
                            )
                            .VCenter()
                            .GridColumn(1)
                        ),
                        activeDraftRequestId.HasValue
                            ? HStack(6,
                                new PillView()
                                    .Text($"Editing Draft · Rev {draftRevision}")
                                    .Type(PillType.Info)
                                    .FontSize(10)
                            )
                            : null
                    )
                    .Margin(0, 0, 0, 8)
                    .GridRow(0),

                    // Scrollable Customer + Discount + Payment Panel + Summary
                    ScrollView(
                        VStack(12,
                            RenderCustomerSection(),
                            RenderPaymentControls()
                        )
                    )
                    .GridRow(1),

                    // Pinned Complete Sale CTA
                    VStack(8,
                        BoxView().HeightRequest(1).Color(BrandTheme.CardBorder),
                        new ShinyButton()
                            .Text(checkingOut
                                ? "Completing…"
                                : grandTotal < 0m
                                    ? $"Complete Return · {UiHelpers.Money(Math.Abs(grandTotal), currency)}"
                                    : $"Complete Sale · {UiHelpers.Money(grandTotal, currency)}")
                            .Type(grandTotal < 0m ? ButtonType.Critical : ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .IsBusy(checkingOut)
                            .HeightRequest(48)
                            .HFill()
                            .OnClicked(CheckoutAsync)
                    )
                    .Margin(0, 8, 0, 0)
                    .GridRow(2)
                ),
                padding: 14);

            return Grid("*", $"*,{sidebarWidth}",
                leftPane.GridColumn(0),
                rightSidebar
                    .Margin(8, 20, 20, 20)
                    .GridColumn(1)
            );
        }

        if (_session.CurrentSession?.HasPermission("MakeSales") != true)
        {
            return VStack(12,
                UiHelpers.EmptyState(
                    "Sales access required",
                    "You need the Make Sales permission to open Express POS.")
            )
            .Padding(_tier == LayoutTier.Phone ? 14 : 20)
            .WithKey("pos:denied");
        }

        if (viewingBillId.HasValue)
        {
            return Grid("*", "*",
                new SaleBillPanel()
                    .SaleId(viewingBillId.Value)
                    .Tier(_tier)
                    .OnClose(() => setViewingBillId(null))
                    .OnVoided(_ =>
                    {
                        setLastReceipt(null);
                        RefreshProducts();
                    })
            )
            .Padding(_tier == LayoutTier.Phone ? 14 : 20)
            .WithKey($"pos:bill:{viewingBillId.Value}");
        }

        VisualNode WrapWithScanner(VisualNode content) =>
            Grid("*", "*",
                content,
                showCameraScanner
                    ? new BarcodeScannerModal()
                        .Title("Scan Product or Receipt Barcode")
                        .ContinuousDefault(true)
                        .OnScanned(code => _ = HandleBarcodeInputAsync(code))
                        .OnClose(() => setShowCameraScanner(false))
                        .WithKey("pos:scanner")
                    : null
            );

        if (splitLayout)
        {
            if (!_posPrefs.IsExpressMode)
            {
                return WrapWithScanner(RenderWebStandardMode()).WithKey("pos:standard");
            }

            var cartWidth = _tier == LayoutTier.Desktop ? 388 : 336;
            return WrapWithScanner(
                Grid("*", $"*,{cartWidth}",
                    RenderCatalogPane(new Thickness(20, 20, 8, 20))
                        .GridColumn(0),

                    RenderCartPane()
                        .Margin(8, 20, 20, 20)
                        .GridColumn(1)
                )).WithKey("pos:express");
        }

        // Phone layout: pinned segmented tabs (Cart wrapped in Shiny BadgeView) + active pane + sticky checkout bar
        return WrapWithScanner(Grid("Auto,*,Auto", "*",
            Border(
                Grid("Auto", "*,*",
                    Border(
                        Label("Catalog")
                            .TextColor(phonePane == "catalog" ? BrandTheme.OnPrimary : BrandTheme.TextSecondary)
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
                                .TextColor(phonePane == "cart" ? BrandTheme.OnPrimary : BrandTheme.TextSecondary)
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

            (phonePane == "cart" && !showParked
                ? RenderCartPane().Margin(14, 4, 14, 14)
                : RenderCatalogPane(new Thickness(14, 4, 14, 14)))
                .GridRow(1),

            cart.Count > 0 && phonePane == "catalog" && !showParked
                ? Border(
                    Grid("Auto", "*,Auto",
                        VStack(1,
                            Label($"{cart.Count} items · {totalUnits:0.##} qty")
                                .TextColor(BrandTheme.OnPrimary)
                                .FontSize(11),
                            Label(UiHelpers.Money(grandTotal, currency))
                                .TextColor(BrandTheme.OnPrimary)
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
                .BackgroundColor(BrandTheme.IsDark ? BrandTheme.CardSurfaceElevated : BrandTheme.CheckoutStripBg)
                .Stroke(BrandTheme.IsDark ? BrandTheme.CardBorder : BrandTheme.CheckoutStripBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius))
                .Margin(14, 0, 14, 12)
                .GridRow(2)
                : null
        ));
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
        .WidthRequest(40)
        .HeightRequest(40)
        .VCenter()
        .OnTapped(onTap);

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
