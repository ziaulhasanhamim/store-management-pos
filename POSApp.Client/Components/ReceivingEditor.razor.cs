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
            line.Product, line.Quantity, line.Cost, line.QuantityValid, line.CostValid)).ToArray());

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
            BaseCost = line.Cost,
            QuantityValid = line.QuantityValid,
            CostValid = line.CostValid
        }).ToList();
        ShowExtraCostPanel = false;
        ExtraCostAmount = 0m;
        ExtraCostAmountValid = true;
        ExtraCostDescription = null;
        ExtraCostApplied = false;
        AppliedExtraCostAmount = 0m;
        AppliedExtraCostNoteSegment = null;
        ExtraCostRevision++;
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
    private bool ShowExtraCostPanel;
    private decimal ExtraCostAmount;
    private bool ExtraCostAmountValid = true;
    private string? ExtraCostDescription;
    private LandedCostStrategy ExtraCostStrategy = LandedCostStrategy.ByValue;
    private bool ExtraCostApplied;
    private decimal AppliedExtraCostAmount;
    private string? AppliedExtraCostNoteSegment;
    private int ExtraCostRevision;
    private CancellationTokenSource? SearchCancellation;
    private ElementReference DialogElement;
    private ElementReference DialogCloseButton;
    private ElementReference DialogSubmitButton;
    private bool FocusDialog;

    private SupplierOption? SelectedSupplier => Options.Suppliers.FirstOrDefault(supplier => supplier.Id == SupplierId);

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
            var initialCost = item.Cost ?? 0;
            Lines.Insert(0, new CartLine
            {
                Product = item,
                Quantity = ReturnMode ? -1 : 1,
                Cost = initialCost,
                BaseCost = initialCost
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
        if (!FocusDialog || Dialog is null)
        {
            return;
        }

        FocusDialog = false;
        await FocusDialogFirstAsync();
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

            var lines = Lines.Select(line => new ReceiveLine(line.Product.Id, line.Quantity, line.Cost)).ToArray();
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
        ReturnMode = false;
        SearchCancellation?.Cancel();
        Searching = false;
        Lines = [];
        Payments = [];
        Invoice = null;
        AllowDuplicateInvoice = false;
        Notes = null;
        Search = "";
        Results = [];
        Completed = null;
        Error = null;
        RequestId = Guid.NewGuid();
        ShowExtraCostPanel = false;
        ExtraCostAmount = 0m;
        ExtraCostAmountValid = true;
        ExtraCostDescription = null;
        ExtraCostStrategy = LandedCostStrategy.ByValue;
        ExtraCostApplied = false;
        AppliedExtraCostAmount = 0m;
        AppliedExtraCostNoteSegment = null;
        ExtraCostRevision = 0;
        SearchCache.Clear();
    }

    private bool HasPositiveLines => Lines.Any(l => l.Quantity > 0);
    private bool CanApplyExtraCost => HasPositiveLines && ExtraCostAmountValid && ExtraCostAmount > 0m && Lines.Where(l => l.Quantity > 0).All(l => l.QuantityValid && l.CostValid);

    private LandedCostAllocationResult? ExtraCostPreview
    {
        get
        {
            if (!ShowExtraCostPanel || !HasPositiveLines || !ExtraCostAmountValid || ExtraCostAmount <= 0m)
            {
                return null;
            }
            var inputs = Lines.Select(l => new LandedCostLineInput(l.Key, l.Quantity, l.BaseCost)).ToArray();
            return LandedCostAllocator.Allocate(inputs, ExtraCostAmount, ExtraCostStrategy);
        }
    }

    private void ToggleExtraCostPanel()
    {
        ShowExtraCostPanel = !ShowExtraCostPanel;
    }

    private void OnLineCostEdited(CartLine line)
    {
        if (!ExtraCostApplied)
        {
            line.BaseCost = line.Cost;
        }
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
                line.Cost = alloc.AdjustedUnitCost;
            }
        }

        var label = string.IsNullOrWhiteSpace(ExtraCostDescription) ? "Extra cost distributed" : ExtraCostDescription.Trim();
        var nextSegment = $"{label}: {Money(preview.RequestedExtraCost)} ({ExtraCostStrategyLabel(ExtraCostStrategy)})";
        UpdateNotesExtraCostSegment(nextSegment);

        AppliedExtraCostNoteSegment = nextSegment;
        AppliedExtraCostAmount = preview.RequestedExtraCost;
        ExtraCostApplied = true;
        ExtraCostRevision++;
    }

    private void ResetExtraCosts()
    {
        foreach (var line in Lines)
        {
            line.Cost = line.BaseCost;
        }

        UpdateNotesExtraCostSegment(null);
        AppliedExtraCostNoteSegment = null;
        AppliedExtraCostAmount = 0m;
        ExtraCostApplied = false;
        ExtraCostRevision++;
    }

    private void UpdateNotesExtraCostSegment(string? nextSegment)
    {
        var current = Notes ?? "";
        if (!string.IsNullOrWhiteSpace(AppliedExtraCostNoteSegment))
        {
            current = current.Replace(" | " + AppliedExtraCostNoteSegment, "", StringComparison.Ordinal)
                             .Replace(AppliedExtraCostNoteSegment + " | ", "", StringComparison.Ordinal)
                             .Replace(AppliedExtraCostNoteSegment, "", StringComparison.Ordinal)
                             .Trim();
        }

        if (!string.IsNullOrWhiteSpace(nextSegment))
        {
            Notes = string.IsNullOrWhiteSpace(current) ? nextSegment : $"{current} | {nextSegment}";
        }
        else
        {
            Notes = string.IsNullOrWhiteSpace(current) ? null : current;
        }
    }

    private static string ExtraCostStrategyLabel(LandedCostStrategy strategy) => strategy switch
    {
        LandedCostStrategy.ByValue => "by value",
        LandedCostStrategy.ByQuantity => "by qty",
        LandedCostStrategy.EqualPerLine => "equal per line",
        _ => "by value"
    };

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
        public Guid Key { get; } = Guid.NewGuid();
        public required ItemRow Product { get; init; }
        public decimal Quantity { get; set; }
        public decimal Cost { get; set; }
        public decimal BaseCost { get; set; }
        public bool QuantityValid { get; set; } = true;
        public bool CostValid { get; set; } = true;

        public bool IsValid => QuantityValid && CostValid && Quantity != 0 && Quantity >= -999999999999999.999m && Quantity <= 999999999999999.999m
            && (Product.AllowFractionUnit || decimal.Truncate(Quantity) == Quantity)
            && decimal.Round(Quantity, 3) == Quantity && Cost >= 0 && Cost <= 9999999999999999.99m
            && decimal.Round(Cost, 2) == Cost && (Cost == 0 || Math.Abs(Quantity) <= 9999999999999999.99m / Cost);

        public decimal Total => IsValid ? decimal.Round(Quantity * Cost, 2, MidpointRounding.AwayFromZero) : 0;
    }
}
