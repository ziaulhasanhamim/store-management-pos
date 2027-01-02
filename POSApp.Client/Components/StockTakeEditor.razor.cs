using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using POSApp.Shared.DTOs;
using POSApp.Shared.Services;

namespace POSApp.Client.Components;

public partial class StockTakeEditor : IAsyncDisposable
{
    [Parameter, EditorRequired]
    public StockTakePage InitialData { get; set; } = default!;

    [Parameter]
    public string Currency { get; set; } = "BDT";

    [Parameter]
    public bool CanDelete { get; set; }

    private static readonly string[] ReasonPresets =
    [
        "Monthly audit",
        "Weekly cycle count",
        "Shelf reconciliation",
        "Opening stock check"
    ];

    private StockTakePage Data = default!;
    private List<CountRow> Rows = [];
    private readonly HashSet<int> InitialScopedIds = [];
    private string TakeName = "";
    private string TakeNote = "";
    private string Reason = "";
    private string Search = "";
    private string View = "uncounted";
    private string ProductSearch = "";
    private int? SelectedId;
    private int? EditingId;
    private decimal FoundQuantity = 1;
    private bool FoundQuantityValid = true;
    private bool QuickScanMode;
    private bool AddToCurrentMode; // false = Set total (default, prevents double-counting), true = + Add
    private bool BlindCount; // off by default
    private bool MoreActionsOpen;
    private string? BulkFillMode; // null | "expected" | "zero"
    private bool BulkFillCategoryOnly;
    private UndoScanState? LastQuickScan;
    private int SearchHighlightIndex = -1;
    private ElementReference ProductSearchField;
    private DecimalField? FoundQuantityField;
    private bool FocusSearch = true;
    private bool FocusQuantity;
    private int Page = 1;
    private bool Busy;
    private bool Review;
    private bool Confirmed;
    private bool ConfirmRefresh;
    private bool ConfirmDiscard;
    private string? Error;
    private string? Notice;
    private readonly Guid CompletionId = Guid.NewGuid();
    private List<CountRow> SearchResults = [];
    private CountRow? PendingSelection;
    private CancellationTokenSource? SearchCancellation;
    private CancellationTokenSource? FilterCancellation;
    private bool Searching;
    private long SearchVersion;
    private Task SearchTask = Task.CompletedTask;

    private bool IsApplied => Data.CompletedAt is not null;
    private bool ReadOnly => !Data.CanEdit || Review || ConfirmRefresh || (CanDelete && ConfirmDiscard) || BulkFillMode is not null;
    private bool ShowExpected => !BlindCount || Review || IsApplied;
    private bool HasInvalid => Rows.Any(row => !row.Valid);
    private CountRow? Selected => Rows.FirstOrDefault(row => row.Item.ProductId == SelectedId) ?? PendingSelection;
    private bool CanAdd => !ReadOnly && !Busy && Selected is { Valid: true } && FoundQuantityValid && FoundQuantity >= (AddToCurrentMode ? 0.001m : 0m);

    // Live global metrics derived from in-memory Rows (exact across all pages!)
    private int TotalScopedCount => Rows.Count;
    private int CountedCount => Rows.Count(row => row.Count.HasValue);
    private int UncountedCount => Rows.Count(row => !row.Count.HasValue);
    private int NeedsRecountCount => Rows.Count(row => row.Item.NeedsRecount);
    private int MatchedCount => Rows.Count(row => row.Difference == 0);
    private int ShortageCount => Rows.Count(row => row.Difference < 0);
    private int ExtraCount => Rows.Count(row => row.Difference > 0);
    private int DiscrepancyCount => ShortageCount + ExtraCount;
    private decimal ShortageValue => -Rows.Where(row => row.Difference < 0).Sum(row => row.Value);
    private decimal ExtraValue => Rows.Where(row => row.Difference > 0).Sum(row => row.Value);
    private decimal NetValue => Rows.Sum(row => row.Value);
    private int ProgressPercent => TotalScopedCount > 0 ? Math.Min(100, (int)Math.Round(CountedCount * 100.0 / TotalScopedCount)) : 0;
    private bool HasCatalogExtras => (ListData?.TotalCatalog ?? 0) > TotalScopedCount;

    private List<CountRow> LargeVariances => Rows
        .Where(row => row.Count.HasValue && (Math.Abs(row.Difference!.Value) >= 10m || Math.Abs(row.Value) >= 5000m))
        .OrderByDescending(row => Math.Abs(row.Value))
        .ToList();

    private List<CountRow> BulkFillTargets => Rows
        .Where(row => !row.Count.HasValue && (!BulkFillCategoryOnly || CategoryId is null || row.Item.CategoryId == CategoryId))
        .ToList();

    private decimal BulkFillZeroLoss => BulkFillTargets.Sum(row => decimal.Round(row.Item.Expected * row.Item.UnitCost, 2, MidpointRounding.AwayFromZero));

    private List<CountRow> Filtered => Rows.Where(row => row.Item.ProductId == EditingId || (
        (View != "differences" || !row.Valid || (row.Difference is not null && row.Difference.Value != 0))
        && (string.IsNullOrWhiteSpace(Search) || row.Item.Name.Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase)
            || row.Item.Barcode?.Contains(Search.Trim(), StringComparison.OrdinalIgnoreCase) == true
            || row.Item.ProductId.ToString() == Search.Trim().TrimStart('#')))).ToList();

    protected override void OnParametersSet()
    {
        if (Data is null || Data.Id != InitialData.Id)
        {
            Load(InitialData);
            if (InitialList is not null)
            {
                SetList(InitialList);
            }
            if (!IsApplied)
            {
                View = UncountedCount > 0 ? "uncounted" : TotalScopedCount > 0 ? "all" : "counted";
            }
            else
            {
                View = DiscrepancyCount > 0 ? "differences" : "counted";
            }
        }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (RendererInfo.IsInteractive && !Connected)
        {
            await InitializeRecoveryAsync();
        }
        if (!RendererInfo.IsInteractive || ReadOnly || Busy)
        {
            return;
        }
        if (FocusQuantity && Selected is not null && FoundQuantityField is not null)
        {
            FocusQuantity = false;
            await FoundQuantityField.FocusAsync();
        }
        else if (FocusSearch)
        {
            FocusSearch = false;
            try
            {
                await ProductSearchField.FocusAsync(preventScroll: true);
            }
            catch
            {
            }
        }
    }

    private void CompleteSelection()
    {
        SelectedId = null;
        PendingSelection = null;
        SearchResults = [];
        SearchHighlightIndex = -1;
        ProductSearch = "";
        FocusQuantity = false;
        FoundQuantity = 1;
        FoundQuantityValid = true;
        FocusSearch = true;
    }

    private void ToggleBlindCount()
    {
        BlindCount = !BlindCount;
        if (BlindCount && View is "differences" or "matched" or "shortage" or "extra")
        {
            View = "counted";
            _ = FilterListAsync();
        }
    }

    private void SetQuickScanMode(bool quickScan)
    {
        QuickScanMode = quickScan;
        LastQuickScan = null;
        ClearSelectionSilently();
        FocusSearch = true;
    }

    private void ClearSelectionSilently()
    {
        SelectedId = null;
        PendingSelection = null;
        SearchHighlightIndex = -1;
        AddToCurrentMode = false;
        FoundQuantity = 1;
        FoundQuantityValid = true;
    }

    private Task ProductSearchChanged() => SearchTask = SearchProductsAsync();

    private async Task SearchProductsAsync()
    {
        SearchCancellation?.Cancel();
        SearchCancellation?.Dispose();
        SearchCancellation = new CancellationTokenSource();
        var token = SearchCancellation.Token;
        var version = ++SearchVersion;
        SelectedId = null;
        PendingSelection = null;
        FocusQuantity = false;
        FoundQuantity = 1;
        FoundQuantityValid = true;
        SearchResults = [];
        SearchHighlightIndex = -1;
        Searching = !string.IsNullOrWhiteSpace(ProductSearch);
        if (!Searching)
        {
            return;
        }
        try
        {
            await Task.Delay(180, token);
            var matches = await Takes.SearchAsync(Data.Id, ProductSearch.Trim(), token);
            if (version != SearchVersion || token.IsCancellationRequested)
            {
                return;
            }
            SearchResults = matches.Select(item => Rows.FirstOrDefault(row => row.Item.ProductId == item.ProductId)
                ?? new CountRow { Item = item }).ToList();
            SearchHighlightIndex = SearchResults.Count > 0 ? 0 : -1;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            if (version == SearchVersion)
            {
                Error = "Unable to search products. Try again; your counts are kept.";
            }
        }
        finally
        {
            if (version == SearchVersion)
            {
                Searching = false;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        Disposed = true;
        SaveCancellation?.Cancel();
        SaveCancellation?.Dispose();
        FilterCancellation?.Cancel();
        FilterCancellation?.Dispose();
        SearchVersion++;
        SearchCancellation?.Cancel();
        SearchCancellation?.Dispose();
        if (DraftModule is not null)
        {
            try
            {
                await DraftModule.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
            }
        }
    }

    private async Task SelectProductAsync(int productId)
    {
        if (ReadOnly || Busy || (Rows.Concat(SearchResults).FirstOrDefault(row => row.Item.ProductId == productId)) is not { } row)
        {
            return;
        }
        if (QuickScanMode)
        {
            await QuickIncrementAsync(row);
            return;
        }
        PendingSelection = row;
        SelectedId = productId;
        AddToCurrentMode = false;
        FoundQuantity = row.Count ?? 1;
        FoundQuantityValid = true;
        FocusQuantity = true;
        FocusSearch = false;
        SearchHighlightIndex = -1;
    }

    private async Task QuickIncrementAsync(CountRow row)
    {
        var previous = row.Count;
        var next = (previous ?? 0m) + 1m;
        if (!ValidCount(row, next))
        {
            Error = "The counted total exceeds the supported quantity or value for this item.";
            return;
        }
        var wasInRows = Rows.Contains(row);
        IncludeRow(row);
        SetTotal(row, next);
        MarkRowDirty(row);
        LastQuickScan = new(row.Item.ProductId, row.Item.Name, row.Item.Unit, previous, next, wasInRows);
        Notice = null;
        Error = null;
        CompleteSelection();
        await ChangedAsync(immediate: true);
    }

    private async Task UndoQuickScanAsync()
    {
        if (LastQuickScan is not { } last || ReadOnly || Busy)
        {
            return;
        }
        var row = Rows.FirstOrDefault(r => r.Item.ProductId == last.ProductId);
        if (row is not null)
        {
            if (last.PreviousCount.HasValue)
            {
                SetTotal(row, last.PreviousCount.Value);
            }
            else if (last.WasInRows)
            {
                row.Count = null;
                row.Text = "";
                row.Valid = true;
            }
            else
            {
                Rows.Remove(row);
                ListRows.Remove(row);
            }
            DirtyProductIds.Add(last.ProductId);
            await ChangedAsync(immediate: true);
        }
        LastQuickScan = null;
        Notice = $"Undid scan for {last.Name}.";
        FocusSearch = true;
    }

    private async Task SearchKeyDown(KeyboardEventArgs args)
    {
        if (ReadOnly || Busy)
        {
            return;
        }
        if (args.Key == "ArrowDown")
        {
            if (SearchResults.Count > 0)
            {
                SearchHighlightIndex = Math.Min(SearchHighlightIndex + 1, SearchResults.Count - 1);
                try { await JS.InvokeVoidAsync("scrollSelectedIntoView", $"#take-search-result-{SearchHighlightIndex}"); } catch { }
            }
            return;
        }
        if (args.Key == "ArrowUp")
        {
            if (SearchResults.Count > 0)
            {
                SearchHighlightIndex = Math.Max(SearchHighlightIndex - 1, 0);
                try { await JS.InvokeVoidAsync("scrollSelectedIntoView", $"#take-search-result-{SearchHighlightIndex}"); } catch { }
            }
            return;
        }
        if (args.Key == "Escape")
        {
            await ClearSelection();
            return;
        }
        if (args.Key != "Enter" || args.Repeat)
        {
            return;
        }
        var term = ProductSearch;
        await SearchTask;
        if (term != ProductSearch || ReadOnly || Busy)
        {
            return;
        }
        var trimmed = ProductSearch.Trim();
        var exact = SearchResults.Where(row =>
            string.Equals(row.Item.Barcode, trimmed, StringComparison.OrdinalIgnoreCase)
            || row.Item.ProductId.ToString(CultureInfo.InvariantCulture) == trimmed.TrimStart('#')).ToArray();
        CountRow? match = exact.Length == 1
            ? exact[0]
            : (SearchHighlightIndex >= 0 && SearchHighlightIndex < SearchResults.Count
                ? SearchResults[SearchHighlightIndex]
                : (SearchResults.Count == 1 ? SearchResults[0] : null));
        if (match is not null)
        {
            await SelectProductAsync(match.Item.ProductId);
        }
    }

    private async Task QuantityKeyDown(KeyboardEventArgs args)
    {
        if (args.Key == "Enter" && !args.Repeat)
        {
            await AddSelected();
        }
        else if (args.Key == "Escape")
        {
            await ClearSelection();
        }
    }

    private async Task InlineCountKeyDownAsync(CountRow row, KeyboardEventArgs args)
    {
        if (args.Key != "Enter" || args.Repeat)
        {
            return;
        }
        EditingId = null;
        if (!HasInvalid && DraftModule is not null)
        {
            try
            {
                await DraftModule.InvokeVoidAsync("focusNextCountInput", row.Item.ProductId);
            }
            catch
            {
            }
        }
        if (!HasInvalid && Unsaved)
        {
            await PersistCountsAsync();
        }
    }

    private async Task ClearSelection()
    {
        SelectedId = null;
        PendingSelection = null;
        SearchCancellation?.Cancel();
        SearchVersion++;
        Searching = false;
        SearchResults = [];
        SearchHighlightIndex = -1;
        FocusQuantity = false;
        ProductSearch = "";
        AddToCurrentMode = false;
        FoundQuantity = 1;
        FoundQuantityValid = true;
        FocusSearch = true;
        await RememberFiltersAsync();
    }

    private async Task AddSelected()
    {
        if (!CanAdd || Selected is not { } row)
        {
            return;
        }
        var total = AddToCurrentMode ? (row.Count ?? 0m) + FoundQuantity : FoundQuantity;
        if (!ValidCount(row, total))
        {
            Error = "The counted total exceeds the supported quantity or value for this item.";
            return;
        }
        IncludeRow(row);
        SetTotal(row, total);
        MarkRowDirty(row);
        Notice = AddToCurrentMode
            ? $"{row.Item.Name}: added {FoundQuantity:0.###}. Total counted: {total:0.###} {row.Item.Unit}."
            : $"{row.Item.Name}: counted total set to {total:0.###} {row.Item.Unit}.";
        Error = null;
        LastQuickScan = null;
        CompleteSelection();
        await ChangedAsync(immediate: true);
    }

    private async Task SetExpectedAsync(CountRow row)
    {
        if (ReadOnly || Busy)
        {
            return;
        }
        if (!ValidCount(row, row.Item.Expected))
        {
            Error = $"Expected quantity for {row.Item.Name} exceeds the supported range.";
            return;
        }
        IncludeRow(row);
        SetTotal(row, row.Item.Expected);
        MarkRowDirty(row);
        Notice = $"{row.Item.Name}: marked as expected ({row.Item.Expected:0.###} {row.Item.Unit}).";
        Error = null;
        await ChangedAsync(immediate: true);
    }

    private async Task SetZeroAsync(CountRow row)
    {
        if (ReadOnly || Busy)
        {
            return;
        }
        IncludeRow(row);
        SetTotal(row, 0);
        MarkRowDirty(row);
        Notice = $"{row.Item.Name}: counted total set to 0 {row.Item.Unit}.";
        Error = null;
        await ChangedAsync(immediate: true);
    }

    private async Task MarkNoneFound()
    {
        if (ReadOnly || Busy || Selected is not { } row)
        {
            return;
        }
        await SetZeroAsync(row);
        CompleteSelection();
    }

    private async Task MatchSelectedExpected()
    {
        if (ReadOnly || Busy || Selected is not { } row)
        {
            return;
        }
        await SetExpectedAsync(row);
        CompleteSelection();
    }

    private void OpenBulkFill(string mode)
    {
        if (ReadOnly || Busy)
        {
            return;
        }
        BulkFillCategoryOnly = CategoryId is not null;
        BulkFillMode = mode;
    }

    private async Task ConfirmBulkFillAsync()
    {
        if (Busy || BulkFillMode is null)
        {
            return;
        }
        var targets = BulkFillTargets;
        if (targets.Count == 0)
        {
            BulkFillMode = null;
            return;
        }
        var mode = BulkFillMode;
        var applied = 0;
        foreach (var row in targets)
        {
            var value = mode == "expected" ? row.Item.Expected : 0m;
            if (!ValidCount(row, value))
            {
                continue;
            }
            SetTotal(row, value);
            MarkRowDirty(row);
            applied++;
        }
        BulkFillMode = null;
        Notice = mode == "expected"
            ? $"Filled {applied} uncounted {(applied == 1 ? "item" : "items")} with their expected quantities."
            : $"Set {applied} uncounted {(applied == 1 ? "item" : "items")} to 0.";
        Error = null;
        await ChangedAsync(immediate: true);
    }

    private async Task ClearOrRemoveCountAsync(CountRow row)
    {
        if (ReadOnly || Busy)
        {
            return;
        }
        var target = Rows.FirstOrDefault(r => r.Item.ProductId == row.Item.ProductId);
        if (target is null)
        {
            return;
        }
        if (InitialScopedIds.Contains(target.Item.ProductId))
        {
            // Keep item in scope as "Not counted" so it moves cleanly back to Uncounted tab
            target.Count = null;
            target.Text = "";
            target.Valid = true;
            Notice = $"{target.Item.Name} cleared and moved back to Not counted.";
        }
        else
        {
            Rows.Remove(target);
            ListRows.Remove(target);
            Notice = $"{target.Item.Name} removed from this count. Its stock will stay unchanged.";
        }
        target.Item = target.Item with { NeedsRecount = false, RecountReason = null, PostCountDelta = 0m };
        DirtyProductIds.Add(target.Item.ProductId);
        Error = null;
        await ChangedAsync(immediate: true);
    }

    private void MarkRowDirty(CountRow row)
    {
        if (row.Count.HasValue)
        {
            row.Item = row.Item with { NeedsRecount = false, RecountReason = null };
        }
        DirtyProductIds.Add(row.Item.ProductId);
    }

    private void IncludeRow(CountRow row)
    {
        if (!Rows.Contains(row))
        {
            Rows.Insert(0, row);
        }
    }

    private static void SetTotal(CountRow row, decimal total)
    {
        row.Count = total;
        row.Text = total.ToString("0.###", CultureInfo.InvariantCulture);
        row.Valid = true;
    }

    private static bool ValidCount(CountRow row, decimal count) =>
        count >= 0 && count <= 999999999999999.999m && decimal.Round(count, 3) == count
        && (row.Item.AllowFractionUnit || decimal.Truncate(count) == count)
        && (row.Item.UnitCost == 0 || Math.Abs(count - row.Item.Expected) <= 9999999999999999.99m / row.Item.UnitCost);

    private void Load(StockTakePage data)
    {
        Data = data;
        TakeName = data.Name;
        TakeNote = data.Note;
        Reason = data.Reason;
        DirtyProductIds.Clear();
        ReasonDirty = false;
        MetadataDirty = false;
        Rows = data.Items.Select(item => new CountRow
        {
            Item = item,
            Count = item.Counted,
            Text = item.Counted?.ToString("0.###", CultureInfo.InvariantCulture) ?? ""
        }).ToList();
        InitialScopedIds.Clear();
        foreach (var item in data.Items)
        {
            InitialScopedIds.Add(item.ProductId);
        }
        Page = Math.Clamp(Page, 1, Math.Max(1, (Filtered.Count + 29) / 30));
    }

    private async Task SetCount(CountRow row, ChangeEventArgs args)
    {
        if (ReadOnly || Busy)
        {
            return;
        }
        row.Text = args.Value?.ToString()?.Trim() ?? "";
        row.Count = null;
        row.Valid = row.Text.Length == 0;
        if (decimal.TryParse(row.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var count)
            && ValidCount(row, count))
        {
            row.Valid = true;
            row.Count = count;
            row.Item = row.Item with { NeedsRecount = false, RecountReason = null };
        }
        if (row.Count.HasValue || row.Text.Length > 0)
        {
            IncludeRow(row);
        }
        DirtyProductIds.Add(row.Item.ProductId);
        Notice = null;
        await ChangedAsync();
    }

    private async Task FinishEditing()
    {
        EditingId = null;
        if (!HasInvalid && Unsaved && await PersistCountsAsync())
        {
            await LoadListAsync();
        }
    }

    private async Task JumpToItemInCountAsync(string itemName)
    {
        Review = false;
        Confirmed = false;
        Search = itemName;
        View = "all";
        CategoryId = null;
        Page = 1;
        await LoadListAsync();
    }

    private async Task BackToCounting()
    {
        Review = false;
        Confirmed = false;
        View = UncountedCount > 0 ? "uncounted" : "all";
        Page = 1;
        await LoadListAsync();
    }

    private Task SaveDraftAsync() => RunAsync(async () =>
    {
        await SaveCountsAsync();
        Notice = "Draft saved. Inventory has not changed.";
    });

    private Task ReviewAsync() => RunAsync(async () =>
    {
        await SaveCountsAsync();
        View = DiscrepancyCount > 0 ? "differences" : "counted";
        Search = "";
        CategoryId = null;
        Page = 1;
        Review = true;
        Confirmed = false;
        await LoadListAsync();
    });

    private Task RefreshAsync() => RunAsync(async () =>
    {
        await SaveCountsAsync();
        var refreshed = await Takes.RefreshAsync(Data.Id, new(Data.Revision));
        Load(refreshed);
        ConfirmRefresh = false;
        await LoadListAsync();
        var parts = new List<string>();
        if (refreshed.RolledForwardCount > 0)
        {
            parts.Add($"{refreshed.RolledForwardCount} counted {(refreshed.RolledForwardCount == 1 ? "item" : "items")} rolled forward with live movements");
        }
        if (refreshed.AddedProductsCount > 0)
        {
            parts.Add($"{refreshed.AddedProductsCount} new {(refreshed.AddedProductsCount == 1 ? "product" : "products")} added");
        }
        if (refreshed.NeedsRecountCount > 0)
        {
            parts.Add($"{refreshed.NeedsRecountCount} {(refreshed.NeedsRecountCount == 1 ? "item needs" : "items need")} recounting");
        }
        Notice = parts.Count > 0
            ? $"Live movements synced: {string.Join(" · ", parts)}."
            : "Live movements synced. All counts are up to date.";
    });

    private Task ApplyAsync() => RunAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(Reason))
        {
            throw new ValidationException("Enter a reason or pick a preset note before applying adjustments.");
        }
        await SaveCountsAsync();
        try
        {
            Load(await Takes.ApplyAsync(Data.Id, new(CompletionId, Data.Revision, Confirmed) { Reason = Reason.Trim() }));
            Review = false;
            View = DiscrepancyCount > 0 ? "differences" : "counted";
            await LoadListAsync();
            Notice = "Stock take applied. Every adjustment is recorded in the item's stock history.";
        }
        catch (Exception ex) when (ex is InventoryRequestException or ValidationException)
        {
            var latest = await Takes.ReadAsync(Data.Id);
            Load(latest);
            if (NeedsRecountCount > 0)
            {
                Review = false;
                Confirmed = false;
                View = "recount";
            }
            await LoadListAsync();
            throw;
        }
    });

    private async Task DiscardDraftAsync()
    {
        if (Busy || !CanDelete)
        {
            return;
        }
        Busy = true;
        Error = null;
        Notice = null;
        try
        {
            await Takes.DiscardDraftAsync(Data.Id);
            SavedVersion = ChangeVersion;
            if (DraftModule is not null)
            {
                try
                {
                    await DraftModule.InvokeVoidAsync("clear", DraftKey, DraftVersion);
                }
                catch (JSException)
                {
                }
            }
            Navigation.NavigateTo("/stock/takes");
        }
        catch (Exception exception)
        {
            Error = exception is InventoryRequestException or ValidationException
                ? exception.Message : "Unable to delete this stock take. Retry safely.";
        }
        finally
        {
            Busy = false;
            await RenderAsync();
        }
    }

    private void ApplyReasonPreset(string preset)
    {
        Reason = preset;
        ReasonDirty = true;
        _ = ChangedAsync();
    }

    private Task ReasonChangedAsync()
    {
        ReasonDirty = true;
        return ChangedAsync();
    }

    private Task MetadataChangedAsync()
    {
        MetadataDirty = true;
        return ChangedAsync();
    }

    private async Task SaveCountsAsync()
    {
        if (!await PersistCountsAsync(force: true))
        {
            throw new ValidationException(Error ?? "Correct the draft before continuing.");
        }
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (Busy || HasInvalid)
        {
            return;
        }
        Busy = true;
        Error = null;
        Notice = null;
        try
        {
            await action();
        }
        catch (Exception exception)
        {
            Error = exception is InventoryRequestException or ValidationException
                ? exception.Message : "Unable to save. Your counts are kept; retry the same action safely.";
        }
        finally
        {
            Busy = false;
        }
    }

    private string Money(decimal amount) => $"{amount:N2} {Currency}";

    private sealed record UndoScanState(int ProductId, string Name, string Unit, decimal? PreviousCount, decimal NewCount, bool WasInRows);

    private sealed class CountRow
    {
        public required StockTakeLine Item { get; set; }
        public string Text { get; set; } = "";
        public decimal? Count { get; set; }
        public bool Valid { get; set; } = true;
        public decimal? Difference => Count - Item.Expected;
        public decimal Value => Difference is not null
            ? decimal.Round(Difference.Value * Item.UnitCost, 2, MidpointRounding.AwayFromZero) : 0;
    }
}
