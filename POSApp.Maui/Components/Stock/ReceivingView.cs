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
    [Inject] DeviceEssentials _essentials;
    [Inject] IDialogService? _dialogs;
    [Inject] IToaster? _toaster;

    private const string DraftKey = "receiving-draft";

    private sealed record PurchaseLine(Guid Key, ItemRow Product, string QuantityText, string CostText, bool IsReturn = false);

    private sealed record SplitPaymentRow(Guid Id, PaymentMethod Method, string AmountText);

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
        var pad = _tier == LayoutTier.Phone ? 14 : 20;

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
        var (newProdCategoryId, setNewProdCategoryId) = UseState<int?>(null);
        var (creatingProduct, setCreatingProduct) = UseState(false);

        var (locationId, setLocationId) = UseState<int?>(null);
        var (invoice, setInvoice) = UseState(string.Empty);
        var (allowDuplicateInvoice, setAllowDuplicateInvoice) = UseState(false);
        var (notes, setNotes) = UseState(string.Empty);
        var (lines, setLines) = UseState<List<PurchaseLine>>([]);

        var (extraCostText, setExtraCostText) = UseState(string.Empty);
        var (landedStrategy, setLandedStrategy) = UseState(LandedCostStrategy.ByValue);

        // Split payments
        var (isSplit, setIsSplit) = UseState(false);
        var (paymentMethod, setPaymentMethod) = UseState(PaymentMethod.Cash);
        var (paymentText, setPaymentText) = UseState(string.Empty);
        var (splitRows, setSplitRows) = UseState<List<SplitPaymentRow>>([
            new(Guid.NewGuid(), PaymentMethod.Cash, string.Empty)
        ]);

        var (searchResults, setSearchResults) = UseState<IReadOnlyList<ItemRow>>([]);
        var (searching, setSearching) = UseState(false);
        var (phonePane, setPhonePane) = UseState("items");
        var (draftRestored, setDraftRestored) = UseState(false);
        var (prefillBanner, setPrefillBanner) = UseState<string?>(null);
        var (requestId, setRequestId) = UseState(Guid.NewGuid());
        var (submitting, setSubmitting) = UseState(false);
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

        async Task LoadRecentReceiptsAsync()
        {
            var cts = RequestCancellation.Replace(receiptsCtsRef, out var ct);
            setLoadingReceipts(true);
            setError(null);
            try
            {
                var list = await _receivingClient.ReceiptsAsync(CancellationToken.None);
                if (!ct.IsCancellationRequested)
                {
                    setRecentReceipts(list);
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    setError($"Unable to load recent receipts. {ex.Message}");
                }
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    setLoadingReceipts(false);
                }
                RequestCancellation.ReleaseOwned(receiptsCtsRef, cts);
            }
        }

        async Task LoadOptionsAsync()
        {
            try
            {
                var optsTask = _receivingClient.OptionsAsync();
                var catsTask = _catalogClient.GetCategoriesAsync(CancellationToken.None);
                await Task.WhenAll(optsTask, catsTask);
                var opts = await optsTask;
                var cats = await catsTask;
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
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                setError($"Unable to load receiving options. {ex.Message}");
            }
        }

        async Task SearchProductsAsync(string q, CancellationToken ct)
        {
            setSearching(true);
            try
            {
                var found = await _receivingClient.SearchAsync(q.Trim(), CancellationToken.None, locationId: null, receivableOnly: true);
                if (!ct.IsCancellationRequested)
                {
                    setSearchResults(found);
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    setError(ex.Message);
                }
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    setSearching(false);
                }
            }
        }

        async Task DebouncedSearchAsync(string q)
        {
            var cts = RequestCancellation.Replace(searchCtsRef, out var ct);
            try
            {
                if (!await RequestCancellation.DelayAsync(220, ct)) return;
                await SearchProductsAsync(q, ct);
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                RequestCancellation.ReleaseOwned(searchCtsRef, cts);
            }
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
            if (state.Payments.Length > 1)
            {
                setIsSplit(true);
                setSplitRows(state.Payments.Select(p => new SplitPaymentRow(
                    Guid.NewGuid(),
                    p.Method,
                    p.Amount.ToString("0.##", CultureInfo.InvariantCulture))).ToList());
            }
            else if (state.Payments.Length == 1)
            {
                setIsSplit(false);
                setPaymentMethod(state.Payments[0].Method);
                setPaymentText(state.Payments[0].Amount.ToString("0.##", CultureInfo.InvariantCulture));
            }
            setDraftRestored(isRestoredDraft);
            setPrefillBanner(bannerText);
        }

        UseEffect(() =>
        {
            _ = LoadOptionsAsync();
            _ = DebouncedSearchAsync(string.Empty);

            // Check Order Intelligence cross-tab prefill first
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
                RequestCancellation.CancelSlot(searchCtsRef);
                RequestCancellation.CancelSlot(receiptsCtsRef);
            };
        }, []);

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
            PaymentMethod method,
            string payText)
        {
            if (curLines.Count == 0 && string.IsNullOrWhiteSpace(inv) && string.IsNullOrWhiteSpace(nts))
            {
                return;
            }
            var payments = isSplit
                ? splitRows
                    .Select(r => new PaymentInput(r.Method, ParseDecimal(r.AmountText)))
                    .Where(p => p.Amount > 0m)
                    .ToArray()
                : (ParseDecimal(payText) > 0m ? [new PaymentInput(method, ParseDecimal(payText))] : Array.Empty<PaymentInput>());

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
            setPaymentText(string.Empty);
            setIsSplit(false);
            setSplitRows([new(Guid.NewGuid(), PaymentMethod.Cash, string.Empty)]);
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
            PersistDraft(supplierId, locationId, invoice, allowDuplicateInvoice, notes, next, paymentMethod, paymentText);
            _essentials.HapticClick();
        }

        void UpdateLine(Guid key, string? qtyText = null, string? costText = null, bool? isReturn = null)
        {
            var next = lines.Select(l => l.Key == key
                ? l with
                {
                    QuantityText = qtyText ?? l.QuantityText,
                    CostText = costText ?? l.CostText,
                    IsReturn = isReturn ?? l.IsReturn
                }
                : l).ToList();
            setLines(next);
            PersistDraft(supplierId, locationId, invoice, allowDuplicateInvoice, notes, next, paymentMethod, paymentText);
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
            PersistDraft(supplierId, locationId, invoice, allowDuplicateInvoice, notes, next, paymentMethod, paymentText);
        }

        void RemoveLine(Guid key)
        {
            var next = lines.Where(l => l.Key != key).ToList();
            setLines(next);
            PersistDraft(supplierId, locationId, invoice, allowDuplicateInvoice, notes, next, paymentMethod, paymentText);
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
            try
            {
                var phone = string.IsNullOrWhiteSpace(newSupPhone) ? null : newSupPhone.Trim();
                var opening = ParseDecimal(newSupDueText);
                var id = await _receivingClient.AddSupplierAsync(new SupplierInput(name, phone, opening));
                await LoadOptionsAsync();
                _essentials.HapticClick();
                setSupplierId(id);
                setShowNewSupplier(false);
                setNewSupName(string.Empty);
                setNewSupPhone(string.Empty);
                setNewSupDueText(string.Empty);
                if (_toaster is not null) await _toaster.SuccessAsync($"Supplier '{name}' added");
            }
            catch (Exception ex)
            {
                setError($"Unable to add supplier. {ex.Message}");
            }
            finally
            {
                setCreatingSupplier(false);
            }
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
            try
            {
                var id = await _receivingClient.AddLocationAsync(new LocationInput(name));
                await LoadOptionsAsync();
                _essentials.HapticClick();
                setLocationId(id);
                setShowNewLocation(false);
                setNewLocName(string.Empty);
                if (_toaster is not null) await _toaster.SuccessAsync($"Location '{name}' added");
            }
            catch (Exception ex)
            {
                setError($"Unable to add location. {ex.Message}");
            }
            finally
            {
                setCreatingLocation(false);
            }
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
            try
            {
                var barcode = string.IsNullOrWhiteSpace(newProdBarcode) ? null : newProdBarcode.Trim();
                var created = await _receivingClient.SaveProductAsync(new ProductInput
                {
                    Name = name,
                    Barcode = barcode,
                    GenerateBarcodeWhenEmpty = barcode is null,
                    Unit = string.IsNullOrWhiteSpace(newProdUnit) ? "piece" : newProdUnit.Trim(),
                    SellingPrice = ParseDecimal(newProdPrice),
                    CostPrice = ParseDecimal(newProdCost),
                    CategoryId = catId,
                    SupplierId = supId
                });
                _essentials.HapticClick();
                setShowNewProduct(false);
                setNewProdName(string.Empty);
                setNewProdBarcode(string.Empty);
                setNewProdUnit("piece");
                setNewProdPrice(string.Empty);
                setNewProdCost(string.Empty);
                AddLine(created);
                if (_toaster is not null) await _toaster.SuccessAsync($"Added '{created.Name}' to receipt");
            }
            catch (Exception ex)
            {
                setError($"Unable to create product. {ex.Message}");
            }
            finally
            {
                setCreatingProduct(false);
            }
        }

        // Landed Cost allocation only across positive purchase lines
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

        var totalAllocatedPaid = isSplit
            ? splitRows.Sum(r => ParseDecimal(r.AmountText))
            : ParseDecimal(paymentText);
        var netPayable = Math.Max(0m, grandTotal);
        var paidNow = grandTotal < 0m ? 0m : Math.Min(netPayable, totalAllocatedPaid);
        var addedToDue = grandTotal < 0m ? grandTotal : Math.Max(0m, netPayable - paidNow);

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
            if (allowDuplicateInvoice && !string.IsNullOrWhiteSpace(invoice) && string.IsNullOrWhiteSpace(notes))
            {
                setError("Add a note explaining the additional delivery when Allow Duplicate Invoice is checked.");
                return;
            }

            var supName = options?.Suppliers.FirstOrDefault(s => s.Id == supplierId.Value)?.Name ?? "Supplier";
            var locName = options?.Locations.FirstOrDefault(l => l.Id == locationId.Value)?.Name ?? "Location";
            var labelVerb = grandTotal < 0m ? "Supplier Return" : "Purchase Receiving";

            if (_dialogs is not null)
            {
                var ok = await _dialogs.Confirm(
                    $"Confirm {labelVerb}",
                    $"{lines.Count} line(s) for {supName} at {locName}\nTotal: {UiHelpers.Money(grandTotal, currency)}\nPaid: {UiHelpers.Money(paidNow, currency)}\nDue Change: {UiHelpers.Money(addedToDue, currency)}",
                    grandTotal < 0m ? "Post Return" : "Receive Stock",
                    "Cancel");
                if (!ok) return;
            }

            setSubmitting(true); setError(null);
            try
            {
                var receiveLines = lines.Select(l =>
                {
                    var absQty = ParseDecimal(l.QuantityText);
                    var signedQty = l.IsReturn ? -absQty : absQty;
                    var unitCost = !l.IsReturn && allocMap.TryGetValue(l.Key, out var alloc)
                        ? alloc.AdjustedUnitCost
                        : ParseDecimal(l.CostText);
                    return new ReceiveLine(l.Product.Id, signedQty, unitCost);
                }).ToList();

                PaymentInput[] paymentsPayload;
                var primaryMethod = paymentMethod;
                if (grandTotal < 0m)
                {
                    paymentsPayload = [];
                }
                else if (isSplit)
                {
                    paymentsPayload = splitRows
                        .Select(r => new PaymentInput(r.Method, ParseDecimal(r.AmountText)))
                        .Where(p => p.Amount > 0m)
                        .ToArray();
                    if (paymentsPayload.Length > 0) primaryMethod = paymentsPayload[0].Method;
                }
                else
                {
                    paymentsPayload = paidNow > 0m ? [new PaymentInput(paymentMethod, paidNow)] : [];
                }

                DateOnly? effectiveWorkingDate = options?.WorkingDate;
                if (options?.CanBackdate == true && backdateEnabled
                    && DateOnly.TryParseExact(workingDateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedWd))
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

                var result = await _receivingClient.ReceiveAsync(cmd);
                _essentials.HapticLongPress();
                ClearDraftAndReset();
                await LoadOptionsAsync();
                if (_toaster is not null)
                {
                    await _toaster.SuccessAsync($"Posted #{result.Number} · {UiHelpers.Money(result.Total, currency)}");
                }
            }
            catch (Exception ex)
            {
                setError($"Receiving failed. {ex.Message}");
            }
            finally
            {
                setSubmitting(false);
            }
        }

        var selectedSupplier = options?.Suppliers.FirstOrDefault(s => s.Id == supplierId);

        VisualNode RenderSearchPane() =>
            Grid("Auto,Auto,*", "*",
                new ShinyFlexLayout([
                    UiHelpers.Chip("Purchase (+)", entryType == "purchase", () => setEntryType("purchase")),
                    UiHelpers.Chip("Supplier Return (−)", entryType == "return", () => setEntryType("return")),
                    new ShinyButton()
                        .Text(showNewProduct ? "Close New" : "+ New Product")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Tonal)
                        .HeightRequest(34)
                        .OnClicked(() => setShowNewProduct(!showNewProduct))
                ])
                .Wrap(FlexWrap.Wrap)
                .ColumnSpacing(6)
                .RowSpacing(6)
                .GridRow(0),

                VStack(8,
                    new ShinyTextEntry()
                        .Placeholder("Search receivable products by name or barcode…")
                        .Text(queryRef.Current)
                        .OnTextChanged((_, e) =>
                        {
                            queryRef.Current = e.NewTextValue ?? string.Empty;
                            _ = DebouncedSearchAsync(queryRef.Current);
                        })
                        .HeightRequest(44),
                    showNewProduct
                        ? Border(
                            VStack(7,
                                Label("Quick-Create Product").TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                                Grid("Auto", "1.4*,1*",
                                    new ShinyTextEntry().Placeholder("Name *").Text(newProdName).OnTextChanged((_, e) => setNewProdName(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                                    new ShinyTextEntry().Placeholder("Barcode (auto)").Text(newProdBarcode).OnTextChanged((_, e) => setNewProdBarcode(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(1)
                                ).ColumnSpacing(6),
                                Grid("Auto", "*,*,*",
                                    new ShinyTextEntry().Placeholder("Unit").Text(newProdUnit).OnTextChanged((_, e) => setNewProdUnit(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                                    new ShinyTextEntry().Placeholder("Price").Text(newProdPrice).OnTextChanged((_, e) => setNewProdPrice(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(1),
                                    new ShinyTextEntry().Placeholder("Cost").Text(newProdCost).OnTextChanged((_, e) => setNewProdCost(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(2)
                                ).ColumnSpacing(6),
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
                                    .HeightRequest(38)
                                    .OnClicked(CreateProductInlineAsync)
                            ).Padding(10)
                        )
                        .BackgroundColor(BrandTheme.CardElevated)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                        : null
                )
                .GridRow(1),

                new ShinyVirtualizedGrid<ItemRow>()
                    .ItemsSource(searchResults)
                    .ColumnCount(1)
                    .ItemSpacing(8)
                    .CellPadding(new Thickness(0))
                    .EmptyText(searching ? "Searching products…" : "No receivable products found")
                    .RenderItem(item =>
                    {
                        var meta = string.IsNullOrWhiteSpace(item.Barcode) ? item.Unit : $"{item.Barcode} · {item.Unit}";
                        var recAttrs = item.Attributes.Where(a => a.ShowInReceiving && !string.IsNullOrWhiteSpace(a.Value)).Take(3).ToArray();
                        return Border(
                            Grid("Auto", "*,Auto",
                                VStack(2,
                                    Label(item.Name)
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(13)
                                        .FontAttributes(FontAttributes.Bold)
                                        .LineBreakMode(LineBreakMode.TailTruncation),
                                    Label(meta)
                                        .TextColor(BrandTheme.TextMuted)
                                        .FontSize(11)
                                        .LineBreakMode(LineBreakMode.TailTruncation),
                                    recAttrs.Length > 0
                                        ? HStack(4,
                                            recAttrs.Select(a =>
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
                                        )
                                        : null
                                )
                                .VCenter()
                                .GridColumn(0),
                                VStack(2,
                                    Label(item.Cost.HasValue ? UiHelpers.Money(item.Cost.Value, currency) : "No cost")
                                        .TextColor(BrandTheme.PrimaryText)
                                        .FontSize(12)
                                        .FontAttributes(FontAttributes.Bold)
                                        .HorizontalTextAlignment(TextAlignment.End),
                                    Label(entryType == "return" ? "− Return" : "+ Receive")
                                        .TextColor(entryType == "return" ? BrandTheme.Warning : BrandTheme.Success)
                                        .FontSize(11)
                                        .FontAttributes(FontAttributes.Bold)
                                        .HorizontalTextAlignment(TextAlignment.End)
                                )
                                .VCenter()
                                .GridColumn(1)
                            )
                            .ColumnSpacing(10)
                            .Padding(12, 9)
                        )
                        .BackgroundColor(BrandTheme.CardSurface)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius));
                    }, renderKey: $"{currency}:{entryType}")
                    .OnItemSelected(AddLine)
                    .GridRow(2)
            )
            .RowSpacing(10);

        VisualNode RenderOrderPane() =>
            ScrollView(
                VStack(12,
                    UiHelpers.Card(
                        VStack(12,
                            // Header
                            Grid("Auto", "*,Auto",
                                new ShinyFlexLayout([
                                    Label("Purchase Receiving")
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(15)
                                        .FontAttributes(FontAttributes.Bold),
                                    draftRestored
                                        ? new PillView().Text("Draft Restored").Type(PillType.Warning).FontSize(10)
                                        : null,
                                    options?.WorkingDate is { } wd
                                        ? new PillView().Text(wd.ToString("yyyy-MM-dd")).Type(PillType.Info).FontSize(10)
                                        : null
                                ])
                                .Wrap(FlexWrap.Wrap)
                                .ColumnSpacing(8)
                                .RowSpacing(4)
                                .GridColumn(0),

                                (draftRestored || lines.Count > 0)
                                    ? new ShinyButton()
                                        .Text("Clear")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Text)
                                        .HeightRequest(30)
                                        .OnClicked(ClearDraftAndReset)
                                        .GridColumn(1)
                                    : null
                            ),

                            prefillBanner is not null
                                ? Border(
                                    Grid("Auto", "*,Auto",
                                        Label(prefillBanner)
                                            .TextColor(BrandTheme.PrimarySoftFg)
                                            .FontSize(12)
                                            .FontAttributes(FontAttributes.Bold)
                                            .VCenter()
                                            .GridColumn(0),
                                        Label("×")
                                            .TextColor(BrandTheme.PrimarySoftFg)
                                            .FontSize(15)
                                            .FontAttributes(FontAttributes.Bold)
                                            .Padding(8, 0)
                                            .OnTapped(() => setPrefillBanner(null))
                                            .GridColumn(1)
                                    ).Padding(12, 8)
                                )
                                .BackgroundColor(BrandTheme.PrimarySoft)
                                .Stroke(BrandTheme.PrimarySoftBorder)
                                .StrokeThickness(1)
                                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                                : null,

                            error is not null ? UiHelpers.ErrorBanner(error) : null,

                            // Searchable Supplier Picker (untruncated!) + New Supplier
                            VStack(6,
                                Grid("Auto", "*,Auto",
                                    new SearchablePicker<SupplierOption>()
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
                                            PersistDraft(id, locationId, invoice, allowDuplicateInvoice, notes, lines, paymentMethod, paymentText);
                                        })
                                        .GridColumn(0),
                                    new ShinyButton()
                                        .Text(showNewSupplier ? "Cancel" : "+ Supplier")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Tonal)
                                        .HeightRequest(40)
                                        .Margin(6, 0, 0, 0)
                                        .OnClicked(() => setShowNewSupplier(!showNewSupplier))
                                        .GridColumn(1)
                                ),

                                showNewSupplier
                                    ? Border(
                                        VStack(7,
                                            new ShinyTextEntry().Placeholder("Supplier Name *").Text(newSupName).OnTextChanged((_, e) => setNewSupName(e.NewTextValue ?? string.Empty)).HeightRequest(40),
                                            Grid("Auto", "*,*",
                                                new ShinyTextEntry().Placeholder("Phone").Text(newSupPhone).OnTextChanged((_, e) => setNewSupPhone(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                                                new ShinyTextEntry().Placeholder("Opening Due").Text(newSupDueText).OnTextChanged((_, e) => setNewSupDueText(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(1)
                                            ).ColumnSpacing(8),
                                            new ShinyButton()
                                                .Text(creatingSupplier ? "Saving…" : "Save Supplier")
                                                .Type(ButtonType.Primary)
                                                .Appearance(ButtonAppearance.Filled)
                                                .IsBusy(creatingSupplier)
                                                .HeightRequest(38)
                                                .OnClicked(CreateSupplierAsync)
                                        ).Padding(10)
                                    )
                                    .BackgroundColor(BrandTheme.CardElevated)
                                    .Stroke(BrandTheme.CardBorder)
                                    .StrokeThickness(1)
                                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                                    : null,

                                selectedSupplier is not null
                                    ? new PillView()
                                        .Text($"Payable Balance: {UiHelpers.Money(selectedSupplier.Balance, currency)}")
                                        .Type(selectedSupplier.Balance > 0m ? PillType.Warning : PillType.Success)
                                        .FontSize(10)
                                        .HStart()
                                    : null
                            ),

                            // Location chips + inline + New Location + Admin Backdating
                            VStack(6,
                                Grid("Auto", "*,Auto",
                                    Label("Receiving Location")
                                        .TextColor(BrandTheme.TextSecondary)
                                        .FontSize(11)
                                        .FontAttributes(FontAttributes.Bold)
                                        .VCenter()
                                        .GridColumn(0),
                                    new ShinyButton()
                                        .Text(showNewLocation ? "Cancel" : "+ New Location")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Text)
                                        .HeightRequest(28)
                                        .OnClicked(() => setShowNewLocation(!showNewLocation))
                                        .GridColumn(1)
                                ),
                                showNewLocation
                                    ? Grid("Auto", "*,Auto",
                                        new ShinyTextEntry()
                                            .Placeholder("Location name…")
                                            .Text(newLocName)
                                            .OnTextChanged((_, e) => setNewLocName(e.NewTextValue ?? string.Empty))
                                            .HeightRequest(38)
                                            .GridColumn(0),
                                        new ShinyButton()
                                            .Text(creatingLocation ? "Adding…" : "Add")
                                            .Type(ButtonType.Primary)
                                            .Appearance(ButtonAppearance.Filled)
                                            .IsBusy(creatingLocation)
                                            .HeightRequest(38)
                                            .Margin(6, 0, 0, 0)
                                            .OnClicked(CreateLocationInlineAsync)
                                            .GridColumn(1)
                                    )
                                    : null,
                                new ShinyFlexLayout([
                                    ..(options?.Locations ?? []).Select(loc =>
                                        UiHelpers.Chip(loc.Name, locationId == loc.Id, () =>
                                        {
                                            setLocationId(loc.Id);
                                            PersistDraft(supplierId, loc.Id, invoice, allowDuplicateInvoice, notes, lines, paymentMethod, paymentText);
                                        }))
                                ])
                                .Wrap(FlexWrap.Wrap)
                                .ColumnSpacing(6)
                                .RowSpacing(6),
                                options?.CanBackdate == true
                                    ? new ShinyFlexLayout(
                                        new VisualNode?[]
                                        {
                                            UiHelpers.Chip(backdateEnabled ? "Backdating ON" : "Admin Backdate", backdateEnabled, () => setBackdateEnabled(!backdateEnabled)),
                                            backdateEnabled
                                                ? new ShinyTextEntry()
                                                    .Placeholder("YYYY-MM-DD")
                                                    .Text(workingDateText)
                                                    .OnTextChanged((_, e) => setWorkingDateText(e.NewTextValue ?? string.Empty))
                                                    .WidthRequest(140)
                                                    .HeightRequest(34)
                                                : null
                                        }.OfType<VisualNode>().ToArray())
                                    .Wrap(FlexWrap.Wrap)
                                    .ColumnSpacing(8)
                                    .RowSpacing(6)
                                    : null
                            ),

                            // Invoice, Allow Duplicate, Notes
                            VStack(6,
                                Grid("Auto", "*,*",
                                    new ShinyTextEntry()
                                        .Placeholder("Invoice # (optional)")
                                        .Text(invoice)
                                        .OnTextChanged((_, e) =>
                                        {
                                            var v = e.NewTextValue ?? string.Empty;
                                            setInvoice(v);
                                            PersistDraft(supplierId, locationId, v, allowDuplicateInvoice, notes, lines, paymentMethod, paymentText);
                                        })
                                        .HeightRequest(40)
                                        .GridColumn(0),
                                    new ShinyTextEntry()
                                        .Placeholder(allowDuplicateInvoice ? "Notes (required for duplicate)" : "Notes (optional)")
                                        .Text(notes)
                                        .OnTextChanged((_, e) =>
                                        {
                                            var v = e.NewTextValue ?? string.Empty;
                                            setNotes(v);
                                            PersistDraft(supplierId, locationId, invoice, allowDuplicateInvoice, v, lines, paymentMethod, paymentText);
                                        })
                                        .HeightRequest(40)
                                        .GridColumn(1)
                                ).ColumnSpacing(8),

                                HStack(8,
                                    UiHelpers.Chip(
                                        allowDuplicateInvoice ? "☑ Allow Duplicate Invoice" : "☐ Allow Duplicate Invoice",
                                        allowDuplicateInvoice,
                                        () =>
                                        {
                                            var next = !allowDuplicateInvoice;
                                            setAllowDuplicateInvoice(next);
                                            PersistDraft(supplierId, locationId, invoice, next, notes, lines, paymentMethod, paymentText);
                                        })
                                )
                            ),

                            // Purchase Lines
                            VStack(6,
                                Label($"Purchase Lines ({lines.Count})")
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(13)
                                    .FontAttributes(FontAttributes.Bold),

                                lines.Count == 0
                                    ? UiHelpers.EmptyState("No purchase lines", "Tap items on the left to add them as purchases or supplier returns.")
                                    : VStack(8,
                                        lines.Select(line =>
                                        {
                                            var alloc = !line.IsReturn && allocMap.TryGetValue(line.Key, out var a) ? a : null;
                                            var baseLineTotal = ParseDecimal(line.QuantityText) * ParseDecimal(line.CostText);
                                            var lineTotal = line.IsReturn ? -baseLineTotal : (alloc?.AdjustedLineTotal ?? baseLineTotal);
                                            var adjUnit = alloc?.AdjustedUnitCost ?? ParseDecimal(line.CostText);
                                            return Border(
                                                VStack(8,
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
                                                            HStack(6,
                                                                Label($"Total {UiHelpers.Money(lineTotal, currency)}")
                                                                    .TextColor(line.IsReturn ? BrandTheme.WarningSoftFg : BrandTheme.TextSecondary)
                                                                    .FontSize(11),
                                                                !line.IsReturn && extraCost > 0m
                                                                    ? new PillView().Text($"Adj {adjUnit:N2}").Type(PillType.Info).FontSize(9)
                                                                    : null
                                                            )
                                                        ).GridColumn(0),

                                                        HStack(8,
                                                            Label(line.IsReturn ? "→ Buy" : "→ Ret")
                                                                .TextColor(BrandTheme.PrimaryText)
                                                                .FontSize(10)
                                                                .FontAttributes(FontAttributes.Bold)
                                                                .VCenter()
                                                                .OnTapped(() => UpdateLine(line.Key, isReturn: !line.IsReturn)),
                                                            Label("Remove")
                                                                .TextColor(BrandTheme.Danger)
                                                                .FontSize(11)
                                                                .FontAttributes(FontAttributes.Bold)
                                                                .VCenter()
                                                                .OnTapped(() => RemoveLine(line.Key))
                                                        ).GridColumn(1)
                                                    ),
                                                    Grid("Auto", "Auto,*,*",
                                                        HStack(4,
                                                            StepperBtn("−", () => StepLineQty(line.Key, -1)),
                                                            StepperBtn("+", () => StepLineQty(line.Key, 1))
                                                        ).VCenter().GridColumn(0),
                                                        new ShinyTextEntry()
                                                            .Placeholder("Qty")
                                                            .Text(line.QuantityText)
                                                            .OnTextChanged((_, e) => UpdateLine(line.Key, qtyText: e.NewTextValue ?? string.Empty))
                                                            .HeightRequest(40)
                                                            .GridColumn(1),
                                                        new ShinyTextEntry()
                                                            .Placeholder("Unit Cost")
                                                            .Text(line.CostText)
                                                            .OnTextChanged((_, e) => UpdateLine(line.Key, costText: e.NewTextValue ?? string.Empty))
                                                            .HeightRequest(40)
                                                            .GridColumn(2)
                                                    ).ColumnSpacing(6)
                                                ).Padding(10)
                                            )
                                            .BackgroundColor(line.IsReturn ? BrandTheme.WarningSoft : BrandTheme.CardElevated)
                                            .Stroke(line.IsReturn ? BrandTheme.WarningSoftBorder : BrandTheme.CardBorder)
                                            .StrokeThickness(1)
                                            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
                                        })
                                    )
                            ),

                            // Landed Cost Expander
                            new Expander(
                                VStack(8,
                                    new ShinyTextEntry()
                                        .Placeholder("Extra cost (freight, customs, labor)")
                                        .Text(extraCostText)
                                        .OnTextChanged((_, e) => setExtraCostText(e.NewTextValue ?? string.Empty))
                                        .HeightRequest(40),

                                    new ButtonGroup(
                                    [
                                        new ShinyButton().Text("By Value").HeightRequest(32),
                                        new ShinyButton().Text("By Qty").HeightRequest(32),
                                        new ShinyButton().Text("Equal / Line").HeightRequest(32)
                                    ])
                                    .SelectionMode(ButtonGroupSelectionMode.Single)
                                    .SelectedIndex((int)landedStrategy)
                                    .OnSelectionChanged((_, e) =>
                                    {
                                        if (e.SelectedIndex is >= 0 and <= 2)
                                        {
                                            setLandedStrategy((LandedCostStrategy)e.SelectedIndex);
                                        }
                                    }),

                                    extraCost > 0m
                                        ? VStack(4,
                                            UiHelpers.InfoRow("Requested", UiHelpers.Money(allocation.RequestedExtraCost, currency)),
                                            UiHelpers.InfoRow("Applied", UiHelpers.Money(allocation.EffectiveAppliedTotal, currency)),
                                            allocation.RoundingDifference != 0m
                                                ? Label($"Rounding diff: {allocation.RoundingDifference:+0.00;-0.00;0.00} {currency}")
                                                    .TextColor(BrandTheme.WarningSoftFg)
                                                    .FontSize(11)
                                                : null
                                        )
                                        : Label("Allocated across positive purchase lines only.")
                                            .TextColor(BrandTheme.TextMuted)
                                            .FontSize(11)
                                ).Padding(10)
                            )
                            .HeaderText("Landed Cost Allocation")
                            .HeaderDetail(extraCost > 0m ? $"+{UiHelpers.Money(allocation.EffectiveAppliedTotal, currency)} applied" : "Freight, customs & labor")
                            .HeaderBackgroundColor(BrandTheme.SurfaceSubtle)
                            .ContentBackgroundColor(BrandTheme.CardElevated)
                            .BorderColor(BrandTheme.CardBorder)
                            .BorderThickness(1)
                            .CornerRadius(BrandTheme.ControlRadius),

                            // Payment Section with wrapping ShinyFlexLayout + Split Payments
                            VStack(8,
                                Grid("Auto", "*,Auto",
                                    Label("Supplier Payment")
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(13)
                                        .FontAttributes(FontAttributes.Bold)
                                        .VCenter()
                                        .GridColumn(0),
                                    grandTotal >= 0m
                                        ? UiHelpers.Chip(isSplit ? "Single Pay" : "Split Pay", isSplit, () =>
                                        {
                                            var next = !isSplit;
                                            setIsSplit(next);
                                            if (next && splitRows.Count == 1 && !string.IsNullOrWhiteSpace(paymentText))
                                            {
                                                setSplitRows([new(Guid.NewGuid(), paymentMethod, paymentText)]);
                                            }
                                        }).GridColumn(1)
                                        : null
                                ),

                                grandTotal < 0m
                                    ? Label("Net supplier return credits the supplier payable balance automatically.")
                                        .TextColor(BrandTheme.TextMuted)
                                        .FontSize(11)
                                    : !isSplit
                                        ? VStack(8,
                                            new ShinyFlexLayout([
                                                ..PaymentMethods.Standard.Select(m =>
                                                    UiHelpers.Chip(PaymentMethods.DisplayName(m), paymentMethod == m, () =>
                                                    {
                                                        setPaymentMethod(m);
                                                        PersistDraft(supplierId, locationId, invoice, allowDuplicateInvoice, notes, lines, m, paymentText);
                                                    }))
                                            ])
                                            .Wrap(FlexWrap.Wrap)
                                            .ColumnSpacing(6)
                                            .RowSpacing(6),
                                            Grid("Auto", "*,Auto,Auto",
                                                new ShinyTextEntry()
                                                    .Placeholder($"Paid now ({netPayable:0.##})")
                                                    .Text(paymentText)
                                                    .OnTextChanged((_, e) =>
                                                    {
                                                        var v = e.NewTextValue ?? string.Empty;
                                                        setPaymentText(v);
                                                        PersistDraft(supplierId, locationId, invoice, allowDuplicateInvoice, notes, lines, paymentMethod, v);
                                                    })
                                                    .HeightRequest(40)
                                                    .GridColumn(0),
                                                new ShinyButton()
                                                    .Text("Pay Full")
                                                    .Type(ButtonType.Secondary)
                                                    .Appearance(ButtonAppearance.Tonal)
                                                    .HeightRequest(40)
                                                    .OnClicked(() =>
                                                    {
                                                        var v = netPayable.ToString("0.##", CultureInfo.InvariantCulture);
                                                        setPaymentText(v);
                                                        PersistDraft(supplierId, locationId, invoice, allowDuplicateInvoice, notes, lines, paymentMethod, v);
                                                    })
                                                    .GridColumn(1),
                                                new ShinyButton()
                                                    .Text("Credit 0")
                                                    .Type(ButtonType.Secondary)
                                                    .Appearance(ButtonAppearance.Outlined)
                                                    .HeightRequest(40)
                                                    .OnClicked(() =>
                                                    {
                                                        setPaymentText("0");
                                                        PersistDraft(supplierId, locationId, invoice, allowDuplicateInvoice, notes, lines, paymentMethod, "0");
                                                    })
                                                    .GridColumn(2)
                                            ).ColumnSpacing(6)
                                        )
                                        : VStack(8,
                                            [
                                                ..splitRows.Select(row =>
                                                Border(
                                                    VStack(6,
                                                        new ShinyFlexLayout([
                                                            ..PaymentMethods.Standard.Select(m =>
                                                                UiHelpers.Chip(PaymentMethods.DisplayName(m), row.Method == m, () =>
                                                                    setSplitRows(splitRows.Select(r => r.Id == row.Id ? r with { Method = m } : r).ToList())))
                                                        ])
                                                        .Wrap(FlexWrap.Wrap)
                                                        .ColumnSpacing(6)
                                                        .RowSpacing(6),
                                                        Grid("Auto", "*,Auto",
                                                            new ShinyTextEntry()
                                                                .Placeholder("Amount")
                                                                .Text(row.AmountText)
                                                                .OnTextChanged((_, e) =>
                                                                {
                                                                    var v = e.NewTextValue ?? string.Empty;
                                                                    setSplitRows(splitRows.Select(r => r.Id == row.Id ? r with { AmountText = v } : r).ToList());
                                                                })
                                                                .HeightRequest(40)
                                                                .GridColumn(0),
                                                            splitRows.Count > 1
                                                                ? new ShinyButton()
                                                                    .Text("Remove")
                                                                    .Type(ButtonType.Critical)
                                                                    .Appearance(ButtonAppearance.Text)
                                                                    .HeightRequest(36)
                                                                    .OnClicked(() => setSplitRows(splitRows.Where(r => r.Id != row.Id).ToList()))
                                                                    .GridColumn(1)
                                                                : null
                                                        ).ColumnSpacing(6)
                                                    ).Padding(8)
                                                )
                                                .BackgroundColor(BrandTheme.CardElevated)
                                                .Stroke(BrandTheme.CardBorder)
                                                .StrokeThickness(1)
                                                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))),
                                            HStack(8,
                                                new ShinyButton()
                                                    .Text("+ Add Split")
                                                    .Type(ButtonType.Secondary)
                                                    .Appearance(ButtonAppearance.Tonal)
                                                    .HeightRequest(34)
                                                    .OnClicked(() => setSplitRows([..splitRows, new(Guid.NewGuid(), PaymentMethod.BankTransfer, string.Empty)])),
                                                new ShinyButton()
                                                    .Text("Fill Remaining")
                                                    .Type(ButtonType.Secondary)
                                                    .Appearance(ButtonAppearance.Outlined)
                                                    .HeightRequest(34)
                                                    .OnClicked(() =>
                                                    {
                                                        var remaining = Math.Max(0m, netPayable - totalAllocatedPaid);
                                                        if (splitRows.Count == 0) return;
                                                        var lastId = splitRows[^1].Id;
                                                        setSplitRows(splitRows.Select(r => r.Id == lastId
                                                            ? r with { AmountText = (ParseDecimal(r.AmountText) + remaining).ToString("0.##", CultureInfo.InvariantCulture) }
                                                            : r).ToList());
                                                    })
                                            )
                                            ]
                                        ),

                                Border(
                                    VStack(4,
                                        UiHelpers.InfoRow("Base Items Total", UiHelpers.Money(baseTotal, currency)),
                                        extraCost > 0m ? UiHelpers.InfoRow("Extra Cost Applied", UiHelpers.Money(allocation.EffectiveAppliedTotal, currency), BrandTheme.Info) : null,
                                        UiHelpers.InfoRow("Grand Total", UiHelpers.Money(grandTotal, currency), BrandTheme.PrimaryText),
                                        grandTotal >= 0m ? UiHelpers.InfoRow("Paid Now", UiHelpers.Money(paidNow, currency), BrandTheme.SuccessSoftFg) : null,
                                        UiHelpers.InfoRow(
                                            grandTotal < 0m ? "Credited to Supplier" : "Added to Supplier Due",
                                            UiHelpers.Money(addedToDue, currency),
                                            addedToDue > 0m ? BrandTheme.WarningSoftFg : BrandTheme.SuccessSoftFg)
                                    ).Padding(12)
                                )
                                .BackgroundColor(BrandTheme.SurfaceSubtle)
                                .StrokeThickness(0)
                                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                            ),

                            new ShinyButton()
                                .Text(submitting
                                    ? "Posting…"
                                    : grandTotal < 0m
                                        ? $"Post Supplier Return · {currency} {Math.Abs(grandTotal):N2}"
                                        : $"Receive Stock · {currency} {grandTotal:N2}")
                                .Type(grandTotal < 0m ? ButtonType.Critical : ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(submitting)
                                .HeightRequest(48)
                                .HFill()
                                .OnClicked(SubmitReceiveAsync)
                        ),
                        padding: 16)
                )
            );

        VisualNode RenderRecentReceipts()
        {
            var compact = _tier == LayoutTier.Phone;
            var splitDesktop = _tier == LayoutTier.Desktop;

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
                    .OnClose(() => setSelectedReceiptId(null));
            }

            var filteredReceipts = string.IsNullOrWhiteSpace(receiptSearch)
                ? recentReceipts
                : recentReceipts.Where(r =>
                    r.Number.Contains(receiptSearch.Trim(), StringComparison.OrdinalIgnoreCase)
                    || r.Supplier.Contains(receiptSearch.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            var recTotalSum = filteredReceipts.Sum(r => r.Total);
            var recPaidSum = filteredReceipts.Sum(r => r.Paid);
            var recDueSum = recTotalSum - recPaidSum;

            var gridNode = Grid("Auto,Auto,Auto,*", "*",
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

                (error is not null ? (VisualNode)UiHelpers.ErrorBanner(error) : BoxView().HeightRequest(0))
                    .GridRow(2),

                new ShinyDataGrid<ReceiptRow>()
                    .ItemsSource(filteredReceipts)
                    .Columns($"receiving:receipts:{_tier}:{currency}:{BrandTheme.IsDark}", BuildReceiptCols)
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Toolbar)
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
                    .GridRow(3)
            ).RowSpacing(10);

            if (splitDesktop)
            {
                return Grid("*", "1.15*,1*",
                    gridNode.GridColumn(0),
                    (selectedReceiptId.HasValue
                        ? (VisualNode)new PurchaseReceiptPanel()
                            .ReceiptId(selectedReceiptId.Value)
                            .Tier(_tier)
                            .OnClose(() => setSelectedReceiptId(null))
                        : UiHelpers.EmptyState("Select a receipt", "Click any purchase receipt on the left to inspect its full line items and totals."))
                        .GridColumn(1)
                ).ColumnSpacing(16);
            }

            return gridNode;
        }

        VisualNode RenderBody()
        {
            if (mode == "receipts")
            {
                return RenderRecentReceipts();
            }

            if (_tier != LayoutTier.Phone)
            {
                return Grid("*", "1*,1.15*",
                    RenderSearchPane().GridColumn(0),
                    RenderOrderPane().GridColumn(1)
                ).ColumnSpacing(16);
            }

            return Grid("Auto,*", "*",
                new ButtonGroup(
                [
                    new ShinyButton().Text("Find Items").HeightRequest(34),
                    new ShinyButton().Text($"Purchase Lines ({lines.Count})").HeightRequest(34)
                ])
                .SelectionMode(ButtonGroupSelectionMode.Single)
                .SelectedIndex(phonePane == "order" ? 1 : 0)
                .OnSelectionChanged((_, e) => setPhonePane(e.SelectedIndex == 1 ? "order" : "items"))
                .GridRow(0),

                (phonePane == "order" ? RenderOrderPane() : RenderSearchPane())
                    .GridRow(1)
            ).RowSpacing(10);
        }

        return Grid("Auto,*", "*",
            new ButtonGroup(
            [
                new ShinyButton().Text("New Purchase").HeightRequest(36),
                new ShinyButton().Text("Recent Receipts").HeightRequest(36)
            ])
            .SelectionMode(ButtonGroupSelectionMode.Single)
            .SelectedIndex(mode == "receipts" ? 1 : 0)
            .OnSelectionChanged((_, e) =>
            {
                var next = e.SelectedIndex == 1 ? "receipts" : "receive";
                if (next != mode) setMode(next);
            })
            .HStart()
            .GridRow(0),

            RenderBody().GridRow(1)
        )
        .RowSpacing(12)
        .Padding(pad);
    }

    private static VisualNode StepperBtn(string text, Action onTap) =>
        Border(
            Label(text)
                .TextColor(BrandTheme.TextPrimary)
                .FontSize(14)
                .FontAttributes(FontAttributes.Bold)
                .HCenter()
                .VCenter()
        )
        .BackgroundColor(BrandTheme.SurfaceSubtle)
        .Stroke(BrandTheme.CardBorder)
        .StrokeThickness(1)
        .StrokeShape(RoundRectangle().CornerRadius(8))
        .WidthRequest(32)
        .HeightRequest(32)
        .OnTapped(onTap);
}
