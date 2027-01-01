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

public sealed partial class ReceivingView : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] IReceivingClient _receivingClient;
    [Inject] ICatalogClient _catalogClient;
    [Inject] AppNavigationState _navState;
    [Inject] LocalDraftStore _draftStore;
    [Inject] AppDataCache _cache;
    [Inject] DeviceEssentials _essentials;
    [Inject] NativePrintService _printer;
    [Inject] SoundFeedbackService _sound;
    [Inject] IDialogService? _dialogs;
    [Inject] IToaster? _toaster;

    private const string DraftKey = "receiving-draft";

    private sealed record PurchaseLine(Guid Key, ItemRow Product, string QuantityText, string CostText, bool IsReturn = false, string NewSellingPriceText = "");

    private sealed record PostedLabelBatch(string Number, IReadOnlyList<(int ProductId, decimal Qty, decimal? Price)> Lines);

    private sealed record ReceivingPaymentRow(Guid Key, PaymentMethod Method, string AmountText);

    private LayoutTier _tier = LayoutTier.Desktop;

    public ReceivingView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    private static decimal ParseDecimal(string? text) =>
        decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var val) && val >= 0m ? val : 0m;

    public override VisualNode Render()
    {
        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var canViewCost = _session.CurrentSession?.HasPermission("ViewCostPrice") == true;
        var pad = _tier == LayoutTier.Phone ? 12 : 18;
        var sidebarWidth = _tier == LayoutTier.Tablet ? 330 : 360;

        var (mode, setMode) = UseState("receive"); // "receive" | "receipts"
        var (entryType, setEntryType) = UseState("purchase"); // "purchase" | "return"
        var (options, setOptions) = UseState<ReceivingOptions?>(null);
        var (categories, setCategories) = UseState<IReadOnlyList<Lookup>>([]);

        var (supplierId, setSupplierId) = UseState<int?>(null);
        var (showNewSupplier, setShowNewSupplier) = UseState(false);
        var (newSupName, setNewSupName) = UseState(string.Empty);
        var (newSupPhone, setNewSupPhone) = UseState(string.Empty);
        var (newSupDueText, setNewSupDueText) = UseState(string.Empty);
        var (creatingSupplier, setCreatingSupplier) = UseState(false);

        // Inline + New Product
        var (showNewProduct, setShowNewProduct) = UseState(false);
        var (newProdName, setNewProdName) = UseState(string.Empty);
        var (newProdBarcode, setNewProdBarcode) = UseState(string.Empty);
        var (newProdUnit, setNewProdUnit) = UseState("piece");
        var (newProdPrice, setNewProdPrice) = UseState(string.Empty);
        var (newProdCost, setNewProdCost) = UseState(string.Empty);
        var (newProdReorder, setNewProdReorder) = UseState(string.Empty);
        var (newProdFraction, setNewProdFraction) = UseState(false);
        var (newProdDescription, setNewProdDescription) = UseState(string.Empty);
        var (newProdCategoryId, setNewProdCategoryId) = UseState<int?>(null);
        var (creatingProduct, setCreatingProduct) = UseState(false);

        var (locationId, setLocationId) = UseState<int?>(null);
        var (invoice, setInvoice) = UseState(string.Empty);
        var (allowDuplicateInvoice, setAllowDuplicateInvoice) = UseState(false);
        var (notes, setNotes) = UseState(string.Empty);
        var (lines, setLines) = UseState<List<PurchaseLine>>([]);

        var (extraCostText, setExtraCostText) = UseState(string.Empty);
        var (landedStrategy, setLandedStrategy) = UseState(LandedCostStrategy.ByValue);
        var (landedExpanded, setLandedExpanded) = UseState(false);

        // Split payments
        var (paymentRows, setPaymentRows) = UseState<List<ReceivingPaymentRow>>([]);

        var (searchResults, setSearchResults) = UseState<IReadOnlyList<ItemRow>>([]);
        var (searching, setSearching) = UseState(false);
        var (searchQuery, setSearchQuery) = UseState(string.Empty);
        var (draftRestored, setDraftRestored) = UseState(false);
        var (prefillBanner, setPrefillBanner) = UseState<string?>(null);
        var (requestId, setRequestId) = UseState(Guid.NewGuid());
        var (submitting, setSubmitting) = UseState(false);
        var (showCameraScanner, setShowCameraScanner) = UseState(false);
        var (lastPostedLabels, setLastPostedLabels) = UseState<PostedLabelBatch?>(null);
        var (error, setError) = UseState<string?>(null);

        var (recentReceipts, setRecentReceipts) = UseState<IReadOnlyList<ReceiptRow>>([]);
        var (receiptSearch, setReceiptSearch) = UseState(string.Empty);
        var (loadingReceipts, setLoadingReceipts) = UseState(false);
        var (selectedReceiptId, setSelectedReceiptId) = UseState<int?>(null);

        // Admin backdating & working date
        var (backdateEnabled, setBackdateEnabled) = UseState(false);
        var (workingDateText, setWorkingDateText) = UseState(string.Empty);

        // Inline + New Location
        var (showNewLocation, setShowNewLocation) = UseState(false);
        var (newLocName, setNewLocName) = UseState(string.Empty);
        var (creatingLocation, setCreatingLocation) = UseState(false);

        var queryRef = UseRef(string.Empty);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);
        var receiptsCtsRef = UseRef<CancellationTokenSource?>(null);
        var (searchFocused, setSearchFocused) = UseState(false);
        var blurCtsRef = UseRef<CancellationTokenSource?>(null);
        var isReturnMode = entryType == "return";

        void HandleSearchFocus()
        {
            RequestCancellation.CancelSlot(blurCtsRef);
            setSearchFocused(true);
        }

        async Task HandleSearchUnfocusAsync()
        {
            var cts = RequestCancellation.Replace(blurCtsRef, out var token);
            var completed = await RequestCancellation.DelayAsync(180, token);
            RequestCancellation.ReleaseOwned(blurCtsRef, cts);
            if (completed && !token.IsCancellationRequested)
            {
                setSearchFocused(false);
            }
        }

        var mountedRef = UseRef(true);
        async Task LoadRecentReceiptsAsync()
        {
            var cts = RequestCancellation.Replace(receiptsCtsRef, out var ct);
            setLoadingReceipts(true);
            setError(null);
            var res = await _receivingClient.ReceiptsAsync(ct).ToResultAsync(ct);
            RequestCancellation.ReleaseOwned(receiptsCtsRef, cts);
            if (!mountedRef.Current || ct.IsCancellationRequested) return;
            if (res.IsFailure)
            {
                if (!res.IsCanceled())
                {
                    setLoadingReceipts(false);
                    setError($"Unable to load recent receipts. {res.UserMessage()}");
                }
                return;
            }
            setLoadingReceipts(false);
            if (res.TryGetOk(out var receipts) && receipts is not null)
            {
                setRecentReceipts(receipts);
            }
        }

        async Task LoadOptionsAsync()
        {
            var optsTask = _receivingClient.OptionsAsync().ToResultAsync();
            var catsTask = _catalogClient.GetCategoriesAsync(CancellationToken.None).ToResultAsync();
            await Task.WhenAll(optsTask, catsTask);
            if (!mountedRef.Current) return;

            var optsRes = await optsTask;
            if (optsRes.IsFailure)
            {
                if (!optsRes.IsCanceled()) setError($"Unable to load receiving options. {optsRes.UserMessage()}");
                return;
            }
            var catsRes = await catsTask;
            if (catsRes.IsFailure)
            {
                if (!catsRes.IsCanceled()) setError($"Unable to load receiving options. {catsRes.UserMessage()}");
                return;
            }

            if (!optsRes.TryGetOk(out var opts) || opts is null) return;
            if (!catsRes.TryGetOk(out var cats) || cats is null) return;
            setOptions(opts);
            setCategories(cats);
            if (!locationId.HasValue && opts.Locations.Count > 0)
            {
                setLocationId(opts.Locations[0].Id);
            }
            if (!supplierId.HasValue && opts.Suppliers.Count > 0)
            {
                setSupplierId(opts.Suppliers[0].Id);
            }
            if (!newProdCategoryId.HasValue && cats.Count > 0)
            {
                setNewProdCategoryId(cats[0].Id);
            }
            if (string.IsNullOrWhiteSpace(workingDateText) && opts.WorkingDate.HasValue)
            {
                setWorkingDateText(opts.WorkingDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            }
        }

        async Task SearchProductsAsync(string q, CancellationToken ct, bool receivableOnly)
        {
            setSearching(true);
            var res = await _receivingClient.SearchAsync(q.Trim(), ct, locationId: null, receivableOnly: receivableOnly).ToResultAsync(ct);
            if (!mountedRef.Current || ct.IsCancellationRequested) return;
            if (res.IsFailure)
            {
                if (!res.IsCanceled())
                {
                    setSearching(false);
                    setError(res.UserMessage());
                }
                return;
            }
            setSearching(false);
            if (res.TryGetOk(out var results) && results is not null)
            {
                setSearchResults(results);
            }
        }

        async Task DebouncedSearchAsync(string q, bool immediate = false, bool? receivableOverride = null)
        {
            var cts = RequestCancellation.Replace(searchCtsRef, out var ct);
            _ = await ResultTaskExtensions.TryAsync(async () =>
            {
                if (!immediate && !await RequestCancellation.DelayAsync(220, ct)) return;
                await SearchProductsAsync(q, ct, receivableOverride ?? !isReturnMode);
            }, ct);
            RequestCancellation.ReleaseOwned(searchCtsRef, cts);
        }

        void ApplyEditorState(ReceivingEditorState state, string? bannerText, bool isRestoredDraft)
        {
            setRequestId(state.RequestId != Guid.Empty ? state.RequestId : Guid.NewGuid());
            if (state.SupplierId > 0) setSupplierId(state.SupplierId);
            if (state.LocationId > 0) setLocationId(state.LocationId);
            setInvoice(state.Invoice ?? string.Empty);
            setAllowDuplicateInvoice(state.AllowDuplicateInvoice);
            setNotes(state.Notes ?? string.Empty);
            setLines(state.Lines.Select(l => new PurchaseLine(
                Guid.NewGuid(),
                l.Product,
                Math.Abs(l.Quantity).ToString("0.##", CultureInfo.InvariantCulture),
                l.Cost.ToString("0.##", CultureInfo.InvariantCulture),
                IsReturn: l.Quantity < 0m)).ToList());
            if (state.Payments.Length > 0)
            {
                setPaymentRows(state.Payments.Select(p => new ReceivingPaymentRow(
                    Guid.NewGuid(),
                    p.Method,
                    p.Amount > 0m ? p.Amount.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty)).ToList());
            }
            setDraftRestored(isRestoredDraft);
            setPrefillBanner(bannerText);
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            _ = LoadOptionsAsync();
            _ = DebouncedSearchAsync(string.Empty, immediate: true, receivableOverride: true);

            var prefill = _navState.ConsumeReceivingPrefill();
            if (prefill is not null)
            {
                ApplyEditorState(prefill, $"Prefilled {prefill.Lines.Length} suggested line(s) from Order Intelligence.", false);
            }
            else
            {
                var saved = _draftStore.Load<ReceivingEditorState>(DraftKey);
                if (saved is not null && (saved.Lines.Length > 0 || !string.IsNullOrWhiteSpace(saved.Invoice) || !string.IsNullOrWhiteSpace(saved.Notes)))
                {
                    ApplyEditorState(saved, null, true);
                }
            }

            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(searchCtsRef);
                RequestCancellation.CancelSlot(receiptsCtsRef);
                RequestCancellation.CancelSlot(blurCtsRef);
            };
        }, []);

        UseEffect(() =>
        {
            if (_navState.ConsumeReceivingPrefill() is { } incoming)
            {
                ApplyEditorState(incoming, $"Prefilled {incoming.Lines.Length} suggested line(s) from Order Intelligence.", false);
            }
        });

        UseEffect(() =>
        {
            if (mode == "receipts")
            {
                _ = LoadRecentReceiptsAsync();
            }
        }, [mode]);

        void PersistDraft(
            int? supId,
            int? locId,
            string inv,
            bool allowDup,
            string nts,
            List<PurchaseLine> curLines,
            List<ReceivingPaymentRow> curPayments)
        {
            if (curLines.Count == 0 && string.IsNullOrWhiteSpace(inv) && string.IsNullOrWhiteSpace(nts))
            {
                _draftStore.Delete(DraftKey);
                return;
            }
            var payments = curPayments
                .Select(r => new PaymentInput(r.Method, ParseDecimal(r.AmountText)))
                .Where(p => p.Amount > 0m)
                .ToArray();

            var state = new ReceivingEditorState(
                RequestId: requestId,
                SupplierId: supId ?? 0,
                LocationId: locId ?? 0,
                WorkingDate: options?.WorkingDate,
                Invoice: string.IsNullOrWhiteSpace(inv) ? null : inv,
                AllowDuplicateInvoice: allowDup,
                Notes: string.IsNullOrWhiteSpace(nts) ? null : nts,
                Payments: payments,
                Lines: curLines.Select(l =>
                {
                    var absQ = ParseDecimal(l.QuantityText);
                    var signedQ = l.IsReturn ? -absQ : absQ;
                    var c = ParseDecimal(l.CostText);
                    return new ReceivingEditorLine(l.Product, signedQ, c, absQ > 0m, c >= 0m);
                }).ToArray());
            _draftStore.ScheduleSave(DraftKey, state);
        }

        void ClearDraftAndReset()
        {
            _draftStore.Delete(DraftKey);
            setDraftRestored(false);
            setPrefillBanner(null);
            setRequestId(Guid.NewGuid());
            setInvoice(string.Empty);
            setAllowDuplicateInvoice(false);
            setNotes(string.Empty);
            setLines([]);
            setExtraCostText(string.Empty);
            setPaymentRows([]);
            setError(null);
        }

        void AddLine(ItemRow item)
        {
            setError(null);
            var isRet = entryType == "return";
            var next = new List<PurchaseLine>(lines);
            var idx = next.FindIndex(l => l.Product.Id == item.Id && l.IsReturn == isRet);
            if (idx >= 0)
            {
                var q = ParseDecimal(next[idx].QuantityText) + 1m;
                next[idx] = next[idx] with { QuantityText = q.ToString("0.##", CultureInfo.InvariantCulture) };
            }
            else
            {
                var initialCost = item.Cost ?? 0m;
                next.Add(new PurchaseLine(
                    Guid.NewGuid(),
                    item,
                    "1",
                    initialCost.ToString("0.##", CultureInfo.InvariantCulture),
                    IsReturn: isRet));
            }
            setLines(next);
            PersistDraft(supplierId, locationId, invoice, allowDuplicateInvoice, notes, next, paymentRows);
            _essentials.HapticClick();
        }

        void UpdateLine(Guid key, string? qtyText = null, string? costText = null, bool? isReturn = null, string? newSellingPriceText = null)
        {
            var next = lines.Select(l => l.Key == key
                ? l with
                {
                    QuantityText = qtyText ?? l.QuantityText,
                    CostText = costText ?? l.CostText,
                    IsReturn = isReturn ?? l.IsReturn,
                    NewSellingPriceText = newSellingPriceText ?? l.NewSellingPriceText
                }
                : l).ToList();
            setLines(next);
            PersistDraft(supplierId, locationId, invoice, allowDuplicateInvoice, notes, next, paymentRows);
        }

        void StepLineQty(Guid key, decimal delta)
        {
            var next = new List<PurchaseLine>(lines);
            var idx = next.FindIndex(l => l.Key == key);
            if (idx < 0) return;
            var updated = ParseDecimal(next[idx].QuantityText) + delta;
            if (updated <= 0m) next.RemoveAt(idx);
            else next[idx] = next[idx] with { QuantityText = updated.ToString("0.##", CultureInfo.InvariantCulture) };
            setLines(next);
            PersistDraft(supplierId, locationId, invoice, allowDuplicateInvoice, notes, next, paymentRows);
        }

        void RemoveLine(Guid key)
        {
            var next = lines.Where(l => l.Key != key).ToList();
            setLines(next);
            PersistDraft(supplierId, locationId, invoice, allowDuplicateInvoice, notes, next, paymentRows);
        }

        async Task CreateSupplierAsync()
        {
            var name = newSupName.Trim();
            if (string.IsNullOrWhiteSpace(name) || creatingSupplier)
            {
                setError("Enter a supplier name.");
                return;
            }
            setCreatingSupplier(true); setError(null);
            var phone = string.IsNullOrWhiteSpace(newSupPhone) ? null : newSupPhone.Trim();
            var opening = decimal.TryParse(newSupDueText?.Trim(), NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsedDue)
                ? parsedDue
                : 0m;
            var res = await _receivingClient.AddSupplierAsync(new SupplierInput(name, phone, opening)).ToResultAsync();
            if (!mountedRef.Current) return;
            if (res.IsFailure)
            {
                setCreatingSupplier(false);
                if (!res.IsCanceled()) setError($"Unable to add supplier. {res.UserMessage()}");
                return;
            }
            CacheInvalidator.InvalidateParties(_cache);
            await LoadOptionsAsync();
            if (!mountedRef.Current) return;
            setCreatingSupplier(false);
            _essentials.HapticClick();
            if (res.TryGetOk(out var newSupId)) setSupplierId(newSupId);
            setShowNewSupplier(false);
            setNewSupName(string.Empty);
            setNewSupPhone(string.Empty);
            setNewSupDueText(string.Empty);
            if (_toaster is not null) await _toaster.SuccessAsync($"Supplier '{name}' added");
        }

        async Task CreateLocationInlineAsync()
        {
            var name = newLocName.Trim();
            if (string.IsNullOrWhiteSpace(name) || creatingLocation)
            {
                setError("Enter a location name.");
                return;
            }
            setCreatingLocation(true); setError(null);
            var res = await _receivingClient.AddLocationAsync(new LocationInput(name)).ToResultAsync();
            if (!mountedRef.Current) return;
            if (res.IsFailure)
            {
                setCreatingLocation(false);
                if (!res.IsCanceled()) setError($"Unable to add location. {res.UserMessage()}");
                return;
            }
            CacheInvalidator.InvalidateStock(_cache);
            await LoadOptionsAsync();
            if (!mountedRef.Current) return;
            setCreatingLocation(false);
            _essentials.HapticClick();
            if (res.TryGetOk(out var newLocId)) setLocationId(newLocId);
            setShowNewLocation(false);
            setNewLocName(string.Empty);
            if (_toaster is not null) await _toaster.SuccessAsync($"Location '{name}' added");
        }

        async Task CreateProductInlineAsync()
        {
            if (creatingProduct) return;
            var name = newProdName.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                setError("Enter a product name.");
                return;
            }
            var catId = newProdCategoryId ?? categories.FirstOrDefault()?.Id ?? 0;
            var supId = supplierId ?? options?.Suppliers.FirstOrDefault()?.Id ?? 0;
            if (catId <= 0 || supId <= 0)
            {
                setError("Choose a category and supplier for the new product.");
                return;
            }
            setCreatingProduct(true); setError(null);
            var barcode = string.IsNullOrWhiteSpace(newProdBarcode) ? null : newProdBarcode.Trim();
            var reorder = int.TryParse(newProdReorder?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rl) && rl >= 0 ? rl : 0;
            var res = await _receivingClient.SaveProductAsync(new ProductInput
            {
                Name = name,
                Barcode = barcode,
                GenerateBarcodeWhenEmpty = barcode is null,
                Unit = string.IsNullOrWhiteSpace(newProdUnit) ? "piece" : newProdUnit.Trim(),
                SellingPrice = ParseDecimal(newProdPrice),
                CostPrice = ParseDecimal(newProdCost),
                ReorderLevel = reorder,
                AllowFractionUnit = newProdFraction,
                Description = string.IsNullOrWhiteSpace(newProdDescription) ? null : newProdDescription.Trim(),
                CategoryId = catId,
                SupplierId = supId
            }).ToResultAsync();
            if (!mountedRef.Current) return;
            setCreatingProduct(false);
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError($"Unable to create product. {res.UserMessage()}");
                return;
            }
            CacheInvalidator.InvalidateStock(_cache);
            _essentials.HapticClick();
            setShowNewProduct(false);
            setNewProdName(string.Empty);
            setNewProdBarcode(string.Empty);
            setNewProdUnit("piece");
            setNewProdPrice(string.Empty);
            setNewProdCost(string.Empty);
            setNewProdReorder(string.Empty);
            setNewProdFraction(false);
            setNewProdDescription(string.Empty);
            if (res.TryGetOk(out var createdProd) && createdProd is not null)
            {
                AddLine(createdProd);
                if (_toaster is not null) await _toaster.SuccessAsync($"Added '{createdProd.Name}' to receipt");
            }
        }

        var extraCost = ParseDecimal(extraCostText);
        var (allocation, allocMap, baseTotal, grandTotal) = UseMemo(() =>
        {
            var purchaseInputs = lines
                .Where(l => !l.IsReturn)
                .Select(l => new LandedCostLineInput(l.Key, ParseDecimal(l.QuantityText), ParseDecimal(l.CostText)))
                .ToList();
            var alloc = LandedCostAllocator.Allocate(purchaseInputs, extraCost, landedStrategy);
            var map = alloc.Lines.ToDictionary(a => a.Key);

            decimal bTotal = 0m;
            decimal gTotal = 0m;
            foreach (var l in lines)
            {
                var qty = ParseDecimal(l.QuantityText);
                var cost = ParseDecimal(l.CostText);
                var lineVal = decimal.Round(qty * cost, 2, MidpointRounding.AwayFromZero);
                if (l.IsReturn)
                {
                    bTotal -= lineVal;
                    gTotal -= lineVal;
                }
                else
                {
                    bTotal += lineVal;
                    gTotal += map.TryGetValue(l.Key, out var a) ? a.AdjustedLineTotal : lineVal;
                }
            }
            return (alloc, map, bTotal, gTotal);
        }, lines, extraCost, landedStrategy);

        var totalPaid = grandTotal < 0m ? 0m : paymentRows.Sum(r => ParseDecimal(r.AmountText));
        var netPayable = Math.Max(0m, grandTotal);
        var addedToDue = grandTotal < 0m ? grandTotal : Math.Max(0m, netPayable - totalPaid);
        var selectedSupplier = options?.Suppliers.FirstOrDefault(s => s.Id == supplierId);
        var supplierBalanceAfter = (selectedSupplier?.Balance ?? 0m) + grandTotal - totalPaid;

        void AddPaymentTender(PaymentMethod method)
        {
            var remaining = Math.Max(0m, netPayable - totalPaid);
            var next = paymentRows.ToList();
            next.Add(new ReceivingPaymentRow(
                Guid.NewGuid(),
                method,
                remaining > 0m ? remaining.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty));
            setPaymentRows(next);
            PersistDraft(supplierId, locationId, invoice, allowDuplicateInvoice, notes, lines, next);
        }

        void SetSingleFullPayment(PaymentMethod method = PaymentMethod.Cash)
        {
            if (netPayable <= 0m)
            {
                setPaymentRows([]);
                PersistDraft(supplierId, locationId, invoice, allowDuplicateInvoice, notes, lines, []);
                return;
            }
            var m = paymentRows.FirstOrDefault()?.Method ?? method;
            var next = new List<ReceivingPaymentRow>
            {
                new(Guid.NewGuid(), m, netPayable.ToString("0.##", CultureInfo.InvariantCulture))
            };
            setPaymentRows(next);
            PersistDraft(supplierId, locationId, invoice, allowDuplicateInvoice, notes, lines, next);
        }

        async Task SubmitReceiveAsync()
        {
            if (submitting) return;
            if (!supplierId.HasValue || supplierId.Value <= 0)
            {
                setError("Select a supplier.");
                return;
            }
            if (!locationId.HasValue || locationId.Value <= 0)
            {
                setError("Select a destination location.");
                return;
            }
            if (lines.Count == 0 || lines.Any(l => ParseDecimal(l.QuantityText) <= 0m))
            {
                setError("Add at least one line with quantity greater than 0.");
                return;
            }
            if (grandTotal >= 0m && totalPaid > netPayable)
            {
                setError("Total payment cannot exceed the purchase total.");
                return;
            }
            if (allowDuplicateInvoice && !string.IsNullOrWhiteSpace(invoice) && string.IsNullOrWhiteSpace(notes))
            {
                setError("Add a note explaining the additional delivery when Allow Duplicate Invoice is checked.");
                return;
            }

            var supName = selectedSupplier?.Name ?? "Supplier";
            var locName = options?.Locations.FirstOrDefault(l => l.Id == locationId.Value)?.Name ?? "Location";
            var labelVerb = grandTotal < 0m ? "Supplier Return" : "Purchase Receiving";

            if (_dialogs is not null)
            {
                var ok = await _dialogs.Confirm(
                    $"Confirm {labelVerb}",
                    $"{lines.Count} line(s) for {supName} at {locName}\nTotal: {UiHelpers.Money(grandTotal, currency)}\nPaid: {UiHelpers.Money(totalPaid, currency)}\nDue Change: {UiHelpers.Money(addedToDue, currency)}",
                    grandTotal < 0m ? "Post Return" : "Post Receiving",
                    "Cancel");
                if (!ok) return;
            }

            setSubmitting(true); setError(null);
            var receiveLines = lines.Select(l =>
            {
                var absQty = ParseDecimal(l.QuantityText);
                var signedQty = l.IsReturn ? -absQty : absQty;
                var unitCost = !l.IsReturn && allocMap.TryGetValue(l.Key, out var alloc)
                    ? alloc.AdjustedUnitCost
                    : ParseDecimal(l.CostText);
                return new ReceiveLine(l.Product.Id, signedQty, unitCost);
            }).ToList();

            var paymentsPayload = grandTotal < 0m
                ? Array.Empty<PaymentInput>()
                : paymentRows
                    .Select(r => new PaymentInput(r.Method, ParseDecimal(r.AmountText)))
                    .Where(p => p.Amount > 0m)
                    .ToArray();
            var primaryMethod = paymentsPayload.FirstOrDefault()?.Method ?? PaymentMethod.Cash;

            DateOnly? effectiveWorkingDate = options?.WorkingDate;
            if (DateOnly.TryParseExact(workingDateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedWd))
            {
                effectiveWorkingDate = parsedWd;
            }

            var cmd = new ReceiveCommand(
                RequestId: requestId,
                SupplierId: supplierId.Value,
                LocationId: locationId.Value,
                Lines: receiveLines,
                Payment: paymentsPayload.Sum(p => p.Amount),
                Method: primaryMethod,
                Invoice: string.IsNullOrWhiteSpace(invoice) ? null : invoice.Trim(),
                Notes: string.IsNullOrWhiteSpace(notes) ? null : notes.Trim())
            {
                WorkingDate = effectiveWorkingDate,
                AllowDuplicateInvoice = allowDuplicateInvoice,
                Payments = paymentsPayload
            };

            var res = await _receivingClient.ReceiveAsync(cmd).ToResultAsync();
            if (!mountedRef.Current) return;
            if (res.IsFailure)
            {
                setSubmitting(false);
                if (!res.IsCanceled()) setError($"Receiving failed. {res.UserMessage()}");
                return;
            }

            // Update optional inline New Selling Price overrides via ICatalogClient.UpdateProductAsync
            var priceOverrides = lines
                .Where(l => !l.IsReturn && !string.IsNullOrWhiteSpace(l.NewSellingPriceText))
                .Select(l => (Line: l, Price: ParseDecimal(l.NewSellingPriceText)))
                .Where(x => x.Price > 0m)
                .ToArray();
            if (priceOverrides.Length > 0)
            {
                var catsRes = await _catalogClient.GetCategoriesAsync().ToResultAsync();
                var cats = catsRes.TryGetOk(out var catList) ? catList : [];
                foreach (var (line, newSellPrice) in priceOverrides)
                {
                    var catId = cats.FirstOrDefault(c => string.Equals(c.Name, line.Product.Category, StringComparison.OrdinalIgnoreCase))?.Id ?? 0;
                    if (catId <= 0 || line.Product.SupplierId <= 0) continue;
                    var adjUnit = allocMap.TryGetValue(line.Key, out var alloc) ? alloc.AdjustedUnitCost : ParseDecimal(line.CostText);
                    _ = await _catalogClient.UpdateProductAsync(line.Product.Id, new ProductInput
                    {
                        Name = line.Product.Name,
                        Barcode = line.Product.Barcode,
                        Unit = line.Product.Unit,
                        SellingPrice = newSellPrice,
                        CostPrice = adjUnit > 0m ? adjUnit : (line.Product.Cost ?? 0m),
                        ReorderLevel = line.Product.ReorderLevel,
                        IsNonStocked = line.Product.IsNonStocked,
                        AllowFractionUnit = line.Product.AllowFractionUnit,
                        CategoryId = catId,
                        SupplierId = line.Product.SupplierId
                    }).ToResultAsync();
                }
            }

            var positiveBatch = lines
                .Where(l => !l.IsReturn && ParseDecimal(l.QuantityText) > 0m)
                .Select(l =>
                {
                    var p = ParseDecimal(l.NewSellingPriceText);
                    return (l.Product.Id, ParseDecimal(l.QuantityText), (decimal?)(p > 0m ? p : l.Product.Price));
                })
                .ToArray();

            CacheInvalidator.InvalidatePurchase(_cache);
            _essentials.HapticLongPress();
            ClearDraftAndReset();
            await LoadOptionsAsync();
            if (!mountedRef.Current) return;
            setSubmitting(false);
            if (res.TryGetOk(out var posted) && posted is not null)
            {
                if (positiveBatch.Length > 0)
                {
                    setLastPostedLabels(new PostedLabelBatch(posted.Number, positiveBatch));
                }
                if (_toaster is not null)
                {
                    await _toaster.SuccessAsync($"Posted #{posted.Number} · {UiHelpers.Money(posted.Total, currency)}");
                }
            }
        }

        async Task PrintPostedLabelsAsync(PostedLabelBatch batch)
        {
            var res = await ResultTaskExtensions.TryAsync(async () =>
            {
                var ids = batch.Lines.Select(x => x.ProductId).Distinct().ToArray();
                var labels = await _catalogClient.GetLabelsAsync(ids);
                var labelMap = labels.ToDictionary(l => l.Id);
                var items = batch.Lines
                    .Where(x => labelMap.ContainsKey(x.ProductId))
                    .Select(x => (
                        Label: labelMap[x.ProductId],
                        Price: x.Price,
                        Copies: Math.Clamp((int)Math.Ceiling(x.Qty), 1, 500)))
                    .ToArray();
                if (items.Length == 0) return false;
                var pdf = InvoicePdfRenderer.RenderBarcodeLabelsPdf(items, 50, 30, _brand.StoreName, currency);
                return await _printer.PrintPdfAsync(pdf, $"Labels_{batch.Number}.pdf", $"Barcode Labels · {batch.Number}");
            });
            if (!mountedRef.Current) return;
            if (res.IsFailure) setError($"Unable to print labels. {res.UserMessage()}");
            else if (_toaster is not null)
            {
                await _toaster.InfoAsync(res.TryGetOk(out var ok) && ok ? "Opened barcode label print dialog" : "No labels found");
            }
        }

        async Task HandleCameraBarcodeAsync(string code)
        {
            var findRes = await _catalogClient.FindByBarcodeAsync(code.Trim()).ToResultAsync();
            if (!mountedRef.Current) return;
            if (findRes.TryGetOk(out var item) && item is not null)
            {
                _sound.PlaySuccess();
                var existing = lines.FirstOrDefault(l => l.Product.Id == item.Id && l.IsReturn == isReturnMode);
                if (existing is not null)
                {
                    StepLineQty(existing.Key, 1m);
                }
                else
                {
                    var next = lines.ToList();
                    next.Add(new PurchaseLine(
                        Guid.NewGuid(),
                        item,
                        "1",
                        (item.Cost ?? 0m).ToString("0.##", CultureInfo.InvariantCulture),
                        isReturnMode));
                    setLines(next);
                    PersistDraft(supplierId, locationId, invoice, allowDuplicateInvoice, notes, next, paymentRows);
                }
                if (_toaster is not null) await _toaster.SuccessAsync($"Added {item.Name}");
            }
            else
            {
                _sound.PlayError();
                setError($"No item matched barcode '{code}'.");
            }
        }

        VisualNode RenderInlineNewProductCard() =>
            Border(
                VStack(6,
                    Grid("Auto", "*,Auto",
                        Label("Quick-Create & Add Product")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(12)
                            .FontAttributes(FontAttributes.Bold)
                            .VCenter()
                            .GridColumn(0),
                        Button("×", () => setShowNewProduct(false))
                            .BackgroundColor(BrandTheme.SurfaceSubtle)
                            .TextColor(BrandTheme.TextSecondary)
                            .WidthRequest(26)
                            .HeightRequest(26)
                            .CornerRadius(6)
                            .GridColumn(1)
                    ),
                    Grid("Auto", "1.4*,1*",
                        new ShinyTextEntry().Placeholder("Product name *").Text(newProdName).OnTextChanged((_, e) => setNewProdName(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                        new ShinyTextEntry().Placeholder("Barcode (auto if empty)").Text(newProdBarcode).OnTextChanged((_, e) => setNewProdBarcode(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(1)
                    ).ColumnSpacing(6),
                    Grid("Auto", canViewCost ? "*,*,*" : "*,*",
                        new ShinyTextEntry().Placeholder("Unit (piece)").Text(newProdUnit).OnTextChanged((_, e) => setNewProdUnit(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                        new ShinyTextEntry().Placeholder("Selling Price").Text(newProdPrice).OnTextChanged((_, e) => setNewProdPrice(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(1),
                        canViewCost
                            ? new ShinyTextEntry().Placeholder("Cost Price").Text(newProdCost).OnTextChanged((_, e) => setNewProdCost(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(2)
                            : null
                    ).ColumnSpacing(6),
                    Grid("Auto", "*,Auto",
                        new ShinyTextEntry().Placeholder("Reorder Level (e.g. 5)").Text(newProdReorder).OnTextChanged((_, e) => setNewProdReorder(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                        UiHelpers.Chip(newProdFraction ? "Fractional ON" : "Allow Fractions", newProdFraction, () => setNewProdFraction(!newProdFraction)).VCenter().GridColumn(1)
                    ).ColumnSpacing(6),
                    new ShinyTextEntry().Placeholder("Description (optional)").Text(newProdDescription).OnTextChanged((_, e) => setNewProdDescription(e.NewTextValue ?? string.Empty)).HeightRequest(40),
                    new SearchablePicker<Lookup>()
                        .Items(categories)
                        .IdSelector(c => c.Id)
                        .LabelSelector(c => c.Name)
                        .SelectedId(newProdCategoryId)
                        .Placeholder("Category *")
                        .SearchPlaceholder("Filter categories…")
                        .OnSelectedId(id => setNewProdCategoryId(id)),
                    new ShinyButton()
                        .Text(creatingProduct ? "Creating…" : "Create & Add Line")
                        .Type(ButtonType.Primary)
                        .Appearance(ButtonAppearance.Filled)
                        .IsBusy(creatingProduct)
                        .IsEnabled(!string.IsNullOrWhiteSpace(newProdName) && !creatingProduct)
                        .HeightRequest(34)
                        .HFill()
                        .OnClicked(CreateProductInlineAsync)
                ).Padding(10)
            )
            .BackgroundColor(BrandTheme.CardElevated)
            .Stroke(BrandTheme.CardBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));

        VisualNode RenderMatchList()
        {
            var visible = searchResults.Take(30).ToList();
            if (searching && visible.Count == 0)
            {
                return Border(
                    Label("Searching products…")
                        .TextColor(BrandTheme.TextMuted)
                        .FontSize(12)
                        .Padding(10, 8)
                )
                .BackgroundColor(BrandTheme.CardElevated)
                .Stroke(BrandTheme.CardBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
            }

            if (visible.Count == 0)
            {
                return Border(
                    Grid("Auto", "*,Auto",
                        Label(string.IsNullOrWhiteSpace(searchQuery) ? "Type to search receivable products" : "No matching products")
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(12)
                            .VCenter()
                            .GridColumn(0),
                        new ShinyButton()
                            .Text("+ New Item")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Tonal)
                            .HeightRequest(28)
                            .FontSize(11)
                            .OnClicked(() => setShowNewProduct(true))
                            .GridColumn(1)
                    ).Padding(10, 8)
                )
                .BackgroundColor(BrandTheme.CardElevated)
                .Stroke(BrandTheme.CardBorder)
                .StrokeThickness(1)
                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
            }

            return Border(
                ScrollView(
                    VStack(0,
                        visible.Select(item =>
                        {
                            var meta = string.IsNullOrWhiteSpace(item.Barcode)
                                ? $"#{item.Id} · {item.Unit}"
                                : $"#{item.Id} · {item.Barcode} · {item.Unit}";
                            var recAttrs = item.Attributes
                                .Where(a => a.ShowInReceiving && !string.IsNullOrWhiteSpace(a.Value))
                                .Take(3)
                                .ToList();

                            return Border(
                                Grid("Auto", "*,Auto",
                                    VStack(2,
                                        Label(item.Name)
                                            .TextColor(BrandTheme.TextPrimary)
                                            .FontSize(12)
                                            .FontAttributes(FontAttributes.Bold)
                                            .LineBreakMode(LineBreakMode.TailTruncation),
                                        Label(meta)
                                            .TextColor(BrandTheme.TextMuted)
                                            .FontSize(10)
                                            .LineBreakMode(LineBreakMode.TailTruncation),
                                        recAttrs.Count > 0
                                            ? Label(string.Join(" · ", recAttrs.Select(a => $"{a.DisplayName}: {a.Value}")))
                                                .TextColor(BrandTheme.SkySoftFg)
                                                .FontSize(10)
                                                .LineBreakMode(LineBreakMode.TailTruncation)
                                            : null
                                    )
                                    .VCenter()
                                    .GridColumn(0),
                                    HStack(8,
                                        canViewCost
                                            ? Label(item.Cost.HasValue ? UiHelpers.Money(item.Cost.Value, currency) : "No cost")
                                                .TextColor(BrandTheme.TextSecondary)
                                                .FontSize(11)
                                                .FontAttributes(FontAttributes.Bold)
                                                .VCenter()
                                            : null,
                                        new PillView()
                                            .Text(isReturnMode ? "− Return" : "+ Add")
                                            .Type(isReturnMode ? PillType.Warning : PillType.Info)
                                            .FontSize(10)
                                            .VCenter()
                                    )
                                    .Margin(8, 0, 0, 0)
                                    .VCenter()
                                    .GridColumn(1)
                                )
                                .Padding(10, 7)
                            )
                            .BackgroundColor(BrandTheme.CardElevated)
                            .Stroke(BrandTheme.CardBorder)
                            .StrokeThickness(0.5)
                            .OnTapped(() => AddLine(item))
                            .WithContextMenu(
                                new ContextMenuAction(isReturnMode ? "Add as Return Line" : "Add to Purchase", () => AddLine(item)),
                                new ContextMenuAction(
                                    string.IsNullOrWhiteSpace(item.Barcode) ? "Copy Name" : $"Copy Barcode ({item.Barcode})",
                                    () => _ = _essentials.CopyTextAsync(string.IsNullOrWhiteSpace(item.Barcode) ? item.Name : item.Barcode),
                                    IsSeparatorBefore: true),
                                new ContextMenuAction("Copy Product Name", () => _ = _essentials.CopyTextAsync(item.Name))
                            );
                        })
                    )
                )
                .MaximumHeightRequest(220)
            )
            .BackgroundColor(BrandTheme.CardSurface)
            .Stroke(BrandTheme.CardBorder)
            .StrokeThickness(1)
            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
        }

        VisualNode RenderItemsFirstLeftContent() =>
            VStack(12,
                // Top action bar: Mode toggle + New Item + Clear Draft
                new ShinyFlexLayout([
                    new ButtonGroup(
                    [
                        new ShinyButton().Text("New Purchase (+)").HeightRequest(32).FontSize(11),
                        new ShinyButton().Text("Supplier Return (−)").HeightRequest(32).FontSize(11)
                    ])
                    .SelectionMode(ButtonGroupSelectionMode.Single)
                    .SelectedIndex(isReturnMode ? 1 : 0)
                    .SelectedAppearance(ButtonAppearance.Filled)
                    .UnselectedAppearance(ButtonAppearance.Outlined)
                    .CornerRadius(8)
                    .OnSelectionChanged((_, e) =>
                    {
                        var next = e.SelectedIndex == 1 ? "return" : "purchase";
                        if (next != entryType)
                        {
                            setEntryType(next);
                            _ = DebouncedSearchAsync(queryRef.Current, immediate: true, receivableOverride: next != "return");
                        }
                    }),

                    new ShinyButton()
                        .Text(showNewProduct ? "Close New Item" : "+ New Item")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Tonal)
                        .HeightRequest(32)
                        .FontSize(11)
                        .OnClicked(() => setShowNewProduct(!showNewProduct)),

                    (draftRestored || lines.Count > 0)
                        ? new ShinyButton()
                            .Text("Clear Draft")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(32)
                            .FontSize(11)
                            .OnClicked(ClearDraftAndReset)
                        : null
                ])
                .Wrap(FlexWrap.Wrap)
                .AlignItems(FlexAlignItems.Center)
                .ColumnSpacing(8)
                .RowSpacing(6),

                // Prefill / Draft restored banner
                prefillBanner is not null
                    ? Border(
                        Grid("Auto", "*,Auto",
                            HStack(8,
                                new PillView().Text("Order Intelligence").Type(PillType.Info).FontSize(10).VCenter(),
                                Label(prefillBanner)
                                    .TextColor(BrandTheme.SkySoftFg)
                                    .FontSize(11)
                                    .FontAttributes(FontAttributes.Bold)
                                    .LineBreakMode(LineBreakMode.TailTruncation)
                                    .VCenter()
                            ).GridColumn(0),
                            Button("Clear", ClearDraftAndReset)
                                .BackgroundColor(BrandTheme.SurfaceSubtle)
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(10)
                                .HeightRequest(26)
                                .CornerRadius(6)
                                .GridColumn(1)
                        ).Padding(10, 6)
                    )
                    .BackgroundColor(BrandTheme.SkySoft)
                    .Stroke(BrandTheme.SkySoftBorder)
                    .StrokeThickness(1)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                    : draftRestored
                        ? Border(
                            Grid("Auto", "Auto,*,Auto",
                                new PillView().Text("Draft Restored").Type(PillType.Warning).FontSize(10).VCenter().GridColumn(0),
                                Label("Unposted purchase draft recovered.")
                                    .TextColor(BrandTheme.WarningSoftFg)
                                    .FontSize(11)
                                    .Margin(8, 0)
                                    .VCenter()
                                    .GridColumn(1),
                                Button("Clear Draft", ClearDraftAndReset)
                                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                                    .TextColor(BrandTheme.TextSecondary)
                                    .FontSize(10)
                                    .HeightRequest(26)
                                    .CornerRadius(6)
                                    .GridColumn(2)
                            ).Padding(10, 6)
                        )
                        .BackgroundColor(BrandTheme.WarningSoft)
                        .Stroke(BrandTheme.WarningSoftBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                        : null,

                // Inline quick-create product card
                showNewProduct ? RenderInlineNewProductCard() : null,

                // Search & Select Item Card
                UiHelpers.Card(
                    VStack(8,
                        Grid("Auto", "*,Auto",
                            Label("Items")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(14)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(0),
                            Label($"{lines.Count} line(s)")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                                .VCenter()
                                .GridColumn(1)
                        ),
                        Grid("Auto", "*,Auto",
                            new ShinyTextEntry()
                                .Placeholder("Search name, barcode, or ID…")
                                .Text(searchQuery)
                                .OnFocused(HandleSearchFocus)
                                .OnUnfocused(() => _ = HandleSearchUnfocusAsync())
                                .OnTextChanged((_, e) =>
                                {
                                    var q = e.NewTextValue ?? string.Empty;
                                    var changed = q != queryRef.Current;
                                    queryRef.Current = q;
                                    setSearchQuery(q);
                                    if (changed && !string.IsNullOrEmpty(q))
                                    {
                                        HandleSearchFocus();
                                    }
                                    _ = DebouncedSearchAsync(q);
                                })
                                .HeightRequest(40)
                                .GridColumn(0),
                            new ShinyButton()
                                .Text("Scan")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(40)
                                .Margin(8, 0, 0, 0)
                                .OnClicked(() => setShowCameraScanner(true))
                                .GridColumn(1)
                        ),
                        searchFocused ? RenderMatchList() : null
                    ),
                    padding: 12),

                // Purchase / Return Lines editor directly below search
                UiHelpers.Card(
                    VStack(8,
                        Grid("Auto", "*,Auto",
                            Label(isReturnMode ? $"Purchase / Return Lines ({lines.Count})" : $"Purchase Lines ({lines.Count})")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(14)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(0),
                            Label(grandTotal < 0m ? $"−{UiHelpers.Money(Math.Abs(grandTotal), currency)}" : UiHelpers.Money(grandTotal, currency))
                                .TextColor(grandTotal < 0m ? BrandTheme.WarningSoftFg : BrandTheme.PrimarySoftFg)
                                .FontSize(14)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(1)
                        ),
                        lines.Count == 0
                            ? UiHelpers.EmptyState(
                                isReturnMode ? "No return lines yet" : "No items added yet",
                                "Search or scan an item above, then enter quantity and unit cost.")
                            : VStack(8,
                                lines.Select(line =>
                                {
                                    var alloc = !line.IsReturn && allocMap.TryGetValue(line.Key, out var a) ? a : null;
                                    var baseLineTotal = ParseDecimal(line.QuantityText) * ParseDecimal(line.CostText);
                                    var lineTotal = line.IsReturn ? -baseLineTotal : (alloc?.AdjustedLineTotal ?? baseLineTotal);
                                    var adjUnit = alloc?.AdjustedUnitCost ?? ParseDecimal(line.CostText);
                                    var hasExtra = !line.IsReturn && extraCost > 0m && alloc is { ExtraPerUnit: > 0m };
                                    var recAttrs = line.Product.Attributes
                                        .Where(at => at.ShowInReceiving && !string.IsNullOrWhiteSpace(at.Value))
                                        .Take(3)
                                        .ToList();

                                    return Border(
                                        VStack(6,
                                            Grid("Auto", "*,Auto",
                                                VStack(2,
                                                    HStack(6,
                                                        Label(line.Product.Name)
                                                            .TextColor(BrandTheme.TextPrimary)
                                                            .FontSize(13)
                                                            .FontAttributes(FontAttributes.Bold)
                                                            .LineBreakMode(LineBreakMode.TailTruncation),
                                                        line.IsReturn
                                                            ? new PillView().Text("RETURN").Type(PillType.Warning).FontSize(9).VCenter()
                                                            : null
                                                    ),
                                                    Label($"#{line.Product.Id} · {line.Product.Unit}{(string.IsNullOrWhiteSpace(line.Product.Barcode) ? "" : $" · {line.Product.Barcode}")}")
                                                        .TextColor(BrandTheme.TextMuted)
                                                        .FontSize(10)
                                                        .LineBreakMode(LineBreakMode.TailTruncation),
                                                    recAttrs.Count > 0
                                                        ? Label(string.Join(" · ", recAttrs.Select(at => $"{at.DisplayName}: {at.Value}")))
                                                            .TextColor(BrandTheme.SkySoftFg)
                                                            .FontSize(10)
                                                            .LineBreakMode(LineBreakMode.TailTruncation)
                                                        : null
                                                ).GridColumn(0),
                                                HStack(8,
                                                    Label(line.IsReturn ? "→ Buy" : "→ Ret")
                                                        .TextColor(BrandTheme.PrimaryText)
                                                        .FontSize(10)
                                                        .FontAttributes(FontAttributes.Bold)
                                                        .VCenter()
                                                        .OnTapped(() => UpdateLine(line.Key, isReturn: !line.IsReturn)),
                                                    Label(UiHelpers.Money(lineTotal, currency))
                                                        .TextColor(line.IsReturn ? BrandTheme.WarningSoftFg : BrandTheme.TextPrimary)
                                                        .FontSize(13)
                                                        .FontAttributes(FontAttributes.Bold)
                                                        .VCenter()
                                                ).GridColumn(1)
                                            ),
                                            Grid("Auto", "Auto,*,Auto,*,Auto",
                                                Button("−", () => StepLineQty(line.Key, -1m))
                                                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                                                    .TextColor(BrandTheme.TextPrimary)
                                                    .CornerRadius(7)
                                                    .WidthRequest(34)
                                                    .HeightRequest(36)
                                                    .GridColumn(0),
                                                new ShinyTextEntry()
                                                    .Placeholder($"Qty ({line.Product.Unit})")
                                                    .Text(line.QuantityText)
                                                    .OnTextChanged((_, e) => UpdateLine(line.Key, qtyText: e.NewTextValue ?? string.Empty))
                                                    .HeightRequest(40)
                                                    .Margin(4, 0)
                                                    .GridColumn(1),
                                                Button("+", () => StepLineQty(line.Key, 1m))
                                                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                                                    .TextColor(BrandTheme.TextPrimary)
                                                    .CornerRadius(7)
                                                    .WidthRequest(34)
                                                    .HeightRequest(36)
                                                    .GridColumn(2),
                                                new ShinyTextEntry()
                                                    .Placeholder($"Unit Cost ({currency})")
                                                    .Text(line.CostText)
                                                    .OnTextChanged((_, e) => UpdateLine(line.Key, costText: e.NewTextValue ?? string.Empty))
                                                    .HeightRequest(40)
                                                    .Margin(8, 0, 4, 0)
                                                    .GridColumn(3),
                                                Button("×", () => RemoveLine(line.Key))
                                                    .BackgroundColor(BrandTheme.DangerSoft)
                                                    .TextColor(BrandTheme.DangerSoftFg)
                                                    .CornerRadius(7)
                                                    .WidthRequest(32)
                                                    .HeightRequest(36)
                                                    .GridColumn(4)
                                            ),
                                            !line.IsReturn && canViewCost
                                                ? ((Func<VisualNode>)(() =>
                                                {
                                                    var prevCost = line.Product.Cost ?? 0m;
                                                    var sellPrice = ParseDecimal(line.NewSellingPriceText) > 0m
                                                        ? ParseDecimal(line.NewSellingPriceText)
                                                        : line.Product.Price;
                                                    var costDeltaPct = prevCost > 0m && adjUnit > 0m
                                                        ? Math.Round((adjUnit - prevCost) / prevCost * 100m, 1)
                                                        : 0m;
                                                    var marginNeg = sellPrice > 0m && adjUnit > sellPrice;
                                                    return Grid("Auto", "*,130",
                                                        new ShinyFlexLayout(
                                                            new VisualNode?[]
                                                            {
                                                                prevCost > 0m && costDeltaPct != 0m
                                                                    ? new PillView()
                                                                        .Text(costDeltaPct > 0m ? $"+{costDeltaPct:0.#}% ↑" : $"{costDeltaPct:0.#}% ↓")
                                                                        .Type(costDeltaPct > 0m ? PillType.Warning : PillType.Success)
                                                                        .FontSize(9)
                                                                        .VCenter()
                                                                    : null,
                                                                marginNeg
                                                                    ? new PillView()
                                                                        .Text($"Margin < 0 (Sell {UiHelpers.Money(sellPrice, currency)})")
                                                                        .Type(PillType.Critical)
                                                                        .FontSize(9)
                                                                        .VCenter()
                                                                    : Label($"Sell {UiHelpers.Money(sellPrice, currency)} · Prev Cost {UiHelpers.Money(prevCost, currency)}")
                                                                        .TextColor(BrandTheme.TextMuted)
                                                                        .FontSize(10)
                                                                        .VCenter()
                                                            }.OfType<VisualNode>().ToArray())
                                                        .Wrap(FlexWrap.Wrap)
                                                        .ColumnSpacing(6)
                                                        .RowSpacing(4)
                                                        .VCenter()
                                                        .GridColumn(0),
                                                        new ShinyTextEntry()
                                                            .Placeholder("New Sell Price")
                                                            .Text(line.NewSellingPriceText)
                                                            .Keyboard(Keyboard.Numeric)
                                                            .OnTextChanged((_, e) => UpdateLine(line.Key, newSellingPriceText: e.NewTextValue ?? string.Empty))
                                                            .HeightRequest(40)
                                                            .GridColumn(1)
                                                    ).ColumnSpacing(6);
                                                }))()
                                                : null,
                                            hasExtra
                                                ? HStack(6,
                                                    new PillView().Text($"Adj {UiHelpers.Money(adjUnit, currency)}/u").Type(PillType.Info).FontSize(9),
                                                    Label($"+{UiHelpers.Money(alloc!.ExtraTotal, currency)} landed")
                                                        .TextColor(BrandTheme.TextMuted)
                                                        .FontSize(10)
                                                        .VCenter()
                                                )
                                                : null
                                        ).Padding(10)
                                    )
                                    .BackgroundColor(line.IsReturn ? BrandTheme.WarningSoft : BrandTheme.CardElevated)
                                    .Stroke(line.IsReturn ? BrandTheme.WarningSoftBorder : BrandTheme.CardBorder)
                                    .StrokeThickness(1)
                                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
                                })
                            )
                    ),
                    padding: 12),

                // Landed Cost Allocation expander directly below lines
                new Expander(
                    VStack(8,
                        Grid("Auto", "Auto,*",
                            Label("Extra Cost")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(12)
                                .VCenter()
                                .GridColumn(0),
                            new ShinyTextEntry()
                                .Placeholder("Freight, customs, labor…")
                                .Text(extraCostText)
                                .OnTextChanged((_, e) => setExtraCostText(e.NewTextValue ?? string.Empty))
                                .HeightRequest(40)
                                .Margin(10, 0, 0, 0)
                                .GridColumn(1)
                        ),
                        new ButtonGroup(
                        [
                            new ShinyButton().Text("By Value").HeightRequest(32).FontSize(11),
                            new ShinyButton().Text("By Qty").HeightRequest(32).FontSize(11),
                            new ShinyButton().Text("Equal / Line").HeightRequest(32).FontSize(11)
                        ])
                        .SelectionMode(ButtonGroupSelectionMode.Single)
                        .SelectedIndex((int)landedStrategy)
                        .SelectedAppearance(ButtonAppearance.Filled)
                        .UnselectedAppearance(ButtonAppearance.Outlined)
                        .CornerRadius(8)
                        .OnSelectionChanged((_, e) => setLandedStrategy(e.SelectedIndex switch
                        {
                            1 => LandedCostStrategy.ByQuantity,
                            2 => LandedCostStrategy.EqualPerLine,
                            _ => LandedCostStrategy.ByValue
                        })),
                        new ShinyFlexLayout([
                            Label($"Requested: {UiHelpers.Money(allocation.RequestedExtraCost, currency)}")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(11),
                            Label($"Applied: {UiHelpers.Money(allocation.EffectiveAppliedTotal, currency)}")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold),
                            allocation.RoundingDifference != 0m
                                ? new PillView()
                                    .Text($"Drift {UiHelpers.Money(allocation.RoundingDifference, currency)}")
                                    .Type(PillType.Warning)
                                    .FontSize(9)
                                : null
                        ])
                        .Wrap(FlexWrap.Wrap)
                        .ColumnSpacing(10)
                        .RowSpacing(4)
                    )
                    .Padding(10)
                )
                .HeaderText("Landed Cost Allocation")
                .HeaderDetail(extraCost > 0m ? $"+{UiHelpers.Money(allocation.EffectiveAppliedTotal, currency)} ({landedStrategy})" : "Optional freight / customs")
                .IsExpanded(landedExpanded)
                .OnExpandedChanged((_, e) => setLandedExpanded(e.IsExpanded))
                .BorderColor(BrandTheme.CardBorder)
                .HeaderBackgroundColor(BrandTheme.SurfaceSubtle)
                .ContentBackgroundColor(BrandTheme.CardElevated)
                .HeaderTextColor(BrandTheme.TextPrimary)
                .HeaderDetailColor(BrandTheme.TextMuted)
            );

        VisualNode RenderReceiptSidebarContent() =>
            UiHelpers.Card(
                VStack(10,
                    Grid("Auto", "*,Auto",
                        Label("Receipt & Payment")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(14)
                            .FontAttributes(FontAttributes.Bold)
                            .VCenter()
                            .GridColumn(0),
                        selectedSupplier is not null
                            ? new PillView()
                                .Text($"Due {UiHelpers.ShortMoney(selectedSupplier.Balance, currency)}")
                                .Type(selectedSupplier.Balance > 0m ? PillType.Warning : PillType.Success)
                                .FontSize(9)
                                .GridColumn(1)
                            : null
                    ),

                    // Supplier picker + inline drawer
                    VStack(6,
                        Grid("Auto", "*,Auto",
                            Label("Supplier")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(0),
                            new ShinyButton()
                                .Text(showNewSupplier ? "Cancel" : "+ New Supplier")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Tonal)
                                .HeightRequest(26)
                                .FontSize(10)
                                .OnClicked(() => setShowNewSupplier(!showNewSupplier))
                                .GridColumn(1)
                        ),
                        showNewSupplier
                            ? Border(
                                VStack(6,
                                    new ShinyTextEntry().Placeholder("Supplier Name *").Text(newSupName).OnTextChanged((_, e) => setNewSupName(e.NewTextValue ?? string.Empty)).HeightRequest(40),
                                    Grid("Auto", "*,*",
                                        new ShinyTextEntry().Placeholder("Phone").Text(newSupPhone).OnTextChanged((_, e) => setNewSupPhone(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                                        new ShinyTextEntry().Placeholder("Opening Due (− for advance)").Text(newSupDueText).OnTextChanged((_, e) => setNewSupDueText(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(1)
                                    ).ColumnSpacing(6),
                                    new ShinyButton()
                                        .Text(creatingSupplier ? "Saving…" : "Save Supplier")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Filled)
                                        .IsBusy(creatingSupplier)
                                        .IsEnabled(!string.IsNullOrWhiteSpace(newSupName) && !creatingSupplier)
                                        .HeightRequest(34)
                                        .HFill()
                                        .OnClicked(CreateSupplierAsync)
                                ).Padding(8)
                            )
                            .BackgroundColor(BrandTheme.CardElevated)
                            .Stroke(BrandTheme.CardBorder)
                            .StrokeThickness(1)
                            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                            : new SearchablePicker<SupplierOption>()
                                .Items(options?.Suppliers ?? [])
                                .IdSelector(s => s.Id)
                                .LabelSelector(s => s.Name)
                                .SubtitleSelector(s => s.Balance != 0m ? $"Balance: {UiHelpers.Money(s.Balance, currency)}" : null)
                                .SelectedId(supplierId)
                                .Placeholder("Select Supplier *")
                                .SearchPlaceholder("Search all suppliers…")
                                .OnSelectedId(id =>
                                {
                                    setSupplierId(id);
                                    PersistDraft(id, locationId, invoice, allowDuplicateInvoice, notes, lines, paymentRows);
                                })
                    ),

                    // Stock location picker + inline drawer
                    VStack(6,
                        Grid("Auto", "*,Auto",
                            Label("Stock Location")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(0),
                            new ShinyButton()
                                .Text(showNewLocation ? "Cancel" : "+ New Location")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Tonal)
                                .HeightRequest(26)
                                .FontSize(10)
                                .OnClicked(() => setShowNewLocation(!showNewLocation))
                                .GridColumn(1)
                        ),
                        showNewLocation
                            ? Border(
                                Grid("Auto", "*,Auto",
                                    new ShinyTextEntry()
                                        .Placeholder("Location name…")
                                        .Text(newLocName)
                                        .OnTextChanged((_, e) => setNewLocName(e.NewTextValue ?? string.Empty))
                                        .HeightRequest(40)
                                        .GridColumn(0),
                                    new ShinyButton()
                                        .Text(creatingLocation ? "Adding…" : "Add")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Filled)
                                        .IsBusy(creatingLocation)
                                        .IsEnabled(!string.IsNullOrWhiteSpace(newLocName) && !creatingLocation)
                                        .HeightRequest(36)
                                        .Margin(6, 0, 0, 0)
                                        .OnClicked(CreateLocationInlineAsync)
                                        .GridColumn(1)
                                ).Padding(8)
                            )
                            .BackgroundColor(BrandTheme.CardElevated)
                            .Stroke(BrandTheme.CardBorder)
                            .StrokeThickness(1)
                            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                            : new SearchablePicker<Lookup>()
                                .Items(options?.Locations ?? [])
                                .IdSelector(l => l.Id)
                                .LabelSelector(l => l.Name)
                                .SelectedId(locationId)
                                .Placeholder("Select Location *")
                                .SearchPlaceholder("Search locations…")
                                .OnSelectedId(id =>
                                {
                                    setLocationId(id);
                                    PersistDraft(supplierId, id, invoice, allowDuplicateInvoice, notes, lines, paymentRows);
                                })
                    ),

                    // Working Date + Admin Backdate
                    VStack(6,
                        Label("Working Date")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(11)
                            .FontAttributes(FontAttributes.Bold),
                        new ShinyTextEntry()
                            .Placeholder("YYYY-MM-DD")
                            .Text(workingDateText)
                            .OnTextChanged((_, e) => setWorkingDateText(e.NewTextValue ?? string.Empty))
                            .HeightRequest(40),
                        options?.CanBackdate == true
                            ? UiHelpers.Chip(
                                backdateEnabled ? "☑ Record Historical Receipt (Backdate)" : "☐ Record Historical Receipt (Backdate)",
                                backdateEnabled,
                                () => setBackdateEnabled(!backdateEnabled))
                            : null
                    ),

                    // Invoice # + Allow Duplicate + Notes
                    VStack(6,
                        Label("Supplier Invoice #")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(11)
                            .FontAttributes(FontAttributes.Bold),
                        new ShinyTextEntry()
                            .Placeholder("Optional")
                            .Text(invoice)
                            .OnTextChanged((_, e) =>
                            {
                                var v = e.NewTextValue ?? string.Empty;
                                setInvoice(v);
                                PersistDraft(supplierId, locationId, v, allowDuplicateInvoice, notes, lines, paymentRows);
                            })
                            .HeightRequest(36),
                        UiHelpers.Chip(
                            allowDuplicateInvoice ? "☑ Allow Duplicate Invoice" : "☐ Allow Duplicate Invoice",
                            allowDuplicateInvoice,
                            () =>
                            {
                                var next = !allowDuplicateInvoice;
                                setAllowDuplicateInvoice(next);
                                PersistDraft(supplierId, locationId, invoice, next, notes, lines, paymentRows);
                            }).HStart(),
                        Label("Notes")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(11)
                            .FontAttributes(FontAttributes.Bold)
                            .Margin(0, 2, 0, 0),
                        new ShinyTextEntry()
                            .Placeholder(allowDuplicateInvoice ? "Notes (required for duplicate)" : "Optional delivery or return notes")
                            .Text(notes)
                            .OnTextChanged((_, e) =>
                            {
                                var v = e.NewTextValue ?? string.Empty;
                                setNotes(v);
                                PersistDraft(supplierId, locationId, invoice, allowDuplicateInvoice, v, lines, paymentRows);
                            })
                            .HeightRequest(36)
                    ),

                    BoxView().HeightRequest(1).Color(BrandTheme.CardBorder),

                    // Split Payments
                    grandTotal < 0m
                        ? Border(
                            VStack(2,
                                Label("SUPPLIER RETURN CREDIT")
                                    .TextColor(BrandTheme.WarningSoftFg)
                                    .FontSize(9)
                                    .FontAttributes(FontAttributes.Bold),
                                Label($"{UiHelpers.Money(Math.Abs(grandTotal), currency)} reduces Supplier Due directly (no cash payment recorded).")
                                    .TextColor(BrandTheme.TextSecondary)
                                    .FontSize(11)
                                    .LineBreakMode(LineBreakMode.WordWrap)
                            ).Padding(9)
                        )
                        .BackgroundColor(BrandTheme.CardElevated)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                        : VStack(6,
                            Label("Split Payments")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(11)
                                .FontAttributes(FontAttributes.Bold),
                            new ShinyFlexLayout([
                                ..PaymentMethods.Standard.Select(m =>
                                    UiHelpers.Chip($"+ {PaymentMethods.DisplayName(m)}", false, () => AddPaymentTender(m))),
                                UiHelpers.Chip("Pay Full", netPayable > 0m && totalPaid == netPayable, () => SetSingleFullPayment()),
                                UiHelpers.Chip("Credit 0", totalPaid == 0m, () =>
                                {
                                    setPaymentRows([]);
                                    PersistDraft(supplierId, locationId, invoice, allowDuplicateInvoice, notes, lines, []);
                                })
                            ])
                            .Wrap(FlexWrap.Wrap)
                            .ColumnSpacing(6)
                            .RowSpacing(6),
                            paymentRows.Count > 0
                                ? VStack(5,
                                    paymentRows.Select(p =>
                                        Grid("Auto", "Auto,*,Auto",
                                            new PillView()
                                                .Text(PaymentMethods.DisplayName(p.Method))
                                                .Type(PillType.Info)
                                                .FontSize(10)
                                                .VCenter()
                                                .GridColumn(0),
                                            new ShinyTextEntry()
                                                .Placeholder("0.00")
                                                .Text(p.AmountText)
                                                .OnTextChanged((_, e) =>
                                                {
                                                    var next = paymentRows.Select(r => r.Key == p.Key ? r with { AmountText = e.NewTextValue ?? string.Empty } : r).ToList();
                                                    setPaymentRows(next);
                                                    PersistDraft(supplierId, locationId, invoice, allowDuplicateInvoice, notes, lines, next);
                                                })
                                                .HeightRequest(34)
                                                .Margin(6, 0)
                                                .GridColumn(1),
                                            Button("×", () =>
                                            {
                                                var next = paymentRows.Where(r => r.Key != p.Key).ToList();
                                                setPaymentRows(next);
                                                PersistDraft(supplierId, locationId, invoice, allowDuplicateInvoice, notes, lines, next);
                                            })
                                                .BackgroundColor(BrandTheme.DangerSoft)
                                                .TextColor(BrandTheme.DangerSoftFg)
                                                .WidthRequest(28)
                                                .HeightRequest(32)
                                                .CornerRadius(6)
                                                .GridColumn(2)
                                        ))
                                )
                                : null
                        ),

                    // Summary box
                    Border(
                        VStack(6,
                            extraCost > 0m
                                ? UiHelpers.InfoRow("Base Items Total", UiHelpers.Money(baseTotal, currency))
                                : null,
                            extraCost > 0m
                                ? UiHelpers.InfoRow("Extra Cost Applied", UiHelpers.Money(allocation.EffectiveAppliedTotal, currency), BrandTheme.Info)
                                : null,
                            Grid("Auto", "*,Auto",
                                Label("GRAND TOTAL")
                                    .TextColor(BrandTheme.TextMuted)
                                    .FontSize(10)
                                    .FontAttributes(FontAttributes.Bold)
                                    .VCenter()
                                    .GridColumn(0),
                                Label(grandTotal < 0m ? $"−{UiHelpers.Money(Math.Abs(grandTotal), currency)}" : UiHelpers.Money(grandTotal, currency))
                                    .TextColor(grandTotal < 0m ? BrandTheme.WarningSoftFg : BrandTheme.TextPrimary)
                                    .FontSize(16)
                                    .FontAttributes(FontAttributes.Bold)
                                    .GridColumn(1)
                            ),
                            grandTotal >= 0m
                                ? Grid("Auto", "*,*",
                                    VStack(1,
                                        Label("TOTAL PAID")
                                            .TextColor(BrandTheme.TextMuted)
                                            .FontSize(9)
                                            .FontAttributes(FontAttributes.Bold),
                                        Label(UiHelpers.Money(totalPaid, currency))
                                            .TextColor(BrandTheme.SuccessSoftFg)
                                            .FontSize(13)
                                            .FontAttributes(FontAttributes.Bold)
                                    ).GridColumn(0),
                                    VStack(1,
                                        Label("ADDED TO DUE")
                                            .TextColor(BrandTheme.TextMuted)
                                            .FontSize(9)
                                            .FontAttributes(FontAttributes.Bold),
                                        Label(UiHelpers.Money(addedToDue, currency))
                                            .TextColor(addedToDue > 0m ? BrandTheme.WarningSoftFg : BrandTheme.SuccessSoftFg)
                                            .FontSize(13)
                                            .FontAttributes(FontAttributes.Bold)
                                    ).GridColumn(1)
                                ).ColumnSpacing(8)
                                : null,
                            selectedSupplier is not null
                                ? Grid("Auto", "*,Auto",
                                    Label("Supplier balance after")
                                        .TextColor(BrandTheme.TextMuted)
                                        .FontSize(10)
                                        .GridColumn(0),
                                    Label(UiHelpers.Money(supplierBalanceAfter, currency))
                                        .TextColor(BrandTheme.TextSecondary)
                                        .FontSize(11)
                                        .FontAttributes(FontAttributes.Bold)
                                        .GridColumn(1)
                                )
                                : null
                        ).Padding(10)
                    )
                    .BackgroundColor(BrandTheme.SurfaceSubtle)
                    .StrokeThickness(0)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius)),

                    new ShinyButton()
                        .Text(submitting
                            ? "Posting…"
                            : grandTotal < 0m
                                ? $"Post Return · {UiHelpers.Money(Math.Abs(grandTotal), currency)}"
                                : $"Post Receiving · {UiHelpers.Money(grandTotal, currency)}")
                        .Type(grandTotal < 0m ? ButtonType.Critical : ButtonType.Primary)
                        .Appearance(ButtonAppearance.Filled)
                        .IsBusy(submitting)
                        .IsEnabled(lines.Count > 0 && supplierId.HasValue && locationId.HasValue && !submitting)
                        .HeightRequest(44)
                        .HFill()
                        .OnClicked(SubmitReceiveAsync)
                ),
                padding: 14);

        VisualNode RenderRecentReceipts()
        {
            var compact = _tier == LayoutTier.Phone;
            var splitDesktop = _tier != LayoutTier.Phone;

            IReadOnlyList<DataGridColumn> BuildReceiptCols()
            {
                var cols = new List<DataGridColumn>
                {
                    new()
                    {
                        Title = "Receipt #",
                        PropertyName = nameof(ReceiptRow.Number),
                        Width = new GridLength(1.15, GridUnitType.Star),
                        ValueGetter = x => ((ReceiptRow)x).Number
                    }
                };
                if (!compact)
                {
                    cols.Add(new()
                    {
                        Title = "Date",
                        PropertyName = nameof(ReceiptRow.At),
                        Width = new GridLength(1.15, GridUnitType.Star),
                        ValueGetter = x => ((ReceiptRow)x).At,
                        TextFormatter = v => v is DateTimeOffset dt ? dt.ToLocalTime().ToString("MMM d, HH:mm") : "—"
                    });
                }
                cols.Add(new()
                {
                    Title = "Supplier",
                    PropertyName = nameof(ReceiptRow.Supplier),
                    Width = new GridLength(1.5, GridUnitType.Star),
                    ValueGetter = x => ((ReceiptRow)x).Supplier
                });
                cols.Add(new()
                {
                    Title = "Total",
                    PropertyName = nameof(ReceiptRow.Total),
                    Width = new GridLength(1.0, GridUnitType.Star),
                    Alignment = DataGridCellAlignment.End,
                    ValueGetter = x => ((ReceiptRow)x).Total,
                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                });
                cols.Add(new()
                {
                    Title = "Due",
                    PropertyName = nameof(ReceiptRow.Id),
                    Width = new GridLength(0.95, GridUnitType.Star),
                    Alignment = DataGridCellAlignment.End,
                    ValueGetter = x => ((ReceiptRow)x).Total - ((ReceiptRow)x).Paid,
                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                    CellStyle = x => x is ReceiptRow r
                        ? new DataGridCellStyle
                        {
                            TextColor = (r.Total - r.Paid) > 0m ? BrandTheme.Warning : BrandTheme.Success,
                            FontAttributes = (r.Total - r.Paid) > 0m ? FontAttributes.Bold : FontAttributes.None
                        }
                        : null
                });
                return cols;
            }

            if (!splitDesktop && selectedReceiptId.HasValue)
            {
                return new PurchaseReceiptPanel()
                    .ReceiptId(selectedReceiptId.Value)
                    .Tier(_tier)
                    .OnClose(() => setSelectedReceiptId(null))
                    .WithKey($"receiving:receipts:detail:{selectedReceiptId.Value}");
            }

            var filteredReceipts = string.IsNullOrWhiteSpace(receiptSearch)
                ? recentReceipts
                : recentReceipts.Where(r =>
                    r.Number.Contains(receiptSearch.Trim(), StringComparison.OrdinalIgnoreCase)
                    || r.Supplier.Contains(receiptSearch.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            var recTotalSum = filteredReceipts.Sum(r => r.Total);
            var recPaidSum = filteredReceipts.Sum(r => r.Paid);
            var recDueSum = recTotalSum - recPaidSum;

            var gridNode = Grid("Auto,Auto,*", "*",
                VStack(8,
                    Grid("Auto", "*,Auto",
                        Label($"Recent Receipts ({filteredReceipts.Count})")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(15)
                            .FontAttributes(FontAttributes.Bold)
                            .VCenter()
                            .GridColumn(0),
                        new ShinyButton()
                            .Text(loadingReceipts ? "Refreshing…" : "Refresh")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .IsBusy(loadingReceipts)
                            .HeightRequest(34)
                            .OnClicked(LoadRecentReceiptsAsync)
                            .GridColumn(1)
                    ),
                    new ShinyTextEntry()
                        .Placeholder("Search receipt # or supplier…")
                        .Text(receiptSearch)
                        .OnTextChanged((_, e) => setReceiptSearch(e.NewTextValue ?? string.Empty))
                        .HeightRequest(40)
                ).GridRow(0),

                Grid("Auto", "*,*,*",
                    UiHelpers.KpiTile("Total", UiHelpers.ShortMoney(recTotalSum, currency), $"{filteredReceipts.Count} receipts", BrandTheme.Primary, compact).GridColumn(0),
                    UiHelpers.KpiTile("Paid", UiHelpers.ShortMoney(recPaidSum, currency), "Settled", BrandTheme.Success, compact).GridColumn(1),
                    UiHelpers.KpiTile("Due", UiHelpers.ShortMoney(recDueSum, currency), "Outstanding", recDueSum > 0 ? BrandTheme.Warning : BrandTheme.Success, compact).GridColumn(2)
                ).ColumnSpacing(8).GridRow(1),

                new ShinyDataGrid<ReceiptRow>()
                    .ItemsSource(filteredReceipts)
                    .Columns($"receiving:receipts:{_tier}:{currency}:{BrandTheme.IsDark}", BuildReceiptCols)
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Menu)
                    .SelectionMode(DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(compact)
                    .IsLoading(loadingReceipts)
                    .EmptyText("No purchase receipts match")
                    .OnItemSelected(row =>
                    {
                        if (row is not null) setSelectedReceiptId(row.Id);
                    })
                    .GridRow(2)
            ).RowSpacing(10);

            if (splitDesktop && selectedReceiptId.HasValue)
            {
                return Grid("*", "1.05*,1.15*",
                    gridNode.GridColumn(0),
                    new PurchaseReceiptPanel()
                        .ReceiptId(selectedReceiptId.Value)
                        .Tier(_tier)
                        .OnClose(() => setSelectedReceiptId(null))
                        .GridColumn(1)
                ).ColumnSpacing(14).WithKey($"receiving:receipts:split:{selectedReceiptId.Value}");
            }

            return gridNode.WithKey("receiving:receipts:list");
        }

        VisualNode RenderPurchaseBody()
        {
            if (_tier == LayoutTier.Phone)
            {
                return ScrollView(
                    VStack(12,
                        RenderItemsFirstLeftContent(),
                        RenderReceiptSidebarContent()
                    )
                    .Padding(0, 0, 0, 16)
                );
            }

            return Grid("*", $"*,{sidebarWidth}",
                ScrollView(
                    Grid(RenderItemsFirstLeftContent()).Padding(0, 0, 4, 16)
                ).GridColumn(0),
                ScrollView(
                    Grid(RenderReceiptSidebarContent()).Padding(0, 0, 0, 16)
                ).GridColumn(1)
            ).ColumnSpacing(14);
        }

        return Grid("*", "*",
            Grid("Auto,Auto,Auto,*", "*",
                new ButtonGroup(
                [
                    new ShinyButton().Text("New Purchase").HeightRequest(38).FontSize(12),
                    new ShinyButton().Text("Recent Receipts").HeightRequest(38).FontSize(12)
                ])
                .SelectionMode(ButtonGroupSelectionMode.Single)
                .SelectedIndex(mode == "receipts" ? 1 : 0)
                .SelectedAppearance(ButtonAppearance.Filled)
                .UnselectedAppearance(ButtonAppearance.Outlined)
                .CornerRadius(10)
                .HFill()
                .OnSelectionChanged((_, e) =>
                {
                    var next = e.SelectedIndex == 1 ? "receipts" : "receive";
                    if (next != mode) setMode(next);
                })
                .GridRow(0),

                lastPostedLabels is { } labelBatch
                    ? Border(
                        Grid("Auto", "*,Auto,Auto",
                            Label($"Posted #{labelBatch.Number} · Print barcode labels for {labelBatch.Lines.Count} line(s)?")
                                .TextColor(BrandTheme.SuccessSoftFg)
                                .FontSize(12)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(0),
                            new ShinyButton()
                                .Text("Print Barcode Labels")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .HeightRequest(32)
                                .OnClicked(() => _ = PrintPostedLabelsAsync(labelBatch))
                                .GridColumn(1),
                            Button("×", () => setLastPostedLabels(null))
                                .BackgroundColor(Colors.Transparent)
                                .TextColor(BrandTheme.SuccessSoftFg)
                                .WidthRequest(28)
                                .HeightRequest(32)
                                .GridColumn(2)
                        ).Padding(12, 8)
                    )
                    .BackgroundColor(BrandTheme.SuccessSoft)
                    .Stroke(BrandTheme.SuccessSoftBorder)
                    .StrokeThickness(1)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                    .Margin(0, 8, 0, 0)
                    .GridRow(1)
                    : BoxView().WidthRequest(0).HeightRequest(0).GridRow(1),

                error is not null
                    ? UiHelpers.ErrorBanner(error).Margin(0, 8, 0, 0).GridRow(2)
                    : BoxView().WidthRequest(0).HeightRequest(0).GridRow(2),

                Grid("*", "*",
                    (mode == "receipts" ? RenderRecentReceipts() : RenderPurchaseBody())
                        .WithKey($"receiving:{mode}")
                )
                .Margin(0, 10, 0, 0)
                .GridRow(3)
            )
            .Padding(pad),

            showCameraScanner
                ? new BarcodeScannerModal()
                    .Title("Scan Item to Receive")
                    .ContinuousDefault(true)
                    .OnScanned(code => _ = HandleCameraBarcodeAsync(code))
                    .OnClose(() => setShowCameraScanner(false))
                    .WithKey("receiving:scanner")
                : null
        );
    }
}
