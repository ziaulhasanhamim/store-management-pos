using Microsoft.JSInterop;
using Microsoft.AspNetCore.Components;
using POSApp.Shared.DTOs;

namespace POSApp.Client.Components;

public partial class StockTakeEditor
{
    [Parameter]
    public StockTakeList? InitialList { get; set; }

    private StockTakeList? ListData;
    private List<CountRow> ListRows = [];
    private string Sort = "name";
    private int? CategoryId;
    private int PageSize = 30;
    private bool ListLoading;
    private long ListVersion;
    private IEnumerable<CountRow> HiddenInvalid => Rows.Where(row => (!row.Valid || row.Item.ProductId == EditingId) && !ListRows.Contains(row));
    private int MatchingCount => ListData?.Count ?? Filtered.Count;

    private void SetList(StockTakeList data)
    {
        ListData = data;
        Page = data.Page;
        var list = new List<CountRow>(data.Rows.Count);
        foreach (var row in data.Rows)
        {
            var existing = Rows.FirstOrDefault(added => added.Item.ProductId == row.Item.ProductId);
            if (existing is not null)
            {
                if (!DirtyProductIds.Contains(row.Item.ProductId) && EditingId != row.Item.ProductId)
                {
                    existing.Item = row.Item;
                }
                list.Add(existing);
            }
            else
            {
                list.Add(new CountRow
                {
                    Item = row.Item,
                    Count = row.Item.Counted,
                    Text = row.Item.Counted?.ToString("0.###") ?? ""
                });
            }
        }
        ListRows = list;
    }

    private async Task LoadListAsync()
    {
        var version = ++ListVersion;
        ListLoading = true;
        await RenderAsync();
        try
        {
            var data = await Takes.BrowseAsync(Data.Id, Search, View, CategoryId, Sort, Page, PageSize);
            if (version == ListVersion)
            {
                SetList(data);
                if (Error == "Unable to load the product list. Retry the search; your counts are kept.")
                {
                    Error = null;
                }
            }
        }
        catch (Exception)
        {
            Error = "Unable to load the product list. Retry the search; your counts are kept.";
        }
        finally
        {
            if (version == ListVersion)
            {
                ListLoading = false;
                await RenderAsync();
            }
        }
    }

    private async Task SelectTabAsync(string view)
    {
        if (View == view && !ListLoading)
        {
            return;
        }
        View = view;
        Page = 1;
        await RememberFiltersAsync();
        if (HasInvalid || Unsaved && !await PersistCountsAsync())
        {
            return;
        }
        await LoadListAsync();
    }

    private async Task DebouncedFilterChangedAsync()
    {
        FilterCancellation?.Cancel();
        FilterCancellation?.Dispose();
        FilterCancellation = new CancellationTokenSource();
        var token = FilterCancellation.Token;
        await RememberFiltersAsync();
        try
        {
            await Task.Delay(250, token);
            if (!token.IsCancellationRequested)
            {
                await FilterListAsync();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private async Task FilterListAsync()
    {
        Page = 1;
        await RememberFiltersAsync();
        if (HasInvalid || Unsaved && !await PersistCountsAsync())
        {
            return;
        }
        await LoadListAsync();
    }

    private async Task SortListAsync(string sort)
    {
        Sort = sort;
        await FilterListAsync();
    }

    private async Task ChangePageAsync(int change)
    {
        if (HasInvalid || Unsaved && !await PersistCountsAsync())
        {
            return;
        }
        Page += change;
        await RememberFiltersAsync();
        await LoadListAsync();
    }

    private async Task RememberFiltersAsync()
    {
        if (DraftModule is null)
        {
            return;
        }
        try
        {
            await DraftModule.InvokeVoidAsync("save", DraftKey + ":filters", new StockTakeFilters(
                Search, View, CategoryId, Sort, Page, PageSize, ProductSearch));
        }
        catch (JSException)
        {
            StorageWarning = "Unable to remember filters on this browser.";
        }
    }

    private async Task RestoreFiltersAsync()
    {
        if (DraftModule is null)
        {
            return;
        }
        try
        {
            var filters = await DraftModule.InvokeAsync<StockTakeFilters?>("read", DraftKey + ":filters");
            if (filters is null)
            {
                return;
            }
            Search = filters.Search;
            View = string.IsNullOrEmpty(filters.View) ? (UncountedCount > 0 ? "uncounted" : "all") : filters.View;
            CategoryId = filters.CategoryId;
            Sort = filters.Sort;
            Page = Math.Max(1, filters.Page);
            PageSize = filters.PageSize is 30 or 50 or 100 ? filters.PageSize : 30;
            ProductSearch = filters.ProductSearch;
            Searching = !string.IsNullOrWhiteSpace(ProductSearch);
            await LoadListAsync();
        }
        catch (JSException)
        {
            StorageWarning = "Unable to restore filters on this browser.";
        }
    }

    private bool InScope(CountRow row) => Rows.Any(added => added.Item.ProductId == row.Item.ProductId);

    private string RowStatus(CountRow row)
    {
        if (!row.Valid) return "Check count";
        if (row.Item.NeedsRecount && !row.Count.HasValue) return "Recount needed";
        if (BlindCount && !Review && !IsApplied)
        {
            if (row.Count.HasValue) return "Counted";
            return InScope(row) ? "Not counted" : "Not added";
        }
        return row.Difference switch
        {
            < 0 => "Shortage",
            > 0 => "Extra",
            0 => "Matched",
            _ => InScope(row) ? "Not counted" : "Not added"
        };
    }

    private string RowAccentClass(CountRow row)
    {
        if (!row.Valid) return "border-l-2 border-l-red-500 bg-red-50/30";
        if (row.Item.NeedsRecount && !row.Count.HasValue) return "border-l-2 border-l-amber-500 bg-amber-50/60";
        if (BlindCount && !Review && !IsApplied)
        {
            return row.Count.HasValue ? "border-l-2 border-l-blue-500 bg-blue-50/25" : "";
        }
        return row.Difference switch
        {
            < 0 => "border-l-2 border-l-rose-500 bg-rose-50/40",
            > 0 => "border-l-2 border-l-emerald-500 bg-emerald-50/40",
            0 => "border-l-2 border-l-emerald-400",
            _ => InScope(row) ? "" : "bg-slate-50/40 text-slate-500"
        };
    }

    private string RowBadgeClass(CountRow row)
    {
        if (!row.Valid) return "bg-red-50 text-red-700 ring-red-200";
        if (row.Item.NeedsRecount && !row.Count.HasValue) return "bg-amber-50 text-amber-800 ring-amber-200";
        if (BlindCount && !Review && !IsApplied)
        {
            return row.Count.HasValue ? "bg-blue-50 text-blue-700 ring-blue-200" : "bg-slate-100 text-slate-600 ring-slate-200";
        }
        return row.Difference switch
        {
            < 0 => "bg-rose-50 text-rose-700 ring-rose-200",
            > 0 => "bg-emerald-50 text-emerald-700 ring-emerald-200",
            0 => "bg-emerald-50 text-emerald-700 ring-emerald-200",
            _ => InScope(row) ? "bg-slate-100 text-slate-600 ring-slate-200" : "bg-slate-50 text-slate-500 ring-slate-200"
        };
    }

    private IReadOnlyList<CountRow> VisibleRows
    {
        get
        {
            if (Review || IsApplied)
            {
                return View switch
                {
                    "differences" => Rows.Where(r => r.Count.HasValue && r.Difference != 0).OrderByDescending(r => Math.Abs(r.Value)).ToList(),
                    "counted" => Rows.Where(r => r.Count.HasValue).ToList(),
                    "uncounted" => Rows.Where(r => !r.Count.HasValue).ToList(),
                    "recount" => Rows.Where(r => r.Item.NeedsRecount).ToList(),
                    _ => Rows
                };
            }
            return ListRows;
        }
    }
}
