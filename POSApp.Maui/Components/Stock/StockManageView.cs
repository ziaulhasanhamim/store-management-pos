using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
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

public sealed partial class StockManageView : HookComponent
{
    [Inject] AppBrandConfig _brand;
    [Inject] SessionController _session;
    [Inject] ICatalogClient _catalogClient;
    [Inject] IReceivingClient _receivingClient;
    [Inject] IAttributeDefinitionClient _attrClient;
    [Inject] IImportClient _importClient;
    [Inject] DeviceEssentials _essentials;
    [Inject] IDialogService? _dialogs;
    [Inject] IToaster? _toaster;

    private static readonly (string Key, string Label)[] SubTabs =
    [
        ("categories", "Categories"),
        ("attributes", "Attributes"),
        ("locations", "Locations"),
        ("bulk", "Bulk Edit & Archive"),
        ("import", "JSON Import")
    ];

    private static readonly string[] AttrKinds = ["Text", "Number", "Checkbox", "Select"];
    private static readonly string[] ImportKinds = ["products", "suppliers", "stock-adjustment"];

    private LayoutTier _tier = LayoutTier.Desktop;

    public StockManageView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    public override VisualNode Render()
    {

        var currency = _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
        var compact = _tier == LayoutTier.Phone;
        var pad = new Thickness(compact ? 14 : 20);

        var (subTab, setSubTab) = UseState("categories");
        var (loading, setLoading) = UseState(false);
        var (saving, setSaving) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        // Categories
        var (categories, setCategories) = UseState<IReadOnlyList<ProductCategoryRow>>([]);
        var (editCatId, setEditCatId) = UseState<int?>(null);
        var (catName, setCatName) = UseState(string.Empty);
        var (catDesc, setCatDesc) = UseState(string.Empty);

        // Attributes
        var (attributes, setAttributes) = UseState<IReadOnlyList<ProductAttributeDefinitionOption>>([]);
        var (editAttrId, setEditAttrId) = UseState(0);
        var (attrKey, setAttrKey) = UseState(string.Empty);
        var (attrDisplay, setAttrDisplay) = UseState(string.Empty);
        var (attrKind, setAttrKind) = UseState("Text");
        var (attrAllowFraction, setAttrAllowFraction) = UseState(false);
        var (attrNonNegative, setAttrNonNegative) = UseState(false);
        var (attrShowItems, setAttrShowItems) = UseState(true);
        var (attrShowSales, setAttrShowSales) = UseState(false);
        var (attrShowReceiving, setAttrShowReceiving) = UseState(false);
        var (attrShowAdjust, setAttrShowAdjust) = UseState(false);
        var (attrOptionsText, setAttrOptionsText) = UseState(string.Empty);

        // Locations
        var (locations, setLocations) = UseState<IReadOnlyList<LocationRow>>([]);
        var (newLocName, setNewLocName) = UseState(string.Empty);
        var (newLocCanSell, setNewLocCanSell) = UseState(true);
        var (selectedLoc, setSelectedLoc) = UseState<LocationRow?>(null);

        // Bulk Edit & Archive
        var (bulkItems, setBulkItems) = UseState<IReadOnlyList<ItemRow>>([]);
        var (bulkPage, setBulkPage) = UseState(1);
        var (bulkTotalPages, setBulkTotalPages) = UseState(1);
        var (importDateText, setImportDateText) = UseState(DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var (bulkSearch, setBulkSearch) = UseState(string.Empty);
        var (bulkArchiveFilter, setBulkArchiveFilter) = UseState<string?>(null);
        var (bulkSelected, setBulkSelected) = UseState<IReadOnlyList<ItemRow>>([]);
        var (bulkSuppliers, setBulkSuppliers) = UseState<IReadOnlyList<SupplierOption>>([]);
        var (targetCategoryId, setTargetCategoryId) = UseState<int?>(null);
        var (targetSupplierId, setTargetSupplierId) = UseState<int?>(null);

        // JSON Import
        var (importKind, setImportKind) = UseState("products");
        var (importFileName, setImportFileName) = UseState("import.json");
        var (importJson, setImportJson) = UseState(string.Empty);
        var (importNotes, setImportNotes) = UseState(string.Empty);
        var (importLocationId, setImportLocationId) = UseState<int?>(null);
        var (importHistory, setImportHistory) = UseState<IReadOnlyList<ImportStatus>>([]);

        var loadCtsRef = UseRef<CancellationTokenSource?>(null);

        async Task LoadActiveTabAsync()
        {
            var cts = RequestCancellation.Replace(loadCtsRef, out var ct);

            setLoading(true);
            setError(null);
            try
            {
                switch (subTab)
                {
                    case "categories":
                    {
                        var rows = await _catalogClient.GetCategoryRowsAsync(CancellationToken.None);
                        if (!ct.IsCancellationRequested) setCategories(rows);
                        break;
                    }
                    case "attributes":
                    {
                        var rows = await _attrClient.ReadAsync(CancellationToken.None);
                        if (!ct.IsCancellationRequested) setAttributes(rows);
                        break;
                    }
                    case "locations":
                    {
                        var rows = await _catalogClient.GetLocationRowsAsync(CancellationToken.None);
                        if (!ct.IsCancellationRequested) {
                            setLocations(rows);
                            if (selectedLoc is not null)
                            {
                                setSelectedLoc(rows.FirstOrDefault(r => r.Id == selectedLoc.Id));
                            }
                        }
                        break;
                    }
                    case "bulk":
                    {
                        var pageTask = _catalogClient.GetItemsAsync(
                            search: string.IsNullOrWhiteSpace(bulkSearch) ? null : bulkSearch.Trim(),
                            page: bulkPage,
                            pageSize: 100,
                            archive: bulkArchiveFilter,
                            ct: CancellationToken.None);
                        var catsTask = categories.Count == 0 ? _catalogClient.GetCategoryRowsAsync(CancellationToken.None) : Task.FromResult(categories);
                        Task<ReceivingOptions?> optsTask = bulkSuppliers.Count == 0
                            ? FetchOptsAsync(_receivingClient)
                            : Task.FromResult<ReceivingOptions?>(null);

                        static async Task<ReceivingOptions?> FetchOptsAsync(IReceivingClient client) => await client.OptionsAsync();

                        await Task.WhenAll(pageTask, catsTask, optsTask);
                        if (ct.IsCancellationRequested) return;
                        var page = await pageTask;
                        var cats = await catsTask;
                        var opts = await optsTask;
                        setBulkItems(page.Items);
                        setBulkTotalPages(Math.Max(1, (int)Math.Ceiling(page.TotalCount / (double)Math.Max(1, page.PageSize))));
                        setBulkSelected([]);
                        if (cats.Count > 0) setCategories(cats);
                        if (opts is not null) setBulkSuppliers(opts.Suppliers);
                        break;
                    }
                    case "import":
                    {
                        var historyTask = _importClient.ReadAsync(importKind, CancellationToken.None);
                        var locTask = locations.Count == 0 ? _catalogClient.GetLocationRowsAsync(CancellationToken.None) : Task.FromResult(locations);
                        await Task.WhenAll(historyTask, locTask);
                        if (ct.IsCancellationRequested) return;
                        var history = await historyTask;
                        var locs = await locTask;
                        setImportHistory(history);
                        if (locs.Count > 0)
                        {
                            setLocations(locs);
                            if (!importLocationId.HasValue) setImportLocationId(locs[0].Id);
                        }
                        break;
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (InventoryRequestException ex)
            {
                if (!ct.IsCancellationRequested) setError(ex.Message);
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested) setError($"Unable to load {subTab}. {ex.Message}");
            }
            finally
            {
                if (!ct.IsCancellationRequested) setLoading(false);
                RequestCancellation.ReleaseOwned(loadCtsRef, cts);
            }
        }

        UseEffect(() =>
        {
            return () =>
            {
                RequestCancellation.CancelSlot(loadCtsRef);
            };
        }, []);

        UseEffect(() =>
        {
            _ = LoadActiveTabAsync();
        }, [subTab, importKind, bulkArchiveFilter ?? "active"]);

        // Category actions
        void ClearCategoryForm()
        {
            setEditCatId(null);
            setCatName(string.Empty);
            setCatDesc(string.Empty);
        }

        async Task SaveCategoryAsync()
        {
            if (saving) return;
            var name = catName.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                setError("Enter a category name.");
                return;
            }
            setSaving(true); setError(null);
            try
            {
                await _catalogClient.SaveCategoryAsync(new CategoryInput
                {
                    Id = editCatId,
                    Name = name,
                    Description = string.IsNullOrWhiteSpace(catDesc) ? null : catDesc.Trim()
                });
                _essentials.HapticClick();
                if (_toaster is not null) await _toaster.SuccessAsync(editCatId.HasValue ? $"Updated '{name}'" : $"Created '{name}'");
                ClearCategoryForm();
                await LoadActiveTabAsync();
            }
            catch (Exception ex)
            {
                setError(ex.Message);
            }
            finally
            {
                setSaving(false);
            }
        }

        // Attribute actions
        void ClearAttrForm()
        {
            setEditAttrId(0);
            setAttrKey(string.Empty);
            setAttrDisplay(string.Empty);
            setAttrKind("Text");
            setAttrAllowFraction(false);
            setAttrNonNegative(false);
            setAttrShowItems(true);
            setAttrShowSales(false);
            setAttrShowReceiving(false);
            setAttrShowAdjust(false);
            setAttrOptionsText(string.Empty);
        }

        void LoadAttrIntoForm(ProductAttributeDefinitionOption opt)
        {
            setEditAttrId(opt.Id);
            setAttrKey(opt.Key);
            setAttrDisplay(opt.DisplayName);
            setAttrKind(opt.Kind);
            setAttrAllowFraction(opt.AllowFraction);
            setAttrNonNegative(opt.NonNegative);
            setAttrShowItems(opt.ShowInItems);
            setAttrShowSales(opt.ShowInSales);
            setAttrShowReceiving(opt.ShowInReceiving);
            setAttrShowAdjust(opt.ShowInStockAdjustment);
            setAttrOptionsText(string.Join(", ", opt.Options.Select(o =>
                string.Equals(o.Value, o.DisplayName, StringComparison.Ordinal) ? o.DisplayName : $"{o.Value}:{o.DisplayName}")));
        }

        async Task SaveAttributeAsync()
        {
            if (saving) return;
            var key = attrKey.Trim();
            var display = attrDisplay.Trim();
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(display))
            {
                setError("Enter both an attribute key and display name.");
                return;
            }
            var options = attrKind == "Select"
                ? attrOptionsText
                    .Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(raw =>
                    {
                        var sep = raw.IndexOf(':');
                        if (sep > 0 && sep < raw.Length - 1)
                        {
                            return new ProductAttributeOptionInput
                            {
                                Value = raw[..sep].Trim(),
                                DisplayName = raw[(sep + 1)..].Trim()
                            };
                        }
                        return new ProductAttributeOptionInput { Value = raw, DisplayName = raw };
                    })
                    .DistinctBy(o => o.Value, StringComparer.OrdinalIgnoreCase)
                    .ToList()
                : [];
            setSaving(true); setError(null);
            try
            {
                await _attrClient.SaveAsync(new ProductAttributeDefinitionInput
                {
                    Id = editAttrId,
                    Key = key,
                    DisplayName = display,
                    Kind = attrKind,
                    AllowFraction = attrAllowFraction,
                    NonNegative = attrNonNegative,
                    ShowInItems = attrShowItems,
                    ShowInSales = attrShowSales,
                    ShowInReceiving = attrShowReceiving,
                    ShowInStockAdjustment = attrShowAdjust,
                    Options = options
                });
                _essentials.HapticClick();
                if (_toaster is not null) await _toaster.SuccessAsync(editAttrId > 0 ? $"Updated '{display}'" : $"Created '{display}'");
                ClearAttrForm();
                await LoadActiveTabAsync();
            }
            catch (Exception ex)
            {
                setError(ex.Message);
            }
            finally
            {
                setSaving(false);
            }
        }

        // Location actions
        async Task AddLocationAsync()
        {
            if (saving) return;
            var name = newLocName.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                setError("Enter a location name.");
                return;
            }
            setSaving(true); setError(null);
            try
            {
                await _receivingClient.AddLocationAsync(new LocationInput(name, newLocCanSell));
                _essentials.HapticClick();
                if (_toaster is not null) await _toaster.SuccessAsync($"Added location '{name}'");
                setNewLocName(string.Empty); setNewLocCanSell(true);
                await LoadActiveTabAsync();
            }
            catch (Exception ex)
            {
                setError(ex.Message);
            }
            finally
            {
                setSaving(false);
            }
        }

        async Task ToggleLocationSellingAsync(LocationRow loc)
        {
            if (saving) return;
            setSaving(true); setError(null);
            try
            {
                await _catalogClient.SetLocationSellingAsync(loc.Id, !loc.CanSell);
                _essentials.HapticClick();
                if (_toaster is not null) await _toaster.SuccessAsync($"{loc.Name}: selling {(!loc.CanSell ? "enabled" : "disabled")}");
                await LoadActiveTabAsync();
            }
            catch (Exception ex)
            {
                setError(ex.Message);
            }
            finally
            {
                setSaving(false);
            }
        }

        // Bulk actions
        async Task RunBulkUpdateAsync()
        {
            if (saving || bulkSelected.Count == 0) return;
            if (!targetCategoryId.HasValue && !targetSupplierId.HasValue)
            {
                setError("Pick a target category and/or supplier to update.");
                return;
            }
            if (_dialogs is not null)
            {
                var ok = await _dialogs.Confirm(
                    "Bulk Update Products",
                    $"Update {bulkSelected.Count} selected product(s)?",
                    "Apply Update",
                    "Cancel");
                if (!ok) return;
            }
            setSaving(true); setError(null);
            try
            {
                var updated = await _catalogClient.BulkUpdateProductsAsync(new BulkEditInput
                {
                    ProductIds = bulkSelected.Select(i => i.Id).ToList(),
                    TargetCategoryId = targetCategoryId,
                    TargetSupplierId = targetSupplierId
                });
                _essentials.HapticLongPress();
                if (_toaster is not null) await _toaster.SuccessAsync($"Updated {updated} product(s)");
                setTargetCategoryId(null); setTargetSupplierId(null);
                await LoadActiveTabAsync();
            }
            catch (Exception ex)
            {
                setError(ex.Message);
            }
            finally
            {
                setSaving(false);
            }
        }

        async Task RunBulkArchiveAsync(string action, string label)
        {
            if (saving || bulkSelected.Count == 0) return;
            if (_dialogs is not null)
            {
                var ok = await _dialogs.Confirm(
                    $"Bulk {label}",
                    $"{label} {bulkSelected.Count} selected product(s)?",
                    label,
                    "Cancel");
                if (!ok) return;
            }
            setSaving(true); setError(null);
            try
            {
                var count = await _catalogClient.BulkArchiveProductsAsync(bulkSelected.Select(i => i.Id).ToArray(), action);
                _essentials.HapticLongPress();
                if (_toaster is not null) await _toaster.SuccessAsync($"{label}: {count} product(s) updated");
                await LoadActiveTabAsync();
            }
            catch (Exception ex)
            {
                setError(ex.Message);
            }
            finally
            {
                setSaving(false);
            }
        }

        UseEffect(() =>
        {
            if (subTab == "bulk")
            {
                _ = LoadActiveTabAsync();
            }
        }, [bulkPage]);

        // Import actions
        async Task EnqueueImportAsync()
        {
            if (saving) return;
            var json = importJson.Trim();
            if (string.IsNullOrWhiteSpace(json))
            {
                setError("Paste JSON content before enqueuing.");
                return;
            }
            if (importKind == "stock-adjustment" && !importLocationId.HasValue)
            {
                setError("Select a location for stock adjustment imports.");
                return;
            }
            if (_dialogs is not null)
            {
                var ok = await _dialogs.Confirm(
                    "Enqueue Import",
                    $"Enqueue a '{importKind}' JSON import job ({importFileName.Trim()})?",
                    "Enqueue",
                    "Cancel");
                if (!ok) return;
            }
            setSaving(true); setError(null);
            try
            {
                DateOnly? impDate = null;
                if (importKind == "stock-adjustment")
                {
                    impDate = DateOnly.TryParseExact(importDateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedD)
                        ? parsedD
                        : DateOnly.FromDateTime(DateTime.Today);
                }
                var status = await _importClient.EnqueueAsync(importKind, new ImportInput(
                    RequestId: Guid.NewGuid(),
                    FileName: string.IsNullOrWhiteSpace(importFileName) ? $"{importKind}.json" : importFileName.Trim(),
                    Json: json,
                    LocationId: importKind == "stock-adjustment" ? importLocationId : null,
                    Date: impDate,
                    Notes: importNotes.Trim()));
                _essentials.HapticClick();
                if (_toaster is not null) await _toaster.SuccessAsync($"Import queued · {status.Status}");
                setImportJson(string.Empty); setImportNotes(string.Empty);
                await LoadActiveTabAsync();
            }
            catch (Exception ex)
            {
                setError(ex.Message);
            }
            finally
            {
                setSaving(false);
            }
        }

        VisualNode RenderCategories()
        {
            IReadOnlyList<DataGridColumn> Cols() =>
            [
                new() { Title = "Category", PropertyName = nameof(ProductCategoryRow.Name), Width = new GridLength(1.6, GridUnitType.Star), ValueGetter = x => ((ProductCategoryRow)x).Name },
                new() { Title = "Description", PropertyName = nameof(ProductCategoryRow.Description), Width = new GridLength(2.0, GridUnitType.Star), NullText = "—", ValueGetter = x => ((ProductCategoryRow)x).Description },
                new() { Title = "Products", PropertyName = nameof(ProductCategoryRow.ProductCount), Width = new GridLength(0.85, GridUnitType.Star), Alignment = DataGridCellAlignment.End, ValueGetter = x => ((ProductCategoryRow)x).ProductCount }
            ];

            return Grid("Auto,*", "*",
                UiHelpers.Card(
                    VStack(8,
                        Grid("Auto", "*,Auto",
                            Label(editCatId.HasValue ? $"Edit Category #{editCatId.Value}" : "Create Category")
                                .TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold).VCenter().GridColumn(0),
                            editCatId.HasValue
                                ? new ShinyButton().Text("New").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Text).HeightRequest(28).OnClicked(ClearCategoryForm).GridColumn(1)
                                : null
                        ),
                        Grid(compact ? "Auto,Auto,Auto" : "Auto", compact ? "*" : "1.2*,1.8*,Auto",
                            new ShinyTextEntry().Placeholder("Category name *").Text(catName).OnTextChanged((_, e) => setCatName(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                            new ShinyTextEntry().Placeholder("Description (optional)").Text(catDesc).OnTextChanged((_, e) => setCatDesc(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1),
                            new ShinyButton()
                                .Text(saving ? "Saving…" : editCatId.HasValue ? "Update" : "Create")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(saving)
                                .HeightRequest(40)
                                .OnClicked(SaveCategoryAsync)
                                .GridRow(compact ? 2 : 0)
                                .GridColumn(compact ? 0 : 2)
                        ).ColumnSpacing(8).RowSpacing(8)
                    ),
                    padding: 12).GridRow(0),

                new ShinyDataGrid<ProductCategoryRow>()
                    .ItemsSource(categories)
                    .Columns($"manage:cats:{compact}:{BrandTheme.IsDark}", Cols)
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Menu)
                    .SelectionMode(DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(compact)
                    .IsLoading(loading)
                    .EmptyText("No categories yet")
                    .OnItemSelected(row =>
                    {
                        if (row is not null)
                        {
                            setEditCatId(row.Id);
                            setCatName(row.Name);
                            setCatDesc(row.Description ?? string.Empty);
                        }
                    })
                    .GridRow(1)
            ).RowSpacing(10);
        }

        VisualNode RenderAttributes()
        {
            IReadOnlyList<DataGridColumn> Cols() =>
            [
                new() { Title = "Display Name", PropertyName = nameof(ProductAttributeDefinitionOption.DisplayName), Width = new GridLength(1.5, GridUnitType.Star), ValueGetter = x => ((ProductAttributeDefinitionOption)x).DisplayName },
                new() { Title = "Key", PropertyName = nameof(ProductAttributeDefinitionOption.Key), Width = new GridLength(1.1, GridUnitType.Star), ValueGetter = x => ((ProductAttributeDefinitionOption)x).Key },
                new() { Title = "Kind", PropertyName = nameof(ProductAttributeDefinitionOption.Kind), Width = new GridLength(0.85, GridUnitType.Star), ValueGetter = x => ((ProductAttributeDefinitionOption)x).Kind },
                new()
                {
                    Title = "Visibility",
                    PropertyName = nameof(ProductAttributeDefinitionOption.ShowInItems),
                    Width = new GridLength(1.4, GridUnitType.Star),
                    ValueGetter = x =>
                    {
                        var o = (ProductAttributeDefinitionOption)x;
                        var tags = new List<string>();
                        if (o.ShowInItems) tags.Add("Items");
                        if (o.ShowInSales) tags.Add("Sales");
                        if (o.ShowInReceiving) tags.Add("Recv");
                        if (o.ShowInStockAdjustment) tags.Add("Adj");
                        return tags.Count == 0 ? "—" : string.Join(", ", tags);
                    }
                }
            ];

            return Grid("Auto,*", "*",
                UiHelpers.Card(
                    VStack(8,
                        Grid("Auto", "*,Auto",
                            Label(editAttrId > 0 ? $"Edit Attribute #{editAttrId}" : "Create Attribute")
                                .TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold).VCenter().GridColumn(0),
                            editAttrId > 0
                                ? new ShinyButton().Text("New").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Text).HeightRequest(28).OnClicked(ClearAttrForm).GridColumn(1)
                                : null
                        ),
                        Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "1*,1.2*",
                            new ShinyTextEntry().Placeholder("Key (e.g. color) *").Text(attrKey).OnTextChanged((_, e) => setAttrKey(e.NewTextValue ?? string.Empty)).HeightRequest(38).GridRow(0).GridColumn(0),
                            new ShinyTextEntry().Placeholder("Display Name (e.g. Color) *").Text(attrDisplay).OnTextChanged((_, e) => setAttrDisplay(e.NewTextValue ?? string.Empty)).HeightRequest(38).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1)
                        ).ColumnSpacing(8).RowSpacing(6),
                        HScrollView(
                            HStack(6,
                                [
                                    ..AttrKinds.Select(k => UiHelpers.Chip(k, attrKind == k, () => setAttrKind(k))),
                                    UiHelpers.Chip("Items", attrShowItems, () => setAttrShowItems(!attrShowItems)),
                                    UiHelpers.Chip("Sales", attrShowSales, () => setAttrShowSales(!attrShowSales)),
                                    UiHelpers.Chip("Receiving", attrShowReceiving, () => setAttrShowReceiving(!attrShowReceiving)),
                                    UiHelpers.Chip("Adjust", attrShowAdjust, () => setAttrShowAdjust(!attrShowAdjust)),
                                    ..(attrKind == "Number"
                                        ? new[]
                                        {
                                            UiHelpers.Chip("Fraction", attrAllowFraction, () => setAttrAllowFraction(!attrAllowFraction)),
                                            UiHelpers.Chip("Non-Negative", attrNonNegative, () => setAttrNonNegative(!attrNonNegative))
                                        }
                                        : [])
                                ])
                        ),
                        attrKind == "Select"
                            ? new ShinyTextEntry()
                                .Placeholder("Options (comma-separated, e.g. Small, Medium, Large)")
                                .Text(attrOptionsText)
                                .OnTextChanged((_, e) => setAttrOptionsText(e.NewTextValue ?? string.Empty))
                                .HeightRequest(38)
                            : null,
                        new ShinyButton()
                            .Text(saving ? "Saving…" : editAttrId > 0 ? "Update Attribute" : "Create Attribute")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Filled)
                            .IsBusy(saving)
                            .HeightRequest(38)
                            .HStart()
                            .OnClicked(SaveAttributeAsync)
                    ),
                    padding: 12).GridRow(0),

                new ShinyDataGrid<ProductAttributeDefinitionOption>()
                    .ItemsSource(attributes)
                    .Columns($"manage:attrs:{compact}:{BrandTheme.IsDark}", Cols)
                    .SortMode(DataGridSortMode.Single)
                    .SelectionMode(DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(compact)
                    .IsLoading(loading)
                    .EmptyText("No attribute definitions yet")
                    .OnItemSelected(row =>
                    {
                        if (row is not null) LoadAttrIntoForm(row);
                    })
                    .GridRow(1)
            ).RowSpacing(10);
        }

        VisualNode RenderLocations()
        {
            IReadOnlyList<DataGridColumn> Cols() =>
            [
                new() { Title = "ID", PropertyName = nameof(LocationRow.Id), Width = new GridLength(70, GridUnitType.Absolute), ValueGetter = x => ((LocationRow)x).Id },
                new() { Title = "Location Name", PropertyName = nameof(LocationRow.Name), Width = new GridLength(2.0, GridUnitType.Star), ValueGetter = x => ((LocationRow)x).Name },
                new()
                {
                    Title = "Can Sell",
                    PropertyName = nameof(LocationRow.CanSell),
                    Width = new GridLength(1.0, GridUnitType.Star),
                    ValueGetter = x => ((LocationRow)x).CanSell ? "Yes" : "Warehouse Only",
                    CellStyle = x => x is LocationRow r
                        ? new DataGridCellStyle
                        {
                            TextColor = r.CanSell ? BrandTheme.Success : BrandTheme.Warning,
                            FontAttributes = FontAttributes.Bold
                        }
                        : null
                }
            ];

            return Grid("Auto,*", "*",
                UiHelpers.Card(
                    VStack(8,
                        Label("Add Stock Location").TextColor(BrandTheme.TextPrimary).FontSize(14).FontAttributes(FontAttributes.Bold),
                        Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "*,Auto,Auto",
                            new ShinyTextEntry().Placeholder("Location name (e.g. Main Store, Warehouse)").Text(newLocName).OnTextChanged((_, e) => setNewLocName(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                            HStack(6,
                                UiHelpers.Chip(newLocCanSell ? "Can Sell: Yes" : "Can Sell: No", newLocCanSell, () => setNewLocCanSell(!newLocCanSell)),
                                new ShinyButton()
                                    .Text(saving ? "Adding…" : "+ Add Location")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Filled)
                                    .IsBusy(saving)
                                    .HeightRequest(40)
                                    .OnClicked(AddLocationAsync)
                            ).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1),
                            selectedLoc is not null
                                ? new ShinyButton()
                                    .Text($"Toggle Can Sell ({selectedLoc.Name})")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .IsEnabled(!saving)
                                    .HeightRequest(40)
                                    .OnClicked(() => _ = ToggleLocationSellingAsync(selectedLoc))
                                    .GridRow(compact ? 1 : 0)
                                    .GridColumn(compact ? 0 : 2)
                                : null
                        ).ColumnSpacing(8).RowSpacing(8)
                    ),
                    padding: 12).GridRow(0),

                new ShinyDataGrid<LocationRow>()
                    .ItemsSource(locations)
                    .Columns($"manage:locs:{compact}:{BrandTheme.IsDark}", Cols)
                    .SortMode(DataGridSortMode.Single)
                    .SelectionMode(DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(compact)
                    .IsLoading(loading)
                    .EmptyText("No locations found")
                    .OnItemSelected(row => setSelectedLoc(row))
                    .GridRow(1)
            ).RowSpacing(10);
        }

        VisualNode RenderBulk()
        {
            IReadOnlyList<DataGridColumn> Cols() =>
            [
                new() { Title = "Product", PropertyName = nameof(ItemRow.Name), Width = new GridLength(1.8, GridUnitType.Star), ValueGetter = x => ((ItemRow)x).Name },
                new() { Title = "Category", PropertyName = nameof(ItemRow.Category), Width = new GridLength(1.0, GridUnitType.Star), NullText = "—", ValueGetter = x => ((ItemRow)x).Category },
                new() { Title = "Supplier", PropertyName = nameof(ItemRow.Supplier), Width = new GridLength(1.1, GridUnitType.Star), NullText = "—", ValueGetter = x => ((ItemRow)x).Supplier },
                new()
                {
                    Title = "Status",
                    PropertyName = nameof(ItemRow.IsArchived),
                    Width = new GridLength(0.9, GridUnitType.Star),
                    ValueGetter = x =>
                    {
                        var i = (ItemRow)x;
                        return i.IsArchived ? "Archived" : i.ReceivingArchived ? "Paused" : "Active";
                    }
                },
                new()
                {
                    Title = "Price",
                    PropertyName = nameof(ItemRow.Price),
                    Width = new GridLength(0.95, GridUnitType.Star),
                    Alignment = DataGridCellAlignment.End,
                    ValueGetter = x => ((ItemRow)x).Price,
                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                }
            ];

            return Grid("Auto,Auto,*,Auto", "*",
                // Filters & search
                VStack(8,
                    Grid("Auto", "*,Auto",
                        new ShinyTextEntry().Placeholder("Search products for bulk edit…").Text(bulkSearch).OnTextChanged((_, e) => setBulkSearch(e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                        new ShinyButton().Text("Load").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Tonal).HeightRequest(40).Margin(8, 0, 0, 0).OnClicked(LoadActiveTabAsync).GridColumn(1)
                    ),
                    HScrollView(
                        HStack(6,
                            UiHelpers.Chip("Active", bulkArchiveFilter is null, () => setBulkArchiveFilter(null)),
                            UiHelpers.Chip("Paused", bulkArchiveFilter == "partial", () => setBulkArchiveFilter("partial")),
                            UiHelpers.Chip("Archived", bulkArchiveFilter == "archived", () => setBulkArchiveFilter("archived"))
                        )
                    )
                ).GridRow(0),

                // Bulk action toolbar
                UiHelpers.Card(
                    VStack(8,
                        HStack(8,
                            new PillView()
                                .Text($"{bulkSelected.Count} selected")
                                .Type(bulkSelected.Count > 0 ? PillType.Info : PillType.Warning)
                                .FontSize(11)
                                .VCenter(),
                            Label("Select rows below to update category/supplier or archive in bulk.")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(12)
                                .VCenter()
                        ),
                        Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "*,*",
                            new SearchablePicker<ProductCategoryRow>()
                                .Items(categories)
                                .IdSelector(c => c.Id)
                                .LabelSelector(c => c.Name)
                                .SubtitleSelector(c => $"{c.ProductCount} product(s)")
                                .SelectedId(targetCategoryId)
                                .Placeholder("Target Category (unchanged)")
                                .SearchPlaceholder("Filter categories…")
                                .AllowClear()
                                .OnSelectedId(id => setTargetCategoryId(id))
                                .GridRow(0)
                                .GridColumn(0),
                            new SearchablePicker<SupplierOption>()
                                .Items(bulkSuppliers)
                                .IdSelector(s => s.Id)
                                .LabelSelector(s => s.Name)
                                .SelectedId(targetSupplierId)
                                .Placeholder("Target Supplier (unchanged)")
                                .SearchPlaceholder("Filter suppliers…")
                                .AllowClear()
                                .OnSelectedId(id => setTargetSupplierId(id))
                                .GridRow(compact ? 1 : 0)
                                .GridColumn(compact ? 0 : 1)
                        ).ColumnSpacing(8).RowSpacing(6),
                        HScrollView(
                            HStack(8,
                                new ShinyButton()
                                    .Text("Apply Category/Supplier")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Filled)
                                    .IsEnabled(bulkSelected.Count > 0 && (targetCategoryId.HasValue || targetSupplierId.HasValue) && !saving)
                                    .HeightRequest(36)
                                    .OnClicked(RunBulkUpdateAsync),
                                new ShinyButton()
                                    .Text("Pause Receiving")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .IsEnabled(bulkSelected.Count > 0 && !saving)
                                    .HeightRequest(36)
                                    .OnClicked(() => _ = RunBulkArchiveAsync("pause", "Pause Receiving")),
                                new ShinyButton()
                                    .Text("Resume")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .IsEnabled(bulkSelected.Count > 0 && !saving)
                                    .HeightRequest(36)
                                    .OnClicked(() => _ = RunBulkArchiveAsync("resume", "Resume Receiving")),
                                new ShinyButton()
                                    .Text("Archive")
                                    .Type(ButtonType.Critical)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .IsEnabled(bulkSelected.Count > 0 && !saving)
                                    .HeightRequest(36)
                                    .OnClicked(() => _ = RunBulkArchiveAsync("archive", "Archive")),
                                new ShinyButton()
                                    .Text("Restore")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .IsEnabled(bulkSelected.Count > 0 && !saving)
                                    .HeightRequest(36)
                                    .OnClicked(() => _ = RunBulkArchiveAsync("restore", "Restore"))
                            )
                        )
                    ),
                    padding: 12).GridRow(1),

                new ShinyDataGrid<ItemRow>()
                    .ItemsSource(bulkItems)
                    .Columns($"manage:bulk:{bulkArchiveFilter ?? "active"}:{currency}:{BrandTheme.IsDark}", Cols)
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Menu)
                    .SelectionMode(DataGridSelectionMode.Multiple)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(compact)
                    .IsLoading(loading)
                    .EmptyText("No products found")
                    .OnSelectionChanged(items => setBulkSelected(items))
                    .GridRow(2),

                bulkTotalPages > 1
                    ? Grid("Auto", "Auto,*,Auto",
                        new ShinyButton().Text("← Prev").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(32).IsEnabled(bulkPage > 1 && !loading).OnClicked(() => setBulkPage(bulkPage - 1)).GridColumn(0),
                        Label($"Page {bulkPage} of {bulkTotalPages}").TextColor(BrandTheme.TextMuted).FontSize(11).HorizontalTextAlignment(TextAlignment.Center).VCenter().GridColumn(1),
                        new ShinyButton().Text("Next →").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(32).IsEnabled(bulkPage < bulkTotalPages && !loading).OnClicked(() => setBulkPage(bulkPage + 1)).GridColumn(2)
                    ).GridRow(3)
                    : BoxView().HeightRequest(0).GridRow(3)
            ).RowSpacing(10);
        }

        VisualNode RenderImport()
        {
            IReadOnlyList<DataGridColumn> Cols() =>
            [
                new() { Title = "File", PropertyName = nameof(ImportStatus.FileName), Width = new GridLength(1.4, GridUnitType.Star), ValueGetter = x => ((ImportStatus)x).FileName },
                new()
                {
                    Title = "Status",
                    PropertyName = nameof(ImportStatus.Status),
                    Width = new GridLength(1.0, GridUnitType.Star),
                    ValueGetter = x => ((ImportStatus)x).Status,
                    CellStyle = x => x is ImportStatus s
                        ? new DataGridCellStyle
                        {
                            TextColor = s.Status switch
                            {
                                "Completed" or "Succeeded" => BrandTheme.Success,
                                "Failed" => BrandTheme.Danger,
                                "Queued" or "Processing" => BrandTheme.Warning,
                                _ => BrandTheme.TextSecondary
                            },
                            FontAttributes = FontAttributes.Bold
                        }
                        : null
                },
                new() { Title = "Message", PropertyName = nameof(ImportStatus.Message), Width = new GridLength(2.0, GridUnitType.Star), NullText = "—", ValueGetter = x => ((ImportStatus)x).Message },
                new()
                {
                    Title = "Created",
                    PropertyName = nameof(ImportStatus.CreatedAt),
                    Width = new GridLength(1.1, GridUnitType.Star),
                    ValueGetter = x => ((ImportStatus)x).CreatedAt,
                    TextFormatter = v => v is DateTimeOffset dt ? dt.ToLocalTime().ToString("MMM d, HH:mm") : "—"
                }
            ];

            var importKindIndex = Math.Max(0, Array.IndexOf(ImportKinds, importKind));

            return Grid("Auto,*", "*",
                UiHelpers.Card(
                    VStack(8,
                        Grid("Auto", "*,Auto",
                            HScrollView(
                                new ButtonGroup(
                                [
                                    new ShinyButton().Text("Products").HeightRequest(34),
                                    new ShinyButton().Text("Suppliers").HeightRequest(34),
                                    new ShinyButton().Text("Stock Adjustment").HeightRequest(34)
                                ])
                                .SelectionMode(ButtonGroupSelectionMode.Single)
                                .SelectedIndex(importKindIndex)
                                .OnSelectionChanged((_, e) =>
                                {
                                    if (e.SelectedIndex >= 0 && e.SelectedIndex < ImportKinds.Length)
                                    {
                                        setImportKind(ImportKinds[e.SelectedIndex]);
                                    }
                                })
                            ).GridColumn(0),
                            new ShinyButton()
                                .Text("Refresh Status")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Outlined)
                                .IsBusy(loading)
                                .HeightRequest(34)
                                .OnClicked(LoadActiveTabAsync)
                                .GridColumn(1)
                        ),

                        importKind == "stock-adjustment" && locations.Count > 0
                            ? VStack(6,
                                HScrollView(
                                    HStack(6,
                                        [
                                            Label("Location:").TextColor(BrandTheme.TextSecondary).FontSize(11).VCenter(),
                                            ..locations.Select(l => UiHelpers.Chip(l.Name, importLocationId == l.Id, () => setImportLocationId(l.Id)))
                                        ])
                                ),
                                new ShinyTextEntry()
                                    .Placeholder("Adjustment Date (YYYY-MM-DD)")
                                    .Text(importDateText)
                                    .OnTextChanged((_, e) => setImportDateText(e.NewTextValue ?? string.Empty))
                                    .WidthRequest(190)
                                    .HeightRequest(36)
                            )
                            : null,

                        HStack(8,
                            new ShinyButton()
                                .Text("Pick JSON File…")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Tonal)
                                .HeightRequest(34)
                                .OnClicked(async () =>
                                {
                                    try
                                    {
                                        var picked = await Microsoft.Maui.Storage.FilePicker.Default.PickAsync(new Microsoft.Maui.Storage.PickOptions
                                        {
                                            PickerTitle = $"Select {importKind} JSON file"
                                        });
                                        if (picked is null) return;
                                        await using var stream = await picked.OpenReadAsync();
                                        using var reader = new StreamReader(stream);
                                        var text = await reader.ReadToEndAsync();
                                        setImportFileName(picked.FileName);
                                        setImportJson(text);
                                    }
                                    catch (Exception ex)
                                    {
                                        setError($"Could not read file: {ex.Message}");
                                    }
                                }),
                            Label("or paste JSON below")
                                .TextColor(BrandTheme.TextMuted)
                                .FontSize(11)
                                .VCenter()
                        ),

                        Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "1*,1.5*",
                            new ShinyTextEntry().Placeholder("File name (e.g. products.json)").Text(importFileName).OnTextChanged((_, e) => setImportFileName(e.NewTextValue ?? string.Empty)).HeightRequest(38).GridRow(0).GridColumn(0),
                            new ShinyTextEntry().Placeholder("Notes (optional)").Text(importNotes).OnTextChanged((_, e) => setImportNotes(e.NewTextValue ?? string.Empty)).HeightRequest(38).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1)
                        ).ColumnSpacing(8).RowSpacing(6),

                        new ShinyTextEntry()
                            .Placeholder($"Paste {importKind} JSON array here…")
                            .Text(importJson)
                            .OnTextChanged((_, e) => setImportJson(e.NewTextValue ?? string.Empty))
                            .HeightRequest(96),

                        HStack(8,
                            new ShinyButton()
                                .Text(saving ? "Enqueuing…" : "Enqueue Import")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(saving)
                                .HeightRequest(38)
                                .OnClicked(EnqueueImportAsync),
                            new ShinyButton()
                                .Text("Clear")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Text)
                                .HeightRequest(38)
                                .OnClicked(() => setImportJson(string.Empty))
                        )
                    ),
                    padding: 12).GridRow(0),

                new ShinyDataGrid<ImportStatus>()
                    .ItemsSource(importHistory)
                    .Columns($"manage:imports:{importKind}:{BrandTheme.IsDark}", Cols)
                    .SortMode(DataGridSortMode.Single)
                    .SelectionMode(DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(compact)
                    .IsLoading(loading)
                    .EmptyText($"No {importKind} import jobs yet")
                    .GridRow(1)
            ).RowSpacing(10);
        }

        var canManageUsers = _session.CurrentSession?.HasPermission("ManageUsers") == true;
        var visibleSubTabs = SubTabs
            .Where(t => t.Key != "import" || canManageUsers)
            .ToArray();
        var effectiveSubTab = visibleSubTabs.Any(t => t.Key == subTab) ? subTab : visibleSubTabs[0].Key;
        var selectedTabIndex = Math.Max(0, Array.FindIndex(visibleSubTabs, t => t.Key == effectiveSubTab));

        VisualNode body = effectiveSubTab switch
        {
            "attributes" => RenderAttributes().WithKey("manage:attributes"),
            "locations" => RenderLocations().WithKey("manage:locations"),
            "bulk" => RenderBulk().WithKey("manage:bulk"),
            "import" => RenderImport().WithKey("manage:import"),
            _ => RenderCategories().WithKey("manage:categories")
        };

        return Grid("Auto,Auto,*", "*",
            HScrollView(
                new ButtonGroup(
                    visibleSubTabs.Select(t => new ShinyButton().Text(t.Label).HeightRequest(34)).ToArray()
                )
                .SelectionMode(ButtonGroupSelectionMode.Single)
                .SelectedIndex(selectedTabIndex)
                .OnSelectionChanged((_, e) =>
                {
                    if (e.SelectedIndex >= 0 && e.SelectedIndex < visibleSubTabs.Length)
                    {
                        var next = visibleSubTabs[e.SelectedIndex].Key;
                        if (next != subTab) setSubTab(next);
                    }
                })
            ).GridRow(0),

            (error is not null ? (VisualNode)UiHelpers.ErrorBanner(error) : BoxView().HeightRequest(0))
                .GridRow(1),

            body.GridRow(2)
        )
        .RowSpacing(10)
        .Padding(pad);
    }
}
