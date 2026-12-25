using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using POSApp.Client.DTOs;
using POSApp.Client.Enums;
using POSApp.Client.Services;

namespace POSApp.Client.Components;

public partial class SalesEditor
{
    private LocalDraft<SalesEditorState>? Recovery;
    private SalesEditorState DraftState => new(RequestId, SaleRevision, LocationId, CustomerId, Options.WorkingDate,
        Discount, DiscountValid, Notes, Payments.ToArray(), Lines.Select(line => new SalesEditorLine(
            line.Product, line.Quantity, line.Price, line.QuantityValid, line.PriceValid)).ToArray())
    {
        RequiresDelivery = RequiresDelivery,
        DeliveryCharge = DeliveryCharge,
        DeliveryCourier = DeliveryCourier,
        TrackingNumber = TrackingNumber
    };

    private void RestoreDraft(SalesEditorState draft)
    {
        if (draft.RequestId == Guid.Empty || draft.Lines is null || draft.Lines.Length > 100 || draft.Payments is null
            || draft.Lines.Any(line => line is null || line.Product is null))
        {
            throw new InvalidOperationException("This saved draft is incompatible. It has been kept; start a new draft or use the server copy.");
        }
        SaleRevision = draft.Revision;
        RequestId = draft.RequestId;
        if (draft.Lines.Length > 0 && draft.LocationId > 0 && Options.Locations.Any(l => l.Id == draft.LocationId))
        {
            LocationId = draft.LocationId;
        }
        else if (Options.DefaultLocationId.HasValue && Options.Locations.Any(l => l.Id == Options.DefaultLocationId.Value))
        {
            LocationId = Options.DefaultLocationId.Value;
        }
        CustomerId = draft.CustomerId;
        SelectedCustomerData = draft.CustomerId.HasValue ? CustomerCache.GetValueOrDefault(draft.CustomerId.Value) : null;
        if (draft.CustomerId is int draftCustomerId)
        {
            _ = HydrateSelectedCustomerAsync(draftCustomerId);
        }
        if (draft.WorkingDate != Options.WorkingDate)
        {
            Error = "Draft recovered from a different working day. Review the current day before submitting.";
        }
        Discount = draft.Discount;
        DiscountValid = draft.DiscountValid;
        DiscountRevision++;
        RequiresDelivery = Options.OnlineDeliveryEnabled && draft.RequiresDelivery;
        DeliveryCharge = RequiresDelivery ? draft.DeliveryCharge : 0m;
        DeliveryCourier = RequiresDelivery ? draft.DeliveryCourier : null;
        TrackingNumber = RequiresDelivery ? draft.TrackingNumber : null;
        DeliveryValid = true;
        DeliveryRevision++;
        Notes = draft.Notes;
        Payments = Options.OnlineDeliveryEnabled
            ? draft.Payments
            : draft.Payments.Where(p => p.Method != PaymentMethod.CashOnDelivery).ToArray();
        Lines.Clear();
        Lines.AddRange(draft.Lines.Select(line => new CartLine
        {
            Product = line.Product,
            Quantity = line.Quantity,
            Price = line.Price,
            QuantityValid = line.QuantityValid,
            PriceValid = line.PriceValid
        }));
    }

    [Parameter]
    public SalesOptions InitialOptions { get; set; } = default!;

    [Parameter]
    public string Currency { get; set; } = "BDT";

    private SalesOptions Options = default!;
    private IReadOnlyList<SalesProduct> Products = [];
    private readonly List<CartLine> Lines = [];
    private Guid RequestId = Guid.NewGuid();
    private long SaleRevision;
    private int LocationId;
    private int? CustomerId;
    private string Search = "";
    private int SelectedProductIndex = -1;
    private string? Notes;
    private decimal Discount;
    private int DiscountRevision;
    private bool RequiresDelivery;
    private decimal DeliveryCharge;
    private bool DeliveryValid = true;
    private int DeliveryRevision;
    private string? DeliveryCourier;
    private string? TrackingNumber;
    private IReadOnlyList<PaymentInput> Payments = [];
    private bool ReturnMode;
    private int? OriginalSaleId;
    private string ReturnReceiptSearch = "";
    private bool LookingUpReceipt;
    private string? ReturnReceiptError;
    private SaleBill? LoadedReturnBill;
    private bool IsCurrentDraft => Options.Drafts.Any(draft => draft.RequestId == RequestId);
    private bool Busy;
    private bool Completed;
    private bool DraftReady = true;
    private bool Searching;
    private bool CustomerDialog;
    private bool CameraDialog;
    private bool CameraPending;
    private bool ShowShortcuts;
    private bool DiscountValid = true;
    private string CustomerName = "";
    private string? CustomerPhone;
    private string? CustomerAddress;
    private decimal CustomerOpening;
    private bool IsBackdating;
    private DateTime? CustomTransactionTime;
    private string? Error;
    private string? Notice;
    private string? CameraError;
    private string? CustomerError;
    private ElementReference SearchField;
    private ElementReference Video;
    private CancellationTokenSource? SearchCancellation;
    private IJSObjectReference? Scanner;
    private DotNetObjectReference<SalesEditor>? Callback;

    private CustomerOption? SelectedCustomerData;
    private readonly Dictionary<int, CustomerOption> CustomerCache = new();
    private CustomerOption? SelectedCustomer => CustomerId.HasValue
        ? (SelectedCustomerData?.Id == CustomerId.Value ? SelectedCustomerData : CustomerCache.GetValueOrDefault(CustomerId.Value))
        : null;
    private SearchableSelect.Option? SelectedCustomerOption => SelectedCustomer is { } c ? ToCustomerSelectOption(c) : null;

    private SearchableSelect.Option ToCustomerSelectOption(CustomerOption customer) =>
        new(customer.Id, customer.Name, $"Due {Money(customer.Balance)}", customer.Phone);

    private async Task<IReadOnlyList<SearchableSelect.Option>> SearchCustomersAsync(string? term, CancellationToken ct)
    {
        var results = await Sales.SearchCustomersAsync(term, ct);
        foreach (var customer in results)
        {
            CustomerCache[customer.Id] = customer;
        }
        return results.Select(ToCustomerSelectOption).ToArray();
    }

    private void OnCustomerChanged(int id)
    {
        CustomerId = id > 0 ? id : null;
        SelectedCustomerData = id > 0 ? CustomerCache.GetValueOrDefault(id) : null;
    }

    private async Task HydrateSelectedCustomerAsync(int id)
    {
        try
        {
            var customer = await Sales.GetCustomerAsync(id);
            if (customer is not null)
            {
                CustomerCache[customer.Id] = customer;
                if (CustomerId == id)
                {
                    SelectedCustomerData = customer;
                    await InvokeAsync(StateHasChanged);
                }
            }
        }
        catch
        {
        }
    }
    private decimal CustomerPreviousDue => SelectedCustomer?.Balance ?? 0m;
    private decimal GrandTotal => Total + CustomerPreviousDue;
    private decimal PayableTotal => Total < 0 ? Math.Abs(Total) : Math.Max(0m, Total + Math.Max(0m, CustomerPreviousDue));
    private decimal Subtotal => Lines.Sum(line => line.Total);
    private decimal EffectiveDeliveryCharge => RequiresDelivery && !ReturnMode && (Subtotal - Discount) >= 0 ? DeliveryCharge : 0m;
    private decimal Total => decimal.Round(Subtotal - Discount + EffectiveDeliveryCharge, 2, MidpointRounding.AwayFromZero);
    private decimal DiscountLimit => Lines.Where(line => line.Quantity > 0).Sum(line => line.Total);
    private decimal Confirmed => Payments.Sum(payment => payment.Amount);
    private decimal CodConfirmed => Payments.Where(payment => payment.Method == PaymentMethod.CashOnDelivery).Sum(payment => payment.Amount);
    private bool HasCodPayment => Payments.Any(payment => payment.Method == PaymentMethod.CashOnDelivery);
    private bool CodAmountExceedsTotal => CodConfirmed > PayableTotal;
    private bool CodCustomerMissingDetails => HasCodPayment && (SelectedCustomer is null
        || string.IsNullOrWhiteSpace(SelectedCustomer.Name)
        || string.IsNullOrWhiteSpace(SelectedCustomer.Phone)
        || string.IsNullOrWhiteSpace(SelectedCustomer.Address));
    private bool DeliveryReturnInvalid => RequiresDelivery && (ReturnMode || Lines.Any(line => line.Quantity < 0) || (Subtotal - Discount) < 0)
        && (DeliveryCharge > 0 || HasCodPayment);
    private bool PaymentsValid => Payments.Count == 0 || (Total != 0
        && Payments.All(payment => Math.Sign(payment.Amount) == Math.Sign(Total))
        && Payments.Take(Payments.Count - 1).Sum(payment => Math.Abs(payment.Amount)) < PayableTotal
        && (Math.Abs(Confirmed) <= PayableTotal || (Total > 0 && Payments[^1].Method == PaymentMethod.Cash))
        && (!HasCodPayment || (RequiresDelivery && Total > 0 && !CodAmountExceedsTotal)));
    private bool WalkInUnsettled => CustomerId is null && (Total >= 0 ? Confirmed < Total : Confirmed != Total);
    private bool Invalid => Searching || LocationId == 0 || Lines.Count == 0 || !DiscountValid || !DeliveryValid || !PaymentsValid
        || Math.Abs(Subtotal) > 9999999999999999.99m || Discount > DiscountLimit
        || Lines.Any(line => !line.QuantityValid || !line.PriceValid || !line.AmountValid);

    private bool IsDrawerOpen => Options.OpenLocationIds.Contains(LocationId);
    private string SelectedLocationName => Options.Locations.FirstOrDefault(l => l.Id == LocationId)?.Name ?? "this location";

    protected override void OnInitialized()
    {
        Options = InitialOptions;
        if (Options.DefaultLocationId.HasValue && Options.Locations.Any(l => l.Id == Options.DefaultLocationId.Value))
        {
            LocationId = Options.DefaultLocationId.Value;
        }
        else
        {
            LocationId = Options.Locations.FirstOrDefault()?.Id ?? 0;
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender && RendererInfo.IsInteractive)
        {
            await SearchField.FocusAsync();
            try
            {
                Scanner = await JS.InvokeAsync<IJSObjectReference>("import", "/barcode-scanner.js");
                Callback = DotNetObjectReference.Create(this);
                await Scanner.InvokeVoidAsync("attachKeyboard", SearchField, Callback);
            }
            catch (JSException)
            {
                // Exact barcode matching still works when scanner timing detection is unavailable.
            }
        }
        if (CameraPending)
        {
            CameraPending = false;
            try
            {
                Scanner ??= await JS.InvokeAsync<IJSObjectReference>("import", "/barcode-scanner.js");
                Callback ??= DotNetObjectReference.Create(this);
                await Scanner.InvokeVoidAsync("start", Video, Callback);
            }
            catch (JSException exception)
            {
                CameraError = exception.Message;
                await InvokeAsync(StateHasChanged);
            }
        }
    }

    private async Task HandleShortcutAsync(KeyboardEventArgs args)
    {
        if (Busy || !DraftReady || CustomerDialog || CameraDialog)
        {
            return;
        }
        if (args.Key == "F1" || args.Key == "?" || (args.AltKey && args.Code == "Slash") || ((args.CtrlKey || args.MetaKey) && args.Code == "Slash"))
        {
            ShowShortcuts = !ShowShortcuts;
        }
        else if (args.Key == "Escape" && ShowShortcuts)
        {
            ShowShortcuts = false;
        }
        else if (args.Key == "F2" || (args.AltKey && (args.Code == "KeyS" || args.Key == "s" || args.Key == "S" || args.Key == "ß")) || ((args.CtrlKey || args.MetaKey) && args.ShiftKey && args.Code == "KeyS"))
        {
            await SearchField.FocusAsync();
        }
        else if (args.Key == "F4" && !Invalid)
        {
            await SaveAsync(false);
        }
        else if ((args.Key == "F9" || ((args.CtrlKey || args.MetaKey) && args.Key == "Enter"))
            && !Invalid && !WalkInUnsettled && !CodCustomerMissingDetails && !CodAmountExceedsTotal && !DeliveryReturnInvalid)
        {
            await SaveAsync(true);
        }
    }

    private string Money(decimal value) => $"{Currency} {value:N2}";

    private Guid? LastScannedLineKey;

    private bool Add(SalesProduct product)
    {
        Completed = false;
        var line = Lines.FirstOrDefault(line => line.Product.Id == product.Id && (line.Quantity < 0) == ReturnMode);
        bool isIncrement = line is not null;
        if (line is null)
        {
            line = new CartLine { Product = product, Quantity = ReturnMode ? -1 : 1, Price = product.Price };
            Lines.Insert(0, line);
        }
        else
        {
            line.Quantity += ReturnMode ? -1 : 1;
            Lines.Remove(line);
            Lines.Insert(0, line);
        }
        LastScannedLineKey = line.Key;
        Error = null;
        return isIncrement;
    }

    private readonly Dictionary<string, IReadOnlyList<SalesProduct>> SearchCache = new(StringComparer.OrdinalIgnoreCase);

    private async Task SelectProductAsync(SalesProduct product)
    {
        SearchCancellation?.Cancel();
        Add(product);
        Search = "";
        Products = [];
        SelectedProductIndex = -1;
        Searching = false;
        await SearchField.FocusAsync();
    }

    private async Task SearchChangedAsync()
    {
        SearchCancellation?.Cancel();
        var query = Search.Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            Products = [];
            Searching = false;
            return;
        }

        var cacheKey = $"{LocationId}:{query}";
        if (SearchCache.TryGetValue(cacheKey, out var cached))
        {
            Products = cached;
            Searching = false;
            var cachedExact = cached.FirstOrDefault(product => !string.IsNullOrEmpty(product.Barcode)
                && string.Equals(product.Barcode, query, StringComparison.OrdinalIgnoreCase));
            if (cachedExact is not null)
            {
                Add(cachedExact);
                Search = "";
                Products = [];
                await SearchField.FocusAsync();
            }
            return;
        }

        Searching = true;
        SearchCancellation?.Dispose();
        SearchCancellation = new CancellationTokenSource();
        var token = SearchCancellation.Token;
        try
        {
            await Task.Delay(200, token);
            var found = await Sales.SearchAsync(LocationId, query, token);
            if (token.IsCancellationRequested)
            {
                return;
            }
            if (SearchCache.Count > 100)
            {
                SearchCache.Clear();
            }
            SearchCache[cacheKey] = found;
            Products = found;
            SelectedProductIndex = found.Count > 0 ? 0 : -1;
            var exact = found.FirstOrDefault(product => !string.IsNullOrEmpty(product.Barcode)
                && string.Equals(product.Barcode, query, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                Add(exact);
                Search = "";
                Products = [];
                SelectedProductIndex = -1;
                await SearchField.FocusAsync();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            Error = exception.Message;
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                Searching = false;
            }
        }
    }

    private async Task SearchKeyAsync(KeyboardEventArgs args)
    {
        if (args.Key == "ArrowDown")
        {
            if (Products.Count > 0)
            {
                SelectedProductIndex = Math.Min(SelectedProductIndex + 1, Products.Count - 1);
                try { await JS.InvokeVoidAsync("scrollSelectedIntoView", $"#sales-search-result-{SelectedProductIndex}"); } catch { }
            }
            return;
        }

        if (args.Key == "ArrowUp")
        {
            if (Products.Count > 0)
            {
                SelectedProductIndex = Math.Max(SelectedProductIndex - 1, 0);
                try { await JS.InvokeVoidAsync("scrollSelectedIntoView", $"#sales-search-result-{SelectedProductIndex}"); } catch { }
            }
            return;
        }

        if (args.Key == "Escape")
        {
            SearchCancellation?.Cancel();
            Products = [];
            Search = "";
            SelectedProductIndex = -1;
            return;
        }

        if (args.Key == "Enter")
        {
            if (SelectedProductIndex >= 0 && SelectedProductIndex < Products.Count)
            {
                var selected = Products[SelectedProductIndex];
                await SelectProductAsync(selected);
            }
            else
            {
                SelectedProductIndex = -1;
                await ScanAsync(Search.Trim());
            }
        }
    }

    private static BarcodeScanOutcome EvaluateScan(string code, IReadOnlyList<SalesProduct> results)
    {
        var exact = results.FirstOrDefault(product => !string.IsNullOrEmpty(product.Barcode)
            && string.Equals(product.Barcode, code, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
        {
            return new ProductFound(exact);
        }
        if (results.Count == 1)
        {
            return new ProductFound(results[0]);
        }
        if (results.Count > 1)
        {
            List<SalesProduct> matches = results.ToList();
            return new AmbiguousMatches(matches);
        }
        return new BarcodeNotFound(code);
    }

    private async Task ScanAsync(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return;
        }
        SearchCancellation?.Cancel();
        Search = "";
        Products = [];
        Searching = true;
        try
        {
            var results = await Sales.SearchAsync(LocationId, code);
            var outcome = EvaluateScan(code, results);
            switch (outcome)
            {
                case ProductFound(var product):
                    Add(product);
                    await SearchField.FocusAsync();
                    break;
                case AmbiguousMatches(var matches):
                    Products = matches;
                    SelectedProductIndex = 0;
                    Error = null;
                    if (string.IsNullOrEmpty(Search))
                    {
                        Search = code;
                    }
                    break;
                case BarcodeNotFound:
                    Error = $"Item with barcode \"{code}\" was not found.";
                    Products = [];
                    break;
            }
        }
        catch (Exception exception)
        {
            Error = exception.Message;
        }
        finally
        {
            Searching = false;
        }
    }

    private async Task ChangeLocationAsync(ChangeEventArgs args)
    {
        if (Lines.Count > 0 || !int.TryParse(args.Value?.ToString(), out var location))
        {
            return;
        }
        LocationId = location;
        SearchCache.Clear();
        try
        {
            Products = await Sales.SearchAsync(LocationId, Search);
        }
        catch (Exception exception)
        {
            Error = exception.Message;
        }
    }

    private async Task SaveAsync(bool complete)
    {
        Busy = true;
        Error = null;
        try
        {
            DateTimeOffset? transactionTime = null;
            if (Options.CanBackdate && IsBackdating && CustomTransactionTime.HasValue)
            {
                transactionTime = UserTime.ToUtcFromLocal(CustomTransactionTime.Value);
            }

            var command = new SalesCommand(RequestId, LocationId, CustomerId,
                Lines.Select(line => new SalesLine(line.Product.Id, line.Quantity, line.Price)).ToArray(),
                Discount, 0, PaymentMethod.Cash, Notes)
            {
                Revision = SaleRevision,
                WorkingDate = Options.WorkingDate,
                Payments = Payments.ToArray(),
                OriginalSaleId = OriginalSaleId,
                TransactionTime = transactionTime,
                RequiresDelivery = Options.OnlineDeliveryEnabled && RequiresDelivery && !ReturnMode && (Subtotal - Discount) >= 0,
                DeliveryCharge = Options.OnlineDeliveryEnabled ? EffectiveDeliveryCharge : 0m,
                DeliveryCourier = Options.OnlineDeliveryEnabled && RequiresDelivery ? DeliveryCourier?.Trim() : null,
                TrackingNumber = Options.OnlineDeliveryEnabled && RequiresDelivery ? TrackingNumber?.Trim() : null
            };
            var result = await Sales.SaveAsync(command, complete);
            SaleRevision = result.Revision;
            if (result.Completed)
            {
                Completed = true;
                var completedRequestId = RequestId;
                Options = Options with { Drafts = Options.Drafts.Where(d => d.RequestId != completedRequestId).ToArray() };
                if (Recovery is not null)
                {
                    await Recovery.ClearAsync();
                }
                UpdateStateAfterSale(command.Lines);
                NewSale();
                Navigation.NavigateTo($"/sales/{result.Id}/bill");
            }
            else
            {
                Options = await Sales.OptionsAsync();
                Notice = "Draft saved. Stock and balances will update when you complete the sale.";
            }
        }
        catch (Exception exception)
        {
            Error = exception.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task ResumeAsync(ChangeEventArgs args)
    {
        if (!Guid.TryParse(args.Value?.ToString(), out var id))
        {
            return;
        }
        Busy = true;
        try
        {
            var draft = await Sales.DraftAsync(id);
            if (draft is null)
            {
                Error = "This draft is no longer available.";
                return;
            }
            SaleRevision = draft.Revision;
            RequestId = draft.RequestId;
            OriginalSaleId = draft.OriginalSaleId;
            DiscountRevision++;
            LocationId = draft.LocationId;
            CustomerId = draft.CustomerId;
            if (draft.Customer is not null)
            {
                CustomerCache[draft.Customer.Id] = draft.Customer;
                SelectedCustomerData = draft.Customer;
            }
            else if (draft.CustomerId is int resumedCustomerId)
            {
                await HydrateSelectedCustomerAsync(resumedCustomerId);
            }
            else
            {
                SelectedCustomerData = null;
            }
            Lines.Clear();
            Lines.AddRange(draft.Lines.Select(line => new CartLine
            {
                Product = line.Product,
                Quantity = line.Quantity,
                Price = line.UnitPrice
            }));
            Discount = draft.Discount;
            RequiresDelivery = Options.OnlineDeliveryEnabled && draft.RequiresDelivery;
            DeliveryCharge = RequiresDelivery ? draft.DeliveryCharge : 0m;
            DeliveryCourier = RequiresDelivery ? draft.DeliveryCourier : null;
            TrackingNumber = RequiresDelivery ? draft.TrackingNumber : null;
            DeliveryValid = true;
            DeliveryRevision++;
            var resumedPayments = draft.Payments ?? (draft.Payment > 0 ? [new PaymentInput(draft.Method, draft.Payment)] : []);
            Payments = Options.OnlineDeliveryEnabled
                ? resumedPayments
                : resumedPayments.Where(p => p.Method != PaymentMethod.CashOnDelivery).ToArray();
            Notes = draft.Notes;
            Notice = "Draft resumed.";
            Error = null;
            SearchCache.Clear();
            Products = await Sales.SearchAsync(LocationId, null);
        }
        catch (Exception exception)
        {
            Error = exception.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    private void UpdateStateAfterSale(IReadOnlyList<SalesLine> soldLines)
    {
        if (soldLines.Count == 0) return;
        var deltas = soldLines.GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));
        if (Products.Count > 0)
        {
            Products = Products.Select(item => deltas.TryGetValue(item.Id, out var delta) ? item with { Available = item.Available - delta } : item).ToArray();
        }
        SearchCache.Clear();
    }

    private void NewSale()
    {
        SearchCancellation?.Cancel();
        Searching = false;
        Search = "";
        DiscountRevision++;
        SaleRevision = 0;
        RequestId = Guid.NewGuid();
        if (Options.DefaultLocationId.HasValue && Options.Locations.Any(l => l.Id == Options.DefaultLocationId.Value))
        {
            LocationId = Options.DefaultLocationId.Value;
        }
        Lines.Clear();
        ReturnMode = false;
        OriginalSaleId = null;
        LoadedReturnBill = null;
        ReturnReceiptSearch = "";
        ReturnReceiptError = null;
        CustomerId = null;
        SelectedCustomerData = null;
        Discount = 0;
        RequiresDelivery = false;
        DeliveryCharge = 0;
        DeliveryValid = true;
        DeliveryRevision++;
        DeliveryCourier = null;
        TrackingNumber = null;
        Payments = [];
        DiscountValid = true;
        Notes = null;
        Notice = null;
        Error = null;
        Completed = false;
        SearchCache.Clear();
    }

    private async Task DiscardActiveDraftAsync()
    {
        if (!IsCurrentDraft) return;
        Busy = true;
        try
        {
            var targetId = RequestId;
            await Sales.DiscardDraftAsync(targetId);
            Options = Options with { Drafts = Options.Drafts.Where(d => d.RequestId != targetId).ToArray() };
            if (Recovery is not null)
            {
                await Recovery.RequestResetAsync();
            }
            else
            {
                NewSale();
            }
            Notice = "Draft discarded.";
            Error = null;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task ReturnReceiptKeyAsync(KeyboardEventArgs args)
    {
        if (args.Key == "Enter")
        {
            await LookupReturnReceiptAsync();
        }
    }

    private async Task LookupReturnReceiptAsync()
    {
        if (string.IsNullOrWhiteSpace(ReturnReceiptSearch)) return;
        LookingUpReceipt = true;
        ReturnReceiptError = null;
        LoadedReturnBill = null;
        try
        {
            var bill = await Sales.FindReceiptAsync(ReturnReceiptSearch.Trim());
            if (bill is null)
            {
                ReturnReceiptError = $"Receipt '{ReturnReceiptSearch.Trim()}' was not found or is voided.";
            }
            else
            {
                LoadedReturnBill = bill;
            }
        }
        catch (Exception ex)
        {
            ReturnReceiptError = ex.Message;
        }
        finally
        {
            LookingUpReceipt = false;
        }
    }

    private async Task LoadReturnLinesAsync()
    {
        if (LoadedReturnBill is null) return;
        Busy = true;
        try
        {
            OriginalSaleId = LoadedReturnBill.Id;
            if (LoadedReturnBill.CustomerId is int returnCustomerId)
            {
                CustomerId = returnCustomerId;
                await HydrateSelectedCustomerAsync(returnCustomerId);
            }
            else if (!string.IsNullOrWhiteSpace(LoadedReturnBill.Customer))
            {
                var matches = await Sales.SearchCustomersAsync(LoadedReturnBill.Customer);
                var matched = matches.FirstOrDefault(c => string.Equals(c.Name, LoadedReturnBill.Customer, StringComparison.OrdinalIgnoreCase));
                if (matched is not null)
                {
                    CustomerCache[matched.Id] = matched;
                    CustomerId = matched.Id;
                    SelectedCustomerData = matched;
                }
            }

            var locationProducts = await Sales.SearchAsync(LocationId, null);
            foreach (var billLine in LoadedReturnBill.Lines)
            {
                var product = locationProducts.FirstOrDefault(p => p.Id == billLine.ProductId)
                    ?? new SalesProduct(billLine.ProductId, billLine.Name, billLine.Barcode, billLine.Unit, billLine.UnitPrice, 0, true);

                Lines.Add(new CartLine
                {
                    Product = product,
                    Quantity = -Math.Abs(billLine.Quantity),
                    Price = billLine.UnitPrice
                });
            }

            Notice = $"Loaded {LoadedReturnBill.Lines.Length} items from receipt {LoadedReturnBill.Number} as returns.";
            LoadedReturnBill = null;
            ReturnReceiptSearch = "";
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    private void OnRequiresDeliveryChanged(ChangeEventArgs args)
    {
        var enabled = args.Value is bool b && b;
        RequiresDelivery = enabled;
        if (enabled)
        {
            if (DeliveryCharge == 0 && Options.DefaultDeliveryCharge > 0)
            {
                DeliveryCharge = Options.DefaultDeliveryCharge;
            }
            DeliveryValid = true;
            DeliveryRevision++;
        }
        else
        {
            DeliveryCharge = 0;
            DeliveryCourier = null;
            TrackingNumber = null;
            DeliveryValid = true;
            DeliveryRevision++;
            if (Payments.Any(p => p.Method == PaymentMethod.CashOnDelivery))
            {
                Payments = Payments.Where(p => p.Method != PaymentMethod.CashOnDelivery).ToArray();
            }
        }
    }

    private void OpenCustomer()
    {
        CustomerError = null;
        CustomerDialog = true;
    }

    private async Task AddCustomerAsync()
    {
        Busy = true;
        try
        {
            var newCustomerId = await Sales.AddCustomerAsync(new CustomerInput(CustomerName, CustomerPhone, CustomerOpening)
            {
                Address = CustomerAddress
            });
            CustomerId = newCustomerId;
            await HydrateSelectedCustomerAsync(newCustomerId);
            CustomerDialog = false;
            CustomerName = "";
            CustomerPhone = null;
            CustomerAddress = null;
            CustomerOpening = 0;
        }
        catch (Exception exception)
        {
            CustomerError = exception.Message;
        }
        finally
        {
            Busy = false;
        }
    }

    private void OpenCamera()
    {
        CameraError = null;
        CameraDialog = true;
        CameraPending = true;
    }

    private async Task CloseDialogsAsync()
    {
        if (Scanner is not null)
        {
            try
            {
                await Scanner.InvokeVoidAsync("stop");
            }
            catch (JSDisconnectedException)
            {
            }
        }
        CameraDialog = false;
        CustomerDialog = false;
    }

    [JSInvokable]
    public Task KeyboardScanned(string code) => InvokeAsync(async () =>
    {
        if (!Busy && !CustomerDialog && !CameraDialog)
        {
            await ScanAsync(code);
            StateHasChanged();
        }
    });

    [JSInvokable]
    public Task Scanned(string code) => InvokeAsync(async () =>
    {
        await CloseDialogsAsync();
        await ScanAsync(code);
        StateHasChanged();
    });

    [JSInvokable]
    public Task ScanFailed(string message) => InvokeAsync(() =>
    {
        if (CameraDialog)
        {
            CameraError = message;
        }
        else
        {
            Error = message;
        }
        StateHasChanged();
    });

    private async Task ScrollToCheckoutAsync()
    {
        try
        {
            await JS.InvokeVoidAsync("scrollSelectedIntoView", "#checkout-section");
        }
        catch (JSDisconnectedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        SearchCancellation?.Cancel();
        SearchCancellation?.Dispose();
        if (Scanner is not null)
        {
            try
            {
                await Scanner.InvokeVoidAsync("detachKeyboard", SearchField);
                await Scanner.InvokeVoidAsync("stop");
                await Scanner.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
            }
        }
        Callback?.Dispose();
    }

    private sealed class CartLine
    {
        public Guid Key { get; } = Guid.NewGuid();
        public required SalesProduct Product { get; init; }
        public decimal Quantity { get; set; }
        public decimal Price { get; set; }
        public bool QuantityValid { get; set; } = true;
        public bool PriceValid { get; set; } = true;
        public bool AmountValid => Price >= 0 && Quantity != 0
            && (Price == 0 || Math.Abs(Quantity) <= 9999999999999999.99m / Price);
        public decimal Total => AmountValid
            ? decimal.Round(Quantity * Price, 2, MidpointRounding.AwayFromZero)
            : 0;
    }
}
