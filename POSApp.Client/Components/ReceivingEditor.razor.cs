using POSApp.Client.Enums;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using POSApp.Client.DTOs;
using POSApp.Client.Services;

namespace POSApp.Client.Components;

public partial class ReceivingEditor
{
    private LocalDraft<ReceivingEditorState>? Recovery;
    private ReceivingEditorState DraftState => new(RequestId, SupplierId, LocationId, Options.WorkingDate,
        Invoice, AllowDuplicateInvoice, Notes, Payments.ToArray(), Lines.Select(line => new ReceivingEditorLine(
            line.Product, line.Quantity, line.Cost, line.QuantityValid, line.CostValid, line.TotalAdjustment)).ToArray());

    private void RestoreDraft(ReceivingEditorState draft)
    {
        if (draft.RequestId == Guid.Empty || draft.Lines is null || draft.Lines.Length > 1000 || draft.Payments is null
            || draft.Lines.Any(line => line is null || line.Product is null))
        {
            throw new InvalidOperationException("This saved draft is incompatible. It has been kept; start a new draft or use the server copy.");
        }
        RequestId = draft.RequestId;
        SupplierId = draft.SupplierId;
        LocationId = draft.LocationId;
        if (draft.WorkingDate != Options.WorkingDate)
        {
            Error = "Draft recovered from a different working day. Review the current day before submitting.";
        }
        Invoice = draft.Invoice;
        AllowDuplicateInvoice = draft.AllowDuplicateInvoice;
        Notes = draft.Notes;
        Payments = draft.Payments;
        Lines = draft.Lines.Select(line => new CartLine
        {
            Product = line.Product,
            Quantity = line.Quantity,
            Cost = line.Cost,
            QuantityValid = line.QuantityValid,
            CostValid = line.CostValid,
            TotalAdjustment = line.TotalAdjustment
        }).ToList();
        ShowExtraCostModal = false;
        ExtraCostAmount = 0m;
        ExtraCostAmountValid = true;
        ExtraCostStrategy = LandedCostStrategy.ByValue;
        ExtraCostRevision++;
        SupplierDropdownOpen = false;
        SupplierSearch = "";
        SupplierHighlightIndex = -1;
        FocusSupplierSearch = false;
    }

    [Parameter, EditorRequired]
    public ReceivingOptions InitialOptions { get; set; } = default!;

    [Parameter]
    public Lookup[] InitialCategories { get; set; } = [];

    [Parameter]
    public string Currency { get; set; } = "BDT";

    private ReceivingOptions Options = default!;
    private IReadOnlyList<Lookup> Categories = [];
    private bool Busy;
    private bool DraftReady = true;
    private bool Searching;
    private bool ReturnMode;
    private bool DialogBusy;
    private bool ShowShortcuts;
    private string? Error;
    private string? Dialog;
    private string? DialogError;
    private string? Invoice;
    private bool IsBackdating;
    private DateTime? CustomTransactionTime;
    private bool AllowDuplicateInvoice;
    private string? Notes;
    private string? Phone;
    private string Search = "";
    private int SelectedResultIndex = -1;
    private string PartyName = "";
    private int SupplierId;
    private int _locationId;
    private int LocationId
    {
        get => _locationId;
        set
        {
            if (_locationId != value)
            {
                _locationId = value;
                SearchCache.Clear();
            }
        }
    }
    private IReadOnlyList<PaymentInput> Payments = [];
    private decimal Paid => Payments.Sum(payment => payment.Amount);
    private decimal OpeningDue;
    private bool OpeningDueValid = true;
    private Guid RequestId = Guid.NewGuid();
    private ReceiveResult? Completed;
    private ProductInput NewItem = new();
    private List<CartLine> Lines = [];
    private IReadOnlyList<ItemRow> Results = [];
    private bool ShowExtraCostModal;
    private decimal ExtraCostAmount;
    private bool ExtraCostAmountValid = true;
    private LandedCostStrategy ExtraCostStrategy = LandedCostStrategy.ByValue;
    private int ExtraCostRevision;
    private bool SupplierDropdownOpen;
    private string SupplierSearch = "";
    private int SupplierHighlightIndex = -1;
    private ElementReference SupplierSearchInput;
    private bool FocusSupplierSearch;
    private CancellationTokenSource? SearchCancellation;
    private ElementReference DialogElement;
    private ElementReference DialogCloseButton;
    private ElementReference DialogSubmitButton;
    private bool FocusDialog;

    private bool FormDisabled => !RendererInfo.IsInteractive || !DraftReady || Busy || Completed is not null;

    private SupplierOption? SelectedSupplier => Options.Suppliers.FirstOrDefault(supplier => supplier.Id == SupplierId);

    private IReadOnlyList<SupplierOption> FilteredSuppliers
    {
        get
        {
            var term = SupplierSearch.Trim();
            IEnumerable<SupplierOption> matches = Options.Suppliers;
            if (!string.IsNullOrEmpty(term))
            {
                matches = matches.Where(supplier =>
                    supplier.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || supplier.Id.ToString().Equals(term, StringComparison.OrdinalIgnoreCase));
            }
            return matches.Take(50).ToArray();
        }
    }

    private decimal Total => Lines.Sum(line => line.Total);

    private bool ReceiveDisabled => Lines.Count == 0 || SupplierId == 0 || LocationId == 0
        || Paid > Math.Max(Total, 0) || Math.Abs(Total) > 9999999999999999.99m
        || Lines.Any(line => !line.IsValid);

    protected override void OnInitialized()
    {
        // The SSR page supplies serializable parameters to both Auto renderers.
        // No database/API load runs again when the component becomes interactive.
        Options = InitialOptions;
        Categories = InitialCategories;
        if (Options.Locations.Count == 1)
        {
            LocationId = Options.Locations[0].Id;
        }
    }

    private readonly Dictionary<string, IReadOnlyList<ItemRow>> SearchCache = new(StringComparer.OrdinalIgnoreCase);

    private async Task SearchChanged()
    {
        SearchCancellation?.Cancel();
        SearchCancellation?.Dispose();
        SearchCancellation = new();
        var cancellationToken = SearchCancellation.Token;

        var term = Search.Trim();
        if (string.IsNullOrWhiteSpace(term))
        {
            Results = [];
            Searching = false;
            return;
        }

        var cacheKey = $"{LocationId}:{term}";
        if (SearchCache.TryGetValue(cacheKey, out var cached))
        {
            Results = cached;
            Searching = false;
            return;
        }

        Searching = true;
        try
        {
            await Task.Delay(200, cancellationToken);
            var found = (await Inventory.SearchAsync(term, cancellationToken)).Where(product => !product.IsNonStocked).ToArray();
            if (!cancellationToken.IsCancellationRequested)
            {
                if (SearchCache.Count > 100)
                {
                    SearchCache.Clear();
                }
                SearchCache[cacheKey] = found;
                Results = found;
                SelectedResultIndex = found.Length > 0 ? 0 : -1;
            }
        }
        catch (OperationCanceledException)
        {
        }

        if (!cancellationToken.IsCancellationRequested)
        {
            Searching = false;
        }
    }

    private async Task SearchKeyDownAsync(KeyboardEventArgs args)
    {
        var count = Math.Min(Results.Count, 30);
        if (args.Key == "ArrowDown")
        {
            if (count > 0)
            {
                SelectedResultIndex = Math.Min(SelectedResultIndex + 1, count - 1);
                try { await JS.InvokeVoidAsync("scrollSelectedIntoView", $"#recv-search-result-{SelectedResultIndex}"); } catch { }
            }
            return;
        }

        if (args.Key == "ArrowUp")
        {
            if (count > 0)
            {
                SelectedResultIndex = Math.Max(SelectedResultIndex - 1, 0);
                try { await JS.InvokeVoidAsync("scrollSelectedIntoView", $"#recv-search-result-{SelectedResultIndex}"); } catch { }
            }
            return;
        }

        if (args.Key == "Escape")
        {
            SearchCancellation?.Cancel();
            Results = [];
            Search = "";
            SelectedResultIndex = -1;
            Searching = false;
            return;
        }

        if (args.Key == "Enter")
        {
            if (SelectedResultIndex >= 0 && SelectedResultIndex < count)
            {
                var selected = Results[SelectedResultIndex];
                AddLine(selected);
            }
        }

        return;
    }

    private void AddLine(ItemRow item)
    {
        if (item.IsNonStocked)
        {
            Error = "Non-stocked items cannot be received.";
            return;
        }
        if (SupplierId == 0)
        {
            SupplierId = item.SupplierId;
        }
        var current = Lines.FirstOrDefault(line => line.Product.Id == item.Id && (line.Quantity < 0) == ReturnMode);
        if (current is null)
        {
            Lines.Insert(0, new CartLine
            {
                Product = item,
                Quantity = ReturnMode ? -1 : 1,
                Cost = item.Cost ?? 0
            });
        }
        else
        {
            current.Quantity += ReturnMode ? -1 : 1;
            Lines.Remove(current);
            Lines.Insert(0, current);
        }

        SearchCancellation?.Cancel();
        Search = "";
        Results = [];
        SelectedResultIndex = -1;
        Searching = false;
    }

    private void OpenItem()
    {
        NewItem = new() { Name = Search, SupplierId = SupplierId };
        OpenDialog("item");
    }

    private void OpenSupplier()
    {
        PartyName = "";
        Phone = null;
        OpeningDue = 0;
        OpeningDueValid = true;
        OpenDialog("supplier");
    }

    private void OpenLocation()
    {
        PartyName = "";
        OpenDialog("location");
    }

    private void OpenDialog(string name)
    {
        CloseSupplierDropdown();
        Dialog = name;
        DialogError = null;
        FocusDialog = true;
    }

    private void CloseDialog()
    {
        if (!DialogBusy)
        {
            Dialog = null;
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (FocusDialog && Dialog is not null)
        {
            FocusDialog = false;
            await FocusDialogFirstAsync();
            return;
        }

        if (FocusSupplierSearch)
        {
            FocusSupplierSearch = false;
            try { await SupplierSearchInput.FocusAsync(preventScroll: true); } catch { }
        }
    }

    private void OpenSupplierDropdown(bool focus = true)
    {
        if (SupplierDropdownOpen && !focus)
        {
            return;
        }

        SupplierDropdownOpen = true;
        SupplierHighlightIndex = FilteredSuppliers.Count > 0 ? 0 : -1;
        FocusSupplierSearch = focus;
    }

    private void CloseSupplierDropdown()
    {
        SupplierDropdownOpen = false;
        SupplierSearch = "";
        SupplierHighlightIndex = -1;
        FocusSupplierSearch = false;
    }

    private void SelectSupplier(SupplierOption supplier)
    {
        SupplierId = supplier.Id;
        CloseSupplierDropdown();
    }

    private void ClearSupplier()
    {
        SupplierId = 0;
        SupplierSearch = "";
        SupplierDropdownOpen = true;
        SupplierHighlightIndex = FilteredSuppliers.Count > 0 ? 0 : -1;
        FocusSupplierSearch = true;
    }

    private void OnSupplierSearchChanged()
    {
        SupplierDropdownOpen = true;
        SupplierHighlightIndex = FilteredSuppliers.Count > 0 ? 0 : -1;
    }

    private async Task OnSupplierSearchKeyDownAsync(KeyboardEventArgs args)
    {
        var matches = FilteredSuppliers;
        if (args.Key == "ArrowDown")
        {
            if (!SupplierDropdownOpen)
            {
                OpenSupplierDropdown(focus: false);
            }
            else if (matches.Count > 0)
            {
                SupplierHighlightIndex = Math.Min(SupplierHighlightIndex + 1, matches.Count - 1);
                try { await JS.InvokeVoidAsync("scrollSelectedIntoView", $"#supplier-search-option-{SupplierHighlightIndex}"); } catch { }
            }
            return;
        }

        if (args.Key == "ArrowUp")
        {
            if (matches.Count > 0)
            {
                SupplierHighlightIndex = Math.Max(SupplierHighlightIndex - 1, 0);
                try { await JS.InvokeVoidAsync("scrollSelectedIntoView", $"#supplier-search-option-{SupplierHighlightIndex}"); } catch { }
            }
            return;
        }

        if (args.Key == "Escape" || args.Key == "Tab")
        {
            CloseSupplierDropdown();
            return;
        }

        if (args.Key == "Enter" && SupplierDropdownOpen && SupplierHighlightIndex >= 0 && SupplierHighlightIndex < matches.Count)
        {
            SelectSupplier(matches[SupplierHighlightIndex]);
        }
    }

    private Task FocusDialogFirstAsync()
    {
        var target = DialogBusy ? DialogElement : DialogCloseButton;
        return target.FocusAsync(preventScroll: true).AsTask();
    }

    private Task FocusDialogLastAsync()
    {
        var target = DialogBusy || (Dialog == "supplier" && !OpeningDueValid)
            ? DialogElement
            : DialogSubmitButton;
        return target.FocusAsync(preventScroll: true).AsTask();
    }

    private void HandleDialogKeyDown(KeyboardEventArgs args)
    {
        if (args.Key == "Escape")
        {
            CloseDialog();
        }
    }

    private async Task SaveItem()
    {
        if (DialogBusy)
        {
            return;
        }

        DialogBusy = true;
        DialogError = null;
        try
        {
            var item = await Inventory.SaveProductAsync(NewItem);
            AddLine(item);
            Dialog = null;
            SearchCache.Clear();
        }
        catch (Exception exception)
        {
            DialogError = Message(exception);
            Logger.LogError(exception, "Quick item failed.");
        }
        finally
        {
            DialogBusy = false;
        }
    }

    private async Task SaveParty()
    {
        if (DialogBusy || (Dialog == "supplier" && !OpeningDueValid))
        {
            return;
        }

        DialogBusy = true;
        DialogError = null;
        try
        {
            if (Dialog == "supplier")
            {
                SupplierId = await Inventory.AddSupplierAsync(new(PartyName, Phone, OpeningDue));
            }
            else
            {
                LocationId = await Inventory.AddLocationAsync(new(PartyName));
            }

            Options = await Inventory.OptionsAsync();
            Dialog = null;
        }
        catch (Exception exception)
        {
            DialogError = Message(exception);
            Logger.LogError(exception, "Quick supplier/location failed.");
        }
        finally
        {
            DialogBusy = false;
        }
    }

    private async Task Receive()
    {
        if (Busy || Completed is not null || ReceiveDisabled)
        {
            return;
        }

        Busy = true;
        Error = null;
        try
        {
            DateTimeOffset? transactionTime = null;
            if (Options.CanBackdate && IsBackdating && CustomTransactionTime.HasValue)
            {
                transactionTime = UserTime.ToUtcFromLocal(CustomTransactionTime.Value);
            }

            var lines = Lines.Select(line => new ReceiveLine(
                line.Product.Id,
                line.Quantity,
                line.Cost,
                line.TotalAdjustment != 0m ? line.Total : null)).ToArray();
            var command = new ReceiveCommand(RequestId, SupplierId, LocationId, lines, 0, PaymentMethod.Cash, Invoice, Notes)
            {
                AllowDuplicateInvoice = AllowDuplicateInvoice,
                WorkingDate = Options.WorkingDate,
                Payments = Payments.ToArray(),
                TransactionTime = transactionTime
            };
            Completed = await Inventory.ReceiveAsync(command);
            Options = await Inventory.OptionsAsync();
            UpdateStateAfterReceive(lines);
        }
        catch (Exception exception)
        {
            Report(exception);
        }
        finally
        {
            Busy = false;
        }
    }

    private void UpdateStateAfterReceive(IReadOnlyList<ReceiveLine> receivedLines)
    {
        if (receivedLines.Count == 0) return;
        var deltas = receivedLines.GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));
        if (Results.Count > 0)
        {
            Results = Results.Select(item => deltas.TryGetValue(item.Id, out var delta) ? item with { Stock = item.Stock + delta } : item).ToArray();
        }
        SearchCache.Clear();
    }

    private void NewReceipt()
    {
        SupplierId = 0;
        CloseSupplierDropdown();
        ReturnMode = false;
        SearchCancellation?.Cancel();
        Searching = false;
        Lines = [];
        Payments = [];
        Invoice = null;
        AllowDuplicateInvoice = false;
        IsBackdating = false;
        CustomTransactionTime = null;
        Notes = null;
        Search = "";
        Results = [];
        Completed = null;
        Error = null;
        RequestId = Guid.NewGuid();
        ShowExtraCostModal = false;
        ExtraCostAmount = 0m;
        ExtraCostAmountValid = true;
        ExtraCostStrategy = LandedCostStrategy.ByValue;
        ExtraCostRevision = 0;
        SearchCache.Clear();
    }

    private bool HasPositiveLines => Lines.Any(l => l.Quantity > 0);
    private bool CanApplyExtraCost => HasPositiveLines && ExtraCostAmountValid && ExtraCostAmount > 0m && Lines.Where(l => l.Quantity > 0).All(l => l.QuantityValid && l.CostValid);

    private LandedCostAllocationResult? ExtraCostPreview
    {
        get
        {
            if (!ShowExtraCostModal || !HasPositiveLines || !ExtraCostAmountValid || ExtraCostAmount <= 0m)
            {
                return null;
            }
            var inputs = Lines.Select(l => new LandedCostLineInput(l.Key, l.Quantity, l.Cost)).ToArray();
            return LandedCostAllocator.Allocate(inputs, ExtraCostAmount, ExtraCostStrategy);
        }
    }

    private void OpenExtraCostModal()
    {
        ExtraCostAmount = 0m;
        ExtraCostAmountValid = true;
        ExtraCostStrategy = LandedCostStrategy.ByValue;
        ShowExtraCostModal = true;
    }

    private void CloseExtraCostModal()
    {
        ShowExtraCostModal = false;
        ExtraCostAmount = 0m;
    }

    private void ApplyExtraCost()
    {
        if (!CanApplyExtraCost)
        {
            return;
        }

        var preview = ExtraCostPreview;
        if (preview is null)
        {
            return;
        }

        var lookup = preview.Lines.ToDictionary(a => a.Key);
        foreach (var line in Lines)
        {
            if (line.Quantity > 0 && lookup.TryGetValue(line.Key, out var alloc))
            {
                var priorAdjustment = line.TotalAdjustment;
                line.Cost = alloc.AdjustedUnitCost;
                var computed = decimal.Round(line.Quantity * alloc.AdjustedUnitCost, 2, MidpointRounding.AwayFromZero);
                line.TotalAdjustment = decimal.Round(alloc.AdjustedLineTotal - computed + priorAdjustment, 2, MidpointRounding.AwayFromZero);
            }
        }

        ExtraCostAmount = 0m;
        ExtraCostRevision++;
        ShowExtraCostModal = false;
    }

    private void Report(Exception exception)
    {
        Error = Message(exception);
        Logger.LogError(exception, "Receiving operation failed.");
    }

    private static string Message(Exception exception)
    {
        return exception switch
        {
            ValidationException or InventoryRequestException => exception.Message,
            UnauthorizedAccessException => "Your account no longer has inventory access.",
            _ => "Unable to save or load. Please try again; the same receipt won't be recorded twice."
        };
    }

    private string Money(decimal value)
    {
        return $"{value:N2} {Currency}";
    }

    public void Dispose()
    {
        SearchCancellation?.Cancel();
        SearchCancellation?.Dispose();
    }

    private sealed class CartLine
    {
        private decimal _quantity;
        private decimal _cost;

        public Guid Key { get; } = Guid.NewGuid();
        public required ItemRow Product { get; init; }
        public decimal Quantity
        {
            get => _quantity;
            set
            {
                if (_quantity != value)
                {
                    _quantity = value;
                    TotalAdjustment = 0m;
                }
            }
        }
        public decimal Cost
        {
            get => _cost;
            set
            {
                if (_cost != value)
                {
                    _cost = value;
                    TotalAdjustment = 0m;
                }
            }
        }
        public decimal TotalAdjustment { get; set; }
        public bool QuantityValid { get; set; } = true;
        public bool CostValid { get; set; } = true;

        public bool IsValid => QuantityValid && CostValid && Quantity != 0 && Quantity >= -999999999999999.999m && Quantity <= 999999999999999.999m
            && (Product.AllowFractionUnit || decimal.Truncate(Quantity) == Quantity)
            && decimal.Round(Quantity, 3) == Quantity && Cost >= 0 && Cost <= 9999999999999999.99m
            && decimal.Round(Cost, 2) == Cost && (Cost == 0 || Math.Abs(Quantity) <= 9999999999999999.99m / Cost)
            && TotalAdjustment >= -decimal.Round(Math.Max(0m, Quantity * Cost), 2, MidpointRounding.AwayFromZero);

        public decimal Total => IsValid ? decimal.Round(Quantity * Cost, 2, MidpointRounding.AwayFromZero) + TotalAdjustment : 0;
    }
}
