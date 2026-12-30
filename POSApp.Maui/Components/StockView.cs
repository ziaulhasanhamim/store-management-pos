using System.Globalization;
using System.Text;
using MauiReactor;
using MauiReactor.Shapes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Security;
using POSApp.Shared.Services;
using Shiny.Maui.Controls.Dialogs;
using Shiny.Maui.Controls.Toast;
using ButtonAppearance = Shiny.Maui.Controls.ButtonAppearance;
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

public sealed class StockView : HookComponent
{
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

    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var catalogClient = Component.Services.GetRequiredService<ICatalogClient>();
        var receivingClient = Component.Services.GetRequiredService<IReceivingClient>();
        var cache = Component.Services.GetRequiredService<AppDataCache>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var dialogs = Component.Services.GetService<IDialogService>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var splitInspector = _tier == LayoutTier.Desktop;

        var cachedCats = cache.Get<IReadOnlyList<Lookup>>("stock:categories") ?? [];
        var cachedPage = cache.Get<CatalogPageDto>("stock:page1");

        var (stockedOnly, setStockedOnly) = UseState(false);
        var (archiveFilter, setArchiveFilter) = UseState<string?>(null);
        var (categoryId, setCategoryId) = UseState<int?>(null);
        var (page, setPage) = UseState(1);

        var (categories, setCategories) = UseState<IReadOnlyList<Lookup>>(cachedCats);
        var (itemsPage, setItemsPage) = UseState<CatalogPageDto?>(cachedPage);
        var (loading, setLoading) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var (selectedDetail, setSelectedDetail) = UseState<ItemDetail?>(null);
        var (detailLoading, setDetailLoading) = UseState(false);

        var (showNewProduct, setShowNewProduct) = UseState(false);
        var (newName, setNewName) = UseState(string.Empty);
        var (newBarcode, setNewBarcode) = UseState(string.Empty);
        var (newUnit, setNewUnit) = UseState("piece");
        var (newPriceText, setNewPriceText) = UseState(string.Empty);
        var (newCostText, setNewCostText) = UseState(string.Empty);
        var (newCategoryId, setNewCategoryId) = UseState<int?>(null);
        var (newSupplierId, setNewSupplierId) = UseState<int?>(null);
        var (suppliers, setSuppliers) = UseState<IReadOnlyList<SupplierOption>>([]);
        var (savingProduct, setSavingProduct) = UseState(false);

        // Edit product inline form inside inspector
        var (editingProductId, setEditingProductId) = UseState<int?>(null);
        var (editName, setEditName) = UseState(string.Empty);
        var (editBarcode, setEditBarcode) = UseState(string.Empty);
        var (editUnit, setEditUnit) = UseState("piece");
        var (editPriceText, setEditPriceText) = UseState(string.Empty);
        var (editCostText, setEditCostText) = UseState(string.Empty);
        var (editReorderText, setEditReorderText) = UseState("0");
        var (editNonStocked, setEditNonStocked) = UseState(false);
        var (editFractional, setEditFractional) = UseState(false);
        var (editDescription, setEditDescription) = UseState(string.Empty);
        var (editCategoryId, setEditCategoryId) = UseState(0);
        var (editSupplierId, setEditSupplierId) = UseState(0);
        var (updatingProduct, setUpdatingProduct) = UseState(false);

        // Batch barcode labels mode
        var (batchLabelsMode, setBatchLabelsMode) = UseState(false);
        var (selectedForLabels, setSelectedForLabels) = UseState<IReadOnlyList<ItemRow>>([]);
        var (labelIdsText, setLabelIdsText) = UseState(string.Empty);
        var (generatedLabels, setGeneratedLabels) = UseState<IReadOnlyList<BarcodeLabel>>([]);
        var (loadingLabels, setLoadingLabels) = UseState(false);

        var queryRef = UseRef(string.Empty);
        var mountedRef = UseRef(true);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);
        var detailCtsRef = UseRef<CancellationTokenSource?>(null);
        var categoriesCtsRef = UseRef<CancellationTokenSource?>(null);

        const int pageSize = 20;

        var canViewCost = (itemsPage?.Items.Any(i => i.Cost.HasValue) == true)
            || (session.CurrentSession?.Roles.Contains(AppRoles.Admin, StringComparer.OrdinalIgnoreCase) == true);
        var canManageInventory = session.CurrentSession?.HasPermission("ManageInventory") == true;

        void SafeSet(Action update)
        {
            if (!mountedRef.Current) return;
            UiHelpers.OnMainThread(() =>
            {
                if (mountedRef.Current)
                {
                    update();
                }
            });
        }

        async Task LoadCategoriesAsync()
        {
            var cts = RequestCancellation.Replace(categoriesCtsRef, out var ct);
            try
            {
                var cats = await catalogClient.GetCategoriesAsync(CancellationToken.None);
                if (ct.IsCancellationRequested) return;
                cache.Set("stock:categories", cats);
                SafeSet(() => setCategories(cats));
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch { }
            finally
            {
                RequestCancellation.ReleaseOwned(categoriesCtsRef, cts);
            }
        }

        async Task LoadItemsAsync(string q, int targetPage, int? targetCatId, bool targetStockedOnly, string? targetArchive, CancellationToken ct)
        {
            SafeSet(() =>
            {
                setLoading(true);
                setError(null);
            });
            try
            {
                var trimmed = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
                var result = await catalogClient.GetItemsAsync(
                    search: trimmed,
                    page: targetPage,
                    pageSize: pageSize,
                    categoryId: targetCatId,
                    stockedOnly: targetStockedOnly,
                    archive: targetArchive,
                    ct: CancellationToken.None);
                if (ct.IsCancellationRequested) return;
                if (trimmed is null && targetPage == 1 && !targetCatId.HasValue && !targetStockedOnly && targetArchive is null)
                {
                    cache.Set("stock:page1", result);
                }
                SafeSet(() =>
                {
                    setPage(targetPage);
                    setItemsPage(result);
                });
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setError($"Unable to load catalog. {ex.Message}"));
                }
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setLoading(false));
                }
            }
        }

        async Task DebouncedLoadItemsAsync(string q, int targetPage, int? targetCatId, bool targetStockedOnly, string? targetArchive)
        {
            var cts = RequestCancellation.Replace(searchCtsRef, out var ct);
            try
            {
                if (!await RequestCancellation.DelayAsync(220, ct)) return;
                await LoadItemsAsync(q, targetPage, targetCatId, targetStockedOnly, targetArchive, ct);
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            finally
            {
                RequestCancellation.ReleaseOwned(searchCtsRef, cts);
            }
        }

        async Task LoadItemsNowAsync(string q, int targetPage, int? targetCatId, bool targetStockedOnly, string? targetArchive)
        {
            var cts = RequestCancellation.Replace(searchCtsRef, out var ct);
            try
            {
                await LoadItemsAsync(q, targetPage, targetCatId, targetStockedOnly, targetArchive, ct);
            }
            finally
            {
                RequestCancellation.ReleaseOwned(searchCtsRef, cts);
            }
        }

        void ApplyFilter(int targetPage, int? targetCatId, bool targetStockedOnly, string? targetArchive)
        {
            setCategoryId(targetCatId);
            setStockedOnly(targetStockedOnly);
            setArchiveFilter(targetArchive);
            setPage(targetPage);
            _ = LoadItemsNowAsync(queryRef.Current, targetPage, targetCatId, targetStockedOnly, targetArchive);
        }

        async Task LoadDetailAsync(int id)
        {
            var cts = RequestCancellation.Replace(detailCtsRef, out var ct);

            SafeSet(() =>
            {
                setDetailLoading(true);
                setError(null);
            });
            try
            {
                var detail = await catalogClient.GetItemAsync(id, CancellationToken.None);
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() =>
                    {
                        setSelectedDetail(detail);
                        setEditingProductId(null);
                    });
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setError($"Unable to load item details. {ex.Message}"));
                }
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setDetailLoading(false));
                }
                RequestCancellation.ReleaseOwned(detailCtsRef, cts);
            }
        }

        async Task LoadSuppliersForCreateAsync()
        {
            if (suppliers.Count > 0) return;
            try
            {
                var opts = await receivingClient.OptionsAsync();
                SafeSet(() =>
                {
                    setSuppliers(opts.Suppliers);
                    if (!newSupplierId.HasValue && opts.Suppliers.Count > 0)
                    {
                        setNewSupplierId(opts.Suppliers[0].Id);
                    }
                });
            }
            catch { }
        }

        async Task SaveNewProductAsync()
        {
            if (savingProduct) return;
            var name = newName.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                SafeSet(() => setError("Enter a product name."));
                return;
            }
            var catId = newCategoryId ?? categories.FirstOrDefault()?.Id ?? 0;
            var supId = newSupplierId ?? suppliers.FirstOrDefault()?.Id ?? 0;
            if (catId <= 0)
            {
                SafeSet(() => setError("Select a category for the new product."));
                return;
            }
            if (supId <= 0)
            {
                SafeSet(() => setError("Select a default supplier for the new product."));
                return;
            }

            var price = decimal.TryParse(newPriceText, NumberStyles.Any, CultureInfo.InvariantCulture, out var pv) && pv >= 0m ? pv : 0m;
            var cost = decimal.TryParse(newCostText, NumberStyles.Any, CultureInfo.InvariantCulture, out var cv) && cv >= 0m ? cv : 0m;
            var unit = string.IsNullOrWhiteSpace(newUnit) ? "piece" : newUnit.Trim();
            var barcode = string.IsNullOrWhiteSpace(newBarcode) ? null : newBarcode.Trim();

            SafeSet(() =>
            {
                setSavingProduct(true);
                setError(null);
            });
            try
            {
                var created = await receivingClient.SaveProductAsync(new ProductInput
                {
                    Name = name,
                    Barcode = barcode,
                    GenerateBarcodeWhenEmpty = barcode is null,
                    Unit = unit,
                    SellingPrice = price,
                    CostPrice = cost,
                    CategoryId = catId,
                    SupplierId = supId
                });
                essentials.HapticClick();
                SafeSet(() =>
                {
                    setShowNewProduct(false);
                    setNewName(string.Empty);
                    setNewBarcode(string.Empty);
                    setNewUnit("piece");
                    setNewPriceText(string.Empty);
                    setNewCostText(string.Empty);
                });
                ApplyFilter(1, categoryId, stockedOnly, archiveFilter);
                if (toaster is not null)
                {
                    await toaster.SuccessAsync($"Created product '{created.Name}'");
                }
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Unable to create product. {ex.Message}"));
            }
            finally
            {
                SafeSet(() => setSavingProduct(false));
            }
        }

        void StartEditProduct(ItemDetail detail)
        {
            var i = detail.Item;
            setEditingProductId(i.Id);
            setEditName(i.Name);
            setEditBarcode(i.Barcode ?? string.Empty);
            setEditUnit(i.Unit);
            setEditPriceText(i.Price.ToString("0.##", CultureInfo.InvariantCulture));
            setEditCostText((i.Cost ?? 0m).ToString("0.##", CultureInfo.InvariantCulture));
            setEditReorderText(i.ReorderLevel.ToString(CultureInfo.InvariantCulture));
            setEditNonStocked(i.IsNonStocked);
            setEditFractional(i.AllowFractionUnit);
            setEditDescription(detail.Description ?? string.Empty);
            setEditCategoryId(detail.CategoryId > 0 ? detail.CategoryId : (categories.FirstOrDefault()?.Id ?? 0));
            setEditSupplierId(i.SupplierId);
            _ = LoadSuppliersForCreateAsync();
        }

        async Task SaveEditProductAsync(ItemDetail detail)
        {
            if (updatingProduct) return;
            var name = editName.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                SafeSet(() => setError("Enter a product name."));
                return;
            }
            var supId = editSupplierId > 0 ? editSupplierId : (detail.Item.SupplierId > 0 ? detail.Item.SupplierId : (suppliers.FirstOrDefault()?.Id ?? 0));
            var catId = editCategoryId > 0 ? editCategoryId : (detail.CategoryId > 0 ? detail.CategoryId : (categories.FirstOrDefault()?.Id ?? 0));
            if (catId <= 0 || supId <= 0)
            {
                SafeSet(() => setError("Select both a valid category and supplier."));
                return;
            }
            var price = decimal.TryParse(editPriceText, NumberStyles.Any, CultureInfo.InvariantCulture, out var pv) && pv >= 0m ? pv : 0m;
            var cost = decimal.TryParse(editCostText, NumberStyles.Any, CultureInfo.InvariantCulture, out var cv) && cv >= 0m ? cv : 0m;
            var reorder = int.TryParse(editReorderText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rv) && rv >= 0 ? rv : 0;

            SafeSet(() => { setUpdatingProduct(true); setError(null); });
            try
            {
                var updated = await catalogClient.UpdateProductAsync(detail.Item.Id, new ProductInput
                {
                    Name = name,
                    Barcode = string.IsNullOrWhiteSpace(editBarcode) ? null : editBarcode.Trim(),
                    GenerateBarcodeWhenEmpty = string.IsNullOrWhiteSpace(editBarcode),
                    Unit = string.IsNullOrWhiteSpace(editUnit) ? "piece" : editUnit.Trim(),
                    SellingPrice = price,
                    CostPrice = cost,
                    ReorderLevel = reorder,
                    IsNonStocked = editNonStocked,
                    AllowFractionUnit = editFractional,
                    Description = string.IsNullOrWhiteSpace(editDescription) ? null : editDescription.Trim(),
                    CategoryId = catId,
                    SupplierId = supId
                });
                essentials.HapticClick();
                if (toaster is not null) await toaster.SuccessAsync($"Updated '{updated.Name}'");
                SafeSet(() => setEditingProductId(null));
                await LoadDetailAsync(detail.Item.Id);
                ApplyFilter(page, categoryId, stockedOnly, archiveFilter);
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Unable to update product. {ex.Message}"));
            }
            finally
            {
                SafeSet(() => setUpdatingProduct(false));
            }
        }

        async Task SetProductArchiveActionAsync(ItemRow item, string action, string label)
        {
            if (dialogs is not null)
            {
                var ok = await dialogs.Confirm(
                    $"{label} Product",
                    $"{label} \"{item.Name}\"?",
                    label,
                    "Cancel");
                if (!ok) return;
            }
            SafeSet(() => setError(null));
            try
            {
                await catalogClient.SetProductArchiveAsync(item.Id, action);
                essentials.HapticLongPress();
                if (toaster is not null) await toaster.SuccessAsync($"{label}: {item.Name}");
                await LoadDetailAsync(item.Id);
                ApplyFilter(page, categoryId, stockedOnly, archiveFilter);
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Unable to {label.ToLowerInvariant()} product. {ex.Message}"));
            }
        }

        async Task GenerateBatchLabelsAsync()
        {
            if (loadingLabels) return;
            var ids = new List<int>(selectedForLabels.Select(i => i.Id));
            if (!string.IsNullOrWhiteSpace(labelIdsText))
            {
                foreach (var token in labelIdsText.Split([',', ' ', '\n', '\r', ';'], StringSplitOptions.RemoveEmptyEntries))
                {
                    if (int.TryParse(token.Trim(), out var id) && id > 0) ids.Add(id);
                }
            }
            var distinct = ids.Distinct().Take(250).ToArray();
            if (distinct.Length == 0)
            {
                SafeSet(() => setError("Select one or more items in the table or enter product IDs."));
                return;
            }
            SafeSet(() => { setLoadingLabels(true); setError(null); });
            try
            {
                var labels = await catalogClient.GetLabelsAsync(distinct);
                essentials.HapticClick();
                SafeSet(() => setGeneratedLabels(labels));
                if (toaster is not null) await toaster.SuccessAsync($"Generated {labels.Count} label(s)");
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Unable to generate barcode labels. {ex.Message}"));
            }
            finally
            {
                SafeSet(() => setLoadingLabels(false));
            }
        }

        UseEffect(() =>
        {
            mountedRef.Current = true;
            _ = LoadCategoriesAsync();
            _ = LoadItemsNowAsync(queryRef.Current, 1, null, false, null);

            return () =>
            {
                mountedRef.Current = false;
                RequestCancellation.CancelSlot(searchCtsRef);
                RequestCancellation.CancelSlot(detailCtsRef);
                RequestCancellation.CancelSlot(categoriesCtsRef);
            };
        }, []);

        var totalPages = itemsPage is null ? 1 : Math.Max(1, (int)Math.Ceiling(itemsPage.TotalCount / (double)pageSize));

        IReadOnlyList<DataGridColumn> BuildColumns()
        {
            var cols = new List<DataGridColumn>
            {
                new()
                {
                    Title = "Product",
                    PropertyName = nameof(ItemRow.Name),
                    Width = new GridLength(2, GridUnitType.Star),
                    ValueGetter = x => ((ItemRow)x).Name
                }
            };

            if (_tier != LayoutTier.Phone)
            {
                cols.Add(new()
                {
                    Title = "Category",
                    PropertyName = nameof(ItemRow.Category),
                    Width = new GridLength(1.1, GridUnitType.Star),
                    NullText = "—",
                    ValueGetter = x => ((ItemRow)x).Category
                });
                cols.Add(new()
                {
                    Title = "Barcode",
                    PropertyName = nameof(ItemRow.Barcode),
                    Width = new GridLength(1.1, GridUnitType.Star),
                    NullText = "—",
                    ValueGetter = x => ((ItemRow)x).Barcode
                });
            }

            cols.Add(new()
            {
                Title = "Stock",
                PropertyName = nameof(ItemRow.Stock),
                Width = new GridLength(0.9, GridUnitType.Star),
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
                Width = new GridLength(1.0, GridUnitType.Star),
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
                    Width = new GridLength(0.9, GridUnitType.Star),
                    Alignment = DataGridCellAlignment.End,
                    NullText = "—",
                    ValueGetter = x => ((ItemRow)x).Cost,
                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                });
            }

            return cols;
        }

        VisualNode RenderInspectorBody()
        {
            if (selectedDetail is null)
            {
                return UiHelpers.EmptyState("Select a product", "Tap any SKU to inspect per-location stock and drawn barcode labels.");
            }

            var item = selectedDetail.Item;
            var codeValue = SanitizeBarcode(item.Barcode, item.Id);

            return UiHelpers.Card(
                VStack(14,
                    Grid("Auto", "*,Auto",
                        VStack(2,
                            Label(item.Name)
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(16)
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

                    !splitInspector
                        ? new ShinyButton()
                            .Text("← Back to Catalog")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(36)
                            .OnClicked(() => setSelectedDetail(null))
                        : null,

                    VStack(6,
                        UiHelpers.InfoRow("Selling Price", UiHelpers.Money(item.Price, currency), BrandTheme.PrimaryText),
                        item.Cost.HasValue ? UiHelpers.InfoRow("Cost Price", UiHelpers.Money(item.Cost.Value, currency)) : null,
                        UiHelpers.InfoRow("Barcode / SKU", codeValue),
                        UiHelpers.InfoRow("Unit", item.Unit),
                        UiHelpers.InfoRow("Reorder Level", item.ReorderLevel.ToString())
                    ),

                    !string.IsNullOrWhiteSpace(selectedDetail.Description)
                        ? Label(selectedDetail.Description)
                            .TextColor(BrandTheme.TextSecondary)
                            .FontSize(12)
                            .LineBreakMode(LineBreakMode.WordWrap)
                        : null,

                    // Drawn Barcode & QR Label Preview (always pure white for reliable laser/camera scanning)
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
                                        .FontAttributes(FontAttributes.Bold)
                                )
                                .VCenter()
                            )
                            .HCenter()
                        )
                        .Padding(20)
                    )
                    .BackgroundColor(BrandTheme.LabelPaperBg)
                    .Stroke(BrandTheme.ImageOutline)
                    .StrokeThickness(1)
                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.TileRadius)),

                    Grid("Auto", "*,*",
                        new ShinyButton()
                            .Text("Copy Barcode")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Tonal)
                            .HeightRequest(38)
                            .OnClicked(async () =>
                            {
                                var ok = await essentials.CopyTextAsync(codeValue);
                                if (toaster is not null)
                                {
                                    if (ok) await toaster.SuccessAsync($"Copied {codeValue}");
                                    else await toaster.DangerAsync("Unable to copy barcode");
                                }
                            })
                            .GridColumn(0),

                        new ShinyButton()
                            .Text("Share Item")
                            .Type(ButtonType.Primary)
                            .Appearance(ButtonAppearance.Outlined)
                            .HeightRequest(38)
                            .OnClicked(async () =>
                            {
                                var summary = $"{item.Name}\nBarcode/SKU: {codeValue}\nPrice: {UiHelpers.Money(item.Price, currency)}\nStock: {UiHelpers.StockLabel(item.Stock, item.Unit, item.IsNonStocked)}\nSupplier: {item.Supplier}";
                                var shared = await essentials.ShareTextAsync(item.Name, summary);
                                if (toaster is not null)
                                {
                                    await toaster.InfoAsync(shared ? "Item details shared" : "Item details copied to clipboard");
                                }
                            })
                            .GridColumn(1)
                    )
                    .ColumnSpacing(8),

                    // Per-location breakdown
                    canManageInventory
                        ? VStack(8,
                            HScrollView(
                                HStack(6,
                                    new ShinyButton()
                                        .Text(editingProductId == item.Id ? "Cancel Edit" : "Edit Product")
                                        .Type(ButtonType.Primary)
                                        .Appearance(editingProductId == item.Id ? ButtonAppearance.Outlined : ButtonAppearance.Tonal)
                                        .HeightRequest(34)
                                        .OnClicked(() =>
                                        {
                                            if (editingProductId == item.Id) setEditingProductId(null);
                                            else StartEditProduct(selectedDetail);
                                        }),
                                    !item.IsArchived && !item.ReceivingArchived
                                        ? new ShinyButton()
                                            .Text("Pause Receiving")
                                            .Type(ButtonType.Secondary)
                                            .Appearance(ButtonAppearance.Tonal)
                                            .HeightRequest(34)
                                            .OnClicked(() => _ = SetProductArchiveActionAsync(item, "pause", "Pause Receiving"))
                                        : null,
                                    !item.IsArchived && item.ReceivingArchived
                                        ? new ShinyButton()
                                            .Text("Resume Receiving")
                                            .Type(ButtonType.Secondary)
                                            .Appearance(ButtonAppearance.Outlined)
                                            .HeightRequest(34)
                                            .OnClicked(() => _ = SetProductArchiveActionAsync(item, "resume", "Resume Receiving"))
                                        : null,
                                    !item.IsArchived
                                        ? new ShinyButton()
                                            .Text("Archive")
                                            .Type(ButtonType.Critical)
                                            .Appearance(ButtonAppearance.Outlined)
                                            .HeightRequest(34)
                                            .OnClicked(() => _ = SetProductArchiveActionAsync(item, "archive", "Archive"))
                                        : new ShinyButton()
                                            .Text("Restore")
                                            .Type(ButtonType.Primary)
                                            .Appearance(ButtonAppearance.Filled)
                                            .HeightRequest(34)
                                            .OnClicked(() => _ = SetProductArchiveActionAsync(item, "restore", "Restore"))
                                )
                            ),
                            editingProductId == item.Id
                                ? Border(
                                    VStack(7,
                                        Label("Edit Product").TextColor(BrandTheme.TextPrimary).FontSize(13).FontAttributes(FontAttributes.Bold),
                                        new ShinyTextEntry().Placeholder("Name *").Text(editName).OnTextChanged((_, e) => setEditName(e.NewTextValue ?? string.Empty)).HeightRequest(36),
                                        Grid("Auto", "*,*",
                                            new ShinyTextEntry().Placeholder("Barcode").Text(editBarcode).OnTextChanged((_, e) => setEditBarcode(e.NewTextValue ?? string.Empty)).HeightRequest(36).GridColumn(0),
                                            new ShinyTextEntry().Placeholder("Unit").Text(editUnit).OnTextChanged((_, e) => setEditUnit(e.NewTextValue ?? string.Empty)).HeightRequest(36).GridColumn(1)
                                        ).ColumnSpacing(6),
                                        Grid("Auto", "*,*,*",
                                            new ShinyTextEntry().Placeholder("Price").Text(editPriceText).OnTextChanged((_, e) => setEditPriceText(e.NewTextValue ?? string.Empty)).HeightRequest(36).GridColumn(0),
                                            new ShinyTextEntry().Placeholder("Cost").Text(editCostText).OnTextChanged((_, e) => setEditCostText(e.NewTextValue ?? string.Empty)).HeightRequest(36).GridColumn(1),
                                            new ShinyTextEntry().Placeholder("Reorder").Text(editReorderText).OnTextChanged((_, e) => setEditReorderText(e.NewTextValue ?? string.Empty)).HeightRequest(36).GridColumn(2)
                                        ).ColumnSpacing(6),
                                        HStack(6,
                                            UiHelpers.Chip("Non-Stocked", editNonStocked, () => setEditNonStocked(!editNonStocked)),
                                            UiHelpers.Chip("Fractional", editFractional, () => setEditFractional(!editFractional))
                                        ),
                                        categories.Count > 0
                                            ? HScrollView(
                                                HStack(6,
                                                    categories.Take(10).Select(c =>
                                                        UiHelpers.Chip(c.Name, editCategoryId == c.Id, () => setEditCategoryId(c.Id)))
                                                )
                                            )
                                            : null,
                                        suppliers.Count > 0
                                            ? HScrollView(
                                                HStack(6,
                                                    suppliers.Take(10).Select(s =>
                                                        UiHelpers.Chip(s.Name, editSupplierId == s.Id, () => setEditSupplierId(s.Id)))
                                                )
                                            )
                                            : null,
                                        new ShinyTextEntry().Placeholder("Description").Text(editDescription).OnTextChanged((_, e) => setEditDescription(e.NewTextValue ?? string.Empty)).HeightRequest(36),
                                        new ShinyButton()
                                            .Text(updatingProduct ? "Saving…" : "Save Changes")
                                            .Type(ButtonType.Primary)
                                            .Appearance(ButtonAppearance.Filled)
                                            .IsBusy(updatingProduct)
                                            .HeightRequest(36)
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
                ),
                padding: 18);
        }

        VisualNode RenderInspector() =>
            new SkeletonView([RenderInspectorBody()])
                .IsBusy(detailLoading)
                .ItemCount(5)
                .BaseColor(BrandTheme.SurfaceSubtle)
                .MinimumHeightRequest(detailLoading ? 320 : 0);

        VisualNode RenderQuickCreateCard() =>
            UiHelpers.Card(
                VStack(8,
                    Grid("Auto", "*,Auto",
                        Label("Quick-Create Product")
                            .TextColor(BrandTheme.TextPrimary)
                            .FontSize(13)
                            .FontAttributes(FontAttributes.Bold)
                            .VCenter()
                            .GridColumn(0),
                        new ShinyButton()
                            .Text("Close")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Text)
                            .HeightRequest(28)
                            .OnClicked(() => setShowNewProduct(false))
                            .GridColumn(1)
                    ),
                    Grid("Auto", "1.5*,1*",
                        new ShinyTextEntry().Placeholder("Product Name *").Text(newName).OnTextChanged((_, e) => setNewName(e.NewTextValue ?? string.Empty)).HeightRequest(38).GridColumn(0),
                        new ShinyTextEntry().Placeholder("Barcode (auto if blank)").Text(newBarcode).OnTextChanged((_, e) => setNewBarcode(e.NewTextValue ?? string.Empty)).HeightRequest(38).GridColumn(1)
                    )
                    .ColumnSpacing(8),
                    Grid("Auto", "*,*,*",
                        new ShinyTextEntry().Placeholder("Unit (piece)").Text(newUnit).OnTextChanged((_, e) => setNewUnit(e.NewTextValue ?? string.Empty)).HeightRequest(38).GridColumn(0),
                        new ShinyTextEntry().Placeholder("Selling Price").Text(newPriceText).OnTextChanged((_, e) => setNewPriceText(e.NewTextValue ?? string.Empty)).HeightRequest(38).GridColumn(1),
                        new ShinyTextEntry().Placeholder("Cost Price").Text(newCostText).OnTextChanged((_, e) => setNewCostText(e.NewTextValue ?? string.Empty)).HeightRequest(38).GridColumn(2)
                    )
                    .ColumnSpacing(8),
                    categories.Count > 0
                        ? HScrollView(
                            HStack(6,
                                categories.Take(10).Select(cat =>
                                    UiHelpers.Chip(cat.Name, (newCategoryId ?? categories.FirstOrDefault()?.Id) == cat.Id, () => setNewCategoryId(cat.Id)))
                            )
                        )
                        : null,
                    suppliers.Count > 0
                        ? HScrollView(
                            HStack(6,
                                suppliers.Take(10).Select(sup =>
                                    UiHelpers.Chip(sup.Name, (newSupplierId ?? suppliers.FirstOrDefault()?.Id) == sup.Id, () => setNewSupplierId(sup.Id)))
                            )
                        )
                        : null,
                    new ShinyButton()
                        .Text(savingProduct ? "Saving…" : "Save Product")
                        .Type(ButtonType.Primary)
                        .Appearance(ButtonAppearance.Filled)
                        .IsBusy(savingProduct)
                        .HeightRequest(38)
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
                    sb.AppendLine($"{l.Name} — {l.Barcode} (#{l.Id})");
                }
                return sb.ToString().TrimEnd();
            }

            return Grid("Auto,Auto,*", "*",
                UiHelpers.Card(
                    VStack(8,
                        Grid("Auto", "*,Auto",
                            Label($"Batch Barcode Labels ({selectedForLabels.Count} selected)")
                                .TextColor(BrandTheme.TextPrimary)
                                .FontSize(14)
                                .FontAttributes(FontAttributes.Bold)
                                .VCenter()
                                .GridColumn(0),
                            new ShinyButton()
                                .Text("Exit Labels")
                                .Type(ButtonType.Secondary)
                                .Appearance(ButtonAppearance.Outlined)
                                .HeightRequest(32)
                                .OnClicked(() => setBatchLabelsMode(false))
                                .GridColumn(1)
                        ),
                        Grid("Auto", "*,Auto",
                            new ShinyTextEntry()
                                .Placeholder("Optional extra IDs (comma-separated, e.g. 1, 2, 5)")
                                .Text(labelIdsText)
                                .OnTextChanged((_, e) => setLabelIdsText(e.NewTextValue ?? string.Empty))
                                .HeightRequest(38)
                                .GridColumn(0),
                            new ShinyButton()
                                .Text(loadingLabels ? "Loading…" : "Generate Labels")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(loadingLabels)
                                .HeightRequest(38)
                                .Margin(8, 0, 0, 0)
                                .OnClicked(GenerateBatchLabelsAsync)
                                .GridColumn(1)
                        ),
                        generatedLabels.Count > 0
                            ? HStack(8,
                                new ShinyButton()
                                    .Text("Copy All")
                                    .Type(ButtonType.Secondary)
                                    .Appearance(ButtonAppearance.Tonal)
                                    .HeightRequest(34)
                                    .OnClicked(async () =>
                                    {
                                        await essentials.CopyTextAsync(FormatLabelsText());
                                        if (toaster is not null) await toaster.SuccessAsync($"Copied {generatedLabels.Count} labels");
                                    }),
                                new ShinyButton()
                                    .Text("Share")
                                    .Type(ButtonType.Primary)
                                    .Appearance(ButtonAppearance.Outlined)
                                    .HeightRequest(34)
                                    .OnClicked(async () =>
                                    {
                                        var shared = await essentials.ShareTextAsync("Barcode Labels", FormatLabelsText());
                                        if (toaster is not null) await toaster.InfoAsync(shared ? "Labels shared" : "Labels copied to clipboard");
                                    })
                            )
                            : null
                    ),
                    padding: 12).GridRow(0),

                (error is not null ? (VisualNode)UiHelpers.ErrorBanner(error) : BoxView().HeightRequest(0))
                    .GridRow(1),

                (generatedLabels.Count == 0
                    ? (VisualNode)UiHelpers.EmptyState("No labels generated yet", "Select rows in the catalog or enter IDs, then tap Generate Labels.")
                    : ScrollView(
                        VStack(10,
                            generatedLabels.Chunk(colCount).Select(row =>
                                Grid("Auto", colCount == 1 ? "*" : "*,*",
                                    row.Select((lbl, idx) =>
                                    {
                                        var safeCode = SanitizeBarcode(lbl.Barcode, lbl.Id);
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
                                                    .PixelHeight(90)
                                                    .WidthRequest(200)
                                                    .HeightRequest(54)
                                                    .HCenter(),
                                                Label(safeCode)
                                                    .TextColor(BrandTheme.LabelInkPrimary)
                                                    .FontSize(11)
                                                    .FontAttributes(FontAttributes.Bold)
                                                    .HCenter()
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

        VisualNode RenderBoundedListPane(Thickness padding) =>
            Grid("Auto,Auto,Auto,*,Auto", "*",
                Grid("Auto", "*,Auto,Auto",
                    new ShinyTextEntry()
                        .Placeholder("Search name, barcode, or supplier…")
                        .Text(queryRef.Current)
                        .OnTextChanged((_, e) =>
                        {
                            queryRef.Current = e.NewTextValue ?? string.Empty;
                            _ = DebouncedLoadItemsAsync(queryRef.Current, 1, categoryId, stockedOnly, archiveFilter);
                        })
                        .HeightRequest(46)
                        .GridColumn(0),
                    new ShinyButton()
                        .Text(batchLabelsMode ? "Exit Labels" : "Batch Labels")
                        .Type(ButtonType.Secondary)
                        .Appearance(batchLabelsMode ? ButtonAppearance.Filled : ButtonAppearance.Outlined)
                        .HeightRequest(46)
                        .Margin(8, 0, 0, 0)
                        .OnClicked(() =>
                        {
                            var next = !batchLabelsMode;
                            setBatchLabelsMode(next);
                            if (!next) setSelectedForLabels([]);
                        })
                        .GridColumn(1),
                    canManageInventory
                        ? new ShinyButton()
                            .Text(showNewProduct ? "Cancel" : "+ New Product")
                            .Type(ButtonType.Primary)
                            .Appearance(showNewProduct ? ButtonAppearance.Outlined : ButtonAppearance.Tonal)
                            .HeightRequest(46)
                            .Margin(8, 0, 0, 0)
                            .OnClicked(() =>
                            {
                                var next = !showNewProduct;
                                setShowNewProduct(next);
                                if (next)
                                {
                                    if (!newCategoryId.HasValue && categories.Count > 0) setNewCategoryId(categories[0].Id);
                                    _ = LoadSuppliersForCreateAsync();
                                }
                            })
                            .GridColumn(2)
                        : null
                )
                .GridRow(0),

                HScrollView(
                    HStack(8,
                        [
                            UiHelpers.Chip("Active", archiveFilter is null, () => ApplyFilter(1, categoryId, stockedOnly, null)),
                            UiHelpers.Chip("Paused", archiveFilter == "partial", () => ApplyFilter(1, categoryId, stockedOnly, "partial")),
                            UiHelpers.Chip("Archived", archiveFilter == "archived", () => ApplyFilter(1, categoryId, stockedOnly, "archived")),
                            UiHelpers.Chip("All Stock", !stockedOnly, () => ApplyFilter(1, categoryId, false, archiveFilter)),
                            UiHelpers.Chip("In Stock Only", stockedOnly, () => ApplyFilter(1, categoryId, true, archiveFilter)),
                            UiHelpers.Chip("All Categories", !categoryId.HasValue, () => ApplyFilter(1, null, stockedOnly, archiveFilter)),
                            ..categories.Take(12).Select(cat =>
                                UiHelpers.Chip(cat.Name, categoryId == cat.Id, () => ApplyFilter(1, cat.Id, stockedOnly, archiveFilter)))
                        ]
                    )
                )
                .GridRow(1),

                (showNewProduct || error is not null)
                    ? VStack(8,
                        showNewProduct ? RenderQuickCreateCard() : null,
                        error is not null ? UiHelpers.ErrorBanner(error) : null
                    )
                    .GridRow(2)
                    : null,

                new ShinyDataGrid<ItemRow>()
                    .ItemsSource(itemsPage?.Items ?? [])
                    .Columns($"stock:{_tier}:{canViewCost}:{currency}:{archiveFilter ?? "active"}:{batchLabelsMode}:{BrandTheme.IsDark}", BuildColumns)
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Toolbar)
                    .SelectionMode(batchLabelsMode ? DataGridSelectionMode.Multiple : DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(_tier == LayoutTier.Phone)
                    .IsLoading(loading)
                    .EmptyText("No products found")
                    .OnItemSelected(item =>
                    {
                        if (!batchLabelsMode && item is not null)
                        {
                            _ = LoadDetailAsync(item.Id);
                        }
                    })
                    .OnSelectionChanged(items =>
                    {
                        if (batchLabelsMode) setSelectedForLabels(items);
                    })
                    .GridRow(3),

                // Pagination footer
                itemsPage is not null
                    ? Grid("Auto", "Auto,*,Auto",
                        new ShinyButton()
                            .Text("Prev")
                            .Type(ButtonType.Secondary)
                            .Appearance(ButtonAppearance.Outlined)
                            .IsEnabled(page > 1)
                            .HeightRequest(36)
                            .OnClicked(() => ApplyFilter(Math.Max(1, page - 1), categoryId, stockedOnly, archiveFilter))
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
                            .OnClicked(() => ApplyFilter(Math.Min(totalPages, page + 1), categoryId, stockedOnly, archiveFilter))
                            .GridColumn(2)
                    )
                    .GridRow(4)
                    : null
            )
            .RowSpacing(10)
            .Padding(padding);

        if (batchLabelsMode && splitInspector)
        {
            return Grid("*", "1.05*,1*",
                RenderBoundedListPane(new Thickness(20, 20, 8, 20)).GridColumn(0),
                RenderBatchLabelsPane(new Thickness(8, 20, 20, 20)).GridColumn(1)
            );
        }

        if (batchLabelsMode && !splitInspector)
        {
            return Grid("1*,1*", "*",
                RenderBoundedListPane(new Thickness(14, 14, 14, 6)).GridRow(0),
                RenderBatchLabelsPane(new Thickness(14, 6, 14, 14)).GridRow(1)
            );
        }

        if (splitInspector)
        {
            return Grid("*", "*,380",
                RenderBoundedListPane(new Thickness(20, 20, 8, 20))
                    .GridColumn(0),

                ScrollView(
                    VStack(RenderInspector()).VStart().Padding(8, 20, 20, 20)
                )
                .GridColumn(1)
            );
        }

        if (selectedDetail is not null || detailLoading)
        {
            return ScrollView(
                VStack(12, RenderInspector())
                    .Padding(14)
            );
        }

        return RenderBoundedListPane(new Thickness(14));
    }
}
