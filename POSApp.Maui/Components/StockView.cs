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

public sealed partial class StockView : HookComponent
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

    private sealed record SortOption(string Key, string Label);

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
        new("id", "ID ↑"),
        new("id-desc", "ID ↓"),
        new("name", "Name A–Z"),
        new("name-desc", "Name Z–A"),
        new("price", "Price ↑"),
        new("price-desc", "Price ↓"),
        new("quantity", "Stock ↑"),
        new("quantity-desc", "Stock ↓"),
        new("supplier", "Supplier A–Z"),
        new("supplier-desc", "Supplier Z–A")
    ];

    private static readonly SortOption[] CostSortOptions =
    [
        new("cost", "Cost ↑"),
        new("cost-desc", "Cost ↓"),
        new("value", "Value ↑"),
        new("value-desc", "Value ↓")
    ];

    private sealed class AttrDraft
    {
        public string TextValue { get; set; } = string.Empty;
        public bool BoolValue { get; set; }
    }

    private LayoutTier _tier = LayoutTier.Desktop;

    public StockView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    private static string SanitizeBarcode(string? raw, int itemId)
    {
        if (string.IsNullOrWhiteSpace(raw)) return $"SKU-{itemId}";
        var cleaned = new string(raw.Trim().Where(c => c >= 32 && c <= 126).ToArray());
        if (cleaned.Length == 0) return $"SKU-{itemId}";
        return cleaned.Length > 32 ? cleaned[..32] : cleaned;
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

    public override VisualNode Render()
    {

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var pagePad = _tier == LayoutTier.Phone ? 12 : 18;
        var canViewCost = _session.CurrentSession?.HasPermission("ViewCostPrice") == true;
        var canManageInventory = _session.CurrentSession?.HasPermission("ManageInventory") == true;
        var canManageUsers = _session.CurrentSession?.HasPermission("ManageUsers") == true;
        var mountedRef = UseRef(true);

        var cachedCats = _cache.Get<IReadOnlyList<Lookup>>("stock:categories") ?? [];
        var cachedPage = _cache.Get<CatalogPageDto>("stock:page1");

        // Filters
        var (stockFilter, setStockFilter) = UseState("all"); // "all" | "in" | "out"
        var (archiveFilter, setArchiveFilter) = UseState<string?>(null); // null | "partial" | "archived"
        var (categoryId, setCategoryId) = UseState<int?>(null);
        var (supplierFilterId, setSupplierFilterId) = UseState<int?>(null);
        var (locationFilterId, setLocationFilterId) = UseState<int?>(null);
        var (sortKey, setSortKey) = UseState("id");
        var (minStockText, setMinStockText) = UseState(string.Empty);
        var (maxStockText, setMaxStockText) = UseState(string.Empty);
        var (labelPresetIdx, setLabelPresetIdx) = UseState(0);
        var (printingLabels, setPrintingLabels) = UseState(false);
        var (page, setPage) = UseState(1);

        // Lookup data
        var (categories, setCategories) = UseState<IReadOnlyList<Lookup>>(cachedCats);
        var (suppliers, setSuppliers) = UseState<IReadOnlyList<SupplierOption>>([]);
        var (locations, setLocations) = UseState<IReadOnlyList<Lookup>>([]);
        var (attrDefs, setAttrDefs) = UseState<IReadOnlyList<ProductAttributeDefinitionOption>>([]);

        // List state
        var (itemsPage, setItemsPage) = UseState<CatalogPageDto?>(cachedPage);
        var (loading, setLoading) = UseState(false);
        var (exporting, setExporting) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        // Inspector state (4 tabs)
        var (selectedDetail, setSelectedDetail) = UseState<ItemDetail?>(null);
        var (detailLoading, setDetailLoading) = UseState(false);
        var (detailHistoryLocId, setDetailHistoryLocId) = UseState<int?>(null);
        var (detailHistoryPage, setDetailHistoryPage) = UseState(1);
        var (exportColumns, setExportColumns) = UseState<HashSet<string>>([]);
        var (showExportPicker, setShowExportPicker) = UseState(false);
        var (inspectorTab, setInspectorTab) = UseState("overview"); // "overview" | "barcodes" | "stock" | "cost"
        var (labelCopies, setLabelCopies) = UseState(1);

        // Create product state
        var (showNewProduct, setShowNewProduct) = UseState(false);
        var (newName, setNewName) = UseState(string.Empty);
        var (newBarcode, setNewBarcode) = UseState(string.Empty);
        var (newAutoBarcode, setNewAutoBarcode) = UseState(true);
        var (newUnit, setNewUnit) = UseState("piece");
        var (newPriceText, setNewPriceText) = UseState(string.Empty);
        var (newCostText, setNewCostText) = UseState(string.Empty);
        var (newReorderText, setNewReorderText) = UseState("0");
        var (newNonStocked, setNewNonStocked) = UseState(false);
        var (newFractional, setNewFractional) = UseState(false);
        var (newDescription, setNewDescription) = UseState(string.Empty);
        var (newCategoryId, setNewCategoryId) = UseState<int?>(null);
        var (newSupplierId, setNewSupplierId) = UseState<int?>(null);
        var (newAttrs, setNewAttrs) = UseState<Dictionary<int, AttrDraft>>([]);
        var (savingProduct, setSavingProduct) = UseState(false);

        // Edit product state inside inspector
        var (editingProductId, setEditingProductId) = UseState<int?>(null);
        var (editName, setEditName) = UseState(string.Empty);
        var (editBarcode, setEditBarcode) = UseState(string.Empty);
        var (editAutoBarcode, setEditAutoBarcode) = UseState(true);
        var (editUnit, setEditUnit) = UseState("piece");
        var (editPriceText, setEditPriceText) = UseState(string.Empty);
        var (editCostText, setEditCostText) = UseState(string.Empty);
        var (editReorderText, setEditReorderText) = UseState("0");
        var (editNonStocked, setEditNonStocked) = UseState(false);
        var (editFractional, setEditFractional) = UseState(false);
        var (editDescription, setEditDescription) = UseState(string.Empty);
        var (editCategoryId, setEditCategoryId) = UseState<int?>(null);
        var (editSupplierId, setEditSupplierId) = UseState<int?>(null);
        var (editAttrs, setEditAttrs) = UseState<Dictionary<int, AttrDraft>>([]);
        var (updatingProduct, setUpdatingProduct) = UseState(false);

        // Batch mode (Batch Labels + Bulk Archive)
        var (batchMode, setBatchMode) = UseState(false);
        var (showBatchLabelsPane, setShowBatchLabelsPane) = UseState(false);
        var (selectedForBatch, setSelectedForBatch) = UseState<IReadOnlyList<ItemRow>>([]);
        var (labelIdsText, setLabelIdsText) = UseState(string.Empty);
        var (generatedLabels, setGeneratedLabels) = UseState<IReadOnlyList<BarcodeLabel>>([]);
        var (loadingLabels, setLoadingLabels) = UseState(false);
        var (bulkBusy, setBulkBusy) = UseState(false);
        var (showCameraScanner, setShowCameraScanner) = UseState(false);
        var (quickEditItem, setQuickEditItem) = UseState<ItemRow?>(null);
        var (quickPriceText, setQuickPriceText) = UseState(string.Empty);
        var (quickReorderText, setQuickReorderText) = UseState(string.Empty);
        var (bulkMarkupText, setBulkMarkupText) = UseState(string.Empty);
        var (bulkTargetCatId, setBulkTargetCatId) = UseState<int?>(null);
        var (bulkTargetSupId, setBulkTargetSupId) = UseState<int?>(null);
        var (drillSaleId, setDrillSaleId) = UseState<int?>(null);
        var (drillPurchaseId, setDrillPurchaseId) = UseState<int?>(null);

        var queryRef = UseRef(string.Empty);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);
        var detailCtsRef = UseRef<CancellationTokenSource?>(null);
        var metaCtsRef = UseRef<CancellationTokenSource?>(null);
        var printActiveRef = UseRef<Func<Task>?>(null);

        static decimal? ParseOptionalStock(string? raw) =>
            !string.IsNullOrWhiteSpace(raw) && decimal.TryParse(raw.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var val)
                ? val
                : null;

        async Task PrintLabelsRollAsync(IReadOnlyList<(BarcodeLabel Label, decimal? Price, int Copies)> items, string jobTitle, bool saveOnly = false)
        {
            if (items.Count == 0 || printingLabels) return;
            var preset = LabelPresets[Math.Clamp(labelPresetIdx, 0, LabelPresets.Length - 1)];
            setPrintingLabels(true);
            setError(null);
            var fileName = $"Labels_{preset.WidthMm}x{preset.HeightMm}_{DateTime.Now:yyyyMMdd_HHmm}.pdf";
            var res = await ResultTaskExtensions.TryAsync(async () =>
            {
                var pdf = InvoicePdfRenderer.RenderBarcodeLabelsPdf(items, preset.WidthMm, preset.HeightMm, _brand.StoreName, currency);
                return saveOnly
                    ? await _printer.SaveOrSharePdfAsync(pdf, fileName, jobTitle)
                    : await _printer.PrintPdfAsync(pdf, fileName, jobTitle);
            });
            if (!mountedRef.Current) return;
            setPrintingLabels(false);
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError($"Unable to render label PDF. {res.UserMessage()}");
                return;
            }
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

        UseEffect(() =>
        {
            var prefillBarcode = _navState.ConsumeNewItemBarcode();
            if (!string.IsNullOrWhiteSpace(prefillBarcode) && canManageInventory)
            {
                setNewBarcode(prefillBarcode);
                setNewAutoBarcode(false);
                setShowNewProduct(true);
            }
            var reg = _printCoordinator.Register(
                () => printActiveRef.Current is not null
                    ? printActiveRef.Current()
                    : (_toaster is not null ? _toaster.InfoAsync("Open Barcodes tab or Batch Labels to print labels.") : Task.CompletedTask),
                "Barcode Labels");
            return () => reg.Dispose();
        }, []);

        const int pageSize = 25;

        async Task LoadMetadataAsync()
        {
            var cts = RequestCancellation.Replace(metaCtsRef, out var ct);
            var catsTask = _catalogClient.GetCategoriesAsync(ct).ToResultAsync(ct);
            var locsTask = _catalogClient.GetLocationsAsync(ct).ToResultAsync(ct);
            var attrsTask = _attrClient.ReadAsync(ct).ToResultAsync(ct);
            var optsTask = canManageInventory
                ? _receivingClient.OptionsAsync().ToResultAsync(ct)
                : Task.FromResult<BetterErrors.Result<ReceivingOptions>>(AppErrors.Canceled("Inventory permission not granted."));

            await Task.WhenAll(catsTask, locsTask, attrsTask, optsTask);
            RequestCancellation.ReleaseOwned(metaCtsRef, cts);
            if (!mountedRef.Current || ct.IsCancellationRequested) return;

            var catsRes = await catsTask;
            var locsRes = await locsTask;
            var defsRes = await attrsTask;
            var optsRes = await optsTask;

            if (catsRes.TryGetOk(out var cats) && cats is not null)
            {
                _cache.Set("stock:categories", cats);
                setCategories(cats);
            }
            if (locsRes.TryGetOk(out var locs) && locs is not null)
            {
                setLocations(locs.Locations);
            }
            if (defsRes.TryGetOk(out var defs) && defs is not null)
            {
                setAttrDefs(defs);
            }
            if (optsRes.TryGetOk(out var opts) && opts is not null)
            {
                setSuppliers(opts.Suppliers);
            }
        }

        async Task LoadItemsAsync(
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
            setLoading(true);
            setError(null);
            var trimmed = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
            var effSort = targetSort ?? sortKey;
            var effMin = ParseOptionalStock(targetMinStock ?? minStockText);
            var effMax = ParseOptionalStock(targetMaxStock ?? maxStockText);
            var res = await _catalogClient.GetItemsAsync(
                search: trimmed,
                page: targetPage,
                pageSize: pageSize,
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
            if (!mountedRef.Current || ct.IsCancellationRequested) return;
            if (res.IsFailure)
            {
                if (!res.IsCanceled())
                {
                    setLoading(false);
                    setError($"Unable to load catalog. {res.UserMessage()}");
                }
                return;
            }
            if (!res.TryGetOk(out var pageData) || pageData is null)
            {
                setLoading(false);
                return;
            }
            if (trimmed is null && targetPage == 1 && !targetCatId.HasValue && !targetSupplierId.HasValue
                && !targetLocationId.HasValue && targetStockFilter == "all" && targetArchive is null
                && effSort == "id" && !effMin.HasValue && !effMax.HasValue)
            {
                _cache.Set("stock:page1", pageData);
            }
            setPage(targetPage);
            setItemsPage(pageData);
            setLoading(false);
        }

        async Task DebouncedLoadItemsAsync(string q)
        {
            var cts = RequestCancellation.Replace(searchCtsRef, out var ct);
            _ = await ResultTaskExtensions.TryAsync(async () =>
            {
                if (!await RequestCancellation.DelayAsync(220, ct)) return;
                await LoadItemsAsync(q, 1, categoryId, supplierFilterId, locationFilterId, stockFilter, archiveFilter, ct);
            }, ct);
            RequestCancellation.ReleaseOwned(searchCtsRef, cts);
        }

        async Task LoadItemsNowAsync(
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
            var cts = RequestCancellation.Replace(searchCtsRef, out var ct);
            try
            {
                await LoadItemsAsync(q, targetPage, targetCatId, targetSupplierId, targetLocationId, targetStockFilter, targetArchive, ct, targetSort, targetMinStock, targetMaxStock);
            }
            finally
            {
                RequestCancellation.ReleaseOwned(searchCtsRef, cts);
            }
        }

        void ApplyFilter(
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
            var effSort = targetSort ?? sortKey;
            var effMin = targetMinStock ?? minStockText;
            var effMax = targetMaxStock ?? maxStockText;
            setCategoryId(targetCatId);
            setSupplierFilterId(targetSupplierId);
            setLocationFilterId(targetLocationId);
            setStockFilter(targetStockFilter);
            setArchiveFilter(targetArchive);
            setSortKey(effSort);
            setMinStockText(effMin);
            setMaxStockText(effMax);
            setPage(targetPage);
            _ = LoadItemsNowAsync(queryRef.Current, targetPage, targetCatId, targetSupplierId, targetLocationId, targetStockFilter, targetArchive, effSort, effMin, effMax);
        }

        async Task LoadDetailAsync(int id, int? locId = null, int page = 1)
        {
            var cts = RequestCancellation.Replace(detailCtsRef, out var ct);
            setDetailLoading(true);
            setError(null);
            var res = await _catalogClient.GetItemAsync(id, locationId: locId, page: page, pageSize: 50, ct: ct).ToResultAsync(ct);
            RequestCancellation.ReleaseOwned(detailCtsRef, cts);
            if (!mountedRef.Current || ct.IsCancellationRequested) return;
            if (res.IsFailure)
            {
                if (!res.IsCanceled())
                {
                    setDetailLoading(false);
                    setError($"Unable to load item details. {res.UserMessage()}");
                }
                return;
            }
            setDetailLoading(false);
            if (res.TryGetOk(out var detail))
            {
                setSelectedDetail(detail);
                setDetailHistoryLocId(locId);
                setDetailHistoryPage(page);
            }
            setEditingProductId(null);
            setLabelCopies(1);
        }

        async Task ExportCatalogAsync(string format)
        {
            if (exporting) return;
            setExporting(true); setError(null);
            var trimmed = string.IsNullOrWhiteSpace(queryRef.Current) ? null : queryRef.Current.Trim();
            IReadOnlyList<string>? selectedCols = exportColumns.Count > 0 ? exportColumns.ToList() : null;
            var res = await ResultTaskExtensions.TryAsync(async () =>
            {
                var (bytes, fileName) = await _reportsClient.DownloadExportAsync(
                    kind: "products",
                    locationId: locationFilterId,
                    supplierId: supplierFilterId,
                    categoryId: categoryId,
                    search: trimmed,
                    format: format,
                    columns: selectedCols,
                    ct: CancellationToken.None);
                var shared = await _essentials.SaveAndShareFileAsync(fileName, bytes, $"Export Products ({format.ToUpperInvariant()})");
                return (fileName, shared);
            });
            if (!mountedRef.Current) return;
            setExporting(false);
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError($"Export failed. {res.UserMessage()}");
                return;
            }
            _essentials.HapticClick();
            if (_toaster is not null && res.TryGetOk(out var exp))
            {
                await _toaster.SuccessAsync(exp.shared ? $"Exported {exp.fileName}" : $"Saved/copied {exp.fileName}");
            }
        }

        async Task SaveNewProductAsync()
        {
            if (savingProduct) return;
            var name = newName.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                setError("Enter a product name.");
                return;
            }
            var catId = newCategoryId ?? categories.FirstOrDefault()?.Id ?? 0;
            var supId = newSupplierId ?? suppliers.FirstOrDefault()?.Id ?? 0;
            if (catId <= 0)
            {
                setError("Select a category for the new product.");
                return;
            }
            if (supId <= 0)
            {
                setError("Select a default supplier for the new product.");
                return;
            }

            var price = decimal.TryParse(newPriceText, NumberStyles.Any, CultureInfo.InvariantCulture, out var pv) && pv >= 0m ? pv : 0m;
            var cost = canViewCost && decimal.TryParse(newCostText, NumberStyles.Any, CultureInfo.InvariantCulture, out var cv) && cv >= 0m ? cv : 0m;
            var reorder = int.TryParse(newReorderText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rv) && rv >= 0 ? rv : 0;
            var unit = string.IsNullOrWhiteSpace(newUnit) ? "piece" : newUnit.Trim();
            var barcode = string.IsNullOrWhiteSpace(newBarcode) ? null : newBarcode.Trim();

            setSavingProduct(true); setError(null);
            var res = await _receivingClient.SaveProductAsync(new ProductInput
            {
                Name = name,
                Barcode = barcode,
                GenerateBarcodeWhenEmpty = newAutoBarcode && barcode is null,
                Unit = unit,
                SellingPrice = price,
                CostPrice = cost,
                ReorderLevel = reorder,
                IsNonStocked = newNonStocked,
                AllowFractionUnit = newFractional,
                Description = string.IsNullOrWhiteSpace(newDescription) ? null : newDescription.Trim(),
                CategoryId = catId,
                SupplierId = supId,
                Attributes = BuildAttributeInputs(attrDefs, newAttrs)
            }).ToResultAsync();
            if (!mountedRef.Current) return;
            setSavingProduct(false);
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError($"Unable to create product. {res.UserMessage()}");
                return;
            }
            CacheInvalidator.InvalidateStock(_cache);
            _essentials.HapticClick();
            setShowNewProduct(false);
            setNewName(string.Empty);
            setNewBarcode(string.Empty);
            setNewAutoBarcode(true);
            setNewUnit("piece");
            setNewPriceText(string.Empty);
            setNewCostText(string.Empty);
            setNewReorderText("0");
            setNewNonStocked(false);
            setNewFractional(false);
            setNewDescription(string.Empty);
            setNewAttrs([]);
            ApplyFilter(1, categoryId, supplierFilterId, locationFilterId, stockFilter, archiveFilter);
            if (_toaster is not null && res.TryGetOk(out var created)) await _toaster.SuccessAsync($"Created '{created.Name}'");
        }

        void StartEditProduct(ItemDetail detail)
        {
            var i = detail.Item;
            setEditingProductId(i.Id);
            setEditName(i.Name);
            setEditBarcode(i.Barcode ?? string.Empty);
            setEditAutoBarcode(string.IsNullOrWhiteSpace(i.Barcode));
            setEditUnit(i.Unit);
            setEditPriceText(i.Price.ToString("0.##", CultureInfo.InvariantCulture));
            setEditCostText((i.Cost ?? 0m).ToString("0.##", CultureInfo.InvariantCulture));
            setEditReorderText(i.ReorderLevel.ToString(CultureInfo.InvariantCulture));
            setEditNonStocked(i.IsNonStocked);
            setEditFractional(i.AllowFractionUnit);
            setEditDescription(detail.Description ?? string.Empty);
            setEditCategoryId(detail.CategoryId > 0 ? detail.CategoryId : categories.FirstOrDefault()?.Id);
            setEditSupplierId(i.SupplierId > 0 ? i.SupplierId : suppliers.FirstOrDefault()?.Id);
            setEditAttrs(SeedAttributeDrafts(attrDefs, detail.Attributes));
        }

        async Task SaveEditProductAsync(ItemDetail detail)
        {
            if (updatingProduct) return;
            var name = editName.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                setError("Enter a product name.");
                return;
            }
            var supId = editSupplierId ?? (detail.Item.SupplierId > 0 ? detail.Item.SupplierId : suppliers.FirstOrDefault()?.Id ?? 0);
            var catId = editCategoryId ?? (detail.CategoryId > 0 ? detail.CategoryId : categories.FirstOrDefault()?.Id ?? 0);
            if (catId <= 0 || supId <= 0)
            {
                setError("Select both a valid category and supplier.");
                return;
            }
            var price = decimal.TryParse(editPriceText, NumberStyles.Any, CultureInfo.InvariantCulture, out var pv) && pv >= 0m ? pv : 0m;
            var cost = canViewCost
                ? (decimal.TryParse(editCostText, NumberStyles.Any, CultureInfo.InvariantCulture, out var cv) && cv >= 0m ? cv : 0m)
                : (detail.Item.Cost ?? 0m);
            var reorder = int.TryParse(editReorderText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rv) && rv >= 0 ? rv : 0;
            var barcode = string.IsNullOrWhiteSpace(editBarcode) ? null : editBarcode.Trim();

            setUpdatingProduct(true); setError(null);
            var res = await _catalogClient.UpdateProductAsync(detail.Item.Id, new ProductInput
            {
                Name = name,
                Barcode = barcode,
                GenerateBarcodeWhenEmpty = editAutoBarcode && barcode is null,
                Unit = string.IsNullOrWhiteSpace(editUnit) ? "piece" : editUnit.Trim(),
                SellingPrice = price,
                CostPrice = cost,
                ReorderLevel = reorder,
                IsNonStocked = editNonStocked,
                AllowFractionUnit = editFractional,
                Description = string.IsNullOrWhiteSpace(editDescription) ? null : editDescription.Trim(),
                CategoryId = catId,
                SupplierId = supId,
                Attributes = BuildAttributeInputs(attrDefs, editAttrs)
            }).ToResultAsync();
            if (!mountedRef.Current) return;
            if (res.IsFailure)
            {
                setUpdatingProduct(false);
                if (!res.IsCanceled()) setError($"Unable to update product. {res.UserMessage()}");
                return;
            }
            CacheInvalidator.InvalidateStock(_cache);
            _essentials.HapticClick();
            if (_toaster is not null && res.TryGetOk(out var updated)) await _toaster.SuccessAsync($"Updated '{updated.Name}'");
            setEditingProductId(null);
            await LoadDetailAsync(detail.Item.Id);
            if (!mountedRef.Current) return;
            setUpdatingProduct(false);
            ApplyFilter(page, categoryId, supplierFilterId, locationFilterId, stockFilter, archiveFilter);
        }

        async Task SetProductArchiveActionAsync(ItemRow item, string action, string label)
        {
            if (_dialogs is not null)
            {
                var ok = await _dialogs.Confirm($"{label} Product", $"{label} \"{item.Name}\"?", label, "Cancel");
                if (!ok) return;
            }
            setError(null);
            var res = await _catalogClient.SetProductArchiveAsync(item.Id, action).ToResultAsync();
            if (!mountedRef.Current) return;
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError($"Unable to {label.ToLowerInvariant()} product. {res.UserMessage()}");
                return;
            }
            CacheInvalidator.InvalidateStock(_cache);
            _essentials.HapticLongPress();
            if (_toaster is not null) await _toaster.SuccessAsync($"{label}: {item.Name}");
            await LoadDetailAsync(item.Id);
            ApplyFilter(page, categoryId, supplierFilterId, locationFilterId, stockFilter, archiveFilter);
        }

        async Task BulkArchiveSelectedAsync()
        {
            if (bulkBusy || selectedForBatch.Count == 0) return;
            if (_dialogs is not null)
            {
                var ok = await _dialogs.Confirm(
                    "Bulk Archive Products",
                    $"Archive {selectedForBatch.Count} selected product(s)?",
                    "Archive",
                    "Cancel");
                if (!ok) return;
            }
            setBulkBusy(true); setError(null);
            var res = await _catalogClient.BulkArchiveProductsAsync(selectedForBatch.Select(i => i.Id).ToArray(), "archive").ToResultAsync();
            if (!mountedRef.Current) return;
            setBulkBusy(false);
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError($"Bulk archive failed. {res.UserMessage()}");
                return;
            }
            CacheInvalidator.InvalidateStock(_cache);
            _essentials.HapticLongPress();
            setSelectedForBatch([]);
            if (_toaster is not null && res.TryGetOk(out var archivedCount)) await _toaster.SuccessAsync($"Archived {archivedCount} product(s)");
            ApplyFilter(page, categoryId, supplierFilterId, locationFilterId, stockFilter, archiveFilter);
        }

        async Task GenerateBatchLabelsAsync()
        {
            if (loadingLabels) return;
            var ids = new List<int>(selectedForBatch.Select(i => i.Id));
            if (!string.IsNullOrWhiteSpace(labelIdsText))
            {
                foreach (var token in labelIdsText.Split([',', ' ', '\n', '\r', ';'], StringSplitOptions.RemoveEmptyEntries))
                {
                    if (int.TryParse(token.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id > 0) ids.Add(id);
                }
            }
            var distinct = ids.Distinct().Take(250).ToArray();
            if (distinct.Length == 0)
            {
                setError("Select one or more items in the table or enter product IDs.");
                return;
            }
            setLoadingLabels(true); setError(null);
            var res = await _catalogClient.GetLabelsAsync(distinct).ToResultAsync();
            if (!mountedRef.Current) return;
            setLoadingLabels(false);
            if (res.IsFailure)
            {
                if (!res.IsCanceled()) setError($"Unable to generate barcode labels. {res.UserMessage()}");
                return;
            }
            _essentials.HapticClick();
            if (res.TryGetOk(out var labels) && labels is not null)
            {
                setGeneratedLabels(labels);
                if (_toaster is not null) await _toaster.SuccessAsync($"Generated {labels.Count} label(s)");
            }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            _ = LoadMetadataAsync();
            _ = LoadItemsNowAsync(queryRef.Current, 1, null, null, null, "all", null);

            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(searchCtsRef);
                RequestCancellation.CancelSlot(detailCtsRef);
                RequestCancellation.CancelSlot(metaCtsRef);
            };
        }, []);

        var totalPages = itemsPage is null ? 1 : Math.Max(1, (int)Math.Ceiling(itemsPage.TotalCount / (double)pageSize));
        var itemPriceById = UseMemo(() =>
        {
            var dict = new Dictionary<int, decimal>();
            foreach (var r in itemsPage?.Items ?? []) dict[r.Id] = r.Price;
            foreach (var r in selectedForBatch) dict[r.Id] = r.Price;
            return dict;
        }, itemsPage, selectedForBatch);

        VisualNode RenderAttributeEditors(Dictionary<int, AttrDraft> draftMap, Action<Dictionary<int, AttrDraft>> setDraftMap)
        {
            if (attrDefs.Count == 0) return BoxView().HeightRequest(0);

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
                    ..attrDefs.Select(def =>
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
                    Width = new GridLength(70, GridUnitType.Absolute),
                    Alignment = DataGridCellAlignment.Center,
                    ValueGetter = x => ((ItemRow)x).Id,
                    TextFormatter = v => v is int id ? $"#{id}" : "—",
                    CellStyle = _ => new DataGridCellStyle
                    {
                        TextColor = BrandTheme.PrimarySoftFg,
                        FontAttributes = FontAttributes.Bold
                    }
                }
            };

            if (_tier != LayoutTier.Phone)
            {
                cols.Add(new()
                {
                    Title = "Barcode",
                    PropertyName = nameof(ItemRow.Barcode),
                    Width = new GridLength(118, GridUnitType.Absolute),
                    NullText = "—",
                    ValueGetter = x => ((ItemRow)x).Barcode,
                    CellStyle = _ => new DataGridCellStyle
                    {
                        TextColor = BrandTheme.TextSecondary
                    }
                });
            }

            cols.Add(new()
            {
                Title = "Item",
                PropertyName = nameof(ItemRow.Name),
                Width = new GridLength(2.6, GridUnitType.Star),
                ValueGetter = x => ((ItemRow)x).Name,
                CellStyle = _ => new DataGridCellStyle
                {
                    FontAttributes = FontAttributes.Bold
                }
            });

            if (_tier == LayoutTier.Desktop)
            {
                cols.Add(new()
                {
                    Title = "Category",
                    PropertyName = nameof(ItemRow.Category),
                    Width = new GridLength(1.25, GridUnitType.Star),
                    NullText = "—",
                    ValueGetter = x => ((ItemRow)x).Category
                });
                cols.Add(new()
                {
                    Title = "Supplier",
                    PropertyName = nameof(ItemRow.Supplier),
                    Width = new GridLength(1.25, GridUnitType.Star),
                    NullText = "—",
                    ValueGetter = x => ((ItemRow)x).Supplier
                });
            }

            cols.Add(new()
            {
                Title = "Stock",
                PropertyName = nameof(ItemRow.Stock),
                Width = new GridLength(100, GridUnitType.Absolute),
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
            });

            cols.Add(new()
            {
                Title = "Price",
                PropertyName = nameof(ItemRow.Price),
                Width = new GridLength(106, GridUnitType.Absolute),
                Alignment = DataGridCellAlignment.End,
                ValueGetter = x => ((ItemRow)x).Price,
                TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
            });

            if (_tier == LayoutTier.Desktop && canViewCost)
            {
                cols.Add(new()
                {
                    Title = "Cost",
                    PropertyName = nameof(ItemRow.Cost),
                    Width = new GridLength(106, GridUnitType.Absolute),
                    Alignment = DataGridCellAlignment.End,
                    NullText = "—",
                    ValueGetter = x => ((ItemRow)x).Cost,
                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                });
                cols.Add(new()
                {
                    Title = "Stock Value",
                    PropertyName = "StockValue",
                    Width = new GridLength(114, GridUnitType.Absolute),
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
                var itemAttrKeys = (itemsPage?.Items ?? [])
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
                        Width = new GridLength(110, GridUnitType.Absolute),
                        NullText = "—",
                        ValueGetter = x => ((ItemRow)x).Attributes.FirstOrDefault(a => string.Equals(a.Key, capturedKey, StringComparison.OrdinalIgnoreCase))?.Value
                    });
                }
            }

            return cols;
        }

        VisualNode RenderInspectorBody()
        {
            if (selectedDetail is null)
            {
                return UiHelpers.EmptyState("Select a product", "Tap any SKU to inspect overview, barcode labels, stock movements, and cost history.");
            }

            var item = selectedDetail.Item;
            var codeValue = SanitizeBarcode(item.Barcode, item.Id);
            var tabs = new List<(string Key, string Label)>
            {
                ("overview", "Overview"),
                ("barcodes", "Barcodes"),
                ("stock", "Stock History")
            };
            if (canViewCost) tabs.Add(("cost", "Cost History"));

            var effectiveTab = tabs.Any(t => t.Key == inspectorTab) ? inspectorTab : "overview";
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
                                    Label($"{labelCopies} label copy(s)")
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
                            StepperBtn("−", () => setLabelCopies(Math.Max(1, labelCopies - 1))),
                            Label(labelCopies.ToString(CultureInfo.InvariantCulture))
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(14)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .WidthRequest(32)
                                .HorizontalTextAlignment(TextAlignment.Center),
                            StepperBtn("+", () => setLabelCopies(Math.Min(100, labelCopies + 1)))
                        ).HCenter().GridColumn(1),
                        Label($"Total: {labelCopies}").TextColor(BrandTheme.TextMuted).FontSize(11).VCenter().GridColumn(2)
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
                                var summary = $"{item.Name}\nBarcode/SKU: {codeValue}\nPrice: {UiHelpers.Money(item.Price, currency)}\nCopies: {labelCopies}\nStock: {UiHelpers.StockLabel(item.Stock, item.Unit, item.IsNonStocked)}";
                                var shared = await _essentials.ShareTextAsync(item.Name, summary);
                                if (_toaster is not null)
                                {
                                    await _toaster.InfoAsync(shared ? "Label shared" : "Label details copied");
                                }
                            })
                            .GridColumn(1)
                    ).ColumnSpacing(8),

                    new ShinyFlexLayout(
                        LabelPresets.Select((preset, pIdx) => (VisualNode)UiHelpers.Chip(preset.Label, labelPresetIdx == pIdx, () => setLabelPresetIdx(pIdx))).ToArray()
                    ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),

                    Grid("Auto", "*,*",
                        new ShinyButton()
                            .Text(printingLabels ? "Preparing…" : "Print Labels (⌘P)")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .IsBusy(printingLabels)
                            .HeightRequest(40)
                            .OnClicked(() => _ = PrintLabelsRollAsync([(new BarcodeLabel(item.Id, item.Name, codeValue), item.Price, labelCopies)], $"Barcode Labels · {item.Name}"))
                            .GridColumn(0),
                        new ShinyButton()
                            .Text("Save Labels PDF")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Tonal)
                            .IsEnabled(!printingLabels)
                            .HeightRequest(40)
                            .OnClicked(() => _ = PrintLabelsRollAsync([(new BarcodeLabel(item.Id, item.Name, codeValue), item.Price, labelCopies)], $"Barcode Labels · {item.Name}", saveOnly: true))
                            .GridColumn(1)
                    ).ColumnSpacing(8)
                ),

                "stock" => VStack(8,
                    new ShinyFlexLayout([
                        UiHelpers.Chip("All Locations", !detailHistoryLocId.HasValue, () => _ = LoadDetailAsync(item.Id, null, 1)),
                        ..locations.Select(l => UiHelpers.Chip(l.Name, detailHistoryLocId == l.Id, () => _ = LoadDetailAsync(item.Id, l.Id, 1)))
                    ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(4),
                    selectedDetail.History.Count == 0
                        ? UiHelpers.EmptyState("No stock movements", "Stock receipts, sales, and adjustments will appear here.")
                        : VStack(6,
                            ((Func<VisualNode[]>)(() =>
                            {
                                var startBal = detailHistoryLocId.HasValue
                                    ? (selectedDetail.Locations.FirstOrDefault(l => l.Id == detailHistoryLocId.Value)?.Quantity ?? item.Stock)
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
                                            if (isSale) setDrillSaleId(idVal);
                                            else if (isPurchase) setDrillPurchaseId(idVal);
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
                                        new ShinyButton().Text("← Prev").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(30).IsEnabled(detailHistoryPage > 1).OnClicked(() => _ = LoadDetailAsync(item.Id, detailHistoryLocId, detailHistoryPage - 1)).GridColumn(0),
                                        Label($"Page {detailHistoryPage} of {hp.Pages}").TextColor(BrandTheme.TextMuted).FontSize(10).HorizontalTextAlignment(TextAlignment.Center).VCenter().GridColumn(1),
                                        new ShinyButton().Text("Next →").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(30).IsEnabled(detailHistoryPage < hp.Pages).OnClicked(() => _ = LoadDetailAsync(item.Id, detailHistoryLocId, detailHistoryPage + 1)).GridColumn(2)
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
                                    .Text(editingProductId == item.Id ? "Cancel Edit" : "Edit Product")
                                    .Type(ButtonType.Primary)
                                    .Appearance(editingProductId == item.Id ? ButtonAppearance.Outlined : ButtonAppearance.Tonal)
                                    .HeightRequest(36)
                                    .OnClicked(() =>
                                    {
                                        if (editingProductId == item.Id) setEditingProductId(null);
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

                            editingProductId == item.Id
                                ? Border(
                                    VStack(8,
                                        Label("Edit Product").TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                                        new ShinyTextEntry().Placeholder("Name *").Text(editName).OnTextChanged((_, e) => setEditName(e.NewTextValue ?? string.Empty)).HeightRequest(40),
                                        Grid("Auto", "*,*",
                                            new ShinyTextEntry().Placeholder("Barcode").Text(editBarcode).OnTextChanged((_, e) => setEditBarcode(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                                            new ShinyTextEntry().Placeholder("Unit").Text(editUnit).OnTextChanged((_, e) => setEditUnit(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(1)
                                        ).ColumnSpacing(6),
                                        UiHelpers.Chip(editAutoBarcode ? "✓ Auto-gen Barcode when blank" : "Auto-gen Barcode off", editAutoBarcode, () => setEditAutoBarcode(!editAutoBarcode)),
                                        Grid("Auto", canViewCost ? "*,*,*" : "*,*",
                                            new ShinyTextEntry().Placeholder("Price").Text(editPriceText).OnTextChanged((_, e) => setEditPriceText(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                                            canViewCost
                                                ? new ShinyTextEntry().Placeholder("Cost").Text(editCostText).OnTextChanged((_, e) => setEditCostText(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(1)
                                                : null,
                                            new ShinyTextEntry().Placeholder("Reorder").Text(editReorderText).OnTextChanged((_, e) => setEditReorderText(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(canViewCost ? 2 : 1)
                                        ).ColumnSpacing(6),
                                        new ShinyFlexLayout([
                                            UiHelpers.Chip("Non-Stocked", editNonStocked, () => setEditNonStocked(!editNonStocked)),
                                            UiHelpers.Chip("Fractional Unit", editFractional, () => setEditFractional(!editFractional))
                                        ])
                                        .Wrap(FlexWrap.Wrap)
                                        .ColumnSpacing(6)
                                        .RowSpacing(6),
                                        new SearchablePicker<Lookup>()
                                            .Items(categories)
                                            .IdSelector(c => c.Id)
                                            .LabelSelector(c => c.Name)
                                            .SelectedId(editCategoryId)
                                            .Placeholder("Select Category *")
                                            .SearchPlaceholder("Filter categories…")
                                            .OnSelectedId(id => setEditCategoryId(id)),
                                        new SearchablePicker<SupplierOption>()
                                            .Items(suppliers)
                                            .IdSelector(s => s.Id)
                                            .LabelSelector(s => s.Name)
                                            .SubtitleSelector(s => s.Balance != 0m ? $"Balance: {s.Balance:N0}" : null)
                                            .SelectedId(editSupplierId)
                                            .Placeholder("Select Supplier *")
                                            .SearchPlaceholder("Filter suppliers…")
                                            .OnSelectedId(id => setEditSupplierId(id)),
                                        new ShinyTextEntry().Placeholder("Description").Text(editDescription).OnTextChanged((_, e) => setEditDescription(e.NewTextValue ?? string.Empty)).HeightRequest(40),
                                        RenderAttributeEditors(editAttrs, setEditAttrs),
                                        new ShinyButton()
                                            .Text(updatingProduct ? "Saving…" : "Save Changes")
                                            .Type(ButtonType.Primary)
                                            .Appearance(ButtonAppearance.Filled)
                                            .IsBusy(updatingProduct)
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
                        .OnClicked(() =>
                        {
                            setSelectedDetail(null);
                            setEditingProductId(null);
                            setDetailLoading(false);
                        }),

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
                            setInspectorTab(tabs[e.SelectedIndex].Key);
                        }
                    }),

                    tabContent
                ),
                padding: 16);
        }

        static int? TryExtractRefId(string? receipt)
        {
            if (string.IsNullOrWhiteSpace(receipt)) return null;
            var digits = new string(receipt.SkipWhile(c => c is < '0' or > '9').TakeWhile(c => c is >= '0' and <= '9').ToArray());
            return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
        }

        async Task SaveQuickEditAsync()
        {
            if (quickEditItem is null || updatingProduct) return;
            var target = quickEditItem;
            var price = decimal.TryParse(quickPriceText.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var pv) && pv >= 0m ? pv : target.Price;
            var reorder = int.TryParse(quickReorderText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rv) && rv >= 0 ? rv : target.ReorderLevel;
            var catId = categories.FirstOrDefault(c => string.Equals(c.Name, target.Category, StringComparison.OrdinalIgnoreCase))?.Id ?? categories.FirstOrDefault()?.Id ?? 0;
            var supId = target.SupplierId > 0 ? target.SupplierId : suppliers.FirstOrDefault()?.Id ?? 0;
            if (catId <= 0 || supId <= 0)
            {
                setError("Category and supplier are required to update this item.");
                return;
            }
            setUpdatingProduct(true);
            setError(null);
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
            if (!mountedRef.Current) return;
            setUpdatingProduct(false);
            if (res.IsFailure)
            {
                setError($"Quick edit failed. {res.UserMessage()}");
                return;
            }
            CacheInvalidator.InvalidateStock(_cache);
            setQuickEditItem(null);
            if (_toaster is not null) await _toaster.SuccessAsync($"Updated {target.Name}");
            _ = LoadItemsAsync(queryRef.Current, page, categoryId, supplierFilterId, locationFilterId, stockFilter, archiveFilter, CancellationToken.None);
        }

        async Task BulkApplyMarkupAsync()
        {
            if (bulkBusy || selectedForBatch.Count == 0) return;
            if (!decimal.TryParse(bulkMarkupText.Trim(), NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var pct))
            {
                setError("Enter a valid markup/price change % (e.g. 10 or -5).");
                return;
            }
            setBulkBusy(true);
            setError(null);
            var updated = 0;
            foreach (var prod in selectedForBatch)
            {
                var catId = categories.FirstOrDefault(c => string.Equals(c.Name, prod.Category, StringComparison.OrdinalIgnoreCase))?.Id ?? categories.FirstOrDefault()?.Id ?? 0;
                var supId = prod.SupplierId > 0 ? prod.SupplierId : suppliers.FirstOrDefault()?.Id ?? 0;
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
            if (!mountedRef.Current) return;
            setBulkBusy(false);
            CacheInvalidator.InvalidateStock(_cache);
            setBulkMarkupText(string.Empty);
            if (_toaster is not null) await _toaster.SuccessAsync($"Updated price ({pct:+0.#;-0.#;0}%) on {updated} item(s)");
            _ = LoadItemsAsync(queryRef.Current, page, categoryId, supplierFilterId, locationFilterId, stockFilter, archiveFilter, CancellationToken.None);
        }

        async Task BulkApplyCategorySupplierAsync()
        {
            if (bulkBusy || selectedForBatch.Count == 0 || (!bulkTargetCatId.HasValue && !bulkTargetSupId.HasValue)) return;
            setBulkBusy(true);
            setError(null);
            var res = await _catalogClient.BulkUpdateProductsAsync(new BulkEditInput
            {
                ProductIds = selectedForBatch.Select(i => i.Id).ToList(),
                TargetCategoryId = bulkTargetCatId,
                TargetSupplierId = bulkTargetSupId
            }).ToResultAsync();
            if (!mountedRef.Current) return;
            setBulkBusy(false);
            if (res.IsFailure)
            {
                setError($"Bulk update failed. {res.UserMessage()}");
                return;
            }
            CacheInvalidator.InvalidateStock(_cache);
            setBulkTargetCatId(null);
            setBulkTargetSupId(null);
            if (_toaster is not null) await _toaster.SuccessAsync($"Updated {selectedForBatch.Count} product(s)");
            _ = LoadItemsAsync(queryRef.Current, page, categoryId, supplierFilterId, locationFilterId, stockFilter, archiveFilter, CancellationToken.None);
        }

        void ReorderSelectedToReceiving()
        {
            if (selectedForBatch.Count == 0) return;
            var firstSup = selectedForBatch.FirstOrDefault(i => i.SupplierId > 0)?.SupplierId ?? 0;
            var firstLoc = locationFilterId ?? locations.FirstOrDefault()?.Id ?? 0;
            var prefillLines = selectedForBatch.Select(i =>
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
                $"Reorder from Catalog ({selectedForBatch.Count} item(s))",
                [],
                prefillLines));
        }

        VisualNode RenderInspector() =>
            new SkeletonView([RenderInspectorBody()])
                .IsBusy(detailLoading)
                .ItemCount(5)
                .BaseColor(BrandTheme.SurfaceSubtle)
                .MinimumHeightRequest(detailLoading ? 320 : 0);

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
                            .OnClicked(() => setShowNewProduct(false))
                            .GridColumn(1)
                    ),
                    Grid("Auto", "1.4*,1*",
                        new ShinyTextEntry().Placeholder("Product Name *").Text(newName).OnTextChanged((_, e) => setNewName(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                        new ShinyTextEntry().Placeholder("Barcode (optional)").Text(newBarcode).OnTextChanged((_, e) => setNewBarcode(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(1)
                    ).ColumnSpacing(8),
                    new ShinyFlexLayout([
                        UiHelpers.Chip(newAutoBarcode ? "✓ Auto-generate Barcode" : "Auto-generate Barcode off", newAutoBarcode, () => setNewAutoBarcode(!newAutoBarcode)),
                        UiHelpers.Chip("Non-Stocked", newNonStocked, () => setNewNonStocked(!newNonStocked)),
                        UiHelpers.Chip("Fractional Unit", newFractional, () => setNewFractional(!newFractional))
                    ])
                    .Wrap(FlexWrap.Wrap)
                    .ColumnSpacing(6)
                    .RowSpacing(6),
                    Grid("Auto", canViewCost ? "*,*,*,*" : "*,*,*",
                        new ShinyTextEntry().Placeholder("Unit").Text(newUnit).OnTextChanged((_, e) => setNewUnit(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                        new ShinyTextEntry().Placeholder("Selling Price").Text(newPriceText).OnTextChanged((_, e) => setNewPriceText(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(1),
                        canViewCost
                            ? new ShinyTextEntry().Placeholder("Cost Price").Text(newCostText).OnTextChanged((_, e) => setNewCostText(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(2)
                            : null,
                        new ShinyTextEntry().Placeholder("Reorder").Text(newReorderText).OnTextChanged((_, e) => setNewReorderText(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(canViewCost ? 3 : 2)
                    ).ColumnSpacing(8),
                    Grid("Auto", "*,*",
                        new SearchablePicker<Lookup>()
                            .Items(categories)
                            .IdSelector(c => c.Id)
                            .LabelSelector(c => c.Name)
                            .SelectedId(newCategoryId ?? categories.FirstOrDefault()?.Id)
                            .Placeholder("Category *")
                            .SearchPlaceholder("Search categories…")
                            .OnSelectedId(id => setNewCategoryId(id))
                            .GridColumn(0),
                        new SearchablePicker<SupplierOption>()
                            .Items(suppliers)
                            .IdSelector(s => s.Id)
                            .LabelSelector(s => s.Name)
                            .SubtitleSelector(s => s.Balance != 0m ? $"Due: {s.Balance:N0}" : null)
                            .SelectedId(newSupplierId ?? suppliers.FirstOrDefault()?.Id)
                            .Placeholder("Supplier *")
                            .SearchPlaceholder("Search suppliers…")
                            .OnSelectedId(id => setNewSupplierId(id))
                            .GridColumn(1)
                    ).ColumnSpacing(8),
                    new ShinyTextEntry().Placeholder("Description (optional)").Text(newDescription).OnTextChanged((_, e) => setNewDescription(e.NewTextValue ?? string.Empty)).HeightRequest(40),
                    RenderAttributeEditors(newAttrs, setNewAttrs),
                    new ShinyButton()
                        .Text(savingProduct ? "Saving…" : "Save Product")
                        .Type(ButtonType.Primary)
                        .Appearance(ButtonAppearance.Filled)
                        .IsBusy(savingProduct)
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
                foreach (var l in generatedLabels)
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
                            Label($"Batch Labels ({selectedForBatch.Count} selected)")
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
                                .OnClicked(() => setShowBatchLabelsPane(false))
                                .GridColumn(1)
                        ),
                        Grid("Auto", "*,Auto",
                            new ShinyTextEntry()
                                .Placeholder("Optional extra IDs (comma-separated, e.g. 1, 2, 5)")
                                .Text(labelIdsText)
                                .OnTextChanged((_, e) => setLabelIdsText(e.NewTextValue ?? string.Empty))
                                .HeightRequest(40)
                                .GridColumn(0),
                            new ShinyButton()
                                .Text(loadingLabels ? "Loading…" : "Generate")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(loadingLabels)
                                .HeightRequest(40)
                                .Margin(8, 0, 0, 0)
                                .OnClicked(GenerateBatchLabelsAsync)
                                .GridColumn(1)
                        ),
                        generatedLabels.Count > 0
                            ? VStack(6,
                                new ShinyFlexLayout(
                                    LabelPresets.Select((preset, pIdx) => (VisualNode)UiHelpers.Chip(preset.Label, labelPresetIdx == pIdx, () => setLabelPresetIdx(pIdx))).ToArray()
                                ).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(6),
                                new ShinyFlexLayout([
                                    new ShinyButton()
                                        .Text(printingLabels ? "Preparing…" : "Print Labels (⌘P)")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Filled)
                                        .IsBusy(printingLabels)
                                        .HeightRequest(34)
                                        .OnClicked(() =>
                                        {
                                            var roll = generatedLabels.Select(l => (l, itemPriceById.TryGetValue(l.Id, out var p) ? (decimal?)p : null, labelCopies)).ToArray();
                                            _ = PrintLabelsRollAsync(roll, "Batch Barcode Labels");
                                        }),
                                    new ShinyButton()
                                        .Text("Save Labels PDF")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Tonal)
                                        .IsEnabled(!printingLabels)
                                        .HeightRequest(34)
                                        .OnClicked(() =>
                                        {
                                            var roll = generatedLabels.Select(l => (l, itemPriceById.TryGetValue(l.Id, out var p) ? (decimal?)p : null, labelCopies)).ToArray();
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
                                            if (_toaster is not null) await _toaster.SuccessAsync($"Copied {generatedLabels.Count} labels");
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

                (error is not null ? (VisualNode)UiHelpers.ErrorBanner(error) : BoxView().HeightRequest(0))
                    .GridRow(1),

                (generatedLabels.Count == 0
                    ? (VisualNode)UiHelpers.EmptyState("No labels generated yet", "Select rows in the catalog or enter IDs, then tap Generate.")
                    : ScrollView(
                        VStack(10,
                            generatedLabels.Chunk(colCount).Select(row =>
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
        var currentPageItems = itemsPage?.Items ?? [];
        var pageUnits = currentPageItems.Where(i => !i.IsNonStocked).Sum(i => i.Stock);
        var pageOutCount = currentPageItems.Count(i => !i.IsNonStocked && i.Stock <= 0m);
        var pageValue = canViewCost ? currentPageItems.Where(i => !i.IsNonStocked && i.Cost.HasValue).Sum(i => i.Stock * i.Cost!.Value) : 0m;

        // Wire active Cmd+P print action dynamically
        if (showBatchLabelsPane && generatedLabels.Count > 0)
        {
            printActiveRef.Current = () =>
            {
                var roll = generatedLabels.Select(l => (l, itemPriceById.TryGetValue(l.Id, out var p) ? (decimal?)p : null, labelCopies)).ToArray();
                return PrintLabelsRollAsync(roll, "Batch Barcode Labels");
            };
        }
        else if (selectedDetail is not null && inspectorTab == "barcodes")
        {
            var sel = selectedDetail.Item;
            var code = SanitizeBarcode(sel.Barcode, sel.Id);
            printActiveRef.Current = () => PrintLabelsRollAsync([(new BarcodeLabel(sel.Id, sel.Name, code), sel.Price, labelCopies)], $"Barcode Labels · {sel.Name}");
        }
        else
        {
            printActiveRef.Current = null;
        }

        VisualNode RenderBoundedListPane(Thickness padding) =>
            Grid("Auto,Auto,Auto,Auto,*,Auto", "*",
                // Row 0: Summary KPI Strip
                Grid("Auto", canViewCost ? "*,*,*,*" : "*,*,*",
                    UiHelpers.KpiTile("Total Items", (itemsPage?.TotalCount ?? 0).ToString("N0"), "Catalog SKUs", BrandTheme.Primary, _tier == LayoutTier.Phone).GridColumn(0),
                    UiHelpers.KpiTile("Page Units", $"{pageUnits:0.##}", $"{currentPageItems.Count} on page", BrandTheme.Success, _tier == LayoutTier.Phone).GridColumn(1),
                    UiHelpers.KpiTile("Out of Stock", pageOutCount.ToString("N0"), "On this page", pageOutCount > 0 ? BrandTheme.Danger : BrandTheme.Success, _tier == LayoutTier.Phone).GridColumn(2),
                    canViewCost
                        ? UiHelpers.KpiTile("Page Value", UiHelpers.ShortMoney(pageValue, currency), "Cost valuation", BrandTheme.Info, _tier == LayoutTier.Phone).GridColumn(3)
                        : null
                )
                .ColumnSpacing(8)
                .GridRow(0),

                // Row 1: Search + Export + Batch + New Product
                VStack(8,
                    Grid("Auto", "*,Auto",
                        new ShinyTextEntry()
                            .Placeholder("Search name, barcode, or supplier…")
                            .Text(queryRef.Current)
                            .OnTextChanged((_, e) =>
                            {
                                queryRef.Current = e.NewTextValue ?? string.Empty;
                                _ = DebouncedLoadItemsAsync(queryRef.Current);
                            })
                            .HeightRequest(44)
                            .GridColumn(0),
                        new ShinyButton()
                            .Text("Scan")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(44)
                            .Margin(8, 0, 0, 0)
                            .OnClicked(() => setShowCameraScanner(true))
                            .GridColumn(1)
                    ),
                    new ShinyFlexLayout([
                        canManageInventory
                            ? new ShinyButton()
                                .Text(showNewProduct ? "Cancel New" : "+ New Product")
                                .Type(ButtonType.Primary)
                                .Appearance(showNewProduct ? ButtonAppearance.Outlined : ButtonAppearance.Filled)
                                .HeightRequest(36)
                                .OnClicked(() =>
                                {
                                    var next = !showNewProduct;
                                    setShowNewProduct(next);
                                    if (next && !newCategoryId.HasValue && categories.Count > 0) setNewCategoryId(categories[0].Id);
                                    if (next && !newSupplierId.HasValue && suppliers.Count > 0) setNewSupplierId(suppliers[0].Id);
                                })
                            : null,
                        new ShinyButton()
                            .Text(batchMode ? "Exit Batch" : "Batch Select")
                            .Type(ButtonType.Secondary)
                            .Appearance(batchMode ? ButtonAppearance.Filled : ButtonAppearance.Outlined)
                            .HeightRequest(36)
                            .OnClicked(() =>
                            {
                                var next = !batchMode;
                                setBatchMode(next);
                                if (!next)
                                {
                                    setShowBatchLabelsPane(false);
                                    setSelectedForBatch([]);
                                }
                            }),
                        new ShinyButton()
                            .Text(showExportPicker ? "Columns ▴" : (exportColumns.Count > 0 ? $"Columns ({exportColumns.Count}) ▾" : "Columns ▾"))
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(36)
                            .OnClicked(() => setShowExportPicker(!showExportPicker)),
                        new ShinyButton()
                            .Text("Export CSV")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Tonal)
                            .IsBusy(exporting)
                            .HeightRequest(36)
                            .OnClicked(() => _ = ExportCatalogAsync("csv")),
                        new ShinyButton()
                            .Text("Export JSON")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .IsBusy(exporting)
                            .HeightRequest(36)
                            .OnClicked(() => _ = ExportCatalogAsync("json"))
                    ])
                    .Wrap(FlexWrap.Wrap)
                    .ColumnSpacing(6)
                    .RowSpacing(6)
                )
                .GridRow(1),

                // Row 2: Always-visible Location selector + Filter Chips + Searchable Pickers
                VStack(8,
                    showExportPicker
                        ? Border(
                            new ShinyFlexLayout([
                                Label("EXPORT COLUMNS:")
                                    .TextColor(BrandTheme.TextMuted)
                                    .FontSize(10)
                                    .FontAttributes(FontAttributes.Bold)
                                    .VCenter(),
                                ..new[] { ("id", "ID"), ("name", "Name"), ("barcode", "Barcode"), ("category", "Category"), ("supplier", "Supplier"), ("stock", "Stock"), ("price", "Price"), ("cost", "Cost"), ("stockValue", "Stock Value") }
                                    .Select(col => UiHelpers.Chip(col.Item2, exportColumns.Contains(col.Item1), () =>
                                    {
                                        var next = new HashSet<string>(exportColumns, StringComparer.OrdinalIgnoreCase);
                                        if (!next.Add(col.Item1)) next.Remove(col.Item1);
                                        setExportColumns(next);
                                    })),
                                exportColumns.Count > 0
                                    ? UiHelpers.Chip("Reset (All)", false, () => setExportColumns([]))
                                    : null
                            ]).Wrap(FlexWrap.Wrap).ColumnSpacing(6).RowSpacing(4).Padding(10, 8)
                        ).BackgroundColor(BrandTheme.CardElevated).Stroke(BrandTheme.CardBorder).StrokeThickness(1).StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                        : null,
                    locations.Count > 0
                        ? new ShinyFlexLayout([
                            Label("LOCATION:")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(10)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter(),
                            UiHelpers.Chip("All Locations", locationFilterId is null, () => ApplyFilter(1, categoryId, supplierFilterId, null, stockFilter, archiveFilter)),
                            ..locations.Select(loc =>
                                UiHelpers.Chip(loc.Name, locationFilterId == loc.Id, () => ApplyFilter(1, categoryId, supplierFilterId, loc.Id, stockFilter, archiveFilter)))
                        ])
                        .Wrap(FlexWrap.Wrap)
                        .ColumnSpacing(6)
                        .RowSpacing(6)
                        : null,

                    new ShinyFlexLayout([
                        UiHelpers.Chip("Active", archiveFilter is null, () => ApplyFilter(1, categoryId, supplierFilterId, locationFilterId, stockFilter, null)),
                        UiHelpers.Chip("Paused", archiveFilter == "partial", () => ApplyFilter(1, categoryId, supplierFilterId, locationFilterId, stockFilter, "partial")),
                        UiHelpers.Chip("Archived", archiveFilter == "archived", () => ApplyFilter(1, categoryId, supplierFilterId, locationFilterId, stockFilter, "archived")),
                        UiHelpers.Chip("All Stock", stockFilter == "all", () => ApplyFilter(1, categoryId, supplierFilterId, locationFilterId, "all", archiveFilter)),
                        UiHelpers.Chip("In Stock", stockFilter == "in", () => ApplyFilter(1, categoryId, supplierFilterId, locationFilterId, "in", archiveFilter)),
                        UiHelpers.Chip("Out of Stock", stockFilter == "out", () => ApplyFilter(1, categoryId, supplierFilterId, locationFilterId, "out", archiveFilter))
                    ])
                    .Wrap(FlexWrap.Wrap)
                    .ColumnSpacing(6)
                    .RowSpacing(6),

                    Grid(_tier == LayoutTier.Phone ? "Auto,Auto,Auto" : "Auto", _tier == LayoutTier.Phone ? "*" : "*,*,*",
                        new SearchablePicker<Lookup>()
                            .Items(categories)
                            .IdSelector(c => c.Id)
                            .LabelSelector(c => c.Name)
                            .SelectedId(categoryId)
                            .AllLabel("All Categories")
                            .AllowClear()
                            .SearchPlaceholder("Filter categories…")
                            .OnSelectedId(id => ApplyFilter(1, id, supplierFilterId, locationFilterId, stockFilter, archiveFilter))
                            .GridRow(0)
                            .GridColumn(0),
                        new SearchablePicker<SupplierOption>()
                            .Items(suppliers)
                            .IdSelector(s => s.Id)
                            .LabelSelector(s => s.Name)
                            .SelectedId(supplierFilterId)
                            .AllLabel("All Suppliers")
                            .AllowClear()
                            .SearchPlaceholder("Filter suppliers…")
                            .OnSelectedId(id => ApplyFilter(1, categoryId, id, locationFilterId, stockFilter, archiveFilter))
                            .GridRow(_tier == LayoutTier.Phone ? 1 : 0)
                            .GridColumn(_tier == LayoutTier.Phone ? 0 : 1),
                        new SearchablePicker<Lookup>()
                            .Items(locations)
                            .IdSelector(l => l.Id)
                            .LabelSelector(l => l.Name)
                            .SelectedId(locationFilterId)
                            .AllLabel("All Locations")
                            .AllowClear()
                            .SearchPlaceholder("Filter locations…")
                            .OnSelectedId(id => ApplyFilter(1, categoryId, supplierFilterId, id, stockFilter, archiveFilter))
                            .GridRow(_tier == LayoutTier.Phone ? 2 : 0)
                            .GridColumn(_tier == LayoutTier.Phone ? 0 : 2)
                    )
                    .ColumnSpacing(8)
                    .RowSpacing(6),

                    Grid(_tier == LayoutTier.Phone ? "Auto,Auto" : "Auto", _tier == LayoutTier.Phone ? "*" : "1.2*,0.7*,0.7*,Auto",
                        new ShinyFlexLayout([
                            ..sortOptions.Select(opt => (VisualNode)UiHelpers.Chip(opt.Label, sortKey == opt.Key, () => ApplyFilter(1, categoryId, supplierFilterId, locationFilterId, stockFilter, archiveFilter, targetSort: opt.Key)))
                        ]).Wrap(FlexWrap.Wrap).ColumnSpacing(4).RowSpacing(4).GridColumn(0),
                        _tier == LayoutTier.Phone
                            ? Grid("Auto", "*,*,Auto",
                                new ShinyTextEntry()
                                    .Placeholder("Min stock")
                                    .Text(minStockText)
                                    .OnTextChanged((_, e) => setMinStockText(e.NewTextValue ?? string.Empty))
                                    .HeightRequest(40)
                                    .GridColumn(0),
                                new ShinyTextEntry()
                                    .Placeholder("Max stock")
                                    .Text(maxStockText)
                                    .OnTextChanged((_, e) => setMaxStockText(e.NewTextValue ?? string.Empty))
                                    .HeightRequest(40)
                                    .GridColumn(1),
                                new ShinyButton()
                                    .Text("Apply")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(36)
                                    .OnClicked(() => ApplyFilter(1, categoryId, supplierFilterId, locationFilterId, stockFilter, archiveFilter, sortKey, minStockText, maxStockText))
                                    .GridColumn(2)
                            ).ColumnSpacing(6).GridRow(1).GridColumn(0)
                            : null,
                        _tier != LayoutTier.Phone
                            ? new ShinyTextEntry()
                                .Placeholder("Min stock")
                                .Text(minStockText)
                                .OnTextChanged((_, e) => setMinStockText(e.NewTextValue ?? string.Empty))
                                .HeightRequest(40)
                                .GridColumn(1)
                            : null,
                        _tier != LayoutTier.Phone
                            ? new ShinyTextEntry()
                                .Placeholder("Max stock")
                                .Text(maxStockText)
                                .OnTextChanged((_, e) => setMaxStockText(e.NewTextValue ?? string.Empty))
                                .HeightRequest(40)
                                .GridColumn(2)
                            : null,
                        _tier != LayoutTier.Phone
                            ? new ShinyButton()
                                .Text("Apply")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Tonal)
                                .HeightRequest(36)
                                .OnClicked(() => ApplyFilter(1, categoryId, supplierFilterId, locationFilterId, stockFilter, archiveFilter, sortKey, minStockText, maxStockText))
                                .GridColumn(3)
                            : null
                    )
                    .ColumnSpacing(6)
                    .RowSpacing(6)
                )
                .GridRow(2),

                // Row 3: Batch toolbar / Quick-Create / Error banner
                (batchMode || showNewProduct || error is not null)
                    ? VStack(8,
                        batchMode
                            ? Border(
                                new ShinyFlexLayout([
                                    new PillView()
                                        .Text($"{selectedForBatch.Count} selected")
                                        .Type(selectedForBatch.Count > 0 ? PillType.Info : PillType.Warning)
                                        .FontSize(11),
                                    new ShinyButton()
                                        .Text(showBatchLabelsPane ? "Hide Labels" : "Batch Labels")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Tonal)
                                        .HeightRequest(34)
                                        .OnClicked(() => setShowBatchLabelsPane(!showBatchLabelsPane)),
                                    canManageInventory
                                        ? new ShinyButton()
                                            .Text("Reorder Selected → Receiving")
                                            .Type(ButtonType.Primary)
                                            .Appearance(ButtonAppearance.Outlined)
                                            .IsEnabled(selectedForBatch.Count > 0)
                                            .HeightRequest(34)
                                            .OnClicked(ReorderSelectedToReceiving)
                                        : null,
                                    canManageInventory
                                        ? new ShinyTextEntry()
                                            .Placeholder("Markup %")
                                            .Text(bulkMarkupText)
                                            .Keyboard(Keyboard.Numeric)
                                            .OnTextChanged((_, e) => setBulkMarkupText(e.NewTextValue ?? string.Empty))
                                            .WidthRequest(96)
                                            .HeightRequest(40)
                                        : null,
                                    canManageInventory
                                        ? new ShinyButton()
                                            .Text("Apply %")
                                            .Type(ButtonType.Secondary)
                                            .Appearance(ButtonAppearance.Tonal)
                                            .IsEnabled(selectedForBatch.Count > 0 && !bulkBusy && !string.IsNullOrWhiteSpace(bulkMarkupText))
                                            .HeightRequest(34)
                                            .OnClicked(BulkApplyMarkupAsync)
                                        : null,
                                    canManageInventory
                                        ? new SearchablePicker<Lookup>()
                                            .Items(categories)
                                            .IdSelector(c => c.Id)
                                            .LabelSelector(c => c.Name)
                                            .SelectedId(bulkTargetCatId)
                                            .Placeholder("Set Category…")
                                            .AllowClear()
                                            .OnSelectedId(setBulkTargetCatId)
                                        : null,
                                    canManageInventory
                                        ? new SearchablePicker<SupplierOption>()
                                            .Items(suppliers)
                                            .IdSelector(s => s.Id)
                                            .LabelSelector(s => s.Name)
                                            .SelectedId(bulkTargetSupId)
                                            .Placeholder("Set Supplier…")
                                            .AllowClear()
                                            .OnSelectedId(setBulkTargetSupId)
                                        : null,
                                    canManageInventory && (bulkTargetCatId.HasValue || bulkTargetSupId.HasValue)
                                        ? new ShinyButton()
                                            .Text("Apply Cat/Sup")
                                            .Type(ButtonType.Primary)
                                            .Appearance(ButtonAppearance.Filled)
                                            .IsEnabled(selectedForBatch.Count > 0 && !bulkBusy)
                                            .HeightRequest(34)
                                            .OnClicked(BulkApplyCategorySupplierAsync)
                                        : null,
                                    canManageUsers
                                        ? new ShinyButton()
                                            .Text(bulkBusy ? "Archiving…" : "Bulk Archive")
                                            .Type(ButtonType.Critical)
                                            .Appearance(ButtonAppearance.Outlined)
                                            .IsEnabled(selectedForBatch.Count > 0 && !bulkBusy)
                                            .IsBusy(bulkBusy)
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
                        showNewProduct ? RenderCreateProductCard() : null,
                        error is not null ? UiHelpers.ErrorBanner(error) : null
                    )
                    .GridRow(3)
                    : null,

                // Row 4: DataGrid (right-click context menu for Quick Edit Price / Reorder…)
                new ShinyDataGrid<ItemRow>()
                    .ItemsSource(itemsPage?.Items ?? [])
                    .Columns($"stock:{_tier}:{canViewCost}:{currency}:{archiveFilter ?? "active"}:{stockFilter}:{locationFilterId ?? 0}:{batchMode}:{BrandTheme.IsDark}", BuildColumns)
                    .RowHeight(_tier == LayoutTier.Phone ? 40 : 44)
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Menu)
                    .SelectionMode(batchMode ? DataGridSelectionMode.Multiple : DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(_tier == LayoutTier.Phone)
                    .IsLoading(loading)
                    .EmptyText("No products found")
                    .OnItemSelected(item =>
                    {
                        if (!batchMode && item is not null)
                        {
                            _ = LoadDetailAsync(item.Id);
                        }
                    })
                    .OnSelectionChanged(items =>
                    {
                        if (batchMode) setSelectedForBatch(items);
                    })
                    .WithContextMenu(
                        new ContextMenuAction("Quick Edit Price / Reorder…", () =>
                        {
                            var target = selectedDetail?.Item ?? selectedForBatch.FirstOrDefault() ?? itemsPage?.Items.FirstOrDefault();
                            if (target is null) return;
                            setQuickEditItem(target);
                            setQuickPriceText(target.Price.ToString("0.##", CultureInfo.InvariantCulture));
                            setQuickReorderText(target.ReorderLevel.ToString(CultureInfo.InvariantCulture));
                        }, IsEnabled: canManageInventory),
                        new ContextMenuAction("Scan Barcode…", () => setShowCameraScanner(true), IsSeparatorBefore: true)
                    )
                    .GridRow(4),

                // Row 5: Pagination footer
                itemsPage is not null
                    ? Grid("Auto", "Auto,*,Auto",
                        new ShinyButton()
                            .Text("Prev")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .IsEnabled(page > 1)
                            .HeightRequest(36)
                            .OnClicked(() => ApplyFilter(Math.Max(1, page - 1), categoryId, supplierFilterId, locationFilterId, stockFilter, archiveFilter))
                            .GridColumn(0),
                        Label($"Page {page} of {totalPages} · {itemsPage.TotalCount} items")
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(12)
                            .HCenter()
                            .VCenter()
                            .GridColumn(1),
                        new ShinyButton()
                            .Text("Next")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .IsEnabled(page < totalPages)
                            .HeightRequest(36)
                            .OnClicked(() => ApplyFilter(Math.Min(totalPages, page + 1), categoryId, supplierFilterId, locationFilterId, stockFilter, archiveFilter))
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
                showCameraScanner
                    ? new BarcodeScannerModal()
                        .Title("Scan Product Barcode")
                        .ContinuousDefault(false)
                        .OnScanned(code =>
                        {
                            _sound.PlaySuccess();
                            queryRef.Current = code;
                            setShowCameraScanner(false);
                            _ = LoadItemsAsync(code, 1, categoryId, supplierFilterId, locationFilterId, stockFilter, archiveFilter, CancellationToken.None);
                        })
                        .OnClose(() => setShowCameraScanner(false))
                        .WithKey("stock:scanner")
                    : null,
                quickEditItem is { } qe
                    ? Grid("*", "*",
                        BoxView().Color(Color.FromArgb("#80000000")).OnTapped(() => setQuickEditItem(null)),
                        Border(
                            VStack(10,
                                Label($"Quick Edit · {qe.Name}")
                                    .TextColor(BrandTheme.TextPrimary).FontSize(15).FontAttributes(FontAttributes.Bold),
                                Grid("Auto", "*,*",
                                    new ShinyTextEntry()
                                        .Placeholder($"Selling Price ({currency})")
                                        .Text(quickPriceText)
                                        .Keyboard(Keyboard.Numeric)
                                        .OnTextChanged((_, e) => setQuickPriceText(e.NewTextValue ?? string.Empty))
                                        .HeightRequest(40)
                                        .GridColumn(0),
                                    new ShinyTextEntry()
                                        .Placeholder("Reorder Level")
                                        .Text(quickReorderText)
                                        .Keyboard(Keyboard.Numeric)
                                        .OnTextChanged((_, e) => setQuickReorderText(e.NewTextValue ?? string.Empty))
                                        .HeightRequest(40)
                                        .GridColumn(1)
                                ).ColumnSpacing(8),
                                HStack(8,
                                    new ShinyButton()
                                        .Text(updatingProduct ? "Saving…" : "Save")
                                        .Type(ButtonType.Primary)
                                        .Appearance(ButtonAppearance.Filled)
                                        .IsBusy(updatingProduct)
                                        .HeightRequest(38)
                                        .OnClicked(SaveQuickEditAsync),
                                    new ShinyButton()
                                        .Text("Cancel")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Outlined)
                                        .HeightRequest(38)
                                        .OnClicked(() => setQuickEditItem(null))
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

        if (drillSaleId.HasValue)
        {
            return Grid("*", "*",
                new SaleBillPanel()
                    .SaleId(drillSaleId.Value)
                    .Tier(_tier)
                    .OnClose(() => setDrillSaleId(null))
            ).Padding(pagePad).WithKey($"stock:drill:sale:{drillSaleId.Value}");
        }

        if (drillPurchaseId.HasValue)
        {
            return Grid("*", "*",
                new PurchaseReceiptPanel()
                    .ReceiptId(drillPurchaseId.Value)
                    .Tier(_tier)
                    .OnClose(() => setDrillPurchaseId(null))
            ).Padding(pagePad).WithKey($"stock:drill:purchase:{drillPurchaseId.Value}");
        }

        if (showBatchLabelsPane)
        {
            return WrapStockOverlays(RenderBatchLabelsPane(new Thickness(pagePad))).WithKey("stock:batch-labels");
        }

        if (selectedDetail is not null || detailLoading)
        {
            return WrapStockOverlays(
                ScrollView(
                    VStack(12, RenderInspector())
                        .Padding(pagePad)
                )).WithKey($"stock:inspector:{selectedDetail?.Item.Id ?? 0}");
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
