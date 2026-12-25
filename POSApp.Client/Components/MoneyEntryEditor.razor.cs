using Microsoft.AspNetCore.Components;
using POSApp.Client.DTOs;
using POSApp.Client.Enums;
using POSApp.Client.Services;

namespace POSApp.Client.Components;

public partial class MoneyEntryEditor
{
    private LocalDraft<MoneyEditorState>? Recovery;
    private MoneyEditorState DraftState => new(BatchId, Data.WorkingDate,
        Lines.Select(line => new MoneyEditorLine(line.Input, line.ValidAmount, line.FixedParty)).ToArray());

    private void RestoreDraft(MoneyEditorState draft)
    {
        if (draft.BatchId == Guid.Empty || draft.Lines is null || draft.Lines.Length > 100
            || draft.Lines.Any(line => line is null || line.Input is null))
        {
            throw new InvalidOperationException("This saved draft is incompatible. It has been kept; start a new draft or use the server copy.");
        }
        BatchId = draft.BatchId;
        if (Data.WorkingDate != draft.WorkingDate)
        {
            Error = "Draft recovered from a different working day. Review the current day before submitting.";
        }
        Lines = draft.Lines.Select(line => new DraftLine
        {
            Input = line.Input,
            ValidAmount = line.ValidAmount,
            FixedParty = line.FixedParty
        }).ToList();
        if (!IsExpense && !IsSupplier)
        {
            _ = HydrateCustomersAsync(Lines.Select(l => l.Input.PartyId).Where(id => id > 0).Distinct().ToArray());
        }
    }

    [Parameter, EditorRequired]
    public MoneyEntryPage InitialData { get; set; } = default!;

    [Parameter]
    public int? InitialPartyId { get; set; }

    [Parameter]
    public string Currency { get; set; } = "BDT";

    private MoneyEntryPage Data = default!;
    private List<DraftLine> Lines = [];
    private Guid BatchId = Guid.NewGuid();
    private string? Error;
    private string? Notice;
    private List<string> SaveWarnings = [];
    private string NewCategory = "";
    private int CategoryVersion;
    private bool Busy;
    private bool LoadingRows;
    private bool DraftReady = true;
    private bool IsBackdating;
    private TimeOnly SelectedTime = new(12, 0);
    private IReadOnlySet<int> PendingIds => Lines
        .Where(line => line.Input.Id.HasValue)
        .Select(line => line.Input.Id!.Value)
        .ToHashSet();

    private bool IsExpense => Data.Kind == "expenses";
    private bool IsSupplier => Data.Kind == "supplier-payments";
    private readonly Dictionary<int, CustomerOption> CustomerCache = new();
    private IReadOnlyList<SearchableSelect.Option> SupplierOptions => IsSupplier
        ? Data.Parties.Select(p => new SearchableSelect.Option(p.Id, p.Name, Money(p.Balance))).ToArray()
        : [];
    private string Label => IsExpense ? "Expenses" : IsSupplier ? "Supplier payments" : "Customer collections";
    private bool SaveDisabled => Lines.Count is 0 or > 100 || Lines.Any(line => !line.ValidAmount
        || line.Input.Amount <= 0 || (IsExpense ? line.Input.CategoryId == 0 : line.Input.PartyId == 0));

    protected override void OnInitialized()
    {
        Data = InitialData;
        if (!IsExpense && !IsSupplier)
        {
            foreach (var party in Data.Parties)
            {
                CustomerCache[party.Id] = new CustomerOption(party.Id, party.Name, party.Balance) { Phone = party.Phone };
            }
        }
        AddLine();
        Lines[0].Input.PartyId = InitialPartyId ?? 0;
    }

    private SearchableSelect.Option? GetCustomerSelectOption(int id) =>
        id > 0 && CustomerCache.TryGetValue(id, out var customer)
            ? new SearchableSelect.Option(customer.Id, customer.Name, Money(customer.Balance), customer.Phone)
            : null;

    private async Task<IReadOnlyList<SearchableSelect.Option>> SearchCustomersAsync(string? term, CancellationToken ct)
    {
        var results = await Entries.SearchCustomersAsync(term, ct);
        foreach (var customer in results)
        {
            CustomerCache[customer.Id] = customer;
        }
        return results.Select(c => new SearchableSelect.Option(c.Id, c.Name, Money(c.Balance), c.Phone)).ToArray();
    }

    private void OnCustomerSelected(DraftLine line, int id)
    {
        line.Input.PartyId = id;
    }

    private async Task HydrateCustomerAsync(int id)
    {
        if (id <= 0)
        {
            return;
        }
        try
        {
            var customer = await Entries.GetCustomerAsync(id);
            if (customer is not null)
            {
                CustomerCache[customer.Id] = customer;
                await InvokeAsync(StateHasChanged);
            }
        }
        catch
        {
        }
    }

    private async Task HydrateCustomersAsync(IReadOnlyList<int> ids)
    {
        var updated = false;
        foreach (var id in ids)
        {
            try
            {
                var customer = await Entries.GetCustomerAsync(id);
                if (customer is not null)
                {
                    CustomerCache[customer.Id] = customer;
                    updated = true;
                }
            }
            catch
            {
            }
        }
        if (updated)
        {
            await InvokeAsync(StateHasChanged);
        }
    }

    private async Task ChangePageAsync(int page)
    {
        if (Busy || LoadingRows)
        {
            return;
        }
        LoadingRows = true;
        Error = null;
        try
        {
            Data = await Entries.ReadAsync(Data.Kind, Data.Date, page, Data.Pagination?.Size ?? 30);
        }
        catch (Exception exception)
        {
            Error = Message(exception);
        }
        finally
        {
            LoadingRows = false;
        }
    }

    private void ResetDraft()
    {
        Error = null;
        Notice = null;
        SaveWarnings = [];
        IsBackdating = false;
        SelectedTime = new(12, 0);
        BatchId = Guid.NewGuid();
        Lines = [];
        AddLine();
    }

    private void AddLine()
    {
        var last = Lines.LastOrDefault()?.Input;
        Lines.Add(new DraftLine
        {
            Input = new MoneyEntryInput
            {
                PartyId = last?.PartyId ?? 0,
                CategoryId = 0,
                StockLocationId = last?.StockLocationId ?? Data.UserDefaultLocationId,
                Method = last?.Method ?? PaymentMethod.Cash
            }
        });
    }

    private void Edit(MoneyEntryRow row)
    {
        if (Busy || !row.CanEdit || Lines.Any(line => line.Input.Id == row.Id))
        {
            return;
        }
        Lines.RemoveAll(line => line.Input.Id is null && line.Input.Amount == 0 && line.Input.Notes.Length == 0);
        Lines.Add(new DraftLine
        {
            FixedParty = row.PurchaseId is not null,
            Input = new MoneyEntryInput
            {
                Id = row.Id,
                Revision = row.Revision,
                PartyId = row.PartyId,
                CategoryId = row.CategoryId,
                StockLocationId = row.StockLocationId,
                Amount = row.Amount,
                Method = row.Method,
                Notes = row.Notes,
                Receipt = row.Receipt,
                TransactionTime = row.At
            }
        });
        if (!IsExpense && !IsSupplier && row.PartyId > 0 && !CustomerCache.ContainsKey(row.PartyId))
        {
            CustomerCache[row.PartyId] = new CustomerOption(row.PartyId, row.Party, 0m);
            _ = HydrateCustomerAsync(row.PartyId);
        }
        Notice = $"Editing entry #{row.Id}. Save to apply the correction.";
    }

    private async Task Save()
    {
        if (Busy || SaveDisabled)
        {
            return;
        }
        Busy = true;
        Error = null;
        Notice = null;
        SaveWarnings = [];
        var committed = false;
        try
        {
            if (Data.Date != Data.WorkingDate)
            {
                var localDt = Data.Date.ToDateTime(SelectedTime);
                var converted = UserTime.ToUtcFromLocal(localDt);
                foreach (var line in Lines)
                {
                    if (line.Input.Id is null || !line.Input.TransactionTime.HasValue)
                    {
                        line.Input.TransactionTime = converted;
                    }
                }
            }
            else if (Data.CanBackdate && IsBackdating)
            {
                var localDt = Data.WorkingDate.ToDateTime(SelectedTime);
                var converted = UserTime.ToUtcFromLocal(localDt);
                foreach (var line in Lines)
                {
                    line.Input.TransactionTime = converted;
                }
            }
            else
            {
                foreach (var line in Lines)
                {
                    if (line.Input.Id is null)
                    {
                        line.Input.TransactionTime = null;
                    }
                }
            }

            var result = await Entries.SaveAsync(Data.Kind, new MoneyEntryCommand(BatchId, Data.Date,
                Lines.Select(line => line.Input).ToArray()));
            committed = true;
            BatchId = Guid.NewGuid();
            IsBackdating = false;
            SelectedTime = new(12, 0);
            Lines = [];
            AddLine();
            Notice = $"Saved {result.Ids.Count} {(result.Ids.Count == 1 ? "entry" : "entries")} for {Data.Date:dd MMM yyyy}. Ready for a new entry.";
            SaveWarnings = result.Warnings.ToList();
            Data = await Entries.ReadAsync(Data.Kind, Data.Date, Data.Pagination?.Number ?? 1, Data.Pagination?.Size ?? 30);
        }
        catch (Exception exception)
        {
            Error = committed ? "Entries were saved, but the history could not refresh. Use the refresh button below." : Message(exception);
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task AddCategory()
    {
        if (Busy || string.IsNullOrWhiteSpace(NewCategory))
        {
            return;
        }
        Busy = true;
        Error = null;
        try
        {
            var savedName = NewCategory.Trim();
            var id = await Entries.SaveCategoryAsync(new(null, savedName));
            Data = await Entries.ReadAsync(Data.Kind, Data.Date, Data.Pagination?.Number ?? 1, Data.Pagination?.Size ?? 30);
            CategoryVersion++;
            NewCategory = "";
            Notice = $"Category '{savedName}' added. Select it from the category list.";
        }
        catch (Exception exception)
        {
            Error = Message(exception);
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task VoidEntryAsync(MoneyEntryRow row)
    {
        if (Busy)
        {
            return;
        }
        Busy = true;
        Error = null;
        Notice = null;
        try
        {
            await Entries.DeleteAsync(Data.Kind, row.Id);
            Notice = IsExpense
                ? $"Expense #{row.Id} was successfully voided."
                : IsSupplier
                    ? $"Payment #{row.Id} was successfully voided. The supplier balance has been restored."
                    : $"Collection #{row.Id} was successfully voided. The customer balance has been restored.";
            Data = await Entries.ReadAsync(Data.Kind, Data.Date, Data.Pagination?.Number ?? 1, Data.Pagination?.Size ?? 30);
        }
        catch (Exception exception)
        {
            Error = Message(exception);
        }
        finally
        {
            Busy = false;
        }
    }

    private async Task Refresh()
    {
        if (Busy)
        {
            return;
        }
        Busy = true;
        Error = null;
        try
        {
            Data = await Entries.ReadAsync(Data.Kind, Data.Date, Data.Pagination?.Number ?? 1, Data.Pagination?.Size ?? 30);
        }
        catch (Exception exception)
        {
            Error = Message(exception);
        }
        finally
        {
            Busy = false;
        }
    }

    private static string Message(Exception exception) => exception switch
    {
        System.ComponentModel.DataAnnotations.ValidationException or InventoryRequestException => exception.Message,
        UnauthorizedAccessException => "Your account no longer has access to this operation.",
        _ => "Unable to complete the request. Your pending entries are kept; retrying won't duplicate them."
    };

    private string Money(decimal amount) => $"{amount:N2} {Currency}";

    private IReadOnlyList<string> GetPendingNegativeWarnings()
    {
        if (!IsExpense && !IsSupplier)
        {
            return [];
        }

        var warnings = new List<string>();
        var currentDay = Data.Date == Data.WorkingDate;
        var cashDeltaByLocation = new Dictionary<int, decimal>();
        var hasCashLineByLocation = new HashSet<int>();
        decimal bankOutflow = 0m;

        foreach (var line in Lines)
        {
            var amount = line.ValidAmount && line.Input.Amount > 0 ? line.Input.Amount : 0m;
            var existing = line.Input.Id is int existingId
                ? Data.Rows.FirstOrDefault(r => r.Id == existingId)
                : null;

            if (line.Input.Method == PaymentMethod.Cash)
            {
                var locId = IsExpense
                    ? (line.Input.StockLocationId ?? Data.ResolvedCashLocationId)
                    : Data.ResolvedCashLocationId;
                if (locId is int cashLocId)
                {
                    hasCashLineByLocation.Add(cashLocId);
                    cashDeltaByLocation[cashLocId] = cashDeltaByLocation.GetValueOrDefault(cashLocId) + amount;
                }
            }
            else
            {
                bankOutflow += amount;
            }

            if (existing is not null)
            {
                if (existing.Method == PaymentMethod.Cash)
                {
                    var oldLocId = existing.StockLocationId ?? Data.ResolvedCashLocationId;
                    if (oldLocId is int oldCashLocId)
                    {
                        cashDeltaByLocation[oldCashLocId] = cashDeltaByLocation.GetValueOrDefault(oldCashLocId) - existing.Amount;
                    }
                }
                else
                {
                    bankOutflow -= existing.Amount;
                }
            }
        }

        if (currentDay)
        {
            foreach (var drawer in Data.DrawerBalances)
            {
                var outflow = cashDeltaByLocation.GetValueOrDefault(drawer.LocationId);
                var projected = drawer.CashBalance - outflow;
                if (outflow > 0 && projected < 0)
                {
                    warnings.Add(drawer.CashBalance >= 0
                        ? $"Cash balance at {drawer.LocationName} ({Money(drawer.CashBalance)}) will become negative ({Money(projected)}) after saving."
                        : $"Cash balance at {drawer.LocationName} is already negative ({Money(drawer.CashBalance)}) and will become {Money(projected)} after saving.");
                }
                else if (drawer.CashBalance < 0 && hasCashLineByLocation.Contains(drawer.LocationId))
                {
                    warnings.Add($"Cash balance at {drawer.LocationName} is currently negative ({Money(drawer.CashBalance)}).");
                }
            }

            if (Data.BankBalance is decimal bankBal && bankOutflow > 0 && bankBal - bankOutflow < 0)
            {
                var projectedBank = bankBal - bankOutflow;
                warnings.Add(bankBal >= 0
                    ? $"Bank balance ({Money(bankBal)}) will become negative ({Money(projectedBank)}) after saving."
                    : $"Bank balance is already negative ({Money(bankBal)}) and will become {Money(projectedBank)} after saving.");
            }
        }

        if (IsSupplier)
        {
            var supplierDelta = new Dictionary<int, decimal>();
            foreach (var line in Lines)
            {
                var amount = line.ValidAmount && line.Input.Amount > 0 ? line.Input.Amount : 0m;
                if (line.Input.PartyId > 0 && amount > 0)
                {
                    supplierDelta[line.Input.PartyId] = supplierDelta.GetValueOrDefault(line.Input.PartyId) + amount;
                }
                if (line.Input.Id is int existingId)
                {
                    var existing = Data.Rows.FirstOrDefault(r => r.Id == existingId);
                    if (existing is not null && existing.PartyId > 0)
                    {
                        supplierDelta[existing.PartyId] = supplierDelta.GetValueOrDefault(existing.PartyId) - existing.Amount;
                    }
                }
            }

            foreach (var (partyId, delta) in supplierDelta)
            {
                if (delta <= 0)
                {
                    continue;
                }
                var party = Data.Parties.FirstOrDefault(p => p.Id == partyId);
                if (party is not null && party.Balance - delta < 0)
                {
                    warnings.Add($"Supplier balance for {party.Name} will become negative ({Money(party.Balance - delta)} advance/overpayment).");
                }
            }
        }

        return warnings;
    }

    private sealed class DraftLine
    {
        public required MoneyEntryInput Input { get; init; }
        public bool ValidAmount { get; set; } = true;
        public bool FixedParty { get; init; }
    }
}
