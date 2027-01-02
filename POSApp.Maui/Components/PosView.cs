using System.Globalization;
using MauiReactor;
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

public sealed class PosViewState
{
    public SalesOptions? Options { get; set; }
    public int? LocationId { get; set; }
    public IReadOnlyList<SalesProduct> Products { get; set; } = [];
    public bool Searching { get; set; }

    public IReadOnlyList<CustomerOption> CustomerResults { get; set; } = [];
    public CustomerOption? SelectedCustomer { get; set; }
    public bool ShowNewCustomer { get; set; }
    public string NewCustName { get; set; } = string.Empty;
    public string NewCustPhone { get; set; } = string.Empty;
    public string NewCustAddress { get; set; } = string.Empty;
    public string NewCustOpeningBalance { get; set; } = string.Empty;
    public bool CreatingCustomer { get; set; }

    public List<PosView.CartItem> Cart { get; set; } = [];
    public string SaleNotes { get; set; } = string.Empty;
    public bool BlindReturnMode { get; set; }
    public string DiscountText { get; set; } = string.Empty;
    public bool DiscountIsPercent { get; set; }
    public string PaymentText { get; set; } = string.Empty;
    public PaymentMethod PaymentMethod { get; set; } = PaymentMethod.Cash;
    public bool IsSplitPayment { get; set; }
    internal List<SplitTenderRow> SplitRows { get; set; } = [];

    public bool RequiresDelivery { get; set; }
    public string DeliveryChargeText { get; set; } = string.Empty;
    public string DeliveryCourier { get; set; } = string.Empty;
    public string TrackingNumber { get; set; } = string.Empty;

    public Guid? ActiveDraftRequestId { get; set; }
    public long DraftRevision { get; set; }
    public bool ShowParked { get; set; }
    public bool ShowParkPrompt { get; set; }
    public string ParkNoteDraft { get; set; } = string.Empty;
    internal Dictionary<Guid, ParkedDraftMeta> DraftMeta { get; set; } = [];
    public bool DraftBusy { get; set; }
    public bool Parking { get; set; }

    public bool ShowReturnLookup { get; set; }
    public string ReceiptLookupText { get; set; } = string.Empty;
    public bool LookupBusy { get; set; }
    public SaleBill? FoundBill { get; set; }
    public int? OriginalSaleId { get; set; }

    public string PhonePane { get; set; } = "catalog";
    public bool CheckingOut { get; set; }
    public bool ShowCheckout { get; set; }
    public bool ShowCustomerPicker { get; set; }
    public string? Error { get; set; }
    public SalesResult? LastReceipt { get; set; }
    public int? LastSaleId { get; set; }
    public int? ViewingBillId { get; set; }
    public bool BackdateEnabled { get; set; }
    public string BackdateText { get; set; } = string.Empty;
    public DateTime? BackdateDateTime { get; set; }
    public bool SearchFocused { get; set; }
    public string SearchText { get; set; } = string.Empty;
    public bool ShowCameraScanner { get; set; }
    public string? UnknownBarcode { get; set; }
    public (PosView.CartItem Item, int Index)? RemovedUndo { get; set; }
    public Dictionary<int, decimal> CostByProductId { get; set; } = [];
    public int SearchFocusToken { get; set; }
    public int CustomerFocusToken { get; set; }
    public int PrefTick { get; set; }
}

public sealed partial class PosView : Component<PosViewState>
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

    public sealed record CartItem(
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

    private string _query = string.Empty;
    private string _customerQuery = string.Empty;
    private bool _mounted;
    private int _prefTick;
    private readonly Ref<CancellationTokenSource?> _searchCts = new(null);
    private readonly Ref<CancellationTokenSource?> _customerCts = new(null);
    private readonly Ref<CancellationTokenSource?> _blurCts = new(null);
    private readonly Ref<CancellationTokenSource?> _undoCts = new(null);
    private readonly HashSet<int> _fetchedCostIds = [];
    private int _searchFocusTick;
    private int _customerFocusTick;
    private int _lastObservedLocationId;
    private readonly List<IDisposable> _shortcutHandles = [];

    public PosView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    private string Currency => _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
    private bool SplitLayout => _tier != LayoutTier.Phone;
    private bool CanViewCost => _session.CurrentSession?.HasPermission("ViewCostPrice") == true;

    private static int? ResolveDefaultLocation(SalesOptions? opts)
    {
        if (opts is null) return null;
        return opts.DefaultLocationId
            ?? opts.OpenLocationIds.FirstOrDefault()
            switch { > 0 and var id => id, _ => opts.Locations.FirstOrDefault()?.Id };
    }

    private (decimal Subtotal, decimal Discount, decimal DeliveryCharge, decimal GrandTotal, decimal PreviousDue, decimal PayableTotal, decimal SingleTendered) ComputeTotals()
    {
        var subtotal = State.Cart.Sum(c => c.Quantity * c.UnitPrice);
        var rawDiscountInput = decimal.TryParse(State.DiscountText, NumberStyles.Any, CultureInfo.InvariantCulture, out var dVal) && dVal > 0 ? dVal : 0m;
        var discount = State.DiscountIsPercent
            ? Math.Round(Math.Max(0m, subtotal) * Math.Min(100m, rawDiscountInput) / 100m, 2)
            : rawDiscountInput;
        var deliveryCharge = State.RequiresDelivery ? PosPaymentPanel.ParseAmount(State.DeliveryChargeText) : 0m;
        var rawTotal = subtotal - discount + deliveryCharge;
        var grandTotal = State.OriginalSaleId.HasValue && rawTotal < 0m ? rawTotal : Math.Max(0m, rawTotal);
        var previousDue = State.SelectedCustomer?.Balance ?? 0m;
        var payableTotal = grandTotal < 0m
            ? Math.Abs(grandTotal)
            : Math.Max(0m, grandTotal + Math.Max(0m, previousDue));
        var singleTendered = string.IsNullOrWhiteSpace(State.PaymentText)
            ? 0m
            : PosPaymentPanel.ParseAmount(State.PaymentText);
        return (subtotal, discount, deliveryCharge, grandTotal, previousDue, payableTotal, singleTendered);
    }

    protected override void OnMounted()
    {
        base.OnMounted();
        _mounted = true;

        var cachedOptions = _cache.Get<SalesOptions>("pos:options");
        var initialLocId = ResolveDefaultLocation(cachedOptions);
        var cachedProducts = initialLocId.HasValue
            ? _cache.Get<IReadOnlyList<SalesProduct>>($"pos:items:{initialLocId.Value}") ?? []
            : [];

        SetState(s =>
        {
            s.Options = cachedOptions;
            s.LocationId = initialLocId;
            s.Products = cachedProducts;
        });

        _posPrefs.Changed += OnPosPrefsChanged;
        _ = LoadOptionsAsync();

        if (initialLocId.HasValue)
        {
            _lastObservedLocationId = initialLocId.Value;
            _ = DebouncedProductSearchAsync(initialLocId.Value, _query);
        }

        if (_shortcuts is not null)
        {
            _ = ResultTaskExtensions.TryAsync(() =>
            {
                if (_shortcuts.IsSupported)
                {
                    void Reg(string gesture, Action action)
                    {
                        _shortcutHandles.Add(_shortcuts.Register(
                            gesture,
                            _ =>
                            {
                                if (!_mounted) return;
                                UiHelpers.OnMainThread(() =>
                                {
                                    if (_mounted)
                                    {
                                        action();
                                    }
                                });
                            },
                            configure: null,
                            window: null));
                    }

                    Reg("Primary+R", RefreshProducts);
                    Reg("Primary+Enter", () =>
                    {
                        if (State.Cart.Count > 0 && !State.CheckingOut) _ = CheckoutAsync();
                    });
                    Reg("Escape", () =>
                    {
                        if (State.ViewingBillId.HasValue) SetState(s => s.ViewingBillId = null);
                        else if (State.ShowReturnLookup) SetState(s => s.ShowReturnLookup = false);
                        else if (State.ShowParked) SetState(s => s.ShowParked = false);
                        else if (State.LastReceipt is not null) SetState(s => s.LastReceipt = null);
                    });
                    Reg("Primary+S", () =>
                    {
                        if (State.Cart.Count > 0 && !State.Parking) OpenParkPrompt();
                    });
                    Reg("Primary+Shift+P", ToggleParked);
                    Reg("Primary+F2", () =>
                    {
                        var (_, _, _, grandTotal, _, _, _) = ComputeTotals();
                        SetState(s =>
                        {
                            var nextSplit = !s.IsSplitPayment;
                            s.IsSplitPayment = nextSplit;
                            if (nextSplit && s.SplitRows.Count == 0 && grandTotal > 0m)
                            {
                                s.SplitRows = [new SplitTenderRow(Guid.NewGuid(), s.PaymentMethod, grandTotal.ToString("0.##", CultureInfo.InvariantCulture))];
                            }
                        });
                    });
                    Reg("Primary+F", () =>
                    {
                        RequestCancellation.CancelSlot(_blurCts);
                        SetState(s =>
                        {
                            s.SearchFocused = true;
                            s.SearchFocusToken = ++_searchFocusTick;
                        });
                    });
                    Reg("Primary+U", () =>
                    {
                        SetState(s =>
                        {
                            s.ShowCustomerPicker = true;
                            s.CustomerFocusToken = ++_customerFocusTick;
                        });
                    });
                }
                return Task.CompletedTask;
            });
        }
    }

    protected override void OnWillUnmount()
    {
        _mounted = false;
        _posPrefs.Changed -= OnPosPrefsChanged;
        RequestCancellation.CancelSlot(_searchCts);
        RequestCancellation.CancelSlot(_customerCts);
        RequestCancellation.CancelSlot(_blurCts);
        RequestCancellation.CancelSlot(_undoCts);
        foreach (var handle in _shortcutHandles)
        {
            UiDispatch.SafeDispose(handle);
        }
        _shortcutHandles.Clear();
        base.OnWillUnmount();
    }

    private void OnPosPrefsChanged()
    {
        if (!_mounted) return;
        UiHelpers.OnMainThread(() =>
        {
            if (_mounted)
            {
                SetState(s => s.PrefTick = ++_prefTick);
            }
        });
    }

    private void ToggleParked()
    {
        var nextOpen = !State.ShowParked;
        SetState(s => s.ShowParked = nextOpen);
        if (nextOpen && State.Options?.Drafts is { Length: > 0 } drafts)
        {
            _ = HydrateDraftMetaAsync(drafts);
        }
    }

    private void HandleSearchFocus()
    {
        RequestCancellation.CancelSlot(_blurCts);
        if (!State.SearchFocused)
        {
            SetState(s => s.SearchFocused = true);
        }
    }

    private async Task HandleSearchUnfocusAsync()
    {
        var cts = RequestCancellation.Replace(_blurCts, out var token);
        var ok = await RequestCancellation.DelayAsync(180, token);
        RequestCancellation.ReleaseOwned(_blurCts, cts);
        if (_mounted && ok && !token.IsCancellationRequested)
        {
            SetState(s => s.SearchFocused = false);
        }
    }

    private void ResetEditor()
    {
        _query = string.Empty;
        _customerQuery = string.Empty;
        SetState(s =>
        {
            s.SearchText = string.Empty;
            s.Cart = [];
            s.SaleNotes = string.Empty;
            s.BlindReturnMode = false;
            s.DiscountText = string.Empty;
            s.DiscountIsPercent = false;
            s.UnknownBarcode = null;
            s.RemovedUndo = null;
            s.PaymentText = string.Empty;
            s.PaymentMethod = PaymentMethod.Cash;
            s.IsSplitPayment = false;
            s.SplitRows = [];
            s.SelectedCustomer = null;
            s.CustomerResults = [];
            s.ShowCustomerPicker = false;
            s.ShowCheckout = false;
            s.RequiresDelivery = false;
            s.DeliveryChargeText = string.Empty;
            s.DeliveryCourier = string.Empty;
            s.TrackingNumber = string.Empty;
            s.ActiveDraftRequestId = null;
            s.DraftRevision = 0L;
            s.OriginalSaleId = null;
            s.FoundBill = null;
            s.ReceiptLookupText = string.Empty;
            s.ShowParkPrompt = false;
            s.ParkNoteDraft = string.Empty;
            s.BackdateEnabled = false;
            s.BackdateText = string.Empty;
            s.BackdateDateTime = null;
        });
    }

    private void NotifyLocationChanged(int locId)
    {
        if (_lastObservedLocationId == locId) return;
        _lastObservedLocationId = locId;
        var cached = _cache.Get<IReadOnlyList<SalesProduct>>($"pos:items:{locId}");
        if (cached is not null && string.IsNullOrWhiteSpace(_query))
        {
            SetState(s => s.Products = cached);
        }
        _ = DebouncedProductSearchAsync(locId, _query);
    }

    private async Task LoadProductsAsync(int locId, string query, CancellationToken ct)
    {
        SetState(s => s.Searching = true);
        var res = await _salesClient.SearchAsync(locId, string.IsNullOrWhiteSpace(query) ? null : query.Trim(), ct).ToResultAsync(ct);
        if (_mounted && !ct.IsCancellationRequested)
        {
            if (res.IsSuccess && res.TryGetOk(out var foundOk) && foundOk is not null && string.IsNullOrWhiteSpace(query))
            {
                _cache.Set($"pos:items:{locId}", foundOk);
            }
            SetState(s =>
            {
                if (res.IsFailure)
                {
                    if (!res.IsCanceled()) s.Error = res.UserMessage();
                }
                else if (res.TryGetOk(out var found) && found is not null)
                {
                    s.Products = found;
                }
                s.Searching = false;
            });
        }
    }

    private async Task DebouncedProductSearchAsync(int locId, string query)
    {
        var cts = RequestCancellation.Replace(_searchCts, out var ct);
        if (await RequestCancellation.DelayAsync(220, ct))
        {
            await LoadProductsAsync(locId, query, ct);
        }
        RequestCancellation.ReleaseOwned(_searchCts, cts);
    }

    private async Task LoadProductsNowAsync(int locId, string query)
    {
        var cts = RequestCancellation.Replace(_searchCts, out var ct);
        await LoadProductsAsync(locId, query, ct);
        RequestCancellation.ReleaseOwned(_searchCts, cts);
    }

    private async Task DebouncedCustomerSearchAsync(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            RequestCancellation.CancelSlot(_customerCts);
            SetState(s => s.CustomerResults = []);
            return;
        }
        var cts = RequestCancellation.Replace(_customerCts, out var ct);
        if (await RequestCancellation.DelayAsync(250, ct))
        {
            var res = await _salesClient.SearchCustomersAsync(query.Trim(), ct).ToResultAsync(ct);
            if (_mounted && !ct.IsCancellationRequested && res.TryGetOk(out var list) && list is not null)
            {
                SetState(s => s.CustomerResults = list);
            }
        }
        RequestCancellation.ReleaseOwned(_customerCts, cts);
    }

    private async Task LoadOptionsAsync()
    {
        var res = await _salesClient.OptionsAsync().ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            if (!res.IsCanceled()) SetState(s => s.Error = $"Unable to load POS options. {res.UserMessage()}");
            return;
        }
        if (res.TryGetOk(out var opts) && opts is not null)
        {
            _cache.Set("pos:options", opts);
            var defaultLoc = ResolveDefaultLocation(opts);
            int? assignedLoc = null;

            SetState(s =>
            {
                s.Options = opts;
                if (defaultLoc.HasValue && !s.LocationId.HasValue)
                {
                    s.LocationId = defaultLoc.Value;
                    assignedLoc = defaultLoc.Value;
                }
            });

            if (assignedLoc.HasValue)
            {
                NotifyLocationChanged(assignedLoc.Value);
            }
        }
    }

    private void RefreshProducts()
    {
        if (!State.LocationId.HasValue)
        {
            _ = LoadOptionsAsync();
            return;
        }
        _ = LoadProductsNowAsync(State.LocationId.Value, _query);
    }

    private void EnsureProductCostLoaded(int productId)
    {
        if (!CanViewCost || productId <= 0) return;
        if (!_fetchedCostIds.Add(productId)) return;
        _ = ResultTaskExtensions.TryAsync(async () =>
        {
            var detail = await _catalogClient.GetItemAsync(productId, State.LocationId);
            if (!_mounted || detail?.Item.Cost is not { } cost || cost <= 0m) return false;
            SetState(s =>
            {
                var next = new Dictionary<int, decimal>(s.CostByProductId) { [productId] = cost };
                s.CostByProductId = next;
            });
            return true;
        });
    }

    private void AddToCart(SalesProduct product, decimal qty = 1m, decimal? priceOverride = null, decimal? maxReturnQty = null)
    {
        EnsureProductCostLoaded(product.Id);
        var effectiveQty = maxReturnQty.HasValue
            ? qty
            : (State.BlindReturnMode && qty > 0m ? -qty : qty);
        var unitPrice = priceOverride ?? product.Price;
        var next = new List<CartItem>(State.Cart);
        string? newError = null;
        var idx = next.FindIndex(c => c.Product.Id == product.Id && c.UnitPrice == unitPrice);
        if (idx >= 0)
        {
            var current = next[idx];
            var updatedQty = current.Quantity + effectiveQty;
            var effectiveMax = current.MaxReturnQty ?? maxReturnQty;
            if (effectiveMax.HasValue && updatedQty < -Math.Abs(effectiveMax.Value))
            {
                updatedQty = -Math.Abs(effectiveMax.Value);
                newError = $"Return quantity for {product.Name} cannot exceed sold qty ({Math.Abs(effectiveMax.Value):0.###}).";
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
        SetState(s =>
        {
            s.Error = newError;
            s.LastReceipt = null;
            s.UnknownBarcode = null;
            s.Cart = next;
        });
    }

    private void UpdateQty(int lineIndex, decimal delta)
    {
        if (lineIndex < 0 || lineIndex >= State.Cart.Count) return;
        var next = new List<CartItem>(State.Cart);
        var item = next[lineIndex];
        var qty = item.Quantity + delta;
        string? err = null;
        var setErr = false;
        if (item.MaxReturnQty.HasValue)
        {
            var maxAbs = Math.Abs(item.MaxReturnQty.Value);
            if (qty < -maxAbs)
            {
                qty = -maxAbs;
                err = $"Return quantity for {item.Product.Name} cannot exceed sold qty ({maxAbs:0.###}).";
                setErr = true;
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
        SetState(s =>
        {
            if (setErr) s.Error = err;
            s.Cart = next;
        });
    }

    private void UpdateQtyText(int lineIndex, string rawText)
    {
        if (lineIndex < 0 || lineIndex >= State.Cart.Count) return;
        var next = new List<CartItem>(State.Cart);
        var item = next[lineIndex];
        string? err = null;
        var setErr = false;
        if (string.IsNullOrWhiteSpace(rawText) || rawText == "-")
        {
            next[lineIndex] = item with { QtyText = rawText };
        }
        else if (decimal.TryParse(rawText.Trim(), NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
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
                    err = $"Return quantity for {item.Product.Name} cannot exceed sold qty ({maxAbs:0.###}).";
                    setErr = true;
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
        SetState(s =>
        {
            if (setErr) s.Error = err;
            s.Cart = next;
        });
    }

    private void UpdateUnitPrice(int lineIndex, string rawText)
    {
        if (lineIndex < 0 || lineIndex >= State.Cart.Count) return;
        var next = new List<CartItem>(State.Cart);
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
        SetState(s => s.Cart = next);
    }

    private void UpdateLineDiscount(int lineIndex, string rawText, bool isPercent)
    {
        if (lineIndex < 0 || lineIndex >= State.Cart.Count) return;
        var next = new List<CartItem>(State.Cart);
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
        SetState(s => s.Cart = next);
    }

    private void RemoveLineAt(int lineIndex)
    {
        if (lineIndex < 0 || lineIndex >= State.Cart.Count) return;
        var removed = State.Cart[lineIndex];
        var next = new List<CartItem>(State.Cart);
        next.RemoveAt(lineIndex);
        SetState(s =>
        {
            s.Cart = next;
            s.RemovedUndo = (removed, lineIndex);
        });
        var cts = RequestCancellation.Replace(_undoCts, out var ct);
        _ = Task.Run(async () =>
        {
            var ok = await RequestCancellation.DelayAsync(5000, ct);
            RequestCancellation.ReleaseOwned(_undoCts, cts);
            if (ok && _mounted)
            {
                UiHelpers.OnMainThread(() =>
                {
                    if (_mounted) SetState(s => s.RemovedUndo = null);
                });
            }
        });
    }

    private void UndoRemoveLine()
    {
        if (State.RemovedUndo is not { } undo) return;
        RequestCancellation.CancelSlot(_undoCts);
        var next = new List<CartItem>(State.Cart);
        var insertIdx = Math.Clamp(undo.Index, 0, next.Count);
        next.Insert(insertIdx, undo.Item);
        SetState(s =>
        {
            s.Cart = next;
            s.RemovedUndo = null;
        });
        _essentials.HapticClick();
    }

    private async Task ConfirmClearCartAsync()
    {
        if (State.Cart.Count == 0 && !State.OriginalSaleId.HasValue && !State.ActiveDraftRequestId.HasValue) return;
        if (_dialogs is not null)
        {
            var ok = await _dialogs.Confirm("Clear cart?", "Remove all items from the current cart?", "Clear", "Keep");
            if (!ok) return;
        }
        ResetEditor();
    }

    private async Task CreateCustomerAsync()
    {
        var name = State.NewCustName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            SetState(s => s.Error = "Enter a customer name.");
            return;
        }
        if (State.CreatingCustomer) return;
        SetState(s =>
        {
            s.CreatingCustomer = true;
            s.Error = null;
        });
        var phone = string.IsNullOrWhiteSpace(State.NewCustPhone) ? null : State.NewCustPhone.Trim();
        var addr = string.IsNullOrWhiteSpace(State.NewCustAddress) ? null : State.NewCustAddress.Trim();
        var opening = 0m;
        if (State.Options?.CanSetOpeningBalance == true && !string.IsNullOrWhiteSpace(State.NewCustOpeningBalance))
        {
            if (!decimal.TryParse(State.NewCustOpeningBalance.Trim(), NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out opening))
            {
                SetState(s =>
                {
                    s.Error = "Enter a valid numeric opening balance.";
                    s.CreatingCustomer = false;
                });
                return;
            }
        }
        var idRes = await _salesClient.AddCustomerAsync(new CustomerInput(name, phone, opening) { Address = addr }).ToResultAsync();
        if (!_mounted) return;
        if (idRes.IsFailure)
        {
            SetState(s =>
            {
                if (!idRes.IsCanceled()) s.Error = $"Could not create customer. {idRes.UserMessage()}";
                s.CreatingCustomer = false;
            });
            return;
        }
        var id = idRes.TryGetOk(out var newId) ? newId : 0;
        var created = new CustomerOption(id, name, opening) { Phone = phone, Address = addr };
        _essentials.HapticClick();
        _customerQuery = string.Empty;
        SetState(s =>
        {
            s.SelectedCustomer = created;
            s.ShowNewCustomer = false;
            s.NewCustName = string.Empty;
            s.NewCustPhone = string.Empty;
            s.NewCustAddress = string.Empty;
            s.NewCustOpeningBalance = string.Empty;
            s.CustomerResults = [];
            s.CreatingCustomer = false;
        });
        if (_toaster is not null)
        {
            await _toaster.SuccessAsync($"Customer '{name}' created");
        }
    }

    private async Task LookupReceiptAsync()
    {
        var num = State.ReceiptLookupText.Trim();
        if (string.IsNullOrWhiteSpace(num) || State.LookupBusy) return;
        SetState(s =>
        {
            s.LookupBusy = true;
            s.Error = null;
        });
        var billRes = await _salesClient.FindReceiptAsync(num).ToResultAsync();
        if (!_mounted) return;
        if (billRes.IsFailure)
        {
            SetState(s =>
            {
                s.LookupBusy = false;
                if (!billRes.IsCanceled()) s.Error = $"Receipt lookup failed. {billRes.UserMessage()}";
            });
            return;
        }
        if (!billRes.TryGetOk(out var bill) || bill is null)
        {
            SetState(s =>
            {
                s.FoundBill = null;
                s.Error = $"Receipt '{num}' was not found.";
                s.LookupBusy = false;
            });
            return;
        }

        CustomerOption? resolvedCust = null;
        if (bill.CustomerId.HasValue)
        {
            var custRes = await _salesClient.GetCustomerAsync(bill.CustomerId.Value).ToResultAsync();
            if (custRes.TryGetOk(out var cust) && cust is not null)
            {
                resolvedCust = cust;
            }
            else if (!string.IsNullOrWhiteSpace(bill.Customer))
            {
                resolvedCust = new CustomerOption(bill.CustomerId.Value, bill.Customer, bill.PreviousDue) { Phone = bill.CustomerPhone, Address = bill.CustomerAddress };
            }
        }
        if (!_mounted) return;
        SetState(s =>
        {
            s.FoundBill = bill;
            if (resolvedCust is not null) s.SelectedCustomer = resolvedCust;
            s.LookupBusy = false;
        });
    }

    private void AddReturnLine(SaleBill bill, BillLine line)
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
        SetState(s => s.OriginalSaleId = bill.Id);
        AddToCart(product, qty: -soldQty, priceOverride: line.UnitPrice, maxReturnQty: soldQty);
    }

    private void ReturnAllLines(SaleBill bill)
    {
        if (bill.Lines.Length == 0) return;
        _essentials.HapticClick();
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
        SetState(s =>
        {
            s.Error = null;
            s.LastReceipt = null;
            s.OriginalSaleId = bill.Id;
            s.Cart = returnItems;
        });
        if (_toaster is not null)
        {
            _ = _toaster.InfoAsync($"Loaded {returnItems.Count} return line(s) from #{bill.Number}");
        }
    }

    private async Task HandleBarcodeInputAsync(string? rawOverride = null)
    {
        var rawInput = (rawOverride ?? _query).Trim();
        if (string.IsNullOrEmpty(rawInput) || !State.LocationId.HasValue) return;
        SetState(s =>
        {
            s.Error = null;
            s.UnknownBarcode = null;
        });

        var parsed = BarcodeWedgeParser.Parse(rawInput);
        if (parsed is null) return;

        if (parsed.Kind == BarcodeScanKind.Receipt && parsed.ReceiptId is { } receiptId)
        {
            _sound.PlaySuccess();
            _essentials.HapticClick();
            _query = string.Empty;
            SetState(s =>
            {
                s.SearchText = string.Empty;
                s.ShowReturnLookup = true;
                s.ReceiptLookupText = receiptId.ToString(CultureInfo.InvariantCulture);
                s.LookupBusy = true;
            });
            var lookupRes = await _salesClient.FindReceiptAsync(receiptId.ToString(CultureInfo.InvariantCulture)).ToResultAsync();
            if (!_mounted) return;
            if (lookupRes.TryGetOk(out var found) && found is not null)
            {
                SetState(s =>
                {
                    s.LookupBusy = false;
                    s.FoundBill = found;
                    if (found.CustomerId.HasValue && !string.IsNullOrWhiteSpace(found.Customer))
                    {
                        s.SelectedCustomer = new CustomerOption(found.CustomerId.Value, found.Customer, found.PreviousDue) { Phone = found.CustomerPhone, Address = found.CustomerAddress };
                    }
                });
                if (_toaster is not null) await _toaster.SuccessAsync($"Opened receipt #{found.Number}");
            }
            else
            {
                _sound.PlayError();
                SetState(s =>
                {
                    s.LookupBusy = false;
                    s.FoundBill = null;
                    s.Error = $"Receipt '{receiptId}' was not found.";
                });
            }
            return;
        }

        var code = parsed.Code;
        var qty = parsed.Quantity;

        var exact = State.Products.FirstOrDefault(p =>
            string.Equals(p.Barcode, code, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            _query = string.Empty;
            SetState(s =>
            {
                s.SearchText = string.Empty;
                s.SearchFocused = false;
            });
            _essentials.HapticClick();
            if (!exact.IsNonStocked && exact.Available <= 0m && !State.BlindReturnMode)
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
        if (!_mounted) return;
        if (findRes.IsFailure)
        {
            _sound.PlayError();
            SetState(s => s.Error = findRes.UserMessage());
            return;
        }
        if (findRes.TryGetOk(out var row) && row is not null)
        {
            if (row.Cost is > 0m)
            {
                _fetchedCostIds.Add(row.Id);
            }
            var salesItem = new SalesProduct(row.Id, row.Name, row.Barcode, row.Unit, row.Price, row.Stock, row.AllowFractionUnit, row.IsNonStocked);
            _query = string.Empty;
            SetState(s =>
            {
                if (row.Cost is > 0m)
                {
                    var nextCosts = new Dictionary<int, decimal>(s.CostByProductId) { [row.Id] = row.Cost.Value };
                    s.CostByProductId = nextCosts;
                }
                s.SearchText = string.Empty;
                s.SearchFocused = false;
            });
            _essentials.HapticClick();
            if (!salesItem.IsNonStocked && salesItem.Available <= 0m && !State.BlindReturnMode)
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
            SetState(s =>
            {
                s.UnknownBarcode = code;
                s.Error = $"No item matched barcode '{code}'.";
            });
        }
    }

    private Task QuickBarcodeAddAsync() => HandleBarcodeInputAsync();

    private bool TryResolveBackdate(out DateTimeOffset? transactionTime, out string? validationError)
    {
        transactionTime = null;
        validationError = null;
        if (State.Options?.CanBackdate != true || !State.BackdateEnabled) return true;
        if (State.BackdateDateTime is { } pickedDt)
        {
            transactionTime = new DateTimeOffset(pickedDt, TimeZoneInfo.Local.GetUtcOffset(pickedDt));
            return true;
        }
        var raw = State.BackdateText.Trim();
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

    private SalesCommand BuildCommand(int locId, DateTimeOffset? transactionTime)
    {
        var (_, discount, deliveryCharge, grandTotal, _, payableTotal, singleTendered) = ComputeTotals();
        var isRefund = grandTotal < 0m;
        var deliveryAllowed = (State.Options?.OnlineDeliveryEnabled ?? false) && State.RequiresDelivery && !isRefund;
        PaymentInput[]? splitInputs = null;
        decimal cmdPayment;
        PaymentMethod cmdMethod;

        if (State.IsSplitPayment)
        {
            splitInputs = State.SplitRows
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
            var effectiveMethod = State.PaymentMethod == PaymentMethod.CashOnDelivery && !deliveryAllowed
                ? PaymentMethod.Cash
                : State.PaymentMethod;
            cmdMethod = effectiveMethod;
            if (isRefund)
            {
                var absRefund = string.IsNullOrWhiteSpace(State.PaymentText)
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
            RequestId: State.ActiveDraftRequestId ?? Guid.NewGuid(),
            LocationId: locId,
            CustomerId: State.SelectedCustomer?.Id,
            Lines: State.Cart.Select(c => new SalesLine(c.Product.Id, c.Quantity, c.UnitPrice)).ToArray(),
            Discount: discount,
            Payment: cmdPayment,
            Method: cmdMethod,
            Notes: string.IsNullOrWhiteSpace(State.SaleNotes) ? null : State.SaleNotes.Trim())
        {
            WorkingDate = State.Options?.WorkingDate,
            TransactionTime = transactionTime,
            Revision = State.DraftRevision,
            Payments = splitInputs is { Length: > 0 } ? splitInputs : null,
            OriginalSaleId = State.OriginalSaleId,
            RequiresDelivery = deliveryAllowed,
            DeliveryCharge = deliveryAllowed ? deliveryCharge : 0m,
            DeliveryCourier = deliveryAllowed && !string.IsNullOrWhiteSpace(State.DeliveryCourier) ? State.DeliveryCourier.Trim() : null,
            TrackingNumber = deliveryAllowed && !string.IsNullOrWhiteSpace(State.TrackingNumber) ? State.TrackingNumber.Trim() : null
        };
    }

    private async Task HydrateDraftMetaAsync(IReadOnlyList<SalesDraftRow> drafts)
    {
        if (drafts.Count == 0) return;
        var next = new Dictionary<Guid, ParkedDraftMeta>(State.DraftMeta);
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
        if (_mounted)
        {
            SetState(s => s.DraftMeta = next);
        }
    }

    private void OpenParkPrompt()
    {
        if (State.Parking || State.CheckingOut || !State.LocationId.HasValue) return;
        if (State.Cart.Count == 0)
        {
            SetState(s => s.Error = "Add at least one item before parking a cart.");
            return;
        }
        SetState(s =>
        {
            s.ParkNoteDraft = s.SaleNotes;
            s.ShowParkPrompt = true;
        });
    }

    private async Task ParkCartAsync(string? noteOverride = null)
    {
        if (State.Parking || State.CheckingOut || !State.LocationId.HasValue) return;
        if (State.Cart.Count == 0)
        {
            SetState(s => s.Error = "Add at least one item before parking a cart.");
            return;
        }

        if (!TryResolveBackdate(out var txTime, out var backdateErr))
        {
            SetState(s => s.Error = backdateErr);
            return;
        }

        var reqId = State.ActiveDraftRequestId ?? Guid.NewGuid();
        var effectiveNote = noteOverride is not null ? noteOverride.Trim() : State.SaleNotes.Trim();
        var preview = string.Join(", ", State.Cart.Take(3).Select(l => $"{l.Quantity:0.##}× {l.Product.Name}"));
        if (State.Cart.Count > 3) preview += $" +{State.Cart.Count - 3} more";
        var itemCount = State.Cart.Count;
        var totalU = State.Cart.Sum(l => Math.Abs(l.Quantity));

        SetState(s =>
        {
            s.Parking = true;
            s.Error = null;
        });
        try
        {
            var baseCmd = BuildCommand(State.LocationId.Value, txTime);
            var cmd = baseCmd with
            {
                RequestId = reqId,
                Notes = string.IsNullOrWhiteSpace(effectiveNote) ? null : effectiveNote
            };
            var parkResult = await _salesClient.SaveAsync(cmd, complete: false).ToResultAsync();
            if (!_mounted) return;
            if (!parkResult.IsSuccess)
            {
                SetState(s => s.Error = parkResult.UserMessage("Unable to park cart."));
                return;
            }
            SetState(s =>
            {
                var updatedMeta = new Dictionary<Guid, ParkedDraftMeta>(s.DraftMeta)
                {
                    [reqId] = new ParkedDraftMeta(
                        Note: string.IsNullOrWhiteSpace(effectiveNote) ? null : effectiveNote,
                        ItemCount: itemCount,
                        TotalUnits: totalU,
                        LinePreview: preview,
                        ParkedAt: DateTimeOffset.UtcNow)
                };
                s.DraftMeta = updatedMeta;
            });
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
            if (_mounted) SetState(s => s.Parking = false);
        }
    }

    private async Task ResumeDraftAsync(SalesDraftRow row)
    {
        if (State.DraftBusy) return;
        if (State.Cart.Count > 0 && _dialogs is not null)
        {
            var ok = await _dialogs.Confirm("Replace current cart?", $"Load parked cart #{row.Number} and replace the current items?", "Replace", "Cancel");
            if (!ok) return;
        }

        SetState(s =>
        {
            s.DraftBusy = true;
            s.Error = null;
        });
        var draftRes = await _salesClient.DraftAsync(row.RequestId).ToResultAsync();
        if (!_mounted) return;
        if (draftRes.IsFailure)
        {
            SetState(s =>
            {
                s.DraftBusy = false;
                if (!draftRes.IsCanceled()) s.Error = $"Unable to resume draft. {draftRes.UserMessage()}";
            });
            return;
        }
        if (!draftRes.TryGetOk(out var draft) || draft is null)
        {
            SetState(s =>
            {
                s.Error = $"Parked cart #{row.Number} is no longer available.";
                s.DraftBusy = false;
            });
            await LoadOptionsAsync();
            return;
        }

        CustomerOption? cust = draft.Customer;
        if (cust is null && draft.CustomerId.HasValue)
        {
            var cRes = await _salesClient.GetCustomerAsync(draft.CustomerId.Value).ToResultAsync();
            if (cRes.TryGetOk(out var fetchedCust)) cust = fetchedCust;
        }
        if (!_mounted) return;

        SetState(s =>
        {
            s.LocationId = draft.LocationId;
            s.Cart = draft.Lines.Select(l => new CartItem(
                l.Product,
                l.Quantity,
                l.UnitPrice,
                l.UnitPrice.ToString("0.##", CultureInfo.InvariantCulture),
                l.Quantity.ToString("0.###", CultureInfo.InvariantCulture))).ToList();
            s.SaleNotes = draft.Notes ?? string.Empty;
            s.SelectedCustomer = cust;
            s.DiscountText = draft.Discount > 0m ? draft.Discount.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
            s.PaymentMethod = draft.Method;

            if (draft.Payments is { Length: > 1 } || (draft.Payments is { Length: 1 } && draft.Payments[0].Amount != draft.Payment))
            {
                s.IsSplitPayment = true;
                s.SplitRows = draft.Payments.Select(p => new SplitTenderRow(Guid.NewGuid(), p.Method, p.Amount.ToString("0.##", CultureInfo.InvariantCulture))).ToList();
                s.PaymentText = string.Empty;
            }
            else
            {
                s.IsSplitPayment = false;
                s.SplitRows = [];
                s.PaymentText = draft.Payment > 0m ? draft.Payment.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
            }

            s.RequiresDelivery = draft.RequiresDelivery;
            s.DeliveryChargeText = draft.DeliveryCharge > 0m ? draft.DeliveryCharge.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
            s.DeliveryCourier = draft.DeliveryCourier ?? string.Empty;
            s.TrackingNumber = draft.TrackingNumber ?? string.Empty;
            s.OriginalSaleId = draft.OriginalSaleId;
            s.ActiveDraftRequestId = draft.RequestId;
            s.DraftRevision = draft.Revision;
            s.ShowParked = false;
            if (!SplitLayout) s.PhonePane = "cart";
            s.DraftBusy = false;
        });

        NotifyLocationChanged(draft.LocationId);
        _essentials.HapticClick();
        if (_toaster is not null)
        {
            await _toaster.InfoAsync($"Resumed draft #{row.Number}");
        }
    }

    private async Task DiscardDraftAsync(SalesDraftRow row)
    {
        if (State.DraftBusy) return;
        if (_dialogs is not null)
        {
            var ok = await _dialogs.Confirm("Discard parked cart?", $"Permanently discard parked cart #{row.Number}?", "Discard", "Keep");
            if (!ok) return;
        }

        SetState(s =>
        {
            s.DraftBusy = true;
            s.Error = null;
        });
        var res = await _salesClient.DiscardDraftAsync(row.RequestId).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.DraftBusy = false;
                if (!res.IsCanceled()) s.Error = $"Unable to discard draft. {res.UserMessage()}";
            });
            return;
        }
        SetState(s =>
        {
            s.DraftBusy = false;
            if (s.ActiveDraftRequestId == row.RequestId)
            {
                s.ActiveDraftRequestId = null;
                s.DraftRevision = 0L;
            }
        });
        await LoadOptionsAsync();
        if (_toaster is not null)
        {
            await _toaster.InfoAsync($"Discarded draft #{row.Number}");
        }
    }

    private async Task CheckoutAsync()
    {
        if (State.CheckingOut || !State.LocationId.HasValue) return;
        if (State.Cart.Count == 0)
        {
            SetState(s => s.Error = "Add at least one item to complete the sale.");
            return;
        }
        var invalidPriceLine = State.Cart.FirstOrDefault(l =>
            !string.IsNullOrWhiteSpace(l.PriceText)
            && (!decimal.TryParse(l.PriceText, NumberStyles.Number, CultureInfo.InvariantCulture, out var p) || p < 0m));
        if (invalidPriceLine is not null)
        {
            SetState(s => s.Error = $"Enter a valid unit price for {invalidPriceLine.Product.Name}.");
            return;
        }

        if (State.Cart.Any(c => c.Quantity == 0m))
        {
            SetState(s => s.Error = "Remove or enter a non-zero quantity for every cart line.");
            return;
        }

        var hasCodTender = State.IsSplitPayment
            ? State.SplitRows.Any(r => r.Method == PaymentMethod.CashOnDelivery && PosPaymentPanel.ParseAmount(r.AmountText) > 0m)
            : State.PaymentMethod == PaymentMethod.CashOnDelivery;
        if (State.RequiresDelivery && hasCodTender)
        {
            var missing = new List<string>();
            if (State.SelectedCustomer is null || string.IsNullOrWhiteSpace(State.SelectedCustomer.Name)) missing.Add("Customer Name");
            if (string.IsNullOrWhiteSpace(State.SelectedCustomer?.Phone)) missing.Add("Phone");
            if (string.IsNullOrWhiteSpace(State.SelectedCustomer?.Address)) missing.Add("Address");
            if (missing.Count > 0)
            {
                SetState(s => s.Error = $"COD delivery requires: {string.Join(", ", missing)}.");
                return;
            }
        }

        if (!TryResolveBackdate(out var txTime, out var backdateErr))
        {
            SetState(s => s.Error = backdateErr);
            return;
        }

        SetState(s =>
        {
            s.CheckingOut = true;
            s.Error = null;
        });
        var soldLocId = State.LocationId.Value;
        var cmd = BuildCommand(soldLocId, txTime);
        var res = await _salesClient.SaveAsync(cmd, complete: true).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.CheckingOut = false;
                if (!res.IsCanceled())
                {
                    var prefix = res.TryGetError(out var fault) && fault is BetterErrors.UnexpectedError or BetterErrors.UnavailableError or BetterErrors.TimeoutError
                        ? "Checkout failed. "
                        : string.Empty;
                    s.Error = $"{prefix}{res.UserMessage()}";
                }
            });
            return;
        }
        if (res.TryGetOk(out var result) && result is not null)
        {
            CacheInvalidator.InvalidateSale(_cache);
            _essentials.HapticLongPress();
            _query = string.Empty;
            _customerQuery = string.Empty;
            SetState(s =>
            {
                s.CheckingOut = false;
                s.LastReceipt = result;
                s.LastSaleId = result.Id;
                s.SearchText = string.Empty;
                s.Cart = [];
                s.SaleNotes = string.Empty;
                s.BlindReturnMode = false;
                s.DiscountText = string.Empty;
                s.DiscountIsPercent = false;
                s.UnknownBarcode = null;
                s.RemovedUndo = null;
                s.PaymentText = string.Empty;
                s.PaymentMethod = PaymentMethod.Cash;
                s.IsSplitPayment = false;
                s.SplitRows = [];
                s.SelectedCustomer = null;
                s.CustomerResults = [];
                s.ShowCustomerPicker = false;
                s.ShowCheckout = false;
                s.RequiresDelivery = false;
                s.DeliveryChargeText = string.Empty;
                s.DeliveryCourier = string.Empty;
                s.TrackingNumber = string.Empty;
                s.ActiveDraftRequestId = null;
                s.DraftRevision = 0L;
                s.OriginalSaleId = null;
                s.FoundBill = null;
                s.ReceiptLookupText = string.Empty;
                s.ShowParkPrompt = false;
                s.ParkNoteDraft = string.Empty;
                s.BackdateEnabled = false;
                s.BackdateText = string.Empty;
                if (_posPrefs.AutoOpenBillOnSale) s.ViewingBillId = result.Id;
                if (!SplitLayout) s.PhonePane = "catalog";
            });
            _ = LoadOptionsAsync();
            _ = LoadProductsNowAsync(soldLocId, string.Empty);
            if (_toaster is not null)
            {
                await _toaster.SuccessAsync($"Receipt {result.Number} completed · {UiHelpers.Money(result.Total, Currency)}");
            }
        }
        else
        {
            SetState(s => s.CheckingOut = false);
        }
    }

    public override VisualNode Render()
    {
        var currency = Currency;
        var splitLayout = SplitLayout;
        var canViewCost = CanViewCost;

        var (subtotal, discount, deliveryCharge, grandTotal, previousDue, _, _) = ComputeTotals();

        var belowCostLines = canViewCost
            ? State.Cart.Where(c => c.Quantity > 0m && State.CostByProductId.TryGetValue(c.Product.Id, out var cost) && cost > 0m && c.UnitPrice < cost)
                .Select(c => (Name: c.Product.Name, Cost: State.CostByProductId[c.Product.Id], Price: c.UnitPrice))
                .ToArray()
            : [];

        var totalUnits = State.Cart.Sum(c => Math.Abs(c.Quantity));
        var badgeText = totalUnits > 0 ? ((int)Math.Ceiling(totalUnits)).ToString(CultureInfo.InvariantCulture) : string.Empty;
        var parkedCount = State.Options?.Drafts.Length ?? 0;
        var parkedBadgeText = parkedCount > 0 ? parkedCount.ToString(CultureInfo.InvariantCulture) : string.Empty;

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
                            .OnClicked(() => SetState(s => s.ViewingBillId = receipt.Id)),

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
                                var res = await _whatsApp.OpenWhatsAppAsync(State.SelectedCustomer?.Phone, summary);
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
                            .OnClicked(() => SetState(s => s.LastReceipt = null))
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
                            .Text(State.ReceiptLookupText)
                            .OnCompleted(() => _ = LookupReceiptAsync())
                            .OnTextChanged((_, e) => SetState(s => s.ReceiptLookupText = e.NewTextValue ?? string.Empty))
                            .HeightRequest(40)
                            .GridColumn(0),
                        new ShinyButton()
                            .Text(State.LookupBusy ? "…" : "Find")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Tonal)
                            .HeightRequest(40)
                            .IsBusy(State.LookupBusy)
                            .Margin(8, 0, 0, 0)
                            .OnClicked(LookupReceiptAsync)
                            .GridColumn(1)
                    ),
                    State.FoundBill is not null
                        ? VStack(6,
                            [
                                Grid("Auto", "*,Auto",
                                    HStack(8,
                                        new PillView()
                                            .Text($"Receipt #{State.FoundBill.Number}")
                                            .Type(PillType.Info)
                                            .FontSize(10)
                                            .VCenter(),
                                        Label($"{State.FoundBill.Customer ?? "Walk-in"} · {UiHelpers.Money(State.FoundBill.Total, currency)} · {State.FoundBill.Lines.Length} line(s)")
                                            .TextColor(BrandTheme.TextSecondary)
                                            .FontSize(11)
                                            .VCenter()
                                    ).GridColumn(0),
                                    new ShinyButton()
                                        .Text("Return All")
                                        .Type(ButtonType.Critical)
                                        .Appearance(ButtonAppearance.Filled)
                                        .HeightRequest(30)
                                        .OnClicked(() => ReturnAllLines(State.FoundBill))
                                        .VCenter()
                                        .GridColumn(1)
                                ),
                                ..State.FoundBill.Lines.Select(line =>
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
                                                .OnClicked(() => AddReturnLine(State.FoundBill, line))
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
                ..(State.Options?.Locations ?? []).Select(loc =>
                    (VisualNode)UiHelpers.Chip(loc.Name, State.LocationId == loc.Id, () =>
                    {
                        if (State.LocationId == loc.Id) return;
                        if (State.Cart.Count > 0)
                        {
                            _ = _toaster?.WarningAsync("Clear or complete the current sale before switching locations.");
                            return;
                        }
                        SetState(s => s.LocationId = loc.Id);
                        NotifyLocationChanged(loc.Id);
                    })),
                State.Cart.Count > 0
                    ? new PillView().Text("Location locked").Type(PillType.Warning).FontSize(9).VCenter()
                    : null,
                State.LastSaleId.HasValue
                    ? new ShinyButton()
                        .Text($"Last Bill #{State.LastSaleId.Value}")
                        .Type(ButtonType.Primary)
                        .Appearance(ButtonAppearance.Tonal)
                        .HeightRequest(32)
                        .OnClicked(() => SetState(s => s.ViewingBillId = s.LastSaleId))
                    : null,
                UiHelpers.Chip(State.BlindReturnMode ? "Blind Return ON (−1)" : "Blind Return", State.BlindReturnMode, () => SetState(s => s.BlindReturnMode = !s.BlindReturnMode)),
                UiHelpers.Chip(State.ShowReturnLookup ? "Hide Return" : "Return / Receipt", State.ShowReturnLookup, () => SetState(s => s.ShowReturnLookup = !s.ShowReturnLookup))
            ])
            .Wrap(FlexWrap.Wrap)
            .ColumnSpacing(6)
            .RowSpacing(6);

        VisualNode RenderStatusBadgesBar() =>
            State.Options is not null
                ? Border(
                    new ShinyFlexLayout([
                        new PillView()
                            .Text(_posPrefs.IsExpressMode ? "Mode: Express" : "Mode: Web Standard")
                            .Type(PillType.Info)
                            .FontSize(10)
                            .VCenter(),
                        State.Options.WorkingDate.HasValue
                            ? new PillView()
                                .Text($"Working Date: {State.Options.WorkingDate.Value:yyyy-MM-dd}")
                                .Type(State.BackdateEnabled ? PillType.Warning : PillType.Info)
                                .FontSize(10)
                                .VCenter()
                            : null,
                        new PillView()
                            .Text($"{State.Options.OpenLocationIds.Length} drawer(s) open")
                            .Type(State.Options.OpenLocationIds.Length > 0 ? PillType.Success : PillType.Warning)
                            .FontSize(10)
                            .VCenter(),
                        State.Options.CanBackdate
                            ? UiHelpers.Chip(State.BackdateEnabled ? "Backdating ON" : "Backdate", State.BackdateEnabled, () => SetState(s =>
                            {
                                var next = !s.BackdateEnabled;
                                s.BackdateEnabled = next;
                                if (next && !s.BackdateDateTime.HasValue)
                                {
                                    var baseDate = s.Options?.WorkingDate ?? DateOnly.FromDateTime(DateTime.Today);
                                    s.BackdateDateTime = baseDate.ToDateTime(TimeOnly.FromDateTime(DateTime.Now));
                                    s.BackdateText = s.BackdateDateTime.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                                }
                            }))
                            : null,
                        State.Options.CanBackdate && State.BackdateEnabled
                            ? ContentView(
                                new AppDatePicker()
                                    .DateTimeValue(State.BackdateDateTime ?? DateTime.Now)
                                    .IncludeTime(true)
                                    .MaxDate(DateOnly.FromDateTime(DateTime.Today))
                                    .Compact()
                                    .OnDateTimeSelected(dt => SetState(s =>
                                    {
                                        s.BackdateDateTime = dt;
                                        s.BackdateText = dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
                                    }))
                            ).WidthRequest(205)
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
                    .Text(State.SearchText)
                    .FocusToken(State.SearchFocusToken)
                    .OnFocused(HandleSearchFocus)
                    .OnUnfocused(() => _ = HandleSearchUnfocusAsync())
                    .OnCompleted(() => _ = HandleBarcodeInputAsync())
                    .OnTextChanged((_, e) =>
                    {
                        var q = e.NewTextValue ?? string.Empty;
                        _query = q;
                        SetState(s =>
                        {
                            s.SearchText = q;
                            if (!string.IsNullOrEmpty(q))
                            {
                                RequestCancellation.CancelSlot(_blurCts);
                                s.SearchFocused = true;
                            }
                        });
                        if (State.LocationId.HasValue)
                        {
                            _ = DebouncedProductSearchAsync(State.LocationId.Value, q);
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
                    .OnClicked(() => SetState(s => s.ShowCameraScanner = true))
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
            State.ShowParkPrompt || State.BlindReturnMode || State.ShowReturnLookup || State.LastReceipt is not null || State.RemovedUndo is not null || State.UnknownBarcode is not null || belowCostLines.Length > 0 || State.Error is not null
                ? VStack(8,
                    State.RemovedUndo is { } undoItem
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
                    State.UnknownBarcode is { } missingCode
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
                                            SetState(s => s.UnknownBarcode = null);
                                            _navState.OpenCatalogNewItem(missingCode);
                                        }),
                                    Button("×", () => SetState(s => s.UnknownBarcode = null))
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
                    State.ShowParkPrompt
                        ? Border(
                            VStack(8,
                                Label("Park Current Cart")
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(13)
                                    .FontAttributes(FontAttributes.Bold),
                                new ShinyTextEntry()
                                    .Placeholder("Optional label or note (e.g. Waiting for wallet transfer)…")
                                    .Text(State.ParkNoteDraft)
                                    .OnTextChanged((_, e) => SetState(s => s.ParkNoteDraft = e.NewTextValue ?? string.Empty))
                                    .HeightRequest(40),
                                HStack(8,
                                    new ShinyButton()
                                        .Text(State.Parking ? "Parking…" : "Confirm Park")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Filled)
                                        .IsBusy(State.Parking)
                                        .HeightRequest(36)
                                        .OnClicked(() => _ = ParkCartAsync(State.ParkNoteDraft)),
                                    new ShinyButton()
                                        .Text("Cancel")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Outlined)
                                        .HeightRequest(36)
                                        .OnClicked(() => SetState(s => s.ShowParkPrompt = false))
                                )
                            )
                            .Padding(12)
                        )
                        .BackgroundColor(BrandTheme.CardElevated)
                        .Stroke(BrandTheme.Primary)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                        : null,
                    State.BlindReturnMode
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
                    State.ShowReturnLookup ? RenderReturnLookupCard() : null,
                    State.LastReceipt is not null ? RenderReceiptCard(State.LastReceipt) : null,
                    State.Error is not null ? UiHelpers.ErrorBanner(State.Error) : null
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
                    // Rich cart line metadata (skipped in Express POS mode)
                    !_posPrefs.IsExpressMode
                        ? Label(
                            string.IsNullOrWhiteSpace(item.Product.Barcode)
                                ? (item.Product.IsNonStocked ? "Service" : $"{item.Product.Available:0.##} {item.Product.Unit} in hand")
                                : (item.Product.IsNonStocked ? $"{item.Product.Barcode} · Service" : $"{item.Product.Barcode} · {item.Product.Available:0.##} {item.Product.Unit} in hand"))
                            .TextColor(overStock ? BrandTheme.DangerSoftFg : BrandTheme.TextMuted)
                            .FontSize(10)
                            .LineBreakMode(LineBreakMode.TailTruncation)
                        : null,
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
            State.Cart.Count == 0
                ? UiHelpers.EmptyState(emptyTitle, emptySubtitle)
                : VStack(6, State.Cart.Select((item, idx) => RenderCartLineCard(item, idx)));

        VisualNode RenderCheckoutSummaryBox() =>
            Border(
                VStack(5,
                    SummaryRow("Subtotal", UiHelpers.Money(subtotal, currency), BrandTheme.TextSecondary),
                    discount > 0 ? SummaryRow("Discount", $"-{UiHelpers.Money(discount, currency)}", BrandTheme.WarningSoftFg) : null,
                    State.RequiresDelivery && deliveryCharge > 0 ? SummaryRow("Delivery", UiHelpers.Money(deliveryCharge, currency), BrandTheme.SkySoftFg) : null,
                    SummaryRow(grandTotal < 0m ? "Refund Total" : "Invoice Total", UiHelpers.Money(grandTotal, currency), BrandTheme.TextPrimary, bold: true, size: 15),
                    State.SelectedCustomer is not null && State.SelectedCustomer.Balance != 0m
                        ? SummaryRow(
                            State.SelectedCustomer.Balance > 0m ? "Previous Due" : "Previous Credit",
                            UiHelpers.Money(State.SelectedCustomer.Balance, currency),
                            State.SelectedCustomer.Balance > 0m ? BrandTheme.WarningSoftFg : BrandTheme.Info)
                        : null,
                    State.SelectedCustomer is not null && State.SelectedCustomer.Balance != 0m
                        ? SummaryRow(
                            "Grand Total",
                            UiHelpers.Money(grandTotal + State.SelectedCustomer.Balance, currency),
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
                        .Placeholder(State.DiscountIsPercent ? "Order Discount (%)" : "Order Discount (৳)")
                        .Text(State.DiscountText)
                        .Keyboard(Keyboard.Numeric)
                        .OnTextChanged((_, e) => SetState(s => s.DiscountText = e.NewTextValue ?? string.Empty))
                        .HeightRequest(40)
                        .GridColumn(0),
                    UiHelpers.Chip("৳", !State.DiscountIsPercent, () => SetState(s => s.DiscountIsPercent = false))
                        .Margin(6, 0, 0, 0)
                        .VCenter()
                        .GridColumn(1),
                    UiHelpers.Chip("%", State.DiscountIsPercent, () => SetState(s => s.DiscountIsPercent = true))
                        .Margin(4, 0, 0, 0)
                        .VCenter()
                        .GridColumn(2)
                ),

                PosPaymentPanel.Render(
                    currency: currency,
                    grandTotal: grandTotal,
                    isSplit: State.IsSplitPayment,
                    onSetSplit: v => SetState(s => s.IsSplitPayment = v),
                    paymentMethod: State.PaymentMethod,
                    onSetPaymentMethod: m => SetState(s => s.PaymentMethod = m),
                    paymentText: State.PaymentText,
                    onSetPaymentText: t => SetState(s => s.PaymentText = t),
                    splitRows: State.SplitRows,
                    onSetSplitRows: rows => SetState(s => s.SplitRows = rows),
                    onlineDeliveryEnabled: State.Options?.OnlineDeliveryEnabled ?? false,
                    requiresDelivery: State.RequiresDelivery,
                    onToggleDelivery: enable => SetState(s =>
                    {
                        s.RequiresDelivery = enable;
                        if (!enable && s.PaymentMethod == PaymentMethod.CashOnDelivery)
                        {
                            s.PaymentMethod = PaymentMethod.Cash;
                        }
                        if (enable && string.IsNullOrWhiteSpace(s.DeliveryChargeText) && (s.Options?.DefaultDeliveryCharge ?? 0m) > 0m)
                        {
                            s.DeliveryChargeText = s.Options!.DefaultDeliveryCharge.ToString("0.##", CultureInfo.InvariantCulture);
                        }
                    }),
                    deliveryChargeText: State.DeliveryChargeText,
                    onSetDeliveryChargeText: t => SetState(s => s.DeliveryChargeText = t),
                    deliveryCourier: State.DeliveryCourier,
                    onSetDeliveryCourier: t => SetState(s => s.DeliveryCourier = t),
                    trackingNumber: State.TrackingNumber,
                    onSetTrackingNumber: t => SetState(s => s.TrackingNumber = t),
                    previousDue: previousDue),

                RenderCheckoutSummaryBox(),

                new ShinyTextEntry()
                    .Placeholder("Sale notes (optional, saved on receipt)…")
                    .Text(State.SaleNotes)
                    .OnTextChanged((_, e) => SetState(s => s.SaleNotes = e.NewTextValue ?? string.Empty))
                    .HeightRequest(40)
            );

        VisualNode RenderCatalogPane(Thickness padding)
        {
            if (State.ShowParked)
            {
                return Grid("*", "*",
                    PosParkedDraftsSheet.Render(
                        State.Options?.Drafts ?? [],
                        currency,
                        State.DraftBusy,
                        onClose: () => SetState(s => s.ShowParked = false),
                        onResume: row => _ = ResumeDraftAsync(row),
                        onDiscard: row => _ = DiscardDraftAsync(row),
                        metadata: State.DraftMeta)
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
                (State.Searching && State.Products.Count == 0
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
                        .ItemsSource(State.Products)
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
            if (State.SelectedCustomer is not null)
            {
                var bal = State.SelectedCustomer.Balance;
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
                                Label(State.SelectedCustomer.Name)
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(13)
                                    .FontAttributes(FontAttributes.Bold),
                                Label(State.SelectedCustomer.Phone ?? State.SelectedCustomer.Address ?? "No phone")
                                    .TextColor(BrandTheme.TextMuted)
                                    .FontSize(11)
                            )
                            .GridColumn(0),
                            Label("Remove")
                                .TextColor(BrandTheme.Danger)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .OnTapped(() => SetState(s => s.SelectedCustomer = null))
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

            if (!State.ShowCustomerPicker)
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
                .OnTapped(() => SetState(s => s.ShowCustomerPicker = true));
            }

            return VStack(6,
                Grid("Auto", "*,Auto,Auto",
                    new ShinyTextEntry()
                        .Placeholder("Customer name or phone…")
                        .Text(_customerQuery)
                        .FocusToken(State.CustomerFocusToken)
                        .OnTextChanged((_, e) =>
                        {
                            _customerQuery = e.NewTextValue ?? string.Empty;
                            _ = DebouncedCustomerSearchAsync(_customerQuery);
                        })
                        .HeightRequest(38)
                        .GridColumn(0),
                    new ShinyButton()
                        .Text(State.ShowNewCustomer ? "Cancel" : "+ New")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Tonal)
                        .HeightRequest(38)
                        .Margin(6, 0, 0, 0)
                        .OnClicked(() => SetState(s => s.ShowNewCustomer = !s.ShowNewCustomer))
                        .GridColumn(1),
                    Button("Done", () => SetState(s =>
                    {
                        s.ShowCustomerPicker = false;
                        s.ShowNewCustomer = false;
                        s.CustomerResults = [];
                    }))
                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                    .TextColor(BrandTheme.TextSecondary)
                    .FontSize(11)
                    .CornerRadius(8)
                    .HeightRequest(38)
                    .Margin(6, 0, 0, 0)
                    .GridColumn(2)
                ),

                State.ShowNewCustomer
                    ? Border(
                        VStack(7,
                            Label("Quick-Create Customer")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(12)
                                .FontAttributes(FontAttributes.Bold),
                            new ShinyTextEntry()
                                .Placeholder("Full Name *")
                                .Text(State.NewCustName)
                                .OnTextChanged((_, e) => SetState(s => s.NewCustName = e.NewTextValue ?? string.Empty))
                                .HeightRequest(40),
                            new ShinyTextEntry()
                                .Placeholder("Phone (optional)")
                                .Text(State.NewCustPhone)
                                .OnTextChanged((_, e) => SetState(s => s.NewCustPhone = e.NewTextValue ?? string.Empty))
                                .HeightRequest(40),
                            new ShinyTextEntry()
                                .Placeholder("Address (optional)")
                                .Text(State.NewCustAddress)
                                .OnTextChanged((_, e) => SetState(s => s.NewCustAddress = e.NewTextValue ?? string.Empty))
                                .HeightRequest(40),
                            State.Options?.CanSetOpeningBalance == true
                                ? new ShinyTextEntry()
                                    .Placeholder("Opening Balance (optional, 0 for none)")
                                    .Text(State.NewCustOpeningBalance)
                                    .OnTextChanged((_, e) => SetState(s => s.NewCustOpeningBalance = e.NewTextValue ?? string.Empty))
                                    .HeightRequest(40)
                                : null,
                            new ShinyButton()
                                .Text(State.CreatingCustomer ? "Saving…" : "Create & Select")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(State.CreatingCustomer)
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

                !State.ShowNewCustomer && State.CustomerResults.Count > 0
                    ? VStack(4,
                        State.CustomerResults.Take(4).Select(c =>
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
                                _customerQuery = string.Empty;
                                SetState(s =>
                                {
                                    s.SelectedCustomer = c;
                                    s.CustomerResults = [];
                                    s.ShowCustomerPicker = false;
                                });
                            }))
                    )
                    : null
            );
        }

        Border RenderCartPane()
        {
            if (State.ShowCheckout)
            {
                return UiHelpers.Card(
                    Grid("Auto,*,Auto", "*",
                        Grid("Auto", "Auto,*",
                            new ShinyButton()
                                .Text($"← Cart ({State.Cart.Count})")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Tonal)
                                .HeightRequest(34)
                                .FontSize(11)
                                .OnClicked(() => SetState(s => s.ShowCheckout = false))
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
                                .Text(State.CheckingOut
                                    ? "Completing…"
                                    : grandTotal < 0m
                                        ? $"Complete Return · {UiHelpers.Money(Math.Abs(grandTotal), currency)}"
                                        : $"Complete Sale · {UiHelpers.Money(grandTotal, currency)}")
                                .Type(grandTotal < 0m ? ButtonType.Critical : ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(State.CheckingOut)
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
                : State.RequiresDelivery && deliveryCharge > 0m
                    ? $"Sub {UiHelpers.Money(subtotal, currency)} · Del +{UiHelpers.Money(deliveryCharge, currency)}"
                    : $"Subtotal {UiHelpers.Money(subtotal, currency)}";

            return UiHelpers.Card(
                Grid("Auto,*,Auto", "*",
                    // Header + Park / Parked / Clear + Compact Customer strip
                    VStack(8,
                        Grid("Auto", "*,Auto",
                            HStack(6,
                                Label($"Cart ({State.Cart.Count})")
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
                                State.OriginalSaleId.HasValue
                                    ? new PillView().Text("Return").Type(PillType.Warning).FontSize(9).VCenter()
                                    : null
                            )
                            .GridColumn(0),

                            HStack(6,
                                new ShinyButton()
                                    .Text(State.Parking ? "…" : "Park")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(30)
                                    .IsBusy(State.Parking)
                                    .IsEnabled(State.Cart.Count > 0)
                                    .OnClicked(OpenParkPrompt),

                                new BadgeView(
                                [
                                    new ShinyButton()
                                        .Text("Parked")
                                        .Type(State.ShowParked ? ButtonType.Primary : ButtonType.Secondary)
                                        .Appearance(State.ShowParked ? ButtonAppearance.Filled : ButtonAppearance.Outlined)
                                        .HeightRequest(30)
                                        .OnClicked(ToggleParked)
                                ])
                                .Text(parkedBadgeText)
                                .MaxCount(99)
                                .BadgeColor(BrandTheme.Warning)
                                .Position(BadgePosition.TopRight),

                                State.Cart.Count > 0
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

                        State.ActiveDraftRequestId.HasValue
                            ? HStack(6,
                                new PillView()
                                    .Text($"Editing Draft · Rev {State.DraftRevision}")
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

                        !State.IsSplitPayment
                            ? new ShinyFlexLayout([
                                ..new (string Label, PaymentMethod Method)[]
                                {
                                    ("Cash", PaymentMethod.Cash),
                                    ("Card", PaymentMethod.Card),
                                    ("Wallet", PaymentMethod.MobileWallet),
                                    ("Bank", PaymentMethod.BankTransfer),
                                    ("COD", PaymentMethod.CashOnDelivery)
                                }.Select(m =>
                                    UiHelpers.Chip(m.Label, State.PaymentMethod == m.Method, () => SetState(s => s.PaymentMethod = m.Method)))
                            ])
                            .Wrap(FlexWrap.Wrap)
                            .ColumnSpacing(6)
                            .RowSpacing(6)
                            : Border(
                                Label($"Split · {State.SplitRows.Count} tenders · Paid {UiHelpers.Money(State.SplitRows.Sum(r => PosPaymentPanel.ParseAmount(r.AmountText)), currency)}")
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
                                Label(State.SelectedCustomer is not null && State.SelectedCustomer.Balance != 0m
                                    ? $"{subSummary} · Bal {UiHelpers.Money(grandTotal + State.SelectedCustomer.Balance, currency)}"
                                    : subSummary)
                                    .TextColor(BrandTheme.TextMuted)
                                    .FontSize(11)
                                    .LineBreakMode(LineBreakMode.TailTruncation)
                            )
                            .VCenter()
                            .GridColumn(0),

                            new ShinyButton()
                                .Text(State.IsSplitPayment ? "Edit Split ▸" : "Pay & Discount ▸")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Tonal)
                                .HeightRequest(34)
                                .FontSize(11)
                                .OnClicked(() => SetState(s => s.ShowCheckout = true))
                                .VCenter()
                                .GridColumn(1)
                        ),

                        new ShinyButton()
                            .Text(State.CheckingOut
                                ? "Completing…"
                                : grandTotal < 0m
                                    ? $"Complete Return · {UiHelpers.Money(Math.Abs(grandTotal), currency)}"
                                    : $"Complete Sale · {UiHelpers.Money(grandTotal, currency)}")
                            .Type(grandTotal < 0m ? ButtonType.Critical : ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .IsBusy(State.CheckingOut)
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
            var showSearchResults = State.SearchFocused
                && (State.Searching || State.Products.Count > 0 || !string.IsNullOrWhiteSpace(_query));

            VisualNode leftPane = State.ShowParked
                ? Grid("*", "*",
                    PosParkedDraftsSheet.Render(
                        State.Options?.Drafts ?? [],
                        currency,
                        State.DraftBusy,
                        onClose: () => SetState(s => s.ShowParked = false),
                        onResume: row => _ = ResumeDraftAsync(row),
                        onDiscard: row => _ = DiscardDraftAsync(row),
                        metadata: State.DraftMeta)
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
                                            Label($"Sale Items ({State.Cart.Count})")
                                                .TextColor(BrandTheme.TextPrimary)
                                                .FontSize(15)
                                                .FontAttributes(FontAttributes.Bold)
                                                .VCenter(),
                                            State.Cart.Count > 0
                                                ? new PillView()
                                                    .Text($"{totalUnits:0.##} qty")
                                                    .Type(PillType.Info)
                                                    .FontSize(10)
                                                    .VCenter()
                                                : null,
                                            State.OriginalSaleId.HasValue
                                                ? new PillView()
                                                    .Text("Return")
                                                    .Type(PillType.Warning)
                                                    .FontSize(9)
                                                    .VCenter()
                                                : null
                                        )
                                        .GridColumn(0),
                                        State.Cart.Count > 0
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
                                    .OnTapped(() => SetState(s => s.SearchFocused = false)),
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
                                                    .Text(State.Searching ? "Searching…" : $"{State.Products.Count} found")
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
                                                Button("×", () => SetState(s => s.SearchFocused = false))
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
                                                .ItemsSource(State.Products)
                                                .ColumnCount(1)
                                                .ItemSpacing(6)
                                                .CellPadding(new Thickness(12, 0, 12, 12))
                                                .EmptyText(State.Searching ? "Searching catalog…" : "No matching products.")
                                                .RenderItem(BuildProductCard, renderKey: $"std-modal:{currency}:{_tier}")
                                                .OnItemSelected(p =>
                                                {
                                                    _essentials.HapticClick();
                                                    AddToCart(p);
                                                })
                                        )
                                        .HeightRequest(State.Products.Count == 0 ? 72 : Math.Min(320, Math.Max(120, State.Products.Count * 86)))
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
                                State.OriginalSaleId.HasValue
                                    ? new PillView().Text("Return").Type(PillType.Warning).FontSize(9).VCenter()
                                    : null
                            )
                            .GridColumn(0),

                            HStack(6,
                                new ShinyButton()
                                    .Text(State.Parking ? "…" : "Park")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(30)
                                    .IsBusy(State.Parking)
                                    .IsEnabled(State.Cart.Count > 0)
                                    .OnClicked(OpenParkPrompt),

                                new ShinyButton()
                                    .Text(parkedCount > 0 ? $"Parked ({parkedCount})" : "Parked")
                                    .Type(State.ShowParked ? ButtonType.Primary : ButtonType.Secondary)
                                    .Appearance(State.ShowParked ? ButtonAppearance.Filled : ButtonAppearance.Outlined)
                                    .HeightRequest(30)
                                    .OnClicked(ToggleParked),

                                State.Cart.Count > 0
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
                        State.ActiveDraftRequestId.HasValue
                            ? HStack(6,
                                new PillView()
                                    .Text($"Editing Draft · Rev {State.DraftRevision}")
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
                            .Text(State.CheckingOut
                                ? "Completing…"
                                : grandTotal < 0m
                                    ? $"Complete Return · {UiHelpers.Money(Math.Abs(grandTotal), currency)}"
                                    : $"Complete Sale · {UiHelpers.Money(grandTotal, currency)}")
                            .Type(grandTotal < 0m ? ButtonType.Critical : ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .IsBusy(State.CheckingOut)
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

        if (State.ViewingBillId.HasValue)
        {
            return Grid("*", "*",
                new SaleBillPanel()
                    .SaleId(State.ViewingBillId.Value)
                    .Tier(_tier)
                    .OnClose(() => SetState(s => s.ViewingBillId = null))
                    .OnVoided(_ =>
                    {
                        SetState(s => s.LastReceipt = null);
                        RefreshProducts();
                    })
            )
            .Padding(_tier == LayoutTier.Phone ? 14 : 20)
            .WithKey($"pos:bill:{State.ViewingBillId.Value}");
        }

        VisualNode WrapWithScanner(VisualNode content) =>
            Grid("*", "*",
                content,
                State.ShowCameraScanner
                    ? new BarcodeScannerModal()
                        .Title("Scan Product or Receipt Barcode")
                        .ContinuousDefault(true)
                        .OnScanned(code => _ = HandleBarcodeInputAsync(code))
                        .OnClose(() => SetState(s => s.ShowCameraScanner = false))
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
                            .TextColor(State.PhonePane == "catalog" ? BrandTheme.OnPrimary : BrandTheme.TextSecondary)
                            .FontSize(12)
                            .FontAttributes(State.PhonePane == "catalog" ? FontAttributes.Bold : FontAttributes.None)
                            .Padding(12, 8)
                            .HCenter()
                    )
                    .BackgroundColor(State.PhonePane == "catalog" ? BrandTheme.Primary : Colors.Transparent)
                    .StrokeThickness(0)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                    .OnTapped(() => SetState(s => s.PhonePane = "catalog"))
                    .GridColumn(0),

                    new BadgeView(
                    [
                        Border(
                            Label("Cart")
                                .TextColor(State.PhonePane == "cart" ? BrandTheme.OnPrimary : BrandTheme.TextSecondary)
                                .FontSize(12)
                                .FontAttributes(State.PhonePane == "cart" ? FontAttributes.Bold : FontAttributes.None)
                                .Padding(12, 8)
                                .HCenter()
                        )
                        .BackgroundColor(State.PhonePane == "cart" ? BrandTheme.Primary : Colors.Transparent)
                        .StrokeThickness(0)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                        .OnTapped(() => SetState(s => s.PhonePane = "cart"))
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

            (State.PhonePane == "cart" && !State.ShowParked
                ? RenderCartPane().Margin(14, 4, 14, 14)
                : RenderCatalogPane(new Thickness(14, 4, 14, 14)))
                .GridRow(1),

            State.Cart.Count > 0 && State.PhonePane == "catalog" && !State.ShowParked
                ? Border(
                    Grid("Auto", "*,Auto",
                        VStack(1,
                            Label($"{State.Cart.Count} items · {totalUnits:0.##} qty")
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
                            .OnClicked(() => SetState(s => s.PhonePane = "cart"))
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
