using System.Globalization;
using MauiReactor;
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

public sealed class StockManageViewState
{
    public string SubTab { get; set; } = "categories";
    public bool Loading { get; set; }
    public bool Saving { get; set; }
    public string? Error { get; set; }

    // Categories
    public IReadOnlyList<ProductCategoryRow> Categories { get; set; } = [];
    public int? EditCatId { get; set; }
    public string CatName { get; set; } = string.Empty;
    public string CatDesc { get; set; } = string.Empty;

    // Attributes
    public IReadOnlyList<ProductAttributeDefinitionOption> Attributes { get; set; } = [];
    public int EditAttrId { get; set; }
    public string AttrKey { get; set; } = string.Empty;
    public string AttrDisplay { get; set; } = string.Empty;
    public string AttrKind { get; set; } = "Text";
    public bool AttrAllowFraction { get; set; }
    public bool AttrNonNegative { get; set; }
    public bool AttrShowItems { get; set; } = true;
    public bool AttrShowSales { get; set; }
    public bool AttrShowReceiving { get; set; }
    public bool AttrShowAdjust { get; set; }
    public string AttrOptionsText { get; set; } = string.Empty;

    // Locations
    public IReadOnlyList<LocationRow> Locations { get; set; } = [];
    public string NewLocName { get; set; } = string.Empty;
    public bool NewLocCanSell { get; set; } = true;
    public LocationRow? SelectedLoc { get; set; }

    // Bulk Edit & Archive
    public IReadOnlyList<ItemRow> BulkItems { get; set; } = [];
    public int BulkPage { get; set; } = 1;
    public int BulkTotalPages { get; set; } = 1;
    public string ImportDateText { get; set; } = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public string BulkSearch { get; set; } = string.Empty;
    public string? BulkArchiveFilter { get; set; }
    public IReadOnlyList<ItemRow> BulkSelected { get; set; } = [];
    public IReadOnlyList<SupplierOption> BulkSuppliers { get; set; } = [];
    public int? TargetCategoryId { get; set; }
    public int? TargetSupplierId { get; set; }

    // JSON Import
    public string ImportKind { get; set; } = "products";
    public string ImportFileName { get; set; } = "import.json";
    public string ImportJson { get; set; } = string.Empty;
    public string ImportNotes { get; set; } = string.Empty;
    public int? ImportLocationId { get; set; }
    public IReadOnlyList<ImportStatus> ImportHistory { get; set; } = [];
}

public sealed partial class StockManageView : Component<StockManageViewState>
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
    private readonly Ref<CancellationTokenSource?> _loadCts = new(null);
    private bool _mounted;

    public StockManageView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    private string Currency => _session.CurrentSession?.CurrencyCode ?? _brand.Currency;
    private bool Compact => _tier == LayoutTier.Phone;

    protected override void OnMounted()
    {
        base.OnMounted();
        _mounted = true;
        _ = LoadActiveTabAsync();
    }

    protected override void OnWillUnmount()
    {
        _mounted = false;
        RequestCancellation.CancelSlot(_loadCts);
        base.OnWillUnmount();
    }

    private async Task LoadActiveTabAsync()
    {
        var cts = RequestCancellation.Replace(_loadCts, out var ct);
        var activeSubTab = State.SubTab;
        var activeImportKind = State.ImportKind;
        var activeBulkSearch = State.BulkSearch;
        var activeBulkPage = State.BulkPage;
        var activeBulkArchiveFilter = State.BulkArchiveFilter;
        var existingCategories = State.Categories;
        var existingLocations = State.Locations;
        var existingBulkSuppliers = State.BulkSuppliers;
        var existingSelectedLoc = State.SelectedLoc;
        var existingImportLocationId = State.ImportLocationId;

        SetState(s =>
        {
            s.Loading = true;
            s.Error = null;
        });

        var res = await ResultTaskExtensions.TryAsync(async () =>
        {
            switch (activeSubTab)
            {
                case "categories":
                {
                    var rows = await _catalogClient.GetCategoryRowsAsync(CancellationToken.None);
                    if (_mounted && !ct.IsCancellationRequested)
                    {
                        SetState(s => s.Categories = rows);
                    }
                    break;
                }
                case "attributes":
                {
                    var rows = await _attrClient.ReadAsync(CancellationToken.None);
                    if (_mounted && !ct.IsCancellationRequested)
                    {
                        SetState(s => s.Attributes = rows);
                    }
                    break;
                }
                case "locations":
                {
                    var rows = await _catalogClient.GetLocationRowsAsync(CancellationToken.None);
                    if (_mounted && !ct.IsCancellationRequested)
                    {
                        SetState(s =>
                        {
                            s.Locations = rows;
                            if (existingSelectedLoc is not null)
                            {
                                s.SelectedLoc = rows.FirstOrDefault(r => r.Id == existingSelectedLoc.Id);
                            }
                        });
                    }
                    break;
                }
                case "bulk":
                {
                    var pageTask = _catalogClient.GetItemsAsync(
                        search: string.IsNullOrWhiteSpace(activeBulkSearch) ? null : activeBulkSearch.Trim(),
                        page: activeBulkPage,
                        pageSize: 100,
                        archive: activeBulkArchiveFilter,
                        ct: CancellationToken.None);
                    var catsTask = existingCategories.Count == 0
                        ? _catalogClient.GetCategoryRowsAsync(CancellationToken.None)
                        : Task.FromResult(existingCategories);
                    Task<ReceivingOptions?> optsTask = existingBulkSuppliers.Count == 0
                        ? FetchOptsAsync(_receivingClient)
                        : Task.FromResult<ReceivingOptions?>(null);

                    static async Task<ReceivingOptions?> FetchOptsAsync(IReceivingClient client) => await client.OptionsAsync();

                    await Task.WhenAll(pageTask, catsTask, optsTask);
                    if (!_mounted || ct.IsCancellationRequested) return;
                    var page = await pageTask;
                    var cats = await catsTask;
                    var opts = await optsTask;
                    SetState(s =>
                    {
                        s.BulkItems = page.Items;
                        s.BulkTotalPages = Math.Max(1, (int)Math.Ceiling(page.TotalCount / (double)Math.Max(1, page.PageSize)));
                        s.BulkSelected = [];
                        if (cats.Count > 0) s.Categories = cats;
                        if (opts is not null) s.BulkSuppliers = opts.Suppliers;
                    });
                    break;
                }
                case "import":
                {
                    var historyTask = _importClient.ReadAsync(activeImportKind, CancellationToken.None);
                    var locTask = existingLocations.Count == 0
                        ? _catalogClient.GetLocationRowsAsync(CancellationToken.None)
                        : Task.FromResult(existingLocations);
                    await Task.WhenAll(historyTask, locTask);
                    if (!_mounted || ct.IsCancellationRequested) return;
                    var history = await historyTask;
                    var locs = await locTask;
                    SetState(s =>
                    {
                        s.ImportHistory = history;
                        if (locs.Count > 0)
                        {
                            s.Locations = locs;
                            if (!existingImportLocationId.HasValue && !s.ImportLocationId.HasValue)
                            {
                                s.ImportLocationId = locs[0].Id;
                            }
                        }
                    });
                    break;
                }
            }
        }, ct);

        if (_mounted && !ct.IsCancellationRequested)
        {
            SetState(s =>
            {
                if (res.IsFailure && !res.IsCanceled())
                {
                    s.Error = res.UserMessage($"Unable to load {activeSubTab}.");
                }
                s.Loading = false;
            });
        }
        RequestCancellation.ReleaseOwned(_loadCts, cts);
    }

    // Category actions
    private void ClearCategoryForm() =>
        SetState(s =>
        {
            s.EditCatId = null;
            s.CatName = string.Empty;
            s.CatDesc = string.Empty;
        });

    private async Task SaveCategoryAsync()
    {
        if (State.Saving) return;
        var name = State.CatName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            SetState(s => s.Error = "Enter a category name.");
            return;
        }
        var editCatId = State.EditCatId;
        var catDesc = State.CatDesc;
        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });
        var res = await _catalogClient.SaveCategoryAsync(new CategoryInput
        {
            Id = editCatId,
            Name = name,
            Description = string.IsNullOrWhiteSpace(catDesc) ? null : catDesc.Trim()
        }).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.Saving = false;
                if (!res.IsCanceled()) s.Error = res.UserMessage();
            });
            return;
        }
        SetState(s => s.Saving = false);
        _essentials.HapticClick();
        if (_toaster is not null) await _toaster.SuccessAsync(editCatId.HasValue ? $"Updated '{name}'" : $"Created '{name}'");
        ClearCategoryForm();
        await LoadActiveTabAsync();
    }

    // Attribute actions
    private void ClearAttrForm() =>
        SetState(s =>
        {
            s.EditAttrId = 0;
            s.AttrKey = string.Empty;
            s.AttrDisplay = string.Empty;
            s.AttrKind = "Text";
            s.AttrAllowFraction = false;
            s.AttrNonNegative = false;
            s.AttrShowItems = true;
            s.AttrShowSales = false;
            s.AttrShowReceiving = false;
            s.AttrShowAdjust = false;
            s.AttrOptionsText = string.Empty;
        });

    private void LoadAttrIntoForm(ProductAttributeDefinitionOption opt) =>
        SetState(s =>
        {
            s.EditAttrId = opt.Id;
            s.AttrKey = opt.Key;
            s.AttrDisplay = opt.DisplayName;
            s.AttrKind = opt.Kind;
            s.AttrAllowFraction = opt.AllowFraction;
            s.AttrNonNegative = opt.NonNegative;
            s.AttrShowItems = opt.ShowInItems;
            s.AttrShowSales = opt.ShowInSales;
            s.AttrShowReceiving = opt.ShowInReceiving;
            s.AttrShowAdjust = opt.ShowInStockAdjustment;
            s.AttrOptionsText = string.Join(", ", opt.Options.Select(o =>
                string.Equals(o.Value, o.DisplayName, StringComparison.Ordinal) ? o.DisplayName : $"{o.Value}:{o.DisplayName}"));
        });

    private async Task SaveAttributeAsync()
    {
        if (State.Saving) return;
        var key = State.AttrKey.Trim();
        var display = State.AttrDisplay.Trim();
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(display))
        {
            SetState(s => s.Error = "Enter both an attribute key and display name.");
            return;
        }
        var editAttrId = State.EditAttrId;
        var attrKind = State.AttrKind;
        var options = attrKind == "Select"
            ? State.AttrOptionsText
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
        var allowFraction = State.AttrAllowFraction;
        var nonNegative = State.AttrNonNegative;
        var showItems = State.AttrShowItems;
        var showSales = State.AttrShowSales;
        var showReceiving = State.AttrShowReceiving;
        var showAdjust = State.AttrShowAdjust;

        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });
        var res = await _attrClient.SaveAsync(new ProductAttributeDefinitionInput
        {
            Id = editAttrId,
            Key = key,
            DisplayName = display,
            Kind = attrKind,
            AllowFraction = allowFraction,
            NonNegative = nonNegative,
            ShowInItems = showItems,
            ShowInSales = showSales,
            ShowInReceiving = showReceiving,
            ShowInStockAdjustment = showAdjust,
            Options = options
        }).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.Saving = false;
                if (!res.IsCanceled()) s.Error = res.UserMessage();
            });
            return;
        }
        SetState(s => s.Saving = false);
        _essentials.HapticClick();
        if (_toaster is not null) await _toaster.SuccessAsync(editAttrId > 0 ? $"Updated '{display}'" : $"Created '{display}'");
        ClearAttrForm();
        await LoadActiveTabAsync();
    }

    // Location actions
    private async Task AddLocationAsync()
    {
        if (State.Saving) return;
        var name = State.NewLocName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            SetState(s => s.Error = "Enter a location name.");
            return;
        }
        var canSell = State.NewLocCanSell;
        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });
        var res = await _receivingClient.AddLocationAsync(new LocationInput(name, canSell)).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.Saving = false;
                if (!res.IsCanceled()) s.Error = res.UserMessage();
            });
            return;
        }
        SetState(s =>
        {
            s.Saving = false;
            s.NewLocName = string.Empty;
            s.NewLocCanSell = true;
        });
        _essentials.HapticClick();
        if (_toaster is not null) await _toaster.SuccessAsync($"Added location '{name}'");
        await LoadActiveTabAsync();
    }

    private async Task ToggleLocationSellingAsync(LocationRow loc)
    {
        if (State.Saving) return;
        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });
        var res = await _catalogClient.SetLocationSellingAsync(loc.Id, !loc.CanSell).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.Saving = false;
                if (!res.IsCanceled()) s.Error = res.UserMessage();
            });
            return;
        }
        SetState(s => s.Saving = false);
        _essentials.HapticClick();
        if (_toaster is not null) await _toaster.SuccessAsync($"{loc.Name}: selling {(!loc.CanSell ? "enabled" : "disabled")}");
        await LoadActiveTabAsync();
    }

    // Bulk actions
    private async Task RunBulkUpdateAsync()
    {
        if (State.Saving || State.BulkSelected.Count == 0) return;
        var targetCategoryId = State.TargetCategoryId;
        var targetSupplierId = State.TargetSupplierId;
        var bulkSelected = State.BulkSelected;
        if (!targetCategoryId.HasValue && !targetSupplierId.HasValue)
        {
            SetState(s => s.Error = "Pick a target category and/or supplier to update.");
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
        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });
        var res = await _catalogClient.BulkUpdateProductsAsync(new BulkEditInput
        {
            ProductIds = bulkSelected.Select(i => i.Id).ToList(),
            TargetCategoryId = targetCategoryId,
            TargetSupplierId = targetSupplierId
        }).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.Saving = false;
                if (!res.IsCanceled()) s.Error = res.UserMessage();
            });
            return;
        }
        var updated = res.TryGetOk(out var u) ? u : 0;
        SetState(s =>
        {
            s.Saving = false;
            s.TargetCategoryId = null;
            s.TargetSupplierId = null;
        });
        _essentials.HapticLongPress();
        if (_toaster is not null) await _toaster.SuccessAsync($"Updated {updated} product(s)");
        await LoadActiveTabAsync();
    }

    private async Task RunBulkArchiveAsync(string action, string label)
    {
        if (State.Saving || State.BulkSelected.Count == 0) return;
        var bulkSelected = State.BulkSelected;
        if (_dialogs is not null)
        {
            var ok = await _dialogs.Confirm(
                $"Bulk {label}",
                $"{label} {bulkSelected.Count} selected product(s)?",
                label,
                "Cancel");
            if (!ok) return;
        }
        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });
        var res = await _catalogClient.BulkArchiveProductsAsync(bulkSelected.Select(i => i.Id).ToArray(), action).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.Saving = false;
                if (!res.IsCanceled()) s.Error = res.UserMessage();
            });
            return;
        }
        var count = res.TryGetOk(out var c) ? c : 0;
        SetState(s => s.Saving = false);
        _essentials.HapticLongPress();
        if (_toaster is not null) await _toaster.SuccessAsync($"{label}: {count} product(s) updated");
        await LoadActiveTabAsync();
    }

    // Import actions
    private async Task EnqueueImportAsync()
    {
        if (State.Saving) return;
        var json = State.ImportJson.Trim();
        var importKind = State.ImportKind;
        var importFileName = State.ImportFileName;
        var importLocationId = State.ImportLocationId;
        var importDateText = State.ImportDateText;
        var importNotes = State.ImportNotes;
        if (string.IsNullOrWhiteSpace(json))
        {
            SetState(s => s.Error = "Paste JSON content before enqueuing.");
            return;
        }
        if (importKind == "stock-adjustment" && !importLocationId.HasValue)
        {
            SetState(s => s.Error = "Select a location for stock adjustment imports.");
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
        SetState(s =>
        {
            s.Saving = true;
            s.Error = null;
        });
        DateOnly? impDate = null;
        if (importKind == "stock-adjustment")
        {
            impDate = DateOnly.TryParseExact(importDateText.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedD)
                ? parsedD
                : DateOnly.FromDateTime(DateTime.Today);
        }
        var res = await _importClient.EnqueueAsync(importKind, new ImportInput(
            RequestId: Guid.NewGuid(),
            FileName: string.IsNullOrWhiteSpace(importFileName) ? $"{importKind}.json" : importFileName.Trim(),
            Json: json,
            LocationId: importKind == "stock-adjustment" ? importLocationId : null,
            Date: impDate,
            Notes: importNotes.Trim())).ToResultAsync();
        if (!_mounted) return;
        if (res.IsFailure)
        {
            SetState(s =>
            {
                s.Saving = false;
                if (!res.IsCanceled()) s.Error = res.UserMessage();
            });
            return;
        }
        SetState(s =>
        {
            s.Saving = false;
            s.ImportJson = string.Empty;
            s.ImportNotes = string.Empty;
        });
        _essentials.HapticClick();
        if (_toaster is not null && res.TryGetOk(out var status) && status is not null)
        {
            await _toaster.SuccessAsync($"Import queued · {status.Status}");
        }
        await LoadActiveTabAsync();
    }

    private VisualNode RenderCategories()
    {
        var compact = Compact;
        var editCatId = State.EditCatId;
        var saving = State.Saving;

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
                        new ShinyTextEntry().Placeholder("Category name *").Text(State.CatName).OnTextChanged((_, e) => SetState(s => s.CatName = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                        new ShinyTextEntry().Placeholder("Description (optional)").Text(State.CatDesc).OnTextChanged((_, e) => SetState(s => s.CatDesc = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1),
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
                .ItemsSource(State.Categories)
                .Columns($"manage:cats:{compact}:{BrandTheme.IsDark}", Cols)
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Menu)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(compact)
                .IsLoading(State.Loading)
                .EmptyText("No categories yet")
                .OnItemSelected(row =>
                {
                    if (row is not null)
                    {
                        SetState(s =>
                        {
                            s.EditCatId = row.Id;
                            s.CatName = row.Name;
                            s.CatDesc = row.Description ?? string.Empty;
                        });
                    }
                })
                .GridRow(1)
        ).RowSpacing(10);
    }

    private VisualNode RenderAttributes()
    {
        var compact = Compact;
        var editAttrId = State.EditAttrId;
        var attrKind = State.AttrKind;
        var saving = State.Saving;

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
                        new ShinyTextEntry().Placeholder("Key (e.g. color) *").Text(State.AttrKey).OnTextChanged((_, e) => SetState(s => s.AttrKey = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                        new ShinyTextEntry().Placeholder("Display Name (e.g. Color) *").Text(State.AttrDisplay).OnTextChanged((_, e) => SetState(s => s.AttrDisplay = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1)
                    ).ColumnSpacing(8).RowSpacing(6),
                    HScrollView(
                        HStack(6,
                            [
                                ..AttrKinds.Select(k => UiHelpers.Chip(k, attrKind == k, () => SetState(s => s.AttrKind = k))),
                                UiHelpers.Chip("Items", State.AttrShowItems, () => SetState(s => s.AttrShowItems = !s.AttrShowItems)),
                                UiHelpers.Chip("Sales", State.AttrShowSales, () => SetState(s => s.AttrShowSales = !s.AttrShowSales)),
                                UiHelpers.Chip("Receiving", State.AttrShowReceiving, () => SetState(s => s.AttrShowReceiving = !s.AttrShowReceiving)),
                                UiHelpers.Chip("Adjust", State.AttrShowAdjust, () => SetState(s => s.AttrShowAdjust = !s.AttrShowAdjust)),
                                ..(attrKind == "Number"
                                    ? new[]
                                    {
                                        UiHelpers.Chip("Fraction", State.AttrAllowFraction, () => SetState(s => s.AttrAllowFraction = !s.AttrAllowFraction)),
                                        UiHelpers.Chip("Non-Negative", State.AttrNonNegative, () => SetState(s => s.AttrNonNegative = !s.AttrNonNegative))
                                    }
                                    : [])
                            ])
                    ),
                    attrKind == "Select"
                        ? new ShinyTextEntry()
                            .Placeholder("Options (comma-separated, e.g. Small, Medium, Large)")
                            .Text(State.AttrOptionsText)
                            .OnTextChanged((_, e) => SetState(s => s.AttrOptionsText = e.NewTextValue ?? string.Empty))
                            .HeightRequest(40)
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
                .ItemsSource(State.Attributes)
                .Columns($"manage:attrs:{compact}:{BrandTheme.IsDark}", Cols)
                .SortMode(DataGridSortMode.Single)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(compact)
                .IsLoading(State.Loading)
                .EmptyText("No attribute definitions yet")
                .OnItemSelected(row =>
                {
                    if (row is not null) LoadAttrIntoForm(row);
                })
                .GridRow(1)
        ).RowSpacing(10);
    }

    private VisualNode RenderLocations()
    {
        var compact = Compact;
        var saving = State.Saving;
        var selectedLoc = State.SelectedLoc;
        var newLocCanSell = State.NewLocCanSell;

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
                        new ShinyTextEntry().Placeholder("Location name (e.g. Main Store, Warehouse)").Text(State.NewLocName).OnTextChanged((_, e) => SetState(s => s.NewLocName = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                        HStack(6,
                            UiHelpers.Chip(newLocCanSell ? "Can Sell: Yes" : "Can Sell: No", newLocCanSell, () => SetState(s => s.NewLocCanSell = !s.NewLocCanSell)),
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
                .ItemsSource(State.Locations)
                .Columns($"manage:locs:{compact}:{BrandTheme.IsDark}", Cols)
                .SortMode(DataGridSortMode.Single)
                .SelectionMode(DataGridSelectionMode.Single)
                .Striped(true)
                .Bordered(true)
                .Dense(compact)
                .IsLoading(State.Loading)
                .EmptyText("No locations found")
                .OnItemSelected(row => SetState(s => s.SelectedLoc = row))
                .GridRow(1)
        ).RowSpacing(10);
    }

    private VisualNode RenderBulk()
    {
        var compact = Compact;
        var currency = Currency;
        var loading = State.Loading;
        var saving = State.Saving;
        var bulkArchiveFilter = State.BulkArchiveFilter;
        var bulkSelected = State.BulkSelected;
        var bulkPage = State.BulkPage;
        var bulkTotalPages = State.BulkTotalPages;
        var targetCategoryId = State.TargetCategoryId;
        var targetSupplierId = State.TargetSupplierId;

        void ChangeBulkArchiveFilter(string? next)
        {
            if (State.BulkArchiveFilter == next) return;
            SetState(s => s.BulkArchiveFilter = next);
            _ = LoadActiveTabAsync();
        }

        void ChangeBulkPage(int next)
        {
            if (State.BulkPage == next) return;
            SetState(s => s.BulkPage = next);
            if (State.SubTab == "bulk")
            {
                _ = LoadActiveTabAsync();
            }
        }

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
                    new ShinyTextEntry().Placeholder("Search products for bulk edit…").Text(State.BulkSearch).OnTextChanged((_, e) => SetState(s => s.BulkSearch = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridColumn(0),
                    new ShinyButton().Text("Load").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Tonal).HeightRequest(40).Margin(8, 0, 0, 0).OnClicked(LoadActiveTabAsync).GridColumn(1)
                ),
                HScrollView(
                    HStack(6,
                        UiHelpers.Chip("Active", bulkArchiveFilter is null, () => ChangeBulkArchiveFilter(null)),
                        UiHelpers.Chip("Paused", bulkArchiveFilter == "partial", () => ChangeBulkArchiveFilter("partial")),
                        UiHelpers.Chip("Archived", bulkArchiveFilter == "archived", () => ChangeBulkArchiveFilter("archived"))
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
                            .Items(State.Categories)
                            .IdSelector(c => c.Id)
                            .LabelSelector(c => c.Name)
                            .SubtitleSelector(c => $"{c.ProductCount} product(s)")
                            .SelectedId(targetCategoryId)
                            .Placeholder("Target Category (unchanged)")
                            .SearchPlaceholder("Filter categories…")
                            .AllowClear()
                            .OnSelectedId(id => SetState(s => s.TargetCategoryId = id))
                            .GridRow(0)
                            .GridColumn(0),
                        new SearchablePicker<SupplierOption>()
                            .Items(State.BulkSuppliers)
                            .IdSelector(s => s.Id)
                            .LabelSelector(s => s.Name)
                            .SelectedId(targetSupplierId)
                            .Placeholder("Target Supplier (unchanged)")
                            .SearchPlaceholder("Filter suppliers…")
                            .AllowClear()
                            .OnSelectedId(id => SetState(s => s.TargetSupplierId = id))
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
                .ItemsSource(State.BulkItems)
                .Columns($"manage:bulk:{bulkArchiveFilter ?? "active"}:{currency}:{BrandTheme.IsDark}", Cols)
                .SortMode(DataGridSortMode.Single)
                .FilterMode(DataGridFilterMode.Menu)
                .SelectionMode(DataGridSelectionMode.Multiple)
                .Striped(true)
                .Bordered(true)
                .Dense(compact)
                .IsLoading(loading)
                .EmptyText("No products found")
                .OnSelectionChanged(items => SetState(s => s.BulkSelected = items))
                .GridRow(2),

            bulkTotalPages > 1
                ? Grid("Auto", "Auto,*,Auto",
                    new ShinyButton().Text("← Prev").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(32).IsEnabled(bulkPage > 1 && !loading).OnClicked(() => ChangeBulkPage(bulkPage - 1)).GridColumn(0),
                    Label($"Page {bulkPage} of {bulkTotalPages}").TextColor(BrandTheme.TextMuted).FontSize(11).HorizontalTextAlignment(TextAlignment.Center).VCenter().GridColumn(1),
                    new ShinyButton().Text("Next →").Type(ButtonType.Secondary).Appearance(ButtonAppearance.Outlined).HeightRequest(32).IsEnabled(bulkPage < bulkTotalPages && !loading).OnClicked(() => ChangeBulkPage(bulkPage + 1)).GridColumn(2)
                ).GridRow(3)
                : BoxView().HeightRequest(0).GridRow(3)
        ).RowSpacing(10);
    }

    private VisualNode RenderImport()
    {
        var compact = Compact;
        var loading = State.Loading;
        var saving = State.Saving;
        var importKind = State.ImportKind;
        var locations = State.Locations;
        var importLocationId = State.ImportLocationId;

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
                                    var next = ImportKinds[e.SelectedIndex];
                                    if (next != State.ImportKind)
                                    {
                                        SetState(s => s.ImportKind = next);
                                        _ = LoadActiveTabAsync();
                                    }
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
                                        ..locations.Select(l => UiHelpers.Chip(l.Name, importLocationId == l.Id, () => SetState(s => s.ImportLocationId = l.Id)))
                                    ])
                            ),
                            new ShinyTextEntry()
                                .Placeholder("Adjustment Date (YYYY-MM-DD)")
                                .Text(State.ImportDateText)
                                .OnTextChanged((_, e) => SetState(s => s.ImportDateText = e.NewTextValue ?? string.Empty))
                                .WidthRequest(190)
                                .HeightRequest(40)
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
                                var res = await ResultTaskExtensions.TryAsync(async () =>
                                {
                                    var picked = await Microsoft.Maui.Storage.FilePicker.Default.PickAsync(new Microsoft.Maui.Storage.PickOptions
                                    {
                                        PickerTitle = $"Select {importKind} JSON file"
                                    });
                                    if (picked is null) return;
                                    await using var stream = await picked.OpenReadAsync();
                                    using var reader = new StreamReader(stream);
                                    var text = await reader.ReadToEndAsync();
                                    if (_mounted)
                                    {
                                        SetState(s =>
                                        {
                                            s.ImportFileName = picked.FileName;
                                            s.ImportJson = text;
                                        });
                                    }
                                });
                                if (_mounted && res.IsFailure && !res.IsCanceled())
                                {
                                    SetState(s => s.Error = $"Could not read file: {res.UserMessage()}");
                                }
                            }),
                        Label("or paste JSON below")
                            .TextColor(BrandTheme.TextMuted)
                            .FontSize(11)
                            .VCenter()
                    ),

                    Grid(compact ? "Auto,Auto" : "Auto", compact ? "*" : "1*,1.5*",
                        new ShinyTextEntry().Placeholder("File name (e.g. products.json)").Text(State.ImportFileName).OnTextChanged((_, e) => SetState(s => s.ImportFileName = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(0).GridColumn(0),
                        new ShinyTextEntry().Placeholder("Notes (optional)").Text(State.ImportNotes).OnTextChanged((_, e) => SetState(s => s.ImportNotes = e.NewTextValue ?? string.Empty)).HeightRequest(40).GridRow(compact ? 1 : 0).GridColumn(compact ? 0 : 1)
                    ).ColumnSpacing(8).RowSpacing(6),

                    new ShinyTextEntry()
                        .Placeholder($"Paste {importKind} JSON array here…")
                        .Text(State.ImportJson)
                        .OnTextChanged((_, e) => SetState(s => s.ImportJson = e.NewTextValue ?? string.Empty))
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
                            .OnClicked(() => SetState(s => s.ImportJson = string.Empty))
                    )
                ),
                padding: 12).GridRow(0),

            new ShinyDataGrid<ImportStatus>()
                .ItemsSource(State.ImportHistory)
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

    public override VisualNode Render()
    {
        var pad = new Thickness(Compact ? 14 : 20);
        var canManageUsers = _session.CurrentSession?.HasPermission("ManageUsers") == true;
        var visibleSubTabs = SubTabs
            .Where(t => t.Key != "import" || canManageUsers)
            .ToArray();
        var subTab = State.SubTab;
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
                        if (next != State.SubTab)
                        {
                            SetState(s => s.SubTab = next);
                            _ = LoadActiveTabAsync();
                        }
                    }
                })
            ).GridRow(0),

            (State.Error is not null ? (VisualNode)UiHelpers.ErrorBanner(State.Error) : BoxView().HeightRequest(0))
                .GridRow(1),

            body.GridRow(2)
        )
        .RowSpacing(10)
        .Padding(pad);
    }
}
