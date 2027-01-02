using System.Globalization;
using System.Text;
using MauiReactor;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Layouts;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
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

public sealed class StockViewState
{
    // Filters
    public string StockFilter { get; set; } = "all"; // "all" | "in" | "out"
    public string? ArchiveFilter { get; set; } // null | "partial" | "archived"
    public int? CategoryId { get; set; }
    public int? SupplierFilterId { get; set; }
    public int? LocationFilterId { get; set; }
    public string SortKey { get; set; } = "id";
    public bool FiltersOpen { get; set; }
    public string MinStockText { get; set; } = string.Empty;
    public string MaxStockText { get; set; } = string.Empty;
    public int LabelPresetIdx { get; set; }
    public bool PrintingLabels { get; set; }
    public int Page { get; set; } = 1;

    // Lookup data
    public IReadOnlyList<Lookup> Categories { get; set; } = [];
    public IReadOnlyList<ProductCategoryRow> CategoryRows { get; set; } = [];
    public IReadOnlyList<SupplierOption> Suppliers { get; set; } = [];
    public IReadOnlyList<Lookup> Locations { get; set; } = [];
    public IReadOnlyList<ProductAttributeDefinitionOption> AttrDefs { get; set; } = [];

    // List state
    public CatalogPageDto? ItemsPage { get; set; }
    public bool Loading { get; set; }
    public bool Exporting { get; set; }
    public string? Error { get; set; }

    // Inspector state (4 tabs)
    public ItemDetail? SelectedDetail { get; set; }
    public bool DetailLoading { get; set; }
    public int? DetailHistoryLocId { get; set; }
    public int DetailHistoryPage { get; set; } = 1;
    public HashSet<string> ExportColumns { get; set; } = [];
    public bool ShowExportPicker { get; set; }
    public string InspectorTab { get; set; } = "overview"; // "overview" | "barcodes" | "stock" | "cost"
    public int LabelCopies { get; set; } = 1;

    // Create product state
    public bool ShowNewProduct { get; set; }
    public string NewName { get; set; } = string.Empty;
    public string NewBarcode { get; set; } = string.Empty;
    public bool NewAutoBarcode { get; set; } = true;
    public string NewUnit { get; set; } = "piece";
    public string NewPriceText { get; set; } = string.Empty;
    public string NewCostText { get; set; } = string.Empty;
    public string NewReorderText { get; set; } = "0";
    public bool NewNonStocked { get; set; }
    public bool NewFractional { get; set; }
    public string NewDescription { get; set; } = string.Empty;
    public int? NewCategoryId { get; set; }
    public int? NewSupplierId { get; set; }
    public Dictionary<int, StockView.AttrDraft> NewAttrs { get; set; } = [];
    public bool SavingProduct { get; set; }

    // Edit product state inside inspector
    public int? EditingProductId { get; set; }
    public string EditName { get; set; } = string.Empty;
    public string EditBarcode { get; set; } = string.Empty;
    public bool EditAutoBarcode { get; set; } = true;
    public string EditUnit { get; set; } = "piece";
    public string EditPriceText { get; set; } = string.Empty;
    public string EditCostText { get; set; } = string.Empty;
    public string EditReorderText { get; set; } = "0";
    public bool EditNonStocked { get; set; }
    public bool EditFractional { get; set; }
    public string EditDescription { get; set; } = string.Empty;
    public int? EditCategoryId { get; set; }
    public int? EditSupplierId { get; set; }
    public Dictionary<int, StockView.AttrDraft> EditAttrs { get; set; } = [];
    public bool UpdatingProduct { get; set; }

    // Batch mode (Batch Labels + Bulk Archive)
    public bool BatchMode { get; set; }
    public bool ShowBatchLabelsPane { get; set; }
    public IReadOnlyList<ItemRow> SelectedForBatch { get; set; } = [];
    public string LabelIdsText { get; set; } = string.Empty;
    public IReadOnlyList<BarcodeLabel> GeneratedLabels { get; set; } = [];
    public bool LoadingLabels { get; set; }
    public bool BulkBusy { get; set; }
    public bool ShowCameraScanner { get; set; }
    public ItemRow? QuickEditItem { get; set; }
    public string QuickPriceText { get; set; } = string.Empty;
    public string QuickReorderText { get; set; } = string.Empty;
    public string BulkMarkupText { get; set; } = string.Empty;
    public int? BulkTargetCatId { get; set; }
    public int? BulkTargetSupId { get; set; }
    public int? DrillSaleId { get; set; }
    public int? DrillPurchaseId { get; set; }
}

public sealed partial class StockView : Component<StockViewState>
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] ICatalogClient _catalogClient;
    [Inject] IReceivingClient _receivingClient;
    [Inject] IAttributeDefinitionClient _attrClient;
    [Inject] IReportsClient _reportsClient;
    [Inject] AppDataCache _cache;
    [Inject] AppNavigationState _navState;
    [Inject] DeviceEssentials _essentials;
    [Inject] SoundFeedbackService _sound;
    [Inject] NativePrintService _printer;
    [Inject] PrintCoordinator _printCoordinator;
    [Inject] IDialogService? _dialogs;
    [Inject] IToaster? _toaster;

    private const int PageSize = 25;

    private static readonly (int WidthMm, int HeightMm, string Label)[] LabelPresets =
    [
        (57, 25, "57×25 mm"),
        (50, 30, "50×30 mm"),
        (50, 25, "50×25 mm"),
        (40, 30, "40×30 mm"),
        (60, 40, "60×40 mm")
    ];

    private static readonly SortOption[] BaseSortOptions =
    [
        new("id", "ID"),
        new("name", "Name"),
        new("barcode", "Barcode"),
        new("supplier", "Supplier"),
        new("price", "Price"),
        new("quantity", "Stock")
    ];

    private static readonly SortOption[] CostSortOptions =
    [
        new("cost", "Cost"),
        new("value", "Stock Value")
    ];

    private static (string Key, bool Desc) ParseSort(string? sort)
    {
        if (string.IsNullOrWhiteSpace(sort)) return ("id", false);
        return sort.EndsWith("-desc", StringComparison.OrdinalIgnoreCase)
            ? (sort[..^5], true)
            : (sort, false);
    }

    private static string BuildSort(string key, bool desc) =>
        desc ? $"{key}-desc" : key;

    public sealed class AttrDraft
    {
        public string TextValue { get; set; } = string.Empty;
        public bool BoolValue { get; set; }
    }

    private LayoutTier _tier = LayoutTier.Desktop;

    private bool _mounted;
    private string _query = string.Empty;
    private readonly Ref<CancellationTokenSource?> _searchCts = new(null);
    private readonly Ref<CancellationTokenSource?> _detailCts = new(null);
    private readonly Ref<CancellationTokenSource?> _metaCts = new(null);
    private Func<Task>? _printActive;
    private IDisposable? _printRegistration;

    // Memoized price lookup map
    private CatalogPageDto? _memoPriceItemsPage;
    private IReadOnlyList<ItemRow>? _memoPriceSelectedForBatch;
    private Dictionary<int, decimal> _memoItemPriceById = [];

    public StockView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    private string Currency => _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
    private bool CanViewCost => _session.CurrentSession?.HasPermission("ViewCostPrice") == true;
    private bool CanManageInventory => _session.CurrentSession?.HasPermission("ManageInventory") == true;
    private bool CanManageUsers => _session.CurrentSession?.HasPermission("ManageUsers") == true;

    private static string SanitizeBarcode(string? raw, int itemId)
    {
        if (string.IsNullOrWhiteSpace(raw)) return $"SKU-{itemId}";
        var cleaned = new string(raw.Trim().Where(c => c >= 32 && c <= 126).ToArray());
        if (cleaned.Length == 0) return $"SKU-{itemId}";
        return cleaned.Length > 32 ? cleaned[..32] : cleaned;
    }

    private static decimal? ParseOptionalStock(string? raw) =>
        !string.IsNullOrWhiteSpace(raw) && decimal.TryParse(raw.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var val)
            ? val
            : null;

    private static int? TryExtractRefId(string? receipt)
    {
        if (string.IsNullOrWhiteSpace(receipt)) return null;
        var digits = new string(receipt.SkipWhile(c => c is < '0' or > '9').TakeWhile(c => c is >= '0' and <= '9').ToArray());
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
    }

    private static List<ProductAttributeInput> BuildAttributeInputs(
        IReadOnlyList<ProductAttributeDefinitionOption> defs,
        IReadOnlyDictionary<int, AttrDraft> values)
    {
        var list = new List<ProductAttributeInput>();
        foreach (var def in defs)
        {
            if (!values.TryGetValue(def.Id, out var draft)) continue;
            var isBool = string.Equals(def.Kind, "Boolean", StringComparison.OrdinalIgnoreCase)
                || string.Equals(def.Kind, "Checkbox", StringComparison.OrdinalIgnoreCase);
            var isNum = string.Equals(def.Kind, "Number", StringComparison.OrdinalIgnoreCase);

            if (isBool)
            {
                list.Add(new ProductAttributeInput
                {
                    DefinitionId = def.Id,
                    BooleanValue = draft.BoolValue
                });
            }
            else if (isNum)
            {
                if (decimal.TryParse(draft.TextValue.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var num))
                {
                    list.Add(new ProductAttributeInput
                    {
                        DefinitionId = def.Id,
                        NumberValue = num
                    });
                }
            }
            else
            {
                var trimmed = draft.TextValue.Trim();
                if (!string.IsNullOrEmpty(trimmed))
                {
                    list.Add(new ProductAttributeInput
                    {
                        DefinitionId = def.Id,
                        TextValue = trimmed
                    });
                }
            }
        }
        return list;
    }

    private static Dictionary<int, AttrDraft> SeedAttributeDrafts(
        IReadOnlyList<ProductAttributeDefinitionOption> defs,
        IReadOnlyList<ItemAttributeDisplay> existing)
    {
        var map = new Dictionary<int, AttrDraft>();
        foreach (var def in defs)
        {
            var match = existing.FirstOrDefault(a =>
                string.Equals(a.Key, def.Key, StringComparison.OrdinalIgnoreCase));
            var raw = match?.StoredValue ?? match?.Value ?? string.Empty;
            var isBool = string.Equals(def.Kind, "Boolean", StringComparison.OrdinalIgnoreCase)
                || string.Equals(def.Kind, "Checkbox", StringComparison.OrdinalIgnoreCase);
            map[def.Id] = new AttrDraft
            {
                TextValue = isBool ? string.Empty : raw,
                BoolValue = isBool && (string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(raw, "yes", StringComparison.OrdinalIgnoreCase)
                    || raw == "1")
            };
        }
        return map;
    }

    private Dictionary<int, decimal> GetItemPriceById()
    {
        if (ReferenceEquals(_memoPriceItemsPage, State.ItemsPage) && ReferenceEquals(_memoPriceSelectedForBatch, State.SelectedForBatch))
        {
            return _memoItemPriceById;
        }
        var dict = new Dictionary<int, decimal>();
        foreach (var r in State.ItemsPage?.Items ?? []) dict[r.Id] = r.Price;
        foreach (var r in State.SelectedForBatch) dict[r.Id] = r.Price;
        _memoPriceItemsPage = State.ItemsPage;
        _memoPriceSelectedForBatch = State.SelectedForBatch;
        _memoItemPriceById = dict;
        return dict;
    }

    protected override void OnMounted()
    {
        base.OnMounted();
        _mounted = true;

        var cachedCats = _cache.Get<IReadOnlyList<Lookup>>("stock:categories") ?? [];
        var cachedPage = _cache.Get<CatalogPageDto>("stock:page1");
        var prefillBarcode = _navState.ConsumeNewItemBarcode();

        SetState(s =>
        {
            s.Categories = cachedCats;
            s.ItemsPage = cachedPage;
            if (!string.IsNullOrWhiteSpace(prefillBarcode) && CanManageInventory)
            {
                s.NewBarcode = prefillBarcode;
                s.NewAutoBarcode = false;
                s.ShowNewProduct = true;
            }
        });

        _printRegistration = _printCoordinator.Register(
            () => _printActive is not null
                ? _printActive()
                : (_toaster is not null ? _toaster.InfoAsync("Open Barcodes tab or Batch Labels to print labels.") : Task.CompletedTask),
            "Barcode Labels");

        _ = LoadMetadataAsync();
        _ = LoadItemsNowAsync(_query, 1, null, null, null, "all", null);
    }

    protected override void OnWillUnmount()
    {
        _mounted = false;
        _printRegistration?.Dispose();
        _printRegistration = null;
        RequestCancellation.CancelSlot(_searchCts);
        RequestCancellation.CancelSlot(_detailCts);
        RequestCancellation.CancelSlot(_metaCts);
        base.OnWillUnmount();
    }

    private async Task PrintLabelsRollAsync(IReadOnlyList<(BarcodeLabel Label, decimal? Price, int Copies)> items, string jobTitle, bool saveOnly = false)
    {
        if (items.Count == 0 || State.PrintingLabels) return;
        var preset = LabelPresets[Math.Clamp(State.LabelPresetIdx, 0, LabelPresets.Length - 1)];
        SetState(s =>
        {
            s.PrintingLabels = true;
            s.Error = null;
        });
        var fileName = $"Labels_{preset.WidthMm}x{preset.HeightMm}_{DateTime.Now:yyyyMMdd_HHmm}.pdf";
        var res = await ResultTaskExtensions.TryAsync(async () =>
        {
            var pdf = InvoicePdfRenderer.RenderBarcodeLabelsPdf(items, preset.WidthMm, preset.HeightMm, _brand.StoreName, Currency);
            return saveOnly
                ? await _printer.SaveOrSharePdfAsync(pdf, fileName, jobTitle)
                : await _printer.PrintPdfAsync(pdf, fileName, jobTitle);
        });
        if (!_mounted) return;
        SetState(s =>
        {
            s.PrintingLabels = false;
            if (res.IsFailure && !res.IsCanceled()) s.Error = $"Unable to render label PDF. {res.UserMessage()}";
        });
        if (res.IsFailure) return;
        if (_toaster is not null && res.TryGetOk(out var ok))
        {
            if (saveOnly)
            {
                await _toaster.InfoAsync(ok ? $"Saved/shared {fileName}" : $"Could not share {fileName}");
            }
            else
            {
                if (ok) await _toaster.SuccessAsync($"Opened print dialog ({preset.Label})");
                else await _toaster.InfoAsync("Print cancelled or unavailable");
            }
        }
    }

    private async Task LoadMetadataAsync()
    {
        var cts = RequestCancellation.Replace(_metaCts, out var ct);
        var catsTask = _catalogClient.GetCategoriesAsync(ct).ToResultAsync(ct);
        var catRowsTask = _catalogClient.GetCategoryRowsAsync(ct).ToResultAsync(ct);
        var locsTask = _catalogClient.GetLocationsAsync(ct).ToResultAsync(ct);
        var attrsTask = _attrClient.ReadAsync(ct).ToResultAsync(ct);
        var optsTask = CanManageInventory
            ? _receivingClient.OptionsAsync().ToResultAsync(ct)
            : Task.FromResult<BetterErrors.Result<ReceivingOptions>>(AppErrors.Canceled("Inventory permission not granted."));

        await Task.WhenAll(catsTask, catRowsTask, locsTask, attrsTask, optsTask);
        RequestCancellation.ReleaseOwned(_metaCts, cts);
        if (!_mounted || ct.IsCancellationRequested) return;

        var catsRes = await catsTask;
        var catRowsRes = await catRowsTask;
        var locsRes = await locsTask;
        var defsRes = await attrsTask;
        var optsRes = await optsTask;

        if (catsRes.TryGetOk(out var catsOk) && catsOk is not null)
        {
            _cache.Set("stock:categories", catsOk);
        }

        SetState(s =>
        {
            if (catsRes.TryGetOk(out var cats) && cats is not null) s.Categories = cats;
            if (catRowsRes.TryGetOk(out var catRows) && catRows is not null)
            {
                s.CategoryRows = catRows;
            }
            else if (catsRes.TryGetOk(out var fallbackCats) && fallbackCats is not null)
            {
                s.CategoryRows = fallbackCats.Select(c => new ProductCategoryRow(c.Id, c.Name, null, 0)).ToList();
            }
            if (locsRes.TryGetOk(out var locs) && locs is not null) s.Locations = locs.Locations;
            if (defsRes.TryGetOk(out var defs) && defs is not null) s.AttrDefs = defs;
            if (optsRes.TryGetOk(out var opts) && opts is not null) s.Suppliers = opts.Suppliers;
        });
    }

    private async Task LoadItemsAsync(
        string q,
        int targetPage,
        int? targetCatId,
        int? targetSupplierId,
        int? targetLocationId,
        string targetStockFilter,
        string? targetArchive,
        CancellationToken ct,
        string? targetSort = null,
        string? targetMinStock = null,
        string? targetMaxStock = null)
    {
        SetState(s =>
        {
            s.Loading = true;
            s.Error = null;
        });
        var trimmed = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        var effSort = targetSort ?? State.SortKey;
        var effMin = ParseOptionalStock(targetMinStock ?? State.MinStockText);
        var effMax = ParseOptionalStock(targetMaxStock ?? State.MaxStockText);
        var res = await _catalogClient.GetItemsAsync(
            search: trimmed,
            page: targetPage,
            pageSize: PageSize,
            locationId: targetLocationId,
            categoryId: targetCatId,
            stockedOnly: targetStockFilter == "in",
            sort: string.IsNullOrWhiteSpace(effSort) || effSort == "id" ? null : effSort,
            archive: targetArchive,
            supplierId: targetSupplierId,
            outOfStockOnly: targetStockFilter == "out",
            minStock: effMin,
            maxStock: effMax,
            ct: ct).ToResultAsync(ct);
        if (!_mounted || ct.IsCancellationRequested) return;
        if (res.IsFailure)
        {
            if (!res.IsCanceled())
            {
                SetState(s =>
                {
                    s.Loading = false;
                    s.Error = $"Unable to load catalog. {res.UserMessage()}";
                });
            }
            return;
        }
        if (!res.TryGetOk(out var pageData) || pageData is null)
        {
            SetState(s => s.Loading = false);
            return;
        }
        if (trimmed is null && targetPage == 1 && !targetCatId.HasValue && !targetSupplierId.HasValue
            && !targetLocationId.HasValue && targetStockFilter == "all" && targetArchive is null
            && effSort == "id" && !effMin.HasValue && !effMax.HasValue)
        {
            _cache.Set("stock:page1", pageData);
        }
        SetState(s =>
        {
            s.Page = targetPage;
            s.ItemsPage = pageData;
            s.Loading = false;
        });
    }

    private async Task DebouncedLoadItemsAsync(string q)
    {
        var cts = RequestCancellation.Replace(_searchCts, out var ct);
        _ = await ResultTaskExtensions.TryAsync(async () =>
        {
            if (!await RequestCancellation.DelayAsync(220, ct)) return;
            await LoadItemsAsync(q, 1, State.CategoryId, State.SupplierFilterId, State.LocationFilterId, State.StockFilter, State.ArchiveFilter, ct);
        }, ct);
        RequestCancellation.ReleaseOwned(_searchCts, cts);
    }

    private async Task LoadItemsNowAsync(
        string q,
        int targetPage,
        int? targetCatId,
        int? targetSupplierId,
        int? targetLocationId,
        string targetStockFilter,
        string? targetArchive,
        string? targetSort = null,
        string? targetMinStock = null,
        string? targetMaxStock = null)
    {
        var cts = RequestCancellation.Replace(_searchCts, out var ct);
        try
        {
            await LoadItemsAsync(q, targetPage, targetCatId, targetSupplierId, targetLocationId, targetStockFilter, targetArchive, ct, targetSort, targetMinStock, targetMaxStock);
        }
        finally
        {
            RequestCancellation.ReleaseOwned(_searchCts, cts);
        }
    }

    private void ApplyFilter(
        int targetPage,
        int? targetCatId,
        int? targetSupplierId,
        int? targetLocationId,
        string targetStockFilter,
        string? targetArchive,
        string? targetSort = null,
        string? targetMinStock = null,
        string? targetMaxStock = null)
    {
        var effSort = targetSort ?? State.SortKey;
        var effMin = targetMinStock ?? State.MinStockText;
        var effMax = targetMaxStock ?? State.MaxStockText;
        SetState(s =>
        {
            s.CategoryId = targetCatId;
            s.SupplierFilterId = targetSupplierId;
            s.LocationFilterId = targetLocationId;
            s.StockFilter = targetStockFilter;
            s.ArchiveFilter = targetArchive;
            s.SortKey = effSort;
            s.MinStockText = effMin;
            s.MaxStockText = effMax;
            s.Page = targetPage;
        });
        _ = LoadItemsNowAsync(_query, targetPage, targetCatId, targetSupplierId, targetLocationId, targetStockFilter, targetArchive, effSort, effMin, effMax);
    }

    private async Task LoadDetailAsync(int id, int? locId = null, int page = 1)
    {
        var cts = RequestCancellation.Replace(_detailCts, out var ct);
        SetState(s =>
        {
            s.DetailLoading = true;
            s.Error = null;
        });
        var res = await _catalogClient.GetItemAsync(id, locationId: locId, page: page, pageSize: 50, ct: ct).ToResultAsync(ct);
        RequestCancellation.ReleaseOwned(_detailCts, cts);
        if (!_mounted || ct.IsCancellationRequested) return;
        if (res.IsFailure)
        {
            if (!res.IsCanceled())
            {
                SetState(s =>
                {
                    s.DetailLoading = false;
                    s.Error = $"Unable to load item details. {res.UserMessage()}";
                });
            }
            return;
        }
        SetState(s =>
        {
            s.DetailLoading = false;
            if (res.TryGetOk(out var detail))
            {
                s.SelectedDetail = detail;
                s.DetailHistoryLocId = locId;
                s.DetailHistoryPage = page;
            }
            s.EditingProductId = null;
            s.LabelCopies = 1;
        });
    }

    private async Task ExportCatalogAsync(string format)
    {
        if (State.Exporting) return;
        SetState(s =>
        {
            s.Exporting = true;
            s.Error = null;
        });
        var trimmed = string.IsNullOrWhiteSpace(_query) ? null : _query.Trim();
        IReadOnlyList<string>? selectedCols = State.ExportColumns.Count > 0 ? State.ExportColumns.ToList() : null;
        var res = await ResultTaskExtensions.TryAsync(async () =>
        {
            var (bytes, fileName) = await _reportsClient.DownloadExportAsync(
                kind: "products",
                locationId: State.LocationFilterId,
                supplierId: State.SupplierFilterId,
                categoryId: State.CategoryId,
                search: trimmed,
                format: format,
                columns: selectedCols,
                ct: CancellationToken.None);
            var shared = await _essentials.SaveAndShareFileAsync(fileName, bytes, $"Export Products ({format.ToUpperInvariant()})");
            return (fileName, shared);
        });
        if (!_mounted) return;
        SetState(s =>
        {
            s.Exporting = false;
            if (res.IsFailure && !res.IsCanceled()) s.Error = $"Export failed. {res.UserMessage()}";
        });
        if (res.IsFailure) return;
        _essentials.HapticClick();
        if (_toaster is not null && res.TryGetOk(out var exp))
        {
            await _toaster.SuccessAsync(exp.shared ? $"Exported {exp.fileName}" : $"Saved/copied {exp.fileName}");
        }
    }

    private async Task SaveNewProductAsync()
    {
        if (State.SavingProduct) return;
        var name = State.NewName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            SetState(s => s.Error = "Enter a product name.");
            return;
        }
        var catId = State.NewCategoryId ?? State.Categories.FirstOrDefault()?.Id ?? 0;
        var supId = State.NewSupplierId ?? State.Suppliers.FirstOrDefault()?.Id ?? 0;
        if (catId <= 0)
        {
            SetState(s => s.Error = "Select a category for the new product.");
            return;
        }
        if (supId <= 0)
        {
            SetState(s => s.Error = "Select a default supplier for the new product.");
            return;
        }

        var price = decimal.TryParse(State.NewPriceText, NumberStyles.Any, CultureInfo.InvariantCulture, out var pv) && pv >= 0m ? pv : 0m;
        var cost = CanViewCost && decimal.TryParse(State.NewCostText, NumberStyles.Any, CultureInfo.InvariantCulture, out var cv) && cv >= 0m ? cv : 0m;
        var reorder = int.TryParse(State.NewReorderText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rv) && rv >= 0 ? rv : 0;
        var unit = string.IsNullOrWhiteSpace(State.NewUnit) ? "piece" : State.NewUnit.Trim();
        var barcode = string.IsNullOrWhiteSpace(State.NewBarcode) ? null : State.NewBarcode.Trim();

        SetState(s =>
        {
            s.SavingProduct = true;
            s.Error = null;
        });
        var res = await _receivingClient.SaveProductAsync(new ProductInput
        {
            Name = name,
            Barcode = barcode,
            GenerateBarcodeWhenEmpty = State.NewAutoBarcode && barcode is null,
            Unit = unit,
            SellingPrice = price,
            CostPrice = cost,
            ReorderLevel = reorder,
            IsNonStocked = State.NewNonStocked,
            AllowFractionUnit = State.NewFractional,
            Description = string.IsNullOrWhiteSpace(State.NewDescription) ? null : State.NewDescription.Trim(),
            CategoryId = catId,
            SupplierId = supId,
            Attributes = BuildAttributeInputs(State.AttrDefs, State.NewAttrs)
        }).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.SavingProduct = false;
                if (!res.IsCanceled()) s.Error = $"Unable to create product. {res.UserMessage()}";
            });
            return;
        }
        CacheInvalidator.InvalidateStock(_cache);
        _essentials.HapticClick();
        SetState(s =>
        {
            s.SavingProduct = false;
            s.ShowNewProduct = false;
            s.NewName = string.Empty;
            s.NewBarcode = string.Empty;
            s.NewAutoBarcode = true;
            s.NewUnit = "piece";
            s.NewPriceText = string.Empty;
            s.NewCostText = string.Empty;
            s.NewReorderText = "0";
            s.NewNonStocked = false;
            s.NewFractional = false;
            s.NewDescription = string.Empty;
            s.NewAttrs = [];
        });
        ApplyFilter(1, State.CategoryId, State.SupplierFilterId, State.LocationFilterId, State.StockFilter, State.ArchiveFilter);
        if (_toaster is not null && res.TryGetOk(out var created)) await _toaster.SuccessAsync($"Created '{created.Name}'");
    }

    private void StartEditProduct(ItemDetail detail)
    {
        var i = detail.Item;
        SetState(s =>
        {
            s.EditingProductId = i.Id;
            s.EditName = i.Name;
            s.EditBarcode = i.Barcode ?? string.Empty;
            s.EditAutoBarcode = string.IsNullOrWhiteSpace(i.Barcode);
            s.EditUnit = i.Unit;
            s.EditPriceText = i.Price.ToString("0.##", CultureInfo.InvariantCulture);
            s.EditCostText = (i.Cost ?? 0m).ToString("0.##", CultureInfo.InvariantCulture);
            s.EditReorderText = i.ReorderLevel.ToString(CultureInfo.InvariantCulture);
            s.EditNonStocked = i.IsNonStocked;
            s.EditFractional = i.AllowFractionUnit;
            s.EditDescription = detail.Description ?? string.Empty;
            s.EditCategoryId = detail.CategoryId > 0 ? detail.CategoryId : s.Categories.FirstOrDefault()?.Id;
            s.EditSupplierId = i.SupplierId > 0 ? i.SupplierId : s.Suppliers.FirstOrDefault()?.Id;
            s.EditAttrs = SeedAttributeDrafts(s.AttrDefs, detail.Attributes);
        });
    }

    private async Task SaveEditProductAsync(ItemDetail detail)
    {
        if (State.UpdatingProduct) return;
        var name = State.EditName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            SetState(s => s.Error = "Enter a product name.");
            return;
        }
        var supId = State.EditSupplierId ?? (detail.Item.SupplierId > 0 ? detail.Item.SupplierId : State.Suppliers.FirstOrDefault()?.Id ?? 0);
        var catId = State.EditCategoryId ?? (detail.CategoryId > 0 ? detail.CategoryId : State.Categories.FirstOrDefault()?.Id ?? 0);
        if (catId <= 0 || supId <= 0)
        {
            SetState(s => s.Error = "Select both a valid category and supplier.");
            return;
        }
        var price = decimal.TryParse(State.EditPriceText, NumberStyles.Any, CultureInfo.InvariantCulture, out var pv) && pv >= 0m ? pv : 0m;
        var cost = CanViewCost
            ? (decimal.TryParse(State.EditCostText, NumberStyles.Any, CultureInfo.InvariantCulture, out var cv) && cv >= 0m ? cv : 0m)
            : (detail.Item.Cost ?? 0m);
        var reorder = int.TryParse(State.EditReorderText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rv) && rv >= 0 ? rv : 0;
        var barcode = string.IsNullOrWhiteSpace(State.EditBarcode) ? null : State.EditBarcode.Trim();

        SetState(s =>
        {
            s.UpdatingProduct = true;
            s.Error = null;
        });
        var res = await _catalogClient.UpdateProductAsync(detail.Item.Id, new ProductInput
        {
            Name = name,
            Barcode = barcode,
            GenerateBarcodeWhenEmpty = State.EditAutoBarcode && barcode is null,
            Unit = string.IsNullOrWhiteSpace(State.EditUnit) ? "piece" : State.EditUnit.Trim(),
            SellingPrice = price,
            CostPrice = cost,
            ReorderLevel = reorder,
            IsNonStocked = State.EditNonStocked,
            AllowFractionUnit = State.EditFractional,
            Description = string.IsNullOrWhiteSpace(State.EditDescription) ? null : State.EditDescription.Trim(),
            CategoryId = catId,
            SupplierId = supId,
            Attributes = BuildAttributeInputs(State.AttrDefs, State.EditAttrs)
        }).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.UpdatingProduct = false;
                if (!res.IsCanceled()) s.Error = $"Unable to update product. {res.UserMessage()}";
            });
            return;
        }
        CacheInvalidator.InvalidateStock(_cache);
        _essentials.HapticClick();
        if (_toaster is not null && res.TryGetOk(out var updated)) await _toaster.SuccessAsync($"Updated '{updated.Name}'");
        SetState(s => s.EditingProductId = null);
        await LoadDetailAsync(detail.Item.Id);
        if (!_mounted) return;
        SetState(s => s.UpdatingProduct = false);
        ApplyFilter(State.Page, State.CategoryId, State.SupplierFilterId, State.LocationFilterId, State.StockFilter, State.ArchiveFilter);
    }

    private async Task SetProductArchiveActionAsync(ItemRow item, string action, string label)
    {
        if (_dialogs is not null)
        {
            var ok = await _dialogs.Confirm($"{label} Product", $"{label} \"{item.Name}\"?", label, "Cancel");
            if (!ok) return;
        }
        SetState(s => s.Error = null);
        var res = await _catalogClient.SetProductArchiveAsync(item.Id, action).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            if (!res.IsCanceled()) SetState(s => s.Error = $"Unable to {label.ToLowerInvariant()} product. {res.UserMessage()}");
            return;
        }
        CacheInvalidator.InvalidateStock(_cache);
        _essentials.HapticLongPress();
        if (_toaster is not null) await _toaster.SuccessAsync($"{label}: {item.Name}");
        await LoadDetailAsync(item.Id);
        ApplyFilter(State.Page, State.CategoryId, State.SupplierFilterId, State.LocationFilterId, State.StockFilter, State.ArchiveFilter);
    }

    private async Task BulkArchiveSelectedAsync()
    {
        if (State.BulkBusy || State.SelectedForBatch.Count == 0) return;
        if (_dialogs is not null)
        {
            var ok = await _dialogs.Confirm(
                "Bulk Archive Products",
                $"Archive {State.SelectedForBatch.Count} selected product(s)?",
                "Archive",
                "Cancel");
            if (!ok) return;
        }
        SetState(s =>
        {
            s.BulkBusy = true;
            s.Error = null;
        });
        var res = await _catalogClient.BulkArchiveProductsAsync(State.SelectedForBatch.Select(i => i.Id).ToArray(), "archive").ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.BulkBusy = false;
                if (!res.IsCanceled()) s.Error = $"Bulk archive failed. {res.UserMessage()}";
            });
            return;
        }
        CacheInvalidator.InvalidateStock(_cache);
        _essentials.HapticLongPress();
        SetState(s =>
        {
            s.BulkBusy = false;
            s.SelectedForBatch = [];
        });
        if (_toaster is not null && res.TryGetOk(out var archivedCount)) await _toaster.SuccessAsync($"Archived {archivedCount} product(s)");
        ApplyFilter(State.Page, State.CategoryId, State.SupplierFilterId, State.LocationFilterId, State.StockFilter, State.ArchiveFilter);
    }

    private async Task GenerateBatchLabelsAsync()
    {
        if (State.LoadingLabels) return;
        var ids = new List<int>(State.SelectedForBatch.Select(i => i.Id));
        if (!string.IsNullOrWhiteSpace(State.LabelIdsText))
        {
            foreach (var token in State.LabelIdsText.Split([',', ' ', '\n', '\r', ';'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (int.TryParse(token.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id > 0) ids.Add(id);
            }
        }
        var distinct = ids.Distinct().Take(250).ToArray();
        if (distinct.Length == 0)
        {
            SetState(s => s.Error = "Select one or more items in the table or enter product IDs.");
            return;
        }
        SetState(s =>
        {
            s.LoadingLabels = true;
            s.Error = null;
        });
        var res = await _catalogClient.GetLabelsAsync(distinct).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.LoadingLabels = false;
                if (!res.IsCanceled()) s.Error = $"Unable to generate barcode labels. {res.UserMessage()}";
            });
            return;
        }
        _essentials.HapticClick();
        if (res.TryGetOk(out var labels) && labels is not null)
        {
            SetState(s =>
            {
                s.LoadingLabels = false;
                s.GeneratedLabels = labels;
            });
            if (_toaster is not null) await _toaster.SuccessAsync($"Generated {labels.Count} label(s)");
        }
        else
        {
            SetState(s => s.LoadingLabels = false);
        }
    }

    private async Task SaveQuickEditAsync()
    {
        if (State.QuickEditItem is null || State.UpdatingProduct) return;
        var target = State.QuickEditItem;
        var price = decimal.TryParse(State.QuickPriceText.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var pv) && pv >= 0m ? pv : target.Price;
        var reorder = int.TryParse(State.QuickReorderText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rv) && rv >= 0 ? rv : target.ReorderLevel;
        var catId = State.Categories.FirstOrDefault(c => string.Equals(c.Name, target.Category, StringComparison.OrdinalIgnoreCase))?.Id ?? State.Categories.FirstOrDefault()?.Id ?? 0;
        var supId = target.SupplierId > 0 ? target.SupplierId : State.Suppliers.FirstOrDefault()?.Id ?? 0;
        if (catId <= 0 || supId <= 0)
        {
            SetState(s => s.Error = "Category and supplier are required to update this item.");
            return;
        }
        SetState(s =>
        {
            s.UpdatingProduct = true;
            s.Error = null;
        });
        var res = await _catalogClient.UpdateProductAsync(target.Id, new ProductInput
        {
            Name = target.Name,
            Barcode = target.Barcode,
            Unit = target.Unit,
            SellingPrice = price,
            CostPrice = target.Cost ?? 0m,
            ReorderLevel = reorder,
            IsNonStocked = target.IsNonStocked,
            AllowFractionUnit = target.AllowFractionUnit,
            CategoryId = catId,
            SupplierId = supId
        }).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.UpdatingProduct = false;
                s.Error = $"Quick edit failed. {res.UserMessage()}";
            });
            return;
        }
        CacheInvalidator.InvalidateStock(_cache);
        SetState(s =>
        {
            s.UpdatingProduct = false;
            s.QuickEditItem = null;
        });
        if (_toaster is not null) await _toaster.SuccessAsync($"Updated {target.Name}");
        _ = LoadItemsAsync(_query, State.Page, State.CategoryId, State.SupplierFilterId, State.LocationFilterId, State.StockFilter, State.ArchiveFilter, CancellationToken.None);
    }

    private async Task BulkApplyMarkupAsync()
    {
        if (State.BulkBusy || State.SelectedForBatch.Count == 0) return;
        if (!decimal.TryParse(State.BulkMarkupText.Trim(), NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var pct))
        {
            SetState(s => s.Error = "Enter a valid markup/price change % (e.g. 10 or -5).");
            return;
        }
        SetState(s =>
        {
            s.BulkBusy = true;
            s.Error = null;
        });
        var updated = 0;
        foreach (var prod in State.SelectedForBatch)
        {
            var catId = State.Categories.FirstOrDefault(c => string.Equals(c.Name, prod.Category, StringComparison.OrdinalIgnoreCase))?.Id ?? State.Categories.FirstOrDefault()?.Id ?? 0;
            var supId = prod.SupplierId > 0 ? prod.SupplierId : State.Suppliers.FirstOrDefault()?.Id ?? 0;
            if (catId <= 0 || supId <= 0) continue;
            var newPrice = Math.Max(0m, Math.Round(prod.Price * (1m + pct / 100m), 2));
            var r = await _catalogClient.UpdateProductAsync(prod.Id, new ProductInput
            {
                Name = prod.Name,
                Barcode = prod.Barcode,
                Unit = prod.Unit,
                SellingPrice = newPrice,
                CostPrice = prod.Cost ?? 0m,
                ReorderLevel = prod.ReorderLevel,
                IsNonStocked = prod.IsNonStocked,
                AllowFractionUnit = prod.AllowFractionUnit,
                CategoryId = catId,
                SupplierId = supId
            }).ToResultAsync();
            if (r.IsSuccess) updated++;
        }
        if (!_mounted) return;
        CacheInvalidator.InvalidateStock(_cache);
        SetState(s =>
        {
            s.BulkBusy = false;
            s.BulkMarkupText = string.Empty;
        });
        if (_toaster is not null) await _toaster.SuccessAsync($"Updated price ({pct:+0.#;-0.#;0}%) on {updated} item(s)");
        _ = LoadItemsAsync(_query, State.Page, State.CategoryId, State.SupplierFilterId, State.LocationFilterId, State.StockFilter, State.ArchiveFilter, CancellationToken.None);
    }

    private async Task BulkApplyCategorySupplierAsync()
    {
        if (State.BulkBusy || State.SelectedForBatch.Count == 0 || (!State.BulkTargetCatId.HasValue && !State.BulkTargetSupId.HasValue)) return;
        SetState(s =>
        {
            s.BulkBusy = true;
            s.Error = null;
        });
        var res = await _catalogClient.BulkUpdateProductsAsync(new BulkEditInput
        {
            ProductIds = State.SelectedForBatch.Select(i => i.Id).ToList(),
            TargetCategoryId = State.BulkTargetCatId,
            TargetSupplierId = State.BulkTargetSupId
        }).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.BulkBusy = false;
                s.Error = $"Bulk update failed. {res.UserMessage()}";
            });
            return;
        }
        CacheInvalidator.InvalidateStock(_cache);
        SetState(s =>
        {
            s.BulkBusy = false;
            s.BulkTargetCatId = null;
            s.BulkTargetSupId = null;
        });
        if (_toaster is not null) await _toaster.SuccessAsync($"Updated {State.SelectedForBatch.Count} product(s)");
        _ = LoadItemsAsync(_query, State.Page, State.CategoryId, State.SupplierFilterId, State.LocationFilterId, State.StockFilter, State.ArchiveFilter, CancellationToken.None);
    }

    private void ReorderSelectedToReceiving()
    {
        if (State.SelectedForBatch.Count == 0) return;
        var firstSup = State.SelectedForBatch.FirstOrDefault(i => i.SupplierId > 0)?.SupplierId ?? 0;
        var firstLoc = State.LocationFilterId ?? State.Locations.FirstOrDefault()?.Id ?? 0;
        var prefillLines = State.SelectedForBatch.Select(i =>
        {
            var qty = i.ReorderLevel > 0 ? Math.Max(1m, i.ReorderLevel - Math.Max(0m, i.Stock)) : 1m;
            return new ReceivingEditorLine(i, qty, i.Cost ?? 0m, true, true);
        }).ToArray();
        _navState.OpenReceivingWithPrefill(new ReceivingEditorState(
            Guid.NewGuid(),
            firstSup,
            firstLoc,
            null,
            null,
            false,
            $"Reorder from Catalog ({State.SelectedForBatch.Count} item(s))",
            [],
            prefillLines));
    }

    public override VisualNode Render()
    {
        var currency = Currency;
        var pagePad = _tier == LayoutTier.Phone ? 12 : 18;
        var canViewCost = CanViewCost;
        var canManageInventory = CanManageInventory;
        var canManageUsers = CanManageUsers;

        var totalPages = State.ItemsPage is null ? 1 : Math.Max(1, (int)Math.Ceiling(State.ItemsPage.TotalCount / (double)PageSize));
        var itemPriceById = GetItemPriceById();

        VisualNode RenderAttributeEditors(Dictionary<int, AttrDraft> draftMap, Action<Dictionary<int, AttrDraft>> setDraftMap)
        {
            if (State.AttrDefs.Count == 0) return BoxView().HeightRequest(0);

            void UpdateDraft(int defId, Action<AttrDraft> mutate)
            {
                var copy = new Dictionary<int, AttrDraft>(draftMap);
                if (!copy.TryGetValue(defId, out var existing))
                {
                    existing = new AttrDraft();
                }
                else
                {
                    existing = new AttrDraft { TextValue = existing.TextValue, BoolValue = existing.BoolValue };
                }
                mutate(existing);
                copy[defId] = existing;
                setDraftMap(copy);
            }

            return VStack(8,
                [
                    Label("Custom Attributes")
                        .TextColor(BrandTheme.TextSecondary)
                        .FontSize(11)
                        .FontAttributes(FontAttributes.Bold),
                    ..State.AttrDefs.Select(def =>
                    {
                        draftMap.TryGetValue(def.Id, out var draft);
                        var kind = def.Kind.Trim();
                        if (string.Equals(kind, "Boolean", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(kind, "Checkbox", StringComparison.OrdinalIgnoreCase))
                        {
                            var isOn = draft?.BoolValue == true;
                            return (VisualNode)HStack(8,
                                UiHelpers.Chip(isOn ? $"✓ {def.DisplayName}" : def.DisplayName, isOn, () =>
                                    UpdateDraft(def.Id, d => d.BoolValue = !d.BoolValue))
                            );
                        }
                        if (string.Equals(kind, "Select", StringComparison.OrdinalIgnoreCase) && def.Options.Count > 0)
                        {
                            var currentVal = draft?.TextValue ?? string.Empty;
                            return (VisualNode)VStack(4,
                                Label(def.DisplayName).TextColor(BrandTheme.TextMuted).FontSize(10),
                                new ShinyFlexLayout([
                                    ..def.Options.Select(opt =>
                                        UiHelpers.Chip(opt.DisplayName,
                                            string.Equals(currentVal, opt.Value, StringComparison.OrdinalIgnoreCase),
                                            () => UpdateDraft(def.Id, d => d.TextValue = string.Equals(d.TextValue, opt.Value, StringComparison.OrdinalIgnoreCase) ? string.Empty : opt.Value)))
                                ])
                                .Wrap(FlexWrap.Wrap)
                                .ColumnSpacing(6)
                                .RowSpacing(6)
                            );
                        }

                        return (VisualNode)new ShinyTextEntry()
                            .Placeholder(string.Equals(kind, "Number", StringComparison.OrdinalIgnoreCase)
                                ? $"{def.DisplayName} (number)"
                                : def.DisplayName)
                            .Text(draft?.TextValue ?? string.Empty)
                            .OnTextChanged((_, e) => UpdateDraft(def.Id, d => d.TextValue = e.NewTextValue ?? string.Empty))
                            .HeightRequest(40);
                    })
                ]
            );
        }

        IReadOnlyList<DataGridColumn> BuildColumns()
        {
            var cols = new List<DataGridColumn>
            {
                new()
                {
                    Title = "ID",
                    PropertyName = nameof(ItemRow.Id),
                    Width = new GridLength(74, GridUnitType.Absolute),
                    Alignment = DataGridCellAlignment.Center,
                    ValueGetter = x => ((ItemRow)x).Id,
                    TextFormatter = v => v is int id ? $"#{id}" : "—",
                    CellStyle = _ => new DataGridCellStyle
                    {
                        TextColor = BrandTheme.PrimarySoftFg,
                        FontAttributes = FontAttributes.Bold
                    }
                },
                new()
                {
                    Title = "Product Name",
                    PropertyName = nameof(ItemRow.Name),
                    Width = new GridLength(230, GridUnitType.Absolute),
                    Wrap = true,
                    ValueGetter = x => ((ItemRow)x).Name,
                    CellStyle = _ => new DataGridCellStyle
                    {
                        FontAttributes = FontAttributes.Bold
                    }
                },
                new()
                {
                    Title = "Barcode",
                    PropertyName = nameof(ItemRow.Barcode),
                    Width = new GridLength(132, GridUnitType.Absolute),
                    NullText = "—",
                    ValueGetter = x => ((ItemRow)x).Barcode,
                    CellStyle = _ => new DataGridCellStyle
                    {
                        TextColor = BrandTheme.TextSecondary
                    }
                },
                new()
                {
                    Title = "Category",
                    PropertyName = nameof(ItemRow.Category),
                    Width = new GridLength(145, GridUnitType.Absolute),
                    Wrap = true,
                    NullText = "—",
                    ValueGetter = x => ((ItemRow)x).Category
                },
                new()
                {
                    Title = "Supplier",
                    PropertyName = nameof(ItemRow.Supplier),
                    Width = new GridLength(155, GridUnitType.Absolute),
                    Wrap = true,
                    NullText = "—",
                    ValueGetter = x => ((ItemRow)x).Supplier
                },
                new()
                {
                    Title = "Stock",
                    PropertyName = nameof(ItemRow.Stock),
                    Width = new GridLength(96, GridUnitType.Absolute),
                    Alignment = DataGridCellAlignment.End,
                    ValueGetter = x => ((ItemRow)x).IsNonStocked ? (object)"Service" : ((ItemRow)x).Stock,
                    TextFormatter = v => v is decimal d ? $"{d:0.##}" : v?.ToString() ?? "—",
                    CellStyle = x => x is ItemRow r && !r.IsNonStocked
                        ? new DataGridCellStyle
                        {
                            TextColor = r.Stock <= 0 ? BrandTheme.Danger : BrandTheme.Success,
                            FontAttributes = FontAttributes.Bold
                        }
                        : null
                },
                new()
                {
                    Title = "Price",
                    PropertyName = nameof(ItemRow.Price),
                    Width = new GridLength(110, GridUnitType.Absolute),
                    Alignment = DataGridCellAlignment.End,
                    ValueGetter = x => ((ItemRow)x).Price,
                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                }
            };

            if (canViewCost)
            {
                cols.Add(new()
                {
                    Title = "Cost",
                    PropertyName = nameof(ItemRow.Cost),
                    Width = new GridLength(110, GridUnitType.Absolute),
                    Alignment = DataGridCellAlignment.End,
                    NullText = "—",
                    ValueGetter = x => ((ItemRow)x).Cost,
                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                });
                cols.Add(new()
                {
                    Title = "Stock Value",
                    PropertyName = "StockValue",
                    Width = new GridLength(124, GridUnitType.Absolute),
                    Alignment = DataGridCellAlignment.End,
                    NullText = "—",
                    ValueGetter = x =>
                    {
                        var row = (ItemRow)x;
                        if (row.IsNonStocked || !row.Cost.HasValue) return (decimal?)null;
                        return row.Stock * row.Cost.Value;
                    },
                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                });
            }

            if (_tier == LayoutTier.Desktop)
            {
                var itemAttrKeys = (State.ItemsPage?.Items ?? [])
                    .SelectMany(i => i.Attributes)
                    .Where(a => a.ShowInItems && !string.IsNullOrWhiteSpace(a.Key))
                    .GroupBy(a => a.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(g => (Key: g.Key, Label: g.First().DisplayName))
                    .Take(5)
                    .ToList();

                foreach (var (attrKey, attrLabel) in itemAttrKeys)
                {
                    var capturedKey = attrKey;
                    cols.Add(new()
                    {
                        Title = attrLabel,
                        PropertyName = $"attr_{capturedKey}",
                        Width = new GridLength(115, GridUnitType.Absolute),
                        NullText = "—",
                        ValueGetter = x => ((ItemRow)x).Attributes.FirstOrDefault(a => string.Equals(a.Key, capturedKey, StringComparison.OrdinalIgnoreCase))?.Value
                    });
                }
            }

            return cols;
        }

        VisualNode RenderInspectorBody()
        {
            if (State.SelectedDetail is null)
            {
                return UiHelpers.EmptyState("Select a product", "Tap any SKU to inspect overview, barcode labels, stock movements, and cost history.");
            }

            var selectedDetail = State.SelectedDetail;
            var item = selectedDetail.Item;
            var codeValue = SanitizeBarcode(item.Barcode, item.Id);
            var tabs = new List<(string Key, string Label)>
            {
                ("overview", "Overview"),
                ("barcodes", "Barcodes"),
                ("stock", "Stock History")
            };
            if (canViewCost) tabs.Add(("cost", "Cost History"));

            var effectiveTab = tabs.Any(t => t.Key == State.InspectorTab) ? State.InspectorTab : "overview";
            var tabIndex = Math.Max(0, tabs.FindIndex(t => t.Key == effectiveTab));
            var marginPct = canViewCost && item.Cost.HasValue && item.Price > 0m
                ? (item.Price - item.Cost.Value) / item.Price * 100m
                : (decimal?)null;

            VisualNode tabContent = effectiveTab switch
            {
                "barcodes" => VStack(12,
                    Border(
                        VStack(12,
                            Label(item.Name)
                                .TextColor(BrandTheme.LabelInkPrimary)
                                .FontSize(13)
                                .FontAttributes(FontAttributes.Bold)
                                .HCenter()
                                .LineBreakMode(LineBreakMode.TailTruncation),

                            new BarcodeView()
                                .Value(codeValue)
                                .PixelWidth(380)
                                .PixelHeight(108)
                                .WidthRequest(248)
                                .HeightRequest(70)
                                .HCenter(),

                            HStack(16,
                                new QRCodeView()
                                    .Value(codeValue)
                                    .Size(176)
                                    .WidthRequest(68)
                                    .HeightRequest(68),
                                VStack(3,
                                    Label(codeValue)
                                        .TextColor(BrandTheme.LabelInkPrimary)
                                        .FontSize(12)
                                        .FontAttributes(FontAttributes.Bold),
                                    Label(UiHelpers.Money(item.Price, currency))
                                        .TextColor(BrandTheme.LabelInkAccent)
                                        .FontSize(14)
                                        .FontAttributes(FontAttributes.Bold),
                                    Label($"{State.LabelCopies} label copy(s)")
                                        .TextColor(BrandTheme.LabelInkPrimary)
                                        .FontSize(10)
                                )
                                .VCenter()
                            )
                            .HCenter()
                        )
                        .Padding(18)
                    )
                    .BackgroundColor(BrandTheme.LabelPaperBg)
                    .Stroke(BrandTheme.ImageOutline)
                    .StrokeThickness(1)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius)),

                    Grid("Auto", "Auto,*,Auto",
                        Label("Label Copies").TextColor(BrandTheme.TextSecondary).FontSize(12).VCenter().GridColumn(0),
                        HStack(8,
                            StepperBtn("−", () => SetState(s => s.LabelCopies = Math.Max(1, s.LabelCopies - 1))),
                            Label(State.LabelCopies.ToString(CultureInfo.InvariantCulture))
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(14)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .WidthRequest(32)
                                .HorizontalTextAlignment(TextAlignment.Center),
                            StepperBtn("+", () => SetState(s => s.LabelCopies = Math.Min(100, s.LabelCopies + 1)))
                        ).HCenter().GridColumn(1),
                        Label($"Total: {State.LabelCopies}").TextColor(BrandTheme.TextMuted).FontSize(11).VCenter().GridColumn(2)
                    ),

                    Grid("Auto", "*,*",
                        new ShinyButton()
                            .Text("Copy Barcode")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Tonal)
                            .HeightRequest(40)
                            .OnClicked(async () =>
                            {
                                var ok = await _essentials.CopyTextAsync(codeValue);
                                if (_toaster is not null)
                                {
                                    if (ok) await _toaster.SuccessAsync($"Copied {codeValue}");
                                    else await _toaster.DangerAsync("Unable to copy barcode");
                                }
                            })
                            .GridColumn(0),

                        new ShinyButton()
                            .Text("Share Label")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(40)
                            .OnClicked(async () =>
                            {
                                var summary = $"{item.Name}\nBarcode/SKU: {codeValue}\nPrice: {UiHelpers.Money(item.Price, currency)}\nCopies: {State.LabelCopies}\nStock: {UiHelpers.StockLabel(item.Stock, item.Unit, item.IsNonStocked)}";
                                var shared = await _essentials.ShareTextAsync(item.Name, summary);
                                if (_toaster is not null)
                                {
                                    await _toaster.InfoAsync(shared ? "Label shared" : "Label details copied");
                                }
                            })
                            .GridColumn(1)
                    ).ColumnSpacing(8),

                    new ShinyFlexLayout(
                        LabelPresets.Select((preset, pIdx) => (VisualNode)UiHelpers.Chip(preset.Label, State.LabelPresetIdx == pIdx, () => SetState(s => s.LabelPresetIdx = pIdx))).ToArray()
                    ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                    Grid("Auto", "*,*",
                        new ShinyButton()
                            .Text(State.PrintingLabels ? "Preparing…" : "Print Labels (⌘P)")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .IsBusy(State.PrintingLabels)
                            .HeightRequest(40)
                            .OnClicked(() => _ = PrintLabelsRollAsync([(new BarcodeLabel(item.Id, item.Name, codeValue), item.Price, State.LabelCopies)], $"Barcode Labels · {item.Name}"))
                            .GridColumn(0),
                        new ShinyButton()
                            .Text("Save Labels PDF")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Tonal)
                            .IsEnabled(!State.PrintingLabels)
                            .HeightRequest(40)
                            .OnClicked(() => _ = PrintLabelsRollAsync([(new BarcodeLabel(item.Id, item.Name, codeValue), item.Price, State.LabelCopies)], $"Barcode Labels · {item.Name}", saveOnly: true))
                            .GridColumn(1)
                    ).ColumnSpacing(8)
                ),

                "stock" => VStack(8,
                    new ShinyFlexLayout([
                        UiHelpers.Chip("All Locations", !State.DetailHistoryLocId.HasValue, () => _ = LoadDetailAsync(item.Id, null, 1)),
                        ..State.Locations.Select(l => UiHelpers.Chip(l.Name, State.DetailHistoryLocId == l.Id, () => _ = LoadDetailAsync(item.Id, l.Id, 1)))
                    ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(4),
                    selectedDetail.History.Count == 0
                        ? UiHelpers.EmptyState("No stock movements", "Stock receipts, sales, and adjustments will appear here.")
                        : VStack(6,
                            ((Func<VisualNode[]>)(() =>
                            {
                                var startBal = State.DetailHistoryLocId.HasValue
                                    ? (selectedDetail.Locations.FirstOrDefault(l => l.Id == State.DetailHistoryLocId.Value)?.Quantity ?? item.Stock)
                                    : item.Stock;
                                var running = startBal;
                                var rows = new List<(StockEvent Event, decimal BalanceAfter)>(selectedDetail.History.Count);
                                foreach (var ev in selectedDetail.History)
                                {
                                    rows.Add((ev, running));
                                    running -= ev.Quantity;
                                }
                                var nodes = new List<VisualNode>();
                                foreach (var row in rows)
                                {
                                    var ev = row.Event;
                                    var refId = TryExtractRefId(ev.Receipt);
                                    var typeName = ev.Type.ToString();
                                    var isSale = typeName.Contains("Sale", StringComparison.OrdinalIgnoreCase);
                                    var isPurchase = typeName.Contains("Purchase", StringComparison.OrdinalIgnoreCase)
                                        || typeName.Contains("Receiv", StringComparison.OrdinalIgnoreCase);
                                    var canOpenRef = refId.HasValue && (isSale || isPurchase);

                                    var card = Border(
                                        Grid("Auto", "*,Auto",
                                            VStack(2,
                                                HStack(6,
                                                    Label($"{ev.Type} · {ev.Location}")
                                                        .TextColor(BrandTheme.TextPrimary)
                                                        .FontSize(12)
                                                        .FontAttributes(FontAttributes.Bold),
                                                    canOpenRef
                                                        ? new PillView().Text("Open ↗").Type(PillType.Info).FontSize(9).VCenter()
                                                        : null
                                                ),
                                                Label($"{ev.At.ToLocalTime():MMM d, yyyy HH:mm}{(string.IsNullOrWhiteSpace(ev.Receipt) ? "" : $" · {ev.Receipt}")}")
                                                    .TextColor(BrandTheme.TextMuted)
                                                    .FontSize(10),
                                                !string.IsNullOrWhiteSpace(ev.Notes)
                                                    ? Label(ev.Notes)
                                                        .TextColor(BrandTheme.TextSecondary)
                                                        .FontSize(10)
                                                        .LineBreakMode(LineBreakMode.WordWrap)
                                                    : null
                                            ).GridColumn(0),
                                            VStack(2,
                                                Label($"{ev.Quantity:+0.##;-0.##;0} {item.Unit}")
                                                    .TextColor(ev.Quantity < 0 ? BrandTheme.Danger : BrandTheme.Success)
                                                    .FontSize(12)
                                                    .FontAttributes(FontAttributes.Bold)
                                                    .HorizontalTextAlignment(TextAlignment.End),
                                                Label($"Bal: {row.BalanceAfter:0.##}")
                                                    .TextColor(BrandTheme.TextSecondary)
                                                    .FontSize(10)
                                                    .FontAttributes(FontAttributes.Bold)
                                                    .HorizontalTextAlignment(TextAlignment.End),
                                                canViewCost && ev.Cost.HasValue
                                                    ? Label($"@{ev.Cost.Value:N2}")
                                                        .TextColor(BrandTheme.TextMuted)
                                                        .FontSize(10)
                                                        .HorizontalTextAlignment(TextAlignment.End)
                                                    : null
                                            ).VCenter().GridColumn(1)
                                        ).Padding(10, 8)
                                    )
                                    .BackgroundColor(BrandTheme.CardElevated)
                                    .Stroke(BrandTheme.CardBorder)
                                    .StrokeThickness(1)
                                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius));

                                    if (canOpenRef && refId is { } idVal)
                                    {
                                        nodes.Add(card.OnTapped(() =>
                                        {
                                            if (isSale) SetState(s => s.DrillSaleId = idVal);
                                            else if (isPurchase) SetState(s => s.DrillPurchaseId = idVal);
                                        }));
                                    }
                                    else
                                    {
                                        nodes.Add(card);
                                    }
                                }
                                if (selectedDetail.HistoryPagination is { } hp && hp.Pages > 1)
                                {
                                    nodes.Add(Grid("Auto", "Auto,*,Auto",
                                        new ShinyButton().Text("← Prev").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(30).IsEnabled(State.DetailHistoryPage > 1).OnClicked(() => _ = LoadDetailAsync(item.Id, State.DetailHistoryLocId, State.DetailHistoryPage - 1)).GridColumn(0),
                                        Label($"Page {State.DetailHistoryPage} of {hp.Pages}").TextColor(BrandTheme.TextMuted).FontSize(10).HorizontalTextAlignment(TextAlignment.Center).VCenter().GridColumn(1),
                                        new ShinyButton().Text("Next →").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(30).IsEnabled(State.DetailHistoryPage < hp.Pages).OnClicked(() => _ = LoadDetailAsync(item.Id, State.DetailHistoryLocId, State.DetailHistoryPage + 1)).GridColumn(2)
                                    ));
                                }
                                return nodes.ToArray();
                            }))()
                        )
                ),

                "cost" when canViewCost => VStack(8,
                    selectedDetail.CostHistory.Count == 0
                        ? UiHelpers.EmptyState("No cost changes", "Weighted average and manual cost updates will appear here.")
                        : VStack(6,
                            selectedDetail.CostHistory.Select(ch =>
                                Border(
                                    Grid("Auto", "*,Auto",
                                        VStack(2,
                                            Label(ch.Reason)
                                                .TextColor(BrandTheme.TextPrimary)
                                                .FontSize(12)
                                                .FontAttributes(FontAttributes.Bold),
                                            Label($"{ch.At.ToLocalTime():MMM d, yyyy HH:mm}{(string.IsNullOrWhiteSpace(ch.User) ? "" : $" · {ch.User}")}")
                                                .TextColor(BrandTheme.TextMuted)
                                                .FontSize(10)
                                        ).GridColumn(0),
                                        VStack(2,
                                            Label($"{ch.OldCost:N2} → {ch.NewCost:N2}")
                                                .TextColor(ch.NewCost > ch.OldCost ? BrandTheme.Warning : BrandTheme.Success)
                                                .FontSize(12)
                                                .FontAttributes(FontAttributes.Bold)
                                                .HorizontalTextAlignment(TextAlignment.End),
                                            Label(currency)
                                                .TextColor(BrandTheme.TextMuted)
                                                .FontSize(9)
                                                .HorizontalTextAlignment(TextAlignment.End)
                                        ).VCenter().GridColumn(1)
                                    ).Padding(10, 8)
                                )
                                .BackgroundColor(BrandTheme.CardElevated)
                                .Stroke(BrandTheme.CardBorder)
                                .StrokeThickness(1)
                                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                        )
                ),

                _ => VStack(12,
                    // Overview KPI grid
                    Grid(canViewCost ? "Auto,Auto" : "Auto", "*,*",
                        UiHelpers.KpiTile("Selling Price", UiHelpers.Money(item.Price, currency), $"Per {item.Unit}", BrandTheme.Primary, compact: true).GridRow(0).GridColumn(0),
                        UiHelpers.KpiTile("Total Stock", UiHelpers.StockLabel(item.Stock, item.Unit, item.IsNonStocked), $"Reorder @ {item.ReorderLevel}", item.Stock <= 0 && !item.IsNonStocked ? BrandTheme.Danger : BrandTheme.Success, compact: true).GridRow(0).GridColumn(1),
                        canViewCost
                            ? UiHelpers.KpiTile("Cost Price", item.Cost.HasValue ? UiHelpers.Money(item.Cost.Value, currency) : "—", "Avg unit cost", BrandTheme.Info, compact: true).GridRow(1).GridColumn(0)
                            : null,
                        canViewCost
                            ? UiHelpers.KpiTile("Margin", marginPct.HasValue ? $"{marginPct.Value:0.#}%" : "—", marginPct.HasValue ? $"{item.Price - item.Cost!.Value:N2} / unit" : "Set cost & price", BrandTheme.Warning, compact: true).GridRow(1).GridColumn(1)
                            : null
                    ).ColumnSpacing(8).RowSpacing(8),

                    VStack(6,
                        UiHelpers.InfoRow("Barcode / SKU", codeValue),
                        UiHelpers.InfoRow("Unit", item.Unit),
                        UiHelpers.InfoRow("Supplier", string.IsNullOrWhiteSpace(item.Supplier) ? "—" : item.Supplier),
                        UiHelpers.InfoRow("Status", item.IsArchived ? "Archived" : item.ReceivingArchived ? "Receiving Paused" : "Active")
                    ),

                    !string.IsNullOrWhiteSpace(selectedDetail.Description)
                        ? Label(selectedDetail.Description)
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(12)
                            .LineBreakMode(LineBreakMode.WordWrap)
                        : null,

                    // Custom Attribute Badges
                    selectedDetail.Attributes.Count > 0
                        ? VStack(6,
                            Label("Attributes")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(13)
                                .FontAttributes(FontAttributes.Bold),
                            new ShinyFlexLayout([
                                ..selectedDetail.Attributes.Select(a =>
                                    new PillView()
                                        .Text($"{a.DisplayName}: {a.Value}")
                                        .Type(PillType.Info)
                                        .FontSize(10))
                            ])
                            .Wrap(FlexWrap.Wrap)
                            .ColumnSpacing(6)
                            .RowSpacing(6)
                        )
                        : null,

                    // Actions
                    canManageInventory
                        ? VStack(8,
                            new ShinyFlexLayout([
                                new ShinyButton()
                                    .Text(State.EditingProductId == item.Id ? "Cancel Edit" : "Edit Product")
                                    .Type(ButtonType.Primary)
                                    .Appearance(State.EditingProductId == item.Id ? ButtonAppearance.Outlined : ButtonAppearance.Tonal)
                                    .HeightRequest(36)
                                    .OnClicked(() =>
                                    {
                                        if (State.EditingProductId == item.Id) SetState(s => s.EditingProductId = null);
                                        else StartEditProduct(selectedDetail);
                                    }),
                                !item.IsArchived && !item.ReceivingArchived
                                    ? new ShinyButton()
                                        .Text("Pause")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Tonal)
                                        .HeightRequest(36)
                                        .OnClicked(() => _ = SetProductArchiveActionAsync(item, "pause", "Pause Receiving"))
                                    : null,
                                !item.IsArchived && item.ReceivingArchived
                                    ? new ShinyButton()
                                        .Text("Resume")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Outlined)
                                        .HeightRequest(36)
                                        .OnClicked(() => _ = SetProductArchiveActionAsync(item, "resume", "Resume Receiving"))
                                    : null,
                                canManageUsers && !item.IsArchived
                                    ? new ShinyButton()
                                        .Text("Archive")
                                        .Type(ButtonType.Critical)
                                        .Appearance(ButtonAppearance.Outlined)
                                        .HeightRequest(36)
                                        .OnClicked(() => _ = SetProductArchiveActionAsync(item, "archive", "Archive"))
                                    : canManageUsers && item.IsArchived
                                        ? new ShinyButton()
                                            .Text("Restore")
                                            .Type(ButtonType.Primary)
                                            .Appearance(ButtonAppearance.Filled)
                                            .HeightRequest(36)
                                            .OnClicked(() => _ = SetProductArchiveActionAsync(item, "restore", "Restore"))
                                        : null
                            ])
                            .Wrap(FlexWrap.Wrap)
                            .ColumnSpacing(6)
                            .RowSpacing(6),

                            State.EditingProductId == item.Id
                                ? Border(
                                    VStack(8,
                                        Label("Edit Product").TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                                        new ShinyTextEntry().Placeholder("Name *").Text(State.EditName).OnTextChanged((_, e) => SetState(s => s.EditName = e.NewTextValue ?? string.Empty)).HeightRequest(40),
                                        Grid("Auto", "*,*",
                                            new ShinyTextEntry().Placeholder("Barcode").Text(State.EditBarcode).OnTextChanged((_, e) => SetState(s => s.EditBarcode = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                                            new ShinyTextEntry().Placeholder("Unit").Text(State.EditUnit).OnTextChanged((_, e) => SetState(s => s.EditUnit = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(1)
                                        ).ColumnSpacing(6),
                                        UiHelpers.Chip(State.EditAutoBarcode ? "✓ Auto-gen Barcode when blank" : "Auto-gen Barcode off", State.EditAutoBarcode, () => SetState(s => s.EditAutoBarcode = !s.EditAutoBarcode)),
                                        Grid("Auto", canViewCost ? "*,*,*" : "*,*",
                                            new ShinyTextEntry().Placeholder("Price").Text(State.EditPriceText).OnTextChanged((_, e) => SetState(s => s.EditPriceText = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                                            canViewCost
                                                ? new ShinyTextEntry().Placeholder("Cost").Text(State.EditCostText).OnTextChanged((_, e) => SetState(s => s.EditCostText = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(1)
                                                : null,
                                            new ShinyTextEntry().Placeholder("Reorder").Text(State.EditReorderText).OnTextChanged((_, e) => SetState(s => s.EditReorderText = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(canViewCost ? 2 : 1)
                                        ).ColumnSpacing(6),
                                        new ShinyFlexLayout([
                                            UiHelpers.Chip("Non-Stocked", State.EditNonStocked, () => SetState(s => s.EditNonStocked = !s.EditNonStocked)),
                                            UiHelpers.Chip("Fractional Unit", State.EditFractional, () => SetState(s => s.EditFractional = !s.EditFractional))
                                        ])
                                        .Wrap(FlexWrap.Wrap)
                                        .ColumnSpacing(6)
                                        .RowSpacing(6),
                                        new CategoryPicker()
                                            .Items(State.CategoryRows.Count > 0 ? State.CategoryRows : State.Categories.Select(c => new ProductCategoryRow(c.Id, c.Name, null, 0)).ToList())
                                            .SelectedId(State.EditCategoryId)
                                            .Placeholder("Select Category *")
                                            .OnSelectedId(id => SetState(s => s.EditCategoryId = id)),
                                        new SupplierPicker()
                                            .Items(State.Suppliers)
                                            .SelectedId(State.EditSupplierId)
                                            .Currency(currency)
                                            .Placeholder("Select Supplier *")
                                            .OnSelectedId(id => SetState(s => s.EditSupplierId = id)),
                                        new ShinyTextEntry().Placeholder("Description").Text(State.EditDescription).OnTextChanged((_, e) => SetState(s => s.EditDescription = e.NewTextValue ?? string.Empty)).HeightRequest(40),
                                        RenderAttributeEditors(State.EditAttrs, next => SetState(s => s.EditAttrs = next)),
                                        new ShinyButton()
                                            .Text(State.UpdatingProduct ? "Saving…" : "Save Changes")
                                            .Type(ButtonType.Primary)
                                            .Appearance(ButtonAppearance.Filled)
                                            .IsBusy(State.UpdatingProduct)
                                            .HeightRequest(40)
                                            .OnClicked(() => _ = SaveEditProductAsync(selectedDetail))
                                    ).Padding(10)
                                )
                                .BackgroundColor(BrandTheme.CardElevated)
                                .Stroke(BrandTheme.CardBorder)
                                .StrokeThickness(1)
                                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                                : null
                        )
                        : null,

                    // Per-location breakdown
                    VStack(6,
                        Label("Stock by Location")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(13)
                            .FontAttributes(FontAttributes.Bold),
                        selectedDetail.Locations.Count == 0
                            ? UiHelpers.EmptyState("No location rows", "This item has no active location balances.")
                            : VStack(5,
                                selectedDetail.Locations.Select(loc =>
                                    Border(
                                        Grid("Auto", "*,Auto",
                                            Label(loc.Name)
                                                .TextColor(BrandTheme.TextPrimary)
                                                .FontSize(12)
                                                .GridColumn(0),
                                            Label($"{loc.Quantity:0.##} {item.Unit}")
                                                .TextColor(loc.Quantity > 0 ? BrandTheme.Success : BrandTheme.Danger)
                                                .FontSize(12)
                                                .FontAttributes(FontAttributes.Bold)
                                                .GridColumn(1)
                                        )
                                        .Padding(10, 7)
                                    )
                                    .BackgroundColor(BrandTheme.CardElevated)
                                    .Stroke(BrandTheme.CardBorder)
                                    .StrokeThickness(1)
                                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius)))
                            )
                    )
                )
            };

            return UiHelpers.Card(
                VStack(12,
                    new ShinyButton()
                        .Text("← Back to Catalog")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .HStart()
                        .HeightRequest(34)
                        .OnClicked(() => SetState(s =>
                        {
                            s.SelectedDetail = null;
                            s.EditingProductId = null;
                            s.DetailLoading = false;
                        })),

                    Grid("Auto", "*,Auto",
                        VStack(2,
                            Label(item.Name)
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(22)
                                .FontAttributes(FontAttributes.Bold),
                            Label($"{item.Category ?? "Uncategorized"} · {item.Supplier}")
                                .TextColor(BrandTheme.TextSecondary)
                                .FontSize(12)
                        )
                        .GridColumn(0),
                        new PillView()
                            .Text(UiHelpers.StockLabel(item.Stock, item.Unit, item.IsNonStocked))
                            .Type(UiHelpers.PillForStock(item.Stock, item.ReorderLevel, item.IsNonStocked))
                            .FontSize(11)
                            .VCenter()
                            .GridColumn(1)
                    ),

                    new ButtonGroup(
                        tabs.Select(t => new ShinyButton().Text(t.Label).HeightRequest(32)).ToArray()
                    )
                    .SelectionMode(ButtonGroupSelectionMode.Single)
                    .SelectedIndex(tabIndex)
                    .OnSelectionChanged((_, e) =>
                    {
                        if (e.SelectedIndex >= 0 && e.SelectedIndex < tabs.Count)
                        {
                            SetState(s => s.InspectorTab = tabs[e.SelectedIndex].Key);
                        }
                    }),

                    tabContent
                ),
                padding: 16);
        }

        VisualNode RenderInspector() =>
            new SkeletonView([RenderInspectorBody()])
                .IsBusy(State.DetailLoading)
                .ItemCount(5)
                .BaseColor(BrandTheme.SurfaceSubtle)
                .MinimumHeightRequest(State.DetailLoading ? 320 : 0);

        VisualNode RenderCreateProductCard() =>
            UiHelpers.Card(
                VStack(8,
                    Grid("Auto", "*,Auto",
                        Label("New Product")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(14)
                            .FontAttributes(FontAttributes.Bold)
                            .VCenter()
                            .GridColumn(0),
                        new ShinyButton()
                            .Text("Close")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Text)
                            .HeightRequest(30)
                            .OnClicked(() => SetState(s => s.ShowNewProduct = false))
                            .GridColumn(1)
                    ),
                    Grid("Auto", "1.4*,1*",
                        new ShinyTextEntry().Placeholder("Product Name *").Text(State.NewName).OnTextChanged((_, e) => SetState(s => s.NewName = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                        new ShinyTextEntry().Placeholder("Barcode (optional)").Text(State.NewBarcode).OnTextChanged((_, e) => SetState(s => s.NewBarcode = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(1)
                    ).ColumnSpacing(8),
                    new ShinyFlexLayout([
                        UiHelpers.Chip(State.NewAutoBarcode ? "✓ Auto-generate Barcode" : "Auto-generate Barcode off", State.NewAutoBarcode, () => SetState(s => s.NewAutoBarcode = !s.NewAutoBarcode)),
                        UiHelpers.Chip("Non-Stocked", State.NewNonStocked, () => SetState(s => s.NewNonStocked = !s.NewNonStocked)),
                        UiHelpers.Chip("Fractional Unit", State.NewFractional, () => SetState(s => s.NewFractional = !s.NewFractional))
                    ])
                    .Wrap(FlexWrap.Wrap)
                    .ColumnSpacing(6)
                    .RowSpacing(6),
                    Grid("Auto", canViewCost ? "*,*,*,*" : "*,*,*",
                        new ShinyTextEntry().Placeholder("Unit").Text(State.NewUnit).OnTextChanged((_, e) => SetState(s => s.NewUnit = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                        new ShinyTextEntry().Placeholder("Selling Price").Text(State.NewPriceText).OnTextChanged((_, e) => SetState(s => s.NewPriceText = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(1),
                        canViewCost
                            ? new ShinyTextEntry().Placeholder("Cost Price").Text(State.NewCostText).OnTextChanged((_, e) => SetState(s => s.NewCostText = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(2)
                            : null,
                        new ShinyTextEntry().Placeholder("Reorder").Text(State.NewReorderText).OnTextChanged((_, e) => SetState(s => s.NewReorderText = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(canViewCost ? 3 : 2)
                    ).ColumnSpacing(8),
                    Grid("Auto", "*,*",
                        new CategoryPicker()
                            .Items(State.CategoryRows.Count > 0 ? State.CategoryRows : State.Categories.Select(c => new ProductCategoryRow(c.Id, c.Name, null, 0)).ToList())
                            .SelectedId(State.NewCategoryId ?? State.Categories.FirstOrDefault()?.Id)
                            .Placeholder("Category *")
                            .OnSelectedId(id => SetState(s => s.NewCategoryId = id))
                            .GridColumn(0),
                        new SupplierPicker()
                            .Items(State.Suppliers)
                            .SelectedId(State.NewSupplierId ?? State.Suppliers.FirstOrDefault()?.Id)
                            .Currency(currency)
                            .Placeholder("Supplier *")
                            .OnSelectedId(id => SetState(s => s.NewSupplierId = id))
                            .GridColumn(1)
                    ).ColumnSpacing(8),
                    new ShinyTextEntry().Placeholder("Description (optional)").Text(State.NewDescription).OnTextChanged((_, e) => SetState(s => s.NewDescription = e.NewTextValue ?? string.Empty)).HeightRequest(40),
                    RenderAttributeEditors(State.NewAttrs, next => SetState(s => s.NewAttrs = next)),
                    new ShinyButton()
                        .Text(State.SavingProduct ? "Saving…" : "Save Product")
                        .Type(ButtonType.Primary)
                        .Appearance(ButtonAppearance.Filled)
                        .IsBusy(State.SavingProduct)
                        .HeightRequest(40)
                        .HStart()
                        .OnClicked(SaveNewProductAsync)
                ),
                padding: 12);

        VisualNode RenderBatchLabelsPane(Thickness padding)
        {
            var colCount = _tier == LayoutTier.Phone ? 1 : 2;
            string FormatLabelsText()
            {
                var sb = new StringBuilder();
                foreach (var l in State.GeneratedLabels)
                {
                    var priceTxt = itemPriceById.TryGetValue(l.Id, out var p) ? $" · {UiHelpers.Money(p, currency)}" : "";
                    sb.AppendLine($"{l.Name} — {l.Barcode}{priceTxt} (#{l.Id})");
                }
                return sb.ToString().TrimEnd();
            }

            return Grid("Auto,Auto,*", "*",
                UiHelpers.Card(
                    VStack(8,
                        Grid("Auto", "*,Auto",
                            Label($"Batch Labels ({State.SelectedForBatch.Count} selected)")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(14)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(0),
                            new ShinyButton()
                                .Text("Close Labels")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(32)
                                .OnClicked(() => SetState(s => s.ShowBatchLabelsPane = false))
                                .GridColumn(1)
                        ),
                        Grid("Auto", "*,Auto",
                            new ShinyTextEntry()
                                .Placeholder("Optional extra IDs (comma-separated, e.g. 1, 2, 5)")
                                .Text(State.LabelIdsText)
                                .OnTextChanged((_, e) => SetState(s => s.LabelIdsText = e.NewTextValue ?? string.Empty))
                                .HeightRequest(40)
                                .GridColumn(0),
                            new ShinyButton()
                                .Text(State.LoadingLabels ? "Loading…" : "Generate")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(State.LoadingLabels)
                                .HeightRequest(40)
                                .Margin(8, 0, 0, 0)
                                .OnClicked(GenerateBatchLabelsAsync)
                                .GridColumn(1)
                        ),
                        State.GeneratedLabels.Count > 0
                            ? VStack(6,
                                new ShinyFlexLayout(
                                    LabelPresets.Select((preset, pIdx) => (VisualNode)UiHelpers.Chip(preset.Label, State.LabelPresetIdx == pIdx, () => SetState(s => s.LabelPresetIdx = pIdx))).ToArray()
                                ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),
                                new ShinyFlexLayout([
                                    new ShinyButton()
                                        .Text(State.PrintingLabels ? "Preparing…" : "Print Labels (⌘P)")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Filled)
                                        .IsBusy(State.PrintingLabels)
                                        .HeightRequest(34)
                                        .OnClicked(() =>
                                        {
                                            var roll = State.GeneratedLabels.Select(l => (l, itemPriceById.TryGetValue(l.Id, out var p) ? (decimal?)p : null, State.LabelCopies)).ToArray();
                                            _ = PrintLabelsRollAsync(roll, "Batch Barcode Labels");
                                        }),
                                    new ShinyButton()
                                        .Text("Save Labels PDF")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Tonal)
                                        .IsEnabled(!State.PrintingLabels)
                                        .HeightRequest(34)
                                        .OnClicked(() =>
                                        {
                                            var roll = State.GeneratedLabels.Select(l => (l, itemPriceById.TryGetValue(l.Id, out var p) ? (decimal?)p : null, State.LabelCopies)).ToArray();
                                            _ = PrintLabelsRollAsync(roll, "Batch Barcode Labels", saveOnly: true);
                                        }),
                                    new ShinyButton()
                                        .Text("Copy All")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Outlined)
                                        .HeightRequest(34)
                                        .OnClicked(async () =>
                                        {
                                            await _essentials.CopyTextAsync(FormatLabelsText());
                                            if (_toaster is not null) await _toaster.SuccessAsync($"Copied {State.GeneratedLabels.Count} labels");
                                        }),
                                    new ShinyButton()
                                        .Text("Share")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Outlined)
                                        .HeightRequest(34)
                                        .OnClicked(async () =>
                                        {
                                            var shared = await _essentials.ShareTextAsync("Barcode Labels", FormatLabelsText());
                                            if (_toaster is not null) await _toaster.InfoAsync(shared ? "Labels shared" : "Labels copied to clipboard");
                                        })
                                ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6)
                            )
                            : null
                    ),
                    padding: 12).GridRow(0),

                (State.Error is not null ? (VisualNode)UiHelpers.ErrorBanner(State.Error) : BoxView().HeightRequest(0))
                    .GridRow(1),

                (State.GeneratedLabels.Count == 0
                    ? (VisualNode)UiHelpers.EmptyState("No labels generated yet", "Select rows in the catalog or enter IDs, then tap Generate.")
                    : ScrollView(
                        VStack(10,
                            State.GeneratedLabels.Chunk(colCount).Select(row =>
                                Grid("Auto", colCount == 1 ? "*" : "*,*",
                                    row.Select((lbl, idx) =>
                                    {
                                        var safeCode = SanitizeBarcode(lbl.Barcode, lbl.Id);
                                        var hasPrice = itemPriceById.TryGetValue(lbl.Id, out var priceVal);
                                        return Border(
                                            VStack(8,
                                                Label(lbl.Name)
                                                    .TextColor(BrandTheme.LabelInkPrimary)
                                                    .FontSize(12)
                                                    .FontAttributes(FontAttributes.Bold)
                                                    .HCenter()
                                                    .LineBreakMode(LineBreakMode.TailTruncation),
                                                new BarcodeView()
                                                    .Value(safeCode)
                                                    .PixelWidth(340)
                                                    .PixelHeight(84)
                                                    .WidthRequest(190)
                                                    .HeightRequest(48)
                                                    .HCenter(),
                                                HStack(10,
                                                    new QRCodeView()
                                                        .Value(safeCode)
                                                        .Size(128)
                                                        .WidthRequest(42)
                                                        .HeightRequest(42),
                                                    VStack(1,
                                                        Label(safeCode)
                                                            .TextColor(BrandTheme.LabelInkPrimary)
                                                            .FontSize(10)
                                                            .FontAttributes(FontAttributes.Bold),
                                                        hasPrice
                                                            ? Label(UiHelpers.Money(priceVal, currency))
                                                                .TextColor(BrandTheme.LabelInkAccent)
                                                                .FontSize(12)
                                                                .FontAttributes(FontAttributes.Bold)
                                                            : null
                                                    ).VCenter()
                                                ).HCenter()
                                            ).Padding(12)
                                        )
                                        .BackgroundColor(BrandTheme.LabelPaperBg)
                                        .Stroke(BrandTheme.ImageOutline)
                                        .StrokeThickness(1)
                                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius))
                                        .GridColumn(idx);
                                    }).ToArray()
                                ).ColumnSpacing(10)
                            )
                        )
                    )).GridRow(2)
            )
            .RowSpacing(10)
            .Padding(padding);
        }

        var sortOptions = canViewCost ? BaseSortOptions.Concat(CostSortOptions).ToArray() : BaseSortOptions;
        var currentPageItems = State.ItemsPage?.Items ?? [];
        var pageUnits = currentPageItems.Where(i => !i.IsNonStocked).Sum(i => i.Stock);
        var pageOutCount = currentPageItems.Count(i => !i.IsNonStocked && i.Stock <= 0m);
        var pageValue = canViewCost ? currentPageItems.Where(i => !i.IsNonStocked && i.Cost.HasValue).Sum(i => i.Stock * i.Cost!.Value) : 0m;

        // Wire active Cmd+P print action dynamically
        if (State.ShowBatchLabelsPane && State.GeneratedLabels.Count > 0)
        {
            _printActive = () =>
            {
                var roll = State.GeneratedLabels.Select(l => (l, itemPriceById.TryGetValue(l.Id, out var p) ? (decimal?)p : null, State.LabelCopies)).ToArray();
                return PrintLabelsRollAsync(roll, "Batch Barcode Labels");
            };
        }
        else if (State.SelectedDetail is not null && State.InspectorTab == "barcodes")
        {
            var sel = State.SelectedDetail.Item;
            var code = SanitizeBarcode(sel.Barcode, sel.Id);
            _printActive = () => PrintLabelsRollAsync([(new BarcodeLabel(sel.Id, sel.Name, code), sel.Price, State.LabelCopies)], $"Barcode Labels · {sel.Name}");
        }
        else
        {
            _printActive = null;
        }

        VisualNode RenderBoundedListPane(Thickness padding) =>
            Grid("Auto,Auto,Auto,Auto,*,Auto", "*",
                // Row 0: Summary KPI Strip
                Grid("Auto", canViewCost ? "*,*,*,*" : "*,*,*",
                    UiHelpers.KpiTile("Total Items", (State.ItemsPage?.TotalCount ?? 0).ToString("N0"), "Catalog SKUs", BrandTheme.Primary, _tier == LayoutTier.Phone).GridColumn(0),
                    UiHelpers.KpiTile("Page Units", $"{pageUnits:0.##}", $"{currentPageItems.Count} on page", BrandTheme.Success, _tier == LayoutTier.Phone).GridColumn(1),
                    UiHelpers.KpiTile("Out of Stock", pageOutCount.ToString("N0"), "On this page", pageOutCount > 0 ? BrandTheme.Danger : BrandTheme.Success, _tier == LayoutTier.Phone).GridColumn(2),
                    canViewCost
                        ? UiHelpers.KpiTile("Page Value", UiHelpers.ShortMoney(pageValue, currency), "Cost valuation", BrandTheme.Info, _tier == LayoutTier.Phone).GridColumn(3)
                        : null
                )
                .ColumnSpacing(8)
                .GridRow(0),

                // Row 1: ServerTableToolbar (Search + Sort + Filters badge + Clear) + action bar
                VStack(8,
                    ((Func<VisualNode>)(() =>
                    {
                        var (curSortKey, curSortDesc) = ParseSort(State.SortKey);
                        var activeFilterCount =
                            (State.CategoryId.HasValue ? 1 : 0)
                            + (State.SupplierFilterId.HasValue ? 1 : 0)
                            + (State.LocationFilterId.HasValue ? 1 : 0)
                            + (State.StockFilter != "all" ? 1 : 0)
                            + (State.ArchiveFilter is not null ? 1 : 0)
                            + (!string.IsNullOrWhiteSpace(State.MinStockText) ? 1 : 0)
                            + (!string.IsNullOrWhiteSpace(State.MaxStockText) ? 1 : 0);

                        return new ServerTableToolbar()
                            .Tier(_tier)
                            .SearchText(_query)
                            .SearchPlaceholder("Search name, barcode, or supplier…")
                            .OnSearchChanged(q =>
                            {
                                _query = q;
                                _ = DebouncedLoadItemsAsync(q);
                            })
                            .SortOptions(sortOptions)
                            .SortKey(curSortKey)
                            .SortDescending(curSortDesc)
                            .OnSortChanged((k, desc) =>
                                ApplyFilter(1, State.CategoryId, State.SupplierFilterId, State.LocationFilterId, State.StockFilter, State.ArchiveFilter, targetSort: BuildSort(k, desc)))
                            .ShowFiltersButton(true)
                            .FiltersOpen(State.FiltersOpen)
                            .ActiveFilterCount(activeFilterCount)
                            .OnToggleFilters(() => SetState(s => s.FiltersOpen = !s.FiltersOpen))
                            .OnClear(() =>
                            {
                                _query = string.Empty;
                                ApplyFilter(1, null, null, null, "all", null, "id", string.Empty, string.Empty);
                            });
                    }))(),
                    new ShinyFlexLayout([
                        new ShinyButton()
                            .Text("Scan")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(36)
                            .OnClicked(() => SetState(s => s.ShowCameraScanner = true)),
                        canManageInventory
                            ? new ShinyButton()
                                .Text(State.ShowNewProduct ? "Cancel New" : "+ New Product")
                                .Type(ButtonType.Primary)
                                .Appearance(State.ShowNewProduct ? ButtonAppearance.Outlined : ButtonAppearance.Filled)
                                .HeightRequest(36)
                                .OnClicked(() => SetState(s =>
                                {
                                    var next = !s.ShowNewProduct;
                                    s.ShowNewProduct = next;
                                    if (next && !s.NewCategoryId.HasValue && s.Categories.Count > 0) s.NewCategoryId = s.Categories[0].Id;
                                    if (next && !s.NewSupplierId.HasValue && s.Suppliers.Count > 0) s.NewSupplierId = s.Suppliers[0].Id;
                                }))
                            : null,
                        new ShinyButton()
                            .Text(State.BatchMode ? "Exit Batch" : "Batch Select")
                            .Type(ButtonType.Secondary)
                            .Appearance(State.BatchMode ? ButtonAppearance.Filled : ButtonAppearance.Outlined)
                            .HeightRequest(36)
                            .OnClicked(() => SetState(s =>
                            {
                                var next = !s.BatchMode;
                                s.BatchMode = next;
                                if (!next)
                                {
                                    s.ShowBatchLabelsPane = false;
                                    s.SelectedForBatch = [];
                                }
                            })),
                        new ShinyButton()
                            .Text(State.ShowExportPicker ? "Columns ▴" : (State.ExportColumns.Count > 0 ? $"Columns ({State.ExportColumns.Count}) ▾" : "Columns ▾"))
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(36)
                            .OnClicked(() => SetState(s => s.ShowExportPicker = !s.ShowExportPicker)),
                        new ShinyButton()
                            .Text("Export CSV")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Tonal)
                            .IsBusy(State.Exporting)
                            .HeightRequest(36)
                            .OnClicked(() => _ = ExportCatalogAsync("csv")),
                        new ShinyButton()
                            .Text("Export JSON")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .IsBusy(State.Exporting)
                            .HeightRequest(36)
                            .OnClicked(() => _ = ExportCatalogAsync("json"))
                    ])
                    .Wrap(FlexWrap.Wrap)
                    .ColumnSpacing(6)
                    .RowSpacing(6)
                )
                .GridRow(1),

                // Row 2: Export columns + collapsible filters panel (unified CategoryPicker, SupplierPicker, LocationPicker)
                VStack(8,
                    State.ShowExportPicker
                        ? Border(
                            new ShinyFlexLayout([
                                Label("EXPORT COLUMNS:")
                                    .TextColor(BrandTheme.TextMuted)
                                    .FontSize(10)
                                    .FontAttributes(FontAttributes.Bold)
                                    .VCenter(),
                                ..new[] { ("id", "ID"), ("name", "Name"), ("barcode", "Barcode"), ("category", "Category"), ("supplier", "Supplier"), ("stock", "Stock"), ("price", "Price"), ("cost", "Cost"), ("stockValue", "Stock Value") }
                                    .Select(col => UiHelpers.Chip(col.Item2, State.ExportColumns.Contains(col.Item1), () =>
                                    {
                                        var next = new HashSet<string>(State.ExportColumns, StringComparer.OrdinalIgnoreCase);
                                        if (!next.Add(col.Item1)) next.Remove(col.Item1);
                                        SetState(s => s.ExportColumns = next);
                                    })),
                                State.ExportColumns.Count > 0
                                    ? UiHelpers.Chip("Reset (All)", false, () => SetState(s => s.ExportColumns = []))
                                    : null
                            ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(4).Padding(10, 8)
                        ).BackgroundColor(BrandTheme.CardElevated).Stroke(BrandTheme.CardBorder).StrokeThickness(1).StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                        : null,
                    State.FiltersOpen
                        ? Border(
                            VStack(8,
                                State.Locations.Count > 0
                                    ? new ShinyFlexLayout([
                                        Label("LOCATION:")
                                            .TextColor(BrandTheme.TextMuted)
                                            .FontSize(10)
                                            .FontAttributes(FontAttributes.Bold)
                                            .VCenter(),
                                        UiHelpers.Chip("All Locations", State.LocationFilterId is null, () => ApplyFilter(1, State.CategoryId, State.SupplierFilterId, null, State.StockFilter, State.ArchiveFilter)),
                                        ..State.Locations.Select(loc =>
                                            UiHelpers.Chip(loc.Name, State.LocationFilterId == loc.Id, () => ApplyFilter(1, State.CategoryId, State.SupplierFilterId, loc.Id, State.StockFilter, State.ArchiveFilter)))
                                    ])
                                    .Wrap(FlexWrap.Wrap)
                                    .ColumnSpacing(6)
                                    .RowSpacing(6)
                                    : null,

                                new ShinyFlexLayout([
                                    UiHelpers.Chip("Active", State.ArchiveFilter is null, () => ApplyFilter(1, State.CategoryId, State.SupplierFilterId, State.LocationFilterId, State.StockFilter, null)),
                                    UiHelpers.Chip("Paused", State.ArchiveFilter == "partial", () => ApplyFilter(1, State.CategoryId, State.SupplierFilterId, State.LocationFilterId, State.StockFilter, "partial")),
                                    UiHelpers.Chip("Archived", State.ArchiveFilter == "archived", () => ApplyFilter(1, State.CategoryId, State.SupplierFilterId, State.LocationFilterId, State.StockFilter, "archived")),
                                    UiHelpers.Chip("All Stock", State.StockFilter == "all", () => ApplyFilter(1, State.CategoryId, State.SupplierFilterId, State.LocationFilterId, "all", State.ArchiveFilter)),
                                    UiHelpers.Chip("In Stock", State.StockFilter == "in", () => ApplyFilter(1, State.CategoryId, State.SupplierFilterId, State.LocationFilterId, "in", State.ArchiveFilter)),
                                    UiHelpers.Chip("Out of Stock", State.StockFilter == "out", () => ApplyFilter(1, State.CategoryId, State.SupplierFilterId, State.LocationFilterId, "out", State.ArchiveFilter))
                                ])
                                .Wrap(FlexWrap.Wrap)
                                .ColumnSpacing(6)
                                .RowSpacing(6),

                                Grid(_tier == LayoutTier.Phone ? "Auto,Auto,Auto" : "Auto", _tier == LayoutTier.Phone ? "*" : "*,*,*",
                                    new CategoryPicker()
                                        .Items(State.CategoryRows.Count > 0 ? State.CategoryRows : State.Categories.Select(c => new ProductCategoryRow(c.Id, c.Name, null, 0)).ToList())
                                        .SelectedId(State.CategoryId)
                                        .AllLabel("All Categories")
                                        .AllowClear()
                                        .Compact()
                                        .OnSelectedId(id => ApplyFilter(1, id, State.SupplierFilterId, State.LocationFilterId, State.StockFilter, State.ArchiveFilter))
                                        .GridRow(0)
                                        .GridColumn(0),
                                    new SupplierPicker()
                                        .Items(State.Suppliers)
                                        .SelectedId(State.SupplierFilterId)
                                        .Currency(currency)
                                        .AllLabel("All Suppliers")
                                        .AllowClear()
                                        .Compact()
                                        .OnSelectedId(id => ApplyFilter(1, State.CategoryId, id, State.LocationFilterId, State.StockFilter, State.ArchiveFilter))
                                        .GridRow(_tier == LayoutTier.Phone ? 1 : 0)
                                        .GridColumn(_tier == LayoutTier.Phone ? 0 : 1),
                                    new LocationPicker()
                                        .Items(State.Locations)
                                        .SelectedId(State.LocationFilterId)
                                        .AllLabel("All Locations")
                                        .AllowClear()
                                        .Compact()
                                        .OnSelectedId(id => ApplyFilter(1, State.CategoryId, State.SupplierFilterId, id, State.StockFilter, State.ArchiveFilter))
                                        .GridRow(_tier == LayoutTier.Phone ? 2 : 0)
                                        .GridColumn(_tier == LayoutTier.Phone ? 0 : 2)
                                )
                                .ColumnSpacing(8)
                                .RowSpacing(6),

                                Grid("Auto", "*,*,Auto",
                                    new ShinyTextEntry()
                                        .Placeholder("Min stock")
                                        .Text(State.MinStockText)
                                        .OnTextChanged((_, e) => SetState(s => s.MinStockText = e.NewTextValue ?? string.Empty))
                                        .HeightRequest(38)
                                        .GridColumn(0),
                                    new ShinyTextEntry()
                                        .Placeholder("Max stock")
                                        .Text(State.MaxStockText)
                                        .OnTextChanged((_, e) => SetState(s => s.MaxStockText = e.NewTextValue ?? string.Empty))
                                        .HeightRequest(38)
                                        .GridColumn(1),
                                    new ShinyButton()
                                        .Text("Apply")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Tonal)
                                        .HeightRequest(38)
                                        .OnClicked(() => ApplyFilter(1, State.CategoryId, State.SupplierFilterId, State.LocationFilterId, State.StockFilter, State.ArchiveFilter, State.SortKey, State.MinStockText, State.MaxStockText))
                                        .GridColumn(2)
                                )
                                .ColumnSpacing(6)
                            ).Padding(10)
                        ).BackgroundColor(BrandTheme.CardElevated).Stroke(BrandTheme.CardBorder).StrokeThickness(1).StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                        : null
                )
                .GridRow(2),

                // Row 3: Batch toolbar / Quick-Create / Error banner
                (State.BatchMode || State.ShowNewProduct || State.Error is not null)
                    ? VStack(8,
                        State.BatchMode
                            ? Border(
                                new ShinyFlexLayout([
                                    new PillView()
                                        .Text($"{State.SelectedForBatch.Count} selected")
                                        .Type(State.SelectedForBatch.Count > 0 ? PillType.Info : PillType.Warning)
                                        .FontSize(11),
                                    new ShinyButton()
                                        .Text(State.ShowBatchLabelsPane ? "Hide Labels" : "Batch Labels")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Tonal)
                                        .HeightRequest(34)
                                        .OnClicked(() => SetState(s => s.ShowBatchLabelsPane = !s.ShowBatchLabelsPane)),
                                    canManageInventory
                                        ? new ShinyButton()
                                            .Text("Reorder Selected → Receiving")
                                            .Type(ButtonType.Primary)
                                            .Appearance(ButtonAppearance.Outlined)
                                            .IsEnabled(State.SelectedForBatch.Count > 0)
                                            .HeightRequest(34)
                                            .OnClicked(ReorderSelectedToReceiving)
                                        : null,
                                    canManageInventory
                                        ? new ShinyTextEntry()
                                            .Placeholder("Markup %")
                                            .Text(State.BulkMarkupText)
                                            .Keyboard(Keyboard.Numeric)
                                            .OnTextChanged((_, e) => SetState(s => s.BulkMarkupText = e.NewTextValue ?? string.Empty))
                                            .WidthRequest(96)
                                            .HeightRequest(40)
                                        : null,
                                    canManageInventory
                                        ? new ShinyButton()
                                            .Text("Apply %")
                                            .Type(ButtonType.Secondary)
                                            .Appearance(ButtonAppearance.Tonal)
                                            .IsEnabled(State.SelectedForBatch.Count > 0 && !State.BulkBusy && !string.IsNullOrWhiteSpace(State.BulkMarkupText))
                                            .HeightRequest(34)
                                            .OnClicked(BulkApplyMarkupAsync)
                                        : null,
                                    canManageInventory
                                        ? new CategoryPicker()
                                            .Items(State.CategoryRows.Count > 0 ? State.CategoryRows : State.Categories.Select(c => new ProductCategoryRow(c.Id, c.Name, null, 0)).ToList())
                                            .SelectedId(State.BulkTargetCatId)
                                            .Placeholder("Set Category…")
                                            .AllowClear()
                                            .Compact()
                                            .OnSelectedId(id => SetState(s => s.BulkTargetCatId = id))
                                        : null,
                                    canManageInventory
                                        ? new SupplierPicker()
                                            .Items(State.Suppliers)
                                            .SelectedId(State.BulkTargetSupId)
                                            .Currency(currency)
                                            .Placeholder("Set Supplier…")
                                            .AllowClear()
                                            .Compact()
                                            .OnSelectedId(id => SetState(s => s.BulkTargetSupId = id))
                                        : null,
                                    canManageInventory && (State.BulkTargetCatId.HasValue || State.BulkTargetSupId.HasValue)
                                        ? new ShinyButton()
                                            .Text("Apply Cat/Sup")
                                            .Type(ButtonType.Primary)
                                            .Appearance(ButtonAppearance.Filled)
                                            .IsEnabled(State.SelectedForBatch.Count > 0 && !State.BulkBusy)
                                            .HeightRequest(34)
                                            .OnClicked(BulkApplyCategorySupplierAsync)
                                        : null,
                                    canManageUsers
                                        ? new ShinyButton()
                                            .Text(State.BulkBusy ? "Archiving…" : "Bulk Archive")
                                            .Type(ButtonType.Critical)
                                            .Appearance(ButtonAppearance.Outlined)
                                            .IsEnabled(State.SelectedForBatch.Count > 0 && !State.BulkBusy)
                                            .IsBusy(State.BulkBusy)
                                            .HeightRequest(34)
                                            .OnClicked(BulkArchiveSelectedAsync)
                                        : null
                                ])
                                .Wrap(FlexWrap.Wrap)
                                .ColumnSpacing(8)
                                .RowSpacing(6)
                                .Padding(10, 8)
                            )
                            .BackgroundColor(BrandTheme.CardElevated)
                            .Stroke(BrandTheme.CardBorder)
                            .StrokeThickness(1)
                            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                            : null,
                        State.ShowNewProduct ? RenderCreateProductCard() : null,
                        State.Error is not null ? UiHelpers.ErrorBanner(State.Error) : null
                    )
                    .GridRow(3)
                    : null,

                // Row 4: DataGrid (right-click context menu for Quick Edit Price / Reorder…)
                new ShinyDataGrid<ItemRow>()
                    .ItemsSource(State.ItemsPage?.Items ?? [])
                    .Columns($"stock:{_tier}:{canViewCost}:{currency}:{State.ArchiveFilter ?? "active"}:{State.StockFilter}:{State.LocationFilterId ?? 0}:{State.BatchMode}:{BrandTheme.IsDark}", BuildColumns)
                    .RowHeight(56)
                    .ServerPaginated()
                    .HorizontalScroll(true)
                    .SelectionMode(State.BatchMode ? DataGridSelectionMode.Multiple : DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(_tier == LayoutTier.Phone)
                    .IsLoading(State.Loading)
                    .EmptyText("No products found")
                    .OnItemSelected(item =>
                    {
                        if (!State.BatchMode && item is not null)
                        {
                            _ = LoadDetailAsync(item.Id);
                        }
                    })
                    .OnSelectionChanged(items =>
                    {
                        if (State.BatchMode) SetState(s => s.SelectedForBatch = items);
                    })
                    .WithContextMenu(
                        new ContextMenuAction("Quick Edit Price / Reorder…", () =>
                        {
                            var target = State.SelectedDetail?.Item ?? State.SelectedForBatch.FirstOrDefault() ?? State.ItemsPage?.Items.FirstOrDefault();
                            if (target is null) return;
                            SetState(s =>
                            {
                                s.QuickEditItem = target;
                                s.QuickPriceText = target.Price.ToString("0.##", CultureInfo.InvariantCulture);
                                s.QuickReorderText = target.ReorderLevel.ToString(CultureInfo.InvariantCulture);
                            });
                        }, IsEnabled: canManageInventory),
                        new ContextMenuAction("Scan Barcode…", () => SetState(s => s.ShowCameraScanner = true), IsSeparatorBefore: true)
                    )
                    .GridRow(4),

                // Row 5: Pagination footer
                State.ItemsPage is not null
                    ? Grid("Auto", "Auto,*,Auto",
                        new ShinyButton()
                            .Text("Prev")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .IsEnabled(State.Page > 1)
                            .HeightRequest(36)
                            .OnClicked(() => ApplyFilter(Math.Max(1, State.Page - 1), State.CategoryId, State.SupplierFilterId, State.LocationFilterId, State.StockFilter, State.ArchiveFilter))
                            .GridColumn(0),
                        Label($"Page {State.Page} of {totalPages} · {State.ItemsPage.TotalCount} items")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(12)
                            .HCenter()
                            .VCenter()
                            .GridColumn(1),
                        new ShinyButton()
                            .Text("Next")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .IsEnabled(State.Page < totalPages)
                            .HeightRequest(36)
                            .OnClicked(() => ApplyFilter(Math.Min(totalPages, State.Page + 1), State.CategoryId, State.SupplierFilterId, State.LocationFilterId, State.StockFilter, State.ArchiveFilter))
                            .GridColumn(2)
                    )
                    .GridRow(5)
                    : null
            )
            .RowSpacing(10)
            .Padding(padding);

        VisualNode WrapStockOverlays(VisualNode root) =>
            Grid("*", "*",
                root,
                State.ShowCameraScanner
                    ? new BarcodeScannerModal()
                        .Title("Scan Product Barcode")
                        .ContinuousDefault(false)
                        .OnScanned(code =>
                        {
                            _sound.PlaySuccess();
                            _query = code;
                            SetState(s => s.ShowCameraScanner = false);
                            _ = LoadItemsAsync(code, 1, State.CategoryId, State.SupplierFilterId, State.LocationFilterId, State.StockFilter, State.ArchiveFilter, CancellationToken.None);
                        })
                        .OnClose(() => SetState(s => s.ShowCameraScanner = false))
                        .WithKey("stock:scanner")
                    : null,
                State.QuickEditItem is { } qe
                    ? Grid("*", "*",
                        BoxView().Color(Color.FromArgb("#80000000")).OnTapped(() => SetState(s => s.QuickEditItem = null)),
                        Border(
                            VStack(10,
                                Label($"Quick Edit · {qe.Name}")
                                    .TextColor(BrandTheme.TextPrimary).FontSize(15).FontAttributes(FontAttributes.Bold),
                                Grid("Auto", "*,*",
                                    new ShinyTextEntry()
                                        .Placeholder($"Selling Price ({currency})")
                                        .Text(State.QuickPriceText)
                                        .Keyboard(Keyboard.Numeric)
                                        .OnTextChanged((_, e) => SetState(s => s.QuickPriceText = e.NewTextValue ?? string.Empty))
                                        .HeightRequest(40)
                                        .GridColumn(0),
                                    new ShinyTextEntry()
                                        .Placeholder("Reorder Level")
                                        .Text(State.QuickReorderText)
                                        .Keyboard(Keyboard.Numeric)
                                        .OnTextChanged((_, e) => SetState(s => s.QuickReorderText = e.NewTextValue ?? string.Empty))
                                        .HeightRequest(40)
                                        .GridColumn(1)
                                ).ColumnSpacing(8),
                                HStack(8,
                                    new ShinyButton()
                                        .Text(State.UpdatingProduct ? "Saving…" : "Save")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Filled)
                                        .IsBusy(State.UpdatingProduct)
                                        .HeightRequest(38)
                                        .OnClicked(SaveQuickEditAsync),
                                    new ShinyButton()
                                        .Text("Cancel")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Outlined)
                                        .HeightRequest(38)
                                        .OnClicked(() => SetState(s => s.QuickEditItem = null))
                                )
                            ).Padding(18)
                        )
                        .MaximumWidthRequest(420)
                        .HFill()
                        .VCenter()
                        .Margin(16)
                        .BackgroundColor(BrandTheme.CardSurface)
                        .Stroke(BrandTheme.CardBorder)
                        .StrokeThickness(1)
                        .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.CardRadius))
                    ).WithKey($"stock:quickedit:{qe.Id}")
                    : null
            );

        if (State.DrillSaleId.HasValue)
        {
            return Grid("*", "*",
                new SaleBillPanel()
                    .SaleId(State.DrillSaleId.Value)
                    .Tier(_tier)
                    .OnClose(() => SetState(s => s.DrillSaleId = null))
            ).Padding(pagePad).WithKey($"stock:drill:sale:{State.DrillSaleId.Value}");
        }

        if (State.DrillPurchaseId.HasValue)
        {
            return Grid("*", "*",
                new PurchaseReceiptPanel()
                    .ReceiptId(State.DrillPurchaseId.Value)
                    .Tier(_tier)
                    .OnClose(() => SetState(s => s.DrillPurchaseId = null))
            ).Padding(pagePad).WithKey($"stock:drill:purchase:{State.DrillPurchaseId.Value}");
        }

        if (State.ShowBatchLabelsPane)
        {
            return WrapStockOverlays(RenderBatchLabelsPane(new Thickness(pagePad))).WithKey("stock:batch-labels");
        }

        if (State.SelectedDetail is not null || State.DetailLoading)
        {
            return WrapStockOverlays(
                ScrollView(
                    VStack(12, RenderInspector())
                        .Padding(pagePad)
                )).WithKey($"stock:inspector:{State.SelectedDetail?.Item.Id ?? 0}");
        }

        return WrapStockOverlays(RenderBoundedListPane(new Thickness(pagePad))).WithKey("stock:list");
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
