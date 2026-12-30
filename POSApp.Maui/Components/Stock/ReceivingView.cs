using System.Globalization;
using MauiReactor;
using static MauiReactor.Component;
using MauiReactor.Shapes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Maui;
using Microsoft.Maui.Graphics;
using POSApp.Maui.Controls;
using POSApp.Maui.Resources.Styles;
using POSApp.Maui.Services;
using POSApp.Shared.DTOs;
using POSApp.Shared.Enums;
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
using NativeBorder = Microsoft.Maui.Controls.Border;
using NativeGrid = Microsoft.Maui.Controls.Grid;
using NativeLabel = Microsoft.Maui.Controls.Label;
using NativeRoundRectangle = Microsoft.Maui.Controls.Shapes.RoundRectangle;
using NativeVStack = Microsoft.Maui.Controls.VerticalStackLayout;
using NativeView = Microsoft.Maui.Controls.View;
using NativeColDef = Microsoft.Maui.Controls.ColumnDefinition;
using NativeLayoutOptions = Microsoft.Maui.Controls.LayoutOptions;

namespace POSApp.Maui.Components;

public sealed class ReceivingView : HookComponent
{
    private const string DraftKey = "receiving-draft";

    private sealed record PurchaseLine(Guid Key, ItemRow Product, string QuantityText, string CostText);

    private sealed class ReceivableCellRefs
    {
        public required NativeBorder Root;
        public required NativeLabel NameLabel;
        public required NativeLabel MetaLabel;
        public required NativeLabel CostLabel;
        public required NativeLabel AddLabel;
    }

    private LayoutTier _tier = LayoutTier.Desktop;

    public ReceivingView Tier(LayoutTier tier)
    {
        _tier = tier;
        return this;
    }

    private static decimal ParseDecimal(string? text) =>
        decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var val) && val >= 0m ? val : 0m;

    public override VisualNode Render()
    {
        var brand = Component.Services.GetRequiredService<AppBrandConfig>();
        var session = Component.Services.GetRequiredService<SessionController>();
        var receivingClient = Component.Services.GetRequiredService<IReceivingClient>();
        var draftStore = Component.Services.GetRequiredService<LocalDraftStore>();
        var essentials = Component.Services.GetRequiredService<DeviceEssentials>();
        var dialogs = Component.Services.GetService<IDialogService>();
        var toaster = Component.Services.GetService<IToaster>();

        var currency = session.CurrentSession?.CurrencyCode ?? brand.Currency;
        var pad = _tier == LayoutTier.Phone ? 14 : 20;

        var (mode, setMode) = UseState("receive");
        var (options, setOptions) = UseState<ReceivingOptions?>(null);
        var (supplierId, setSupplierId) = UseState<int?>(null);
        var (supplierQuery, setSupplierQuery) = UseState(string.Empty);
        var (showNewSupplier, setShowNewSupplier) = UseState(false);
        var (newSupName, setNewSupName) = UseState(string.Empty);
        var (newSupPhone, setNewSupPhone) = UseState(string.Empty);
        var (newSupDueText, setNewSupDueText) = UseState(string.Empty);
        var (creatingSupplier, setCreatingSupplier) = UseState(false);

        var (locationId, setLocationId) = UseState<int?>(null);
        var (invoice, setInvoice) = UseState(string.Empty);
        var (notes, setNotes) = UseState(string.Empty);
        var (lines, setLines) = UseState<List<PurchaseLine>>([]);

        var (extraCostText, setExtraCostText) = UseState(string.Empty);
        var (landedStrategy, setLandedStrategy) = UseState(LandedCostStrategy.ByValue);
        var (paymentMethod, setPaymentMethod) = UseState(PaymentMethod.Cash);
        var (paymentText, setPaymentText) = UseState(string.Empty);

        var (searchResults, setSearchResults) = UseState<IReadOnlyList<ItemRow>>([]);
        var (searching, setSearching) = UseState(false);
        var (phonePane, setPhonePane) = UseState("items");
        var (draftRestored, setDraftRestored) = UseState(false);
        var (requestId, setRequestId) = UseState(Guid.NewGuid());
        var (submitting, setSubmitting) = UseState(false);
        var (error, setError) = UseState<string?>(null);

        var (recentReceipts, setRecentReceipts) = UseState<IReadOnlyList<ReceiptRow>>([]);
        var (loadingReceipts, setLoadingReceipts) = UseState(false);

        var queryRef = UseRef(string.Empty);
        var mountedRef = UseRef(true);
        var searchCtsRef = UseRef<CancellationTokenSource?>(null);
        var receiptsCtsRef = UseRef<CancellationTokenSource?>(null);

        void SafeSet(Action update)
        {
            if (!mountedRef.Current) return;
            UiHelpers.OnMainThread(() =>
            {
                if (mountedRef.Current) update();
            });
        }

        void CancelSearch()
        {
            var prev = searchCtsRef.Current;
            searchCtsRef.Current = null;
            if (prev is not null)
            {
                prev.Cancel();
                prev.Dispose();
            }
        }

        void CancelReceipts()
        {
            var prev = receiptsCtsRef.Current;
            receiptsCtsRef.Current = null;
            if (prev is not null)
            {
                prev.Cancel();
                prev.Dispose();
            }
        }

        async Task LoadRecentReceiptsAsync()
        {
            CancelReceipts();
            var cts = new CancellationTokenSource();
            receiptsCtsRef.Current = cts;
            var ct = cts.Token;

            SafeSet(() =>
            {
                setLoadingReceipts(true);
                setError(null);
            });
            try
            {
                var list = await receivingClient.ReceiptsAsync(ct);
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setRecentReceipts(list));
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setError($"Unable to load recent receipts. {ex.Message}"));
                }
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setLoadingReceipts(false));
                }
            }
        }

        async Task LoadOptionsAsync()
        {
            try
            {
                var opts = await receivingClient.OptionsAsync();
                SafeSet(() =>
                {
                    setOptions(opts);
                    if (!locationId.HasValue && opts.Locations.Count > 0)
                    {
                        setLocationId(opts.Locations[0].Id);
                    }
                    if (!supplierId.HasValue && opts.Suppliers.Count > 0)
                    {
                        setSupplierId(opts.Suppliers[0].Id);
                    }
                });
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Unable to load receiving options. {ex.Message}"));
            }
        }

        async Task SearchProductsAsync(string q, CancellationToken ct)
        {
            SafeSet(() => setSearching(true));
            try
            {
                var found = await receivingClient.SearchAsync(q.Trim(), ct, locationId: null, receivableOnly: true);
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setSearchResults(found));
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setError(ex.Message));
                }
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    SafeSet(() => setSearching(false));
                }
            }
        }

        async Task DebouncedSearchAsync(string q)
        {
            CancelSearch();
            var cts = new CancellationTokenSource();
            searchCtsRef.Current = cts;
            try
            {
                await Task.Delay(220, cts.Token);
                await SearchProductsAsync(q, cts.Token);
            }
            catch (OperationCanceledException) { }
        }

        // Initial load + local draft restore
        UseEffect(() =>
        {
            mountedRef.Current = true;
            _ = LoadOptionsAsync();
            _ = DebouncedSearchAsync(string.Empty);

            var saved = draftStore.Load<ReceivingEditorState>(DraftKey);
            if (saved is not null && (saved.Lines.Length > 0 || !string.IsNullOrWhiteSpace(saved.Invoice) || !string.IsNullOrWhiteSpace(saved.Notes)))
            {
                SafeSet(() =>
                {
                    setRequestId(saved.RequestId != Guid.Empty ? saved.RequestId : Guid.NewGuid());
                    if (saved.SupplierId > 0) setSupplierId(saved.SupplierId);
                    if (saved.LocationId > 0) setLocationId(saved.LocationId);
                    setInvoice(saved.Invoice ?? string.Empty);
                    setNotes(saved.Notes ?? string.Empty);
                    setLines(saved.Lines.Select(l => new PurchaseLine(
                        Guid.NewGuid(),
                        l.Product,
                        l.Quantity.ToString("0.##", CultureInfo.InvariantCulture),
                        l.Cost.ToString("0.##", CultureInfo.InvariantCulture))).ToList());
                    if (saved.Payments.Length > 0)
                    {
                        setPaymentMethod(saved.Payments[0].Method);
                        setPaymentText(saved.Payments[0].Amount.ToString("0.##", CultureInfo.InvariantCulture));
                    }
                    setDraftRestored(true);
                });
            }

            return () =>
            {
                mountedRef.Current = false;
                CancelSearch();
                CancelReceipts();
            };
        }, []);

        UseEffect(() =>
        {
            if (mode == "receipts")
            {
                _ = LoadRecentReceiptsAsync();
            }
        }, [mode]);

        // Auto-save ReceivingEditorState on changes
        void PersistDraft(
            int? supId,
            int? locId,
            string inv,
            string nts,
            List<PurchaseLine> curLines,
            PaymentMethod method,
            string payText)
        {
            if (curLines.Count == 0 && string.IsNullOrWhiteSpace(inv) && string.IsNullOrWhiteSpace(nts))
            {
                return;
            }
            var payAmt = ParseDecimal(payText);
            var state = new ReceivingEditorState(
                RequestId: requestId,
                SupplierId: supId ?? 0,
                LocationId: locId ?? 0,
                WorkingDate: options?.WorkingDate,
                Invoice: string.IsNullOrWhiteSpace(inv) ? null : inv,
                AllowDuplicateInvoice: false,
                Notes: string.IsNullOrWhiteSpace(nts) ? null : nts,
                Payments: payAmt > 0m ? [new PaymentInput(method, payAmt)] : [],
                Lines: curLines.Select(l =>
                {
                    var q = ParseDecimal(l.QuantityText);
                    var c = ParseDecimal(l.CostText);
                    return new ReceivingEditorLine(l.Product, q, c, q > 0m, c >= 0m);
                }).ToArray());
            draftStore.ScheduleSave(DraftKey, state);
        }

        void ClearDraftAndReset()
        {
            draftStore.Delete(DraftKey);
            setDraftRestored(false);
            setRequestId(Guid.NewGuid());
            setInvoice(string.Empty);
            setNotes(string.Empty);
            setLines([]);
            setExtraCostText(string.Empty);
            setPaymentText(string.Empty);
            setError(null);
        }

        void AddLine(ItemRow item)
        {
            setError(null);
            var next = new List<PurchaseLine>(lines);
            var idx = next.FindIndex(l => l.Product.Id == item.Id);
            if (idx >= 0)
            {
                var q = ParseDecimal(next[idx].QuantityText) + 1m;
                next[idx] = next[idx] with { QuantityText = q.ToString("0.##", CultureInfo.InvariantCulture) };
            }
            else
            {
                var initialCost = item.Cost ?? 0m;
                next.Add(new PurchaseLine(
                    Guid.NewGuid(),
                    item,
                    "1",
                    initialCost.ToString("0.##", CultureInfo.InvariantCulture)));
            }
            setLines(next);
            PersistDraft(supplierId, locationId, invoice, notes, next, paymentMethod, paymentText);
            essentials.HapticClick();
        }

        void UpdateLine(Guid key, string? qtyText = null, string? costText = null)
        {
            var next = lines.Select(l => l.Key == key
                ? l with
                {
                    QuantityText = qtyText ?? l.QuantityText,
                    CostText = costText ?? l.CostText
                }
                : l).ToList();
            setLines(next);
            PersistDraft(supplierId, locationId, invoice, notes, next, paymentMethod, paymentText);
        }

        void StepLineQty(Guid key, decimal delta)
        {
            var next = new List<PurchaseLine>(lines);
            var idx = next.FindIndex(l => l.Key == key);
            if (idx < 0) return;
            var updated = ParseDecimal(next[idx].QuantityText) + delta;
            if (updated <= 0m) next.RemoveAt(idx);
            else next[idx] = next[idx] with { QuantityText = updated.ToString("0.##", CultureInfo.InvariantCulture) };
            setLines(next);
            PersistDraft(supplierId, locationId, invoice, notes, next, paymentMethod, paymentText);
        }

        void RemoveLine(Guid key)
        {
            var next = lines.Where(l => l.Key != key).ToList();
            setLines(next);
            PersistDraft(supplierId, locationId, invoice, notes, next, paymentMethod, paymentText);
        }

        async Task CreateSupplierAsync()
        {
            var name = newSupName.Trim();
            if (string.IsNullOrWhiteSpace(name) || creatingSupplier)
            {
                SafeSet(() => setError("Enter a supplier name."));
                return;
            }
            SafeSet(() =>
            {
                setCreatingSupplier(true);
                setError(null);
            });
            try
            {
                var phone = string.IsNullOrWhiteSpace(newSupPhone) ? null : newSupPhone.Trim();
                var opening = ParseDecimal(newSupDueText);
                var id = await receivingClient.AddSupplierAsync(new SupplierInput(name, phone, opening));
                await LoadOptionsAsync();
                essentials.HapticClick();
                SafeSet(() =>
                {
                    setSupplierId(id);
                    setShowNewSupplier(false);
                    setNewSupName(string.Empty);
                    setNewSupPhone(string.Empty);
                    setNewSupDueText(string.Empty);
                    setSupplierQuery(string.Empty);
                });
                if (toaster is not null)
                {
                    await toaster.SuccessAsync($"Supplier '{name}' added");
                }
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Unable to add supplier. {ex.Message}"));
            }
            finally
            {
                SafeSet(() => setCreatingSupplier(false));
            }
        }

        // Landed Cost allocation
        var extraCost = ParseDecimal(extraCostText);
        var (allocation, allocMap, baseTotal, grandTotal) = UseMemo(() =>
        {
            var inputs = lines
                .Select(l => new LandedCostLineInput(l.Key, ParseDecimal(l.QuantityText), ParseDecimal(l.CostText)))
                .ToList();
            var alloc = LandedCostAllocator.Allocate(inputs, extraCost, landedStrategy);
            var map = alloc.Lines.ToDictionary(a => a.Key);
            var bTotal = lines.Sum(l => ParseDecimal(l.QuantityText) * ParseDecimal(l.CostText));
            var gTotal = alloc.Lines.Sum(a => a.AdjustedLineTotal);
            return (alloc, map, bTotal, gTotal);
        }, lines, extraCost, landedStrategy);
        var paidNow = Math.Min(grandTotal, ParseDecimal(paymentText));
        var addedToDue = Math.Max(0m, grandTotal - paidNow);

        async Task SubmitReceiveAsync()
        {
            if (submitting) return;
            if (!supplierId.HasValue || supplierId.Value <= 0)
            {
                SafeSet(() => setError("Select a supplier."));
                return;
            }
            if (!locationId.HasValue || locationId.Value <= 0)
            {
                SafeSet(() => setError("Select a destination location."));
                return;
            }
            if (lines.Count == 0 || lines.Any(l => ParseDecimal(l.QuantityText) <= 0m))
            {
                SafeSet(() => setError("Add at least one line with quantity greater than 0."));
                return;
            }

            var supName = options?.Suppliers.FirstOrDefault(s => s.Id == supplierId.Value)?.Name ?? "Supplier";
            var locName = options?.Locations.FirstOrDefault(l => l.Id == locationId.Value)?.Name ?? "Location";

            if (dialogs is not null)
            {
                var ok = await dialogs.Confirm(
                    "Confirm Purchase Receiving",
                    $"Receive {lines.Count} line(s) from {supName} into {locName}?\nTotal: {UiHelpers.Money(grandTotal, currency)}\nPaid: {UiHelpers.Money(paidNow, currency)}\nAdded to Due: {UiHelpers.Money(addedToDue, currency)}",
                    "Receive Stock",
                    "Cancel");
                if (!ok) return;
            }

            SafeSet(() =>
            {
                setSubmitting(true);
                setError(null);
            });
            try
            {
                var receiveLines = lines.Select(l =>
                {
                    var qty = ParseDecimal(l.QuantityText);
                    var unitCost = allocMap.TryGetValue(l.Key, out var alloc)
                        ? alloc.AdjustedUnitCost
                        : ParseDecimal(l.CostText);
                    return new ReceiveLine(l.Product.Id, qty, unitCost);
                }).ToList();

                var cmd = new ReceiveCommand(
                    RequestId: requestId,
                    SupplierId: supplierId.Value,
                    LocationId: locationId.Value,
                    Lines: receiveLines,
                    Payment: paidNow,
                    Method: paymentMethod,
                    Invoice: string.IsNullOrWhiteSpace(invoice) ? null : invoice.Trim(),
                    Notes: string.IsNullOrWhiteSpace(notes) ? null : notes.Trim())
                {
                    WorkingDate = options?.WorkingDate,
                    Payments = paidNow > 0m ? [new PaymentInput(paymentMethod, paidNow)] : []
                };

                var result = await receivingClient.ReceiveAsync(cmd);
                essentials.HapticLongPress();
                SafeSet(ClearDraftAndReset);
                await LoadOptionsAsync();
                if (toaster is not null)
                {
                    await toaster.SuccessAsync($"Received #{result.Number} · {UiHelpers.Money(result.Total, currency)}");
                }
            }
            catch (Exception ex)
            {
                SafeSet(() => setError($"Receiving failed. {ex.Message}"));
            }
            finally
            {
                SafeSet(() => setSubmitting(false));
            }
        }

        NativeView CreateItemCell()
        {
            var nameLabel = new NativeLabel
            {
                FontSize = 13,
                FontAttributes = FontAttributes.Bold,
                LineBreakMode = LineBreakMode.TailTruncation
            };
            var metaLabel = new NativeLabel
            {
                FontSize = 11,
                LineBreakMode = LineBreakMode.TailTruncation
            };
            var costLabel = new NativeLabel
            {
                FontSize = 12,
                FontAttributes = FontAttributes.Bold,
                HorizontalTextAlignment = TextAlignment.End
            };
            var addLabel = new NativeLabel
            {
                Text = "+ Receive",
                FontSize = 11,
                FontAttributes = FontAttributes.Bold,
                HorizontalTextAlignment = TextAlignment.End
            };

            var left = new NativeVStack { Spacing = 2, VerticalOptions = NativeLayoutOptions.Center, Children = { nameLabel, metaLabel } };
            var right = new NativeVStack { Spacing = 2, VerticalOptions = NativeLayoutOptions.Center, Children = { costLabel, addLabel } };

            var grid = new NativeGrid
            {
                ColumnDefinitions =
                {
                    new NativeColDef(GridLength.Star),
                    new NativeColDef(GridLength.Auto)
                },
                ColumnSpacing = 10,
                Padding = new Thickness(12, 9)
            };
            NativeGrid.SetColumn(left, 0);
            grid.Children.Add(left);
            NativeGrid.SetColumn(right, 1);
            grid.Children.Add(right);

            var root = new NativeBorder
            {
                StrokeThickness = 1,
                StrokeShape = new NativeRoundRectangle { CornerRadius = new CornerRadius(BrandTheme.TileRadius) },
                Content = grid
            };
            root.Resources["refs"] = new ReceivableCellRefs
            {
                Root = root,
                NameLabel = nameLabel,
                MetaLabel = metaLabel,
                CostLabel = costLabel,
                AddLabel = addLabel
            };
            return root;
        }

        void BindItemCell(NativeView view, ItemRow item)
        {
            if (view is not NativeBorder border
                || !border.Resources.TryGetValue("refs", out var obj)
                || obj is not ReceivableCellRefs r)
            {
                return;
            }
            r.Root.BackgroundColor = BrandTheme.CardSurface;
            r.Root.Stroke = BrandTheme.CardBorder;
            r.NameLabel.Text = item.Name;
            r.NameLabel.TextColor = BrandTheme.TextPrimary;
            r.MetaLabel.Text = string.IsNullOrWhiteSpace(item.Barcode) ? item.Unit : $"{item.Barcode} · {item.Unit}";
            r.MetaLabel.TextColor = BrandTheme.TextMuted;
            r.CostLabel.Text = item.Cost.HasValue ? UiHelpers.Money(item.Cost.Value, currency) : "No cost";
            r.CostLabel.TextColor = BrandTheme.PrimaryText;
            r.AddLabel.TextColor = BrandTheme.Success;
        }

        var selectedSupplier = options?.Suppliers.FirstOrDefault(s => s.Id == supplierId);
        var filteredSuppliers = UseMemo(() =>
            (options?.Suppliers ?? [])
                .Where(s => string.IsNullOrWhiteSpace(supplierQuery)
                    || s.Name.Contains(supplierQuery.Trim(), StringComparison.OrdinalIgnoreCase))
                .Take(8)
                .ToList(),
            options, supplierQuery);

        VisualNode RenderSearchPane() =>
            Grid("Auto,*", "*",
                new TextEntry()
                    .Placeholder("Search receivable products by name or barcode…")
                    .Text(queryRef.Current)
                    .OnTextChanged((_, e) =>
                    {
                        queryRef.Current = e.NewTextValue ?? string.Empty;
                        _ = DebouncedSearchAsync(queryRef.Current);
                    })
                    .HeightRequest(44)
                    .GridRow(0),

                new ShinyVirtualizedGrid<ItemRow>()
                    .ItemsSource(searchResults)
                    .ColumnCount(1)
                    .ItemSpacing(8)
                    .CellPadding(new Thickness(0))
                    .EmptyText(searching ? "Searching products…" : "No receivable products found")
                    .ItemCell(CreateItemCell, BindItemCell)
                    .OnItemSelected(AddLine)
                    .GridRow(1)
            )
            .RowSpacing(10);

        VisualNode RenderOrderPane() =>
            ScrollView(
                VStack(12,
                    UiHelpers.Card(
                        VStack(12,
                            // Header with Draft Restored pill
                            Grid("Auto", "*,Auto",
                                HStack(8,
                                    Label("Purchase Receiving")
                                        .TextColor(BrandTheme.TextPrimary)
                                        .FontSize(15)
                                        .FontAttributes(FontAttributes.Bold)
                                        .VCenter(),
                                    draftRestored
                                        ? new PillView().Text("Draft Restored").Type(PillType.Warning).FontSize(10).VCenter()
                                        : null
                                )
                                .GridColumn(0),

                                (draftRestored || lines.Count > 0)
                                    ? new ShinyButton()
                                        .Text("Clear Draft")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Text)
                                        .HeightRequest(30)
                                        .OnClicked(ClearDraftAndReset)
                                        .GridColumn(1)
                                    : null
                            ),

                            error is not null ? UiHelpers.ErrorBanner(error) : null,

                            // Supplier picker & inline + New Supplier
                            VStack(6,
                                Grid("Auto", "*,Auto",
                                    new TextEntry()
                                        .Placeholder(selectedSupplier is not null ? $"Supplier: {selectedSupplier.Name}" : "Search supplier…")
                                        .Text(supplierQuery)
                                        .OnTextChanged((_, e) => setSupplierQuery(e.NewTextValue ?? string.Empty))
                                        .HeightRequest(40)
                                        .GridColumn(0),
                                    new ShinyButton()
                                        .Text(showNewSupplier ? "Cancel" : "+ New Supplier")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Tonal)
                                        .HeightRequest(40)
                                        .Margin(6, 0, 0, 0)
                                        .OnClicked(() => setShowNewSupplier(!showNewSupplier))
                                        .GridColumn(1)
                                ),

                                showNewSupplier
                                    ? Border(
                                        VStack(7,
                                            new TextEntry().Placeholder("Supplier Name *").Text(newSupName).OnTextChanged((_, e) => setNewSupName(e.NewTextValue ?? string.Empty)).HeightRequest(38),
                                            Grid("Auto", "*,*",
                                                new TextEntry().Placeholder("Phone").Text(newSupPhone).OnTextChanged((_, e) => setNewSupPhone(e.NewTextValue ?? string.Empty)).HeightRequest(38).GridColumn(0),
                                                new TextEntry().Placeholder("Opening Due").Text(newSupDueText).OnTextChanged((_, e) => setNewSupDueText(e.NewTextValue ?? string.Empty)).HeightRequest(38).GridColumn(1)
                                            )
                                            .ColumnSpacing(8),
                                            new ShinyButton()
                                                .Text(creatingSupplier ? "Saving…" : "Save Supplier")
                                                .Type(ButtonType.Primary)
                                                .Appearance(ButtonAppearance.Filled)
                                                .IsBusy(creatingSupplier)
                                                .HeightRequest(36)
                                                .OnClicked(CreateSupplierAsync)
                                        )
                                        .Padding(10)
                                    )
                                    .BackgroundColor(BrandTheme.CardElevated)
                                    .Stroke(BrandTheme.CardBorder)
                                    .StrokeThickness(1)
                                    .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                                    : null,

                                !showNewSupplier && filteredSuppliers.Count > 0
                                    ? HScrollView(
                                        HStack(6,
                                            filteredSuppliers.Select(s =>
                                                UiHelpers.Chip(
                                                    s.Balance != 0m ? $"{s.Name} ({s.Balance:N0})" : s.Name,
                                                    supplierId == s.Id,
                                                    () =>
                                                    {
                                                        setSupplierId(s.Id);
                                                        PersistDraft(s.Id, locationId, invoice, notes, lines, paymentMethod, paymentText);
                                                    }))
                                        )
                                    )
                                    : null,

                                selectedSupplier is not null
                                    ? HStack(6,
                                        new PillView()
                                            .Text($"Payable Balance: {UiHelpers.Money(selectedSupplier.Balance, currency)}")
                                            .Type(selectedSupplier.Balance > 0m ? PillType.Warning : PillType.Success)
                                            .FontSize(10)
                                    )
                                    : null
                            ),

                            // Location chips
                            VStack(5,
                                Label("Receiving Location")
                                    .TextColor(BrandTheme.TextSecondary)
                                    .FontSize(11)
                                    .FontAttributes(FontAttributes.Bold),
                                HScrollView(
                                    HStack(6,
                                        (options?.Locations ?? []).Select(loc =>
                                            UiHelpers.Chip(loc.Name, locationId == loc.Id, () =>
                                            {
                                                setLocationId(loc.Id);
                                                PersistDraft(supplierId, loc.Id, invoice, notes, lines, paymentMethod, paymentText);
                                            }))
                                    )
                                )
                            ),

                            // Invoice & Notes
                            Grid("Auto", "*,*",
                                new TextEntry()
                                    .Placeholder("Invoice # (optional)")
                                    .Text(invoice)
                                    .OnTextChanged((_, e) =>
                                    {
                                        var v = e.NewTextValue ?? string.Empty;
                                        setInvoice(v);
                                        PersistDraft(supplierId, locationId, v, notes, lines, paymentMethod, paymentText);
                                    })
                                    .HeightRequest(40)
                                    .GridColumn(0),
                                new TextEntry()
                                    .Placeholder("Notes (optional)")
                                    .Text(notes)
                                    .OnTextChanged((_, e) =>
                                    {
                                        var v = e.NewTextValue ?? string.Empty;
                                        setNotes(v);
                                        PersistDraft(supplierId, locationId, invoice, v, lines, paymentMethod, paymentText);
                                    })
                                    .HeightRequest(40)
                                    .GridColumn(1)
                            )
                            .ColumnSpacing(8),

                            // Purchase Lines
                            VStack(6,
                                Label($"Purchase Lines ({lines.Count})")
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(13)
                                    .FontAttributes(FontAttributes.Bold),

                                lines.Count == 0
                                    ? UiHelpers.EmptyState("No purchase lines", "Tap receivable items on the left to add them.")
                                    : VStack(8,
                                        lines.Select(line =>
                                        {
                                            var alloc = allocMap.TryGetValue(line.Key, out var a) ? a : null;
                                            var lineTotal = alloc?.AdjustedLineTotal ?? (ParseDecimal(line.QuantityText) * ParseDecimal(line.CostText));
                                            var adjUnit = alloc?.AdjustedUnitCost ?? ParseDecimal(line.CostText);
                                            return Border(
                                                VStack(8,
                                                    Grid("Auto", "*,Auto",
                                                        VStack(1,
                                                            Label(line.Product.Name)
                                                                .TextColor(BrandTheme.TextPrimary)
                                                                .FontSize(13)
                                                                .FontAttributes(FontAttributes.Bold)
                                                                .LineBreakMode(LineBreakMode.TailTruncation),
                                                            HStack(6,
                                                                Label($"Total {UiHelpers.Money(lineTotal, currency)}")
                                                                    .TextColor(BrandTheme.TextSecondary)
                                                                    .FontSize(11),
                                                                extraCost > 0m
                                                                    ? new PillView()
                                                                        .Text($"Adj {adjUnit:N2}")
                                                                        .Type(PillType.Info)
                                                                        .FontSize(9)
                                                                    : null
                                                            )
                                                        )
                                                        .GridColumn(0),

                                                        Label("Remove")
                                                            .TextColor(BrandTheme.Danger)
                                                            .FontSize(11)
                                                            .FontAttributes(FontAttributes.Bold)
                                                            .VCenter()
                                                            .OnTapped(() => RemoveLine(line.Key))
                                                            .GridColumn(1)
                                                    ),
                                                    Grid("Auto", "Auto,*,*",
                                                        HStack(4,
                                                            StepperBtn("−", () => StepLineQty(line.Key, -1)),
                                                            StepperBtn("+", () => StepLineQty(line.Key, 1))
                                                        )
                                                        .VCenter()
                                                        .GridColumn(0),
                                                        new TextEntry()
                                                            .Placeholder("Qty")
                                                            .Text(line.QuantityText)
                                                            .OnTextChanged((_, e) => UpdateLine(line.Key, qtyText: e.NewTextValue ?? string.Empty))
                                                            .HeightRequest(36)
                                                            .GridColumn(1),
                                                        new TextEntry()
                                                            .Placeholder("Base Cost")
                                                            .Text(line.CostText)
                                                            .OnTextChanged((_, e) => UpdateLine(line.Key, costText: e.NewTextValue ?? string.Empty))
                                                            .HeightRequest(36)
                                                            .GridColumn(2)
                                                    )
                                                    .ColumnSpacing(6)
                                                )
                                                .Padding(10)
                                            )
                                            .BackgroundColor(BrandTheme.CardElevated)
                                            .Stroke(BrandTheme.CardBorder)
                                            .StrokeThickness(1)
                                            .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius));
                                        })
                                    )
                            ),

                            // Landed Cost Expander
                            new Expander(
                                VStack(8,
                                    new TextEntry()
                                        .Placeholder("Extra cost (freight, customs, labor)")
                                        .Text(extraCostText)
                                        .OnTextChanged((_, e) => setExtraCostText(e.NewTextValue ?? string.Empty))
                                        .HeightRequest(40),

                                    new ButtonGroup(
                                    [
                                        new ShinyButton().Text("By Value").HeightRequest(32),
                                        new ShinyButton().Text("By Qty").HeightRequest(32),
                                        new ShinyButton().Text("Equal / Line").HeightRequest(32)
                                    ])
                                    .SelectionMode(ButtonGroupSelectionMode.Single)
                                    .SelectedIndex((int)landedStrategy)
                                    .OnSelectionChanged((_, e) =>
                                    {
                                        if (e.SelectedIndex is >= 0 and <= 2)
                                        {
                                            setLandedStrategy((LandedCostStrategy)e.SelectedIndex);
                                        }
                                    }),

                                    extraCost > 0m
                                        ? VStack(4,
                                            UiHelpers.InfoRow("Requested", UiHelpers.Money(allocation.RequestedExtraCost, currency)),
                                            UiHelpers.InfoRow("Applied", UiHelpers.Money(allocation.EffectiveAppliedTotal, currency)),
                                            allocation.RoundingDifference != 0m
                                                ? Border(
                                                    Label($"Rounding diff: {allocation.RoundingDifference:+0.00;-0.00;0.00} {currency}")
                                                        .TextColor(BrandTheme.WarningSoftFg)
                                                        .FontSize(11)
                                                        .FontAttributes(FontAttributes.Bold)
                                                        .Padding(10, 5)
                                                )
                                                .BackgroundColor(BrandTheme.WarningSoft)
                                                .Stroke(BrandTheme.WarningSoftBorder)
                                                .StrokeThickness(1)
                                                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ChipRadius))
                                                : null
                                        )
                                        : Label("Enter extra cost above to allocate proportionally across purchase lines.")
                                            .TextColor(BrandTheme.TextMuted)
                                            .FontSize(11)
                                )
                                .Padding(10)
                            )
                            .HeaderText("Landed Cost Allocation")
                            .HeaderDetail(extraCost > 0m ? $"+{UiHelpers.Money(allocation.EffectiveAppliedTotal, currency)} applied" : "Freight, customs & labor")
                            .HeaderBackgroundColor(BrandTheme.SurfaceSubtle)
                            .ContentBackgroundColor(BrandTheme.CardElevated)
                            .BorderColor(BrandTheme.CardBorder)
                            .BorderThickness(1)
                            .CornerRadius(BrandTheme.ControlRadius),

                            // Payment Section
                            VStack(8,
                                Label("Supplier Payment")
                                    .TextColor(BrandTheme.TextPrimary)
                                    .FontSize(13)
                                    .FontAttributes(FontAttributes.Bold),
                                HScrollView(
                                    HStack(6,
                                        PaymentMethods.Standard.Select(m =>
                                            UiHelpers.Chip(PaymentMethods.DisplayName(m), paymentMethod == m, () =>
                                            {
                                                setPaymentMethod(m);
                                                PersistDraft(supplierId, locationId, invoice, notes, lines, m, paymentText);
                                            }))
                                    )
                                ),
                                Grid("Auto", "*,Auto,Auto",
                                    new TextEntry()
                                        .Placeholder($"Paid now ({grandTotal:0.##})")
                                        .Text(paymentText)
                                        .OnTextChanged((_, e) =>
                                        {
                                            var v = e.NewTextValue ?? string.Empty;
                                            setPaymentText(v);
                                            PersistDraft(supplierId, locationId, invoice, notes, lines, paymentMethod, v);
                                        })
                                        .HeightRequest(40)
                                        .GridColumn(0),
                                    new ShinyButton()
                                        .Text("Pay Full")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Tonal)
                                        .HeightRequest(40)
                                        .OnClicked(() =>
                                        {
                                            var v = grandTotal.ToString("0.##", CultureInfo.InvariantCulture);
                                            setPaymentText(v);
                                            PersistDraft(supplierId, locationId, invoice, notes, lines, paymentMethod, v);
                                        })
                                        .GridColumn(1),
                                    new ShinyButton()
                                        .Text("Credit 0")
                                        .Type(ButtonType.Secondary)
                                        .Appearance(ButtonAppearance.Outlined)
                                        .HeightRequest(40)
                                        .OnClicked(() =>
                                        {
                                            setPaymentText("0");
                                            PersistDraft(supplierId, locationId, invoice, notes, lines, paymentMethod, "0");
                                        })
                                        .GridColumn(2)
                                )
                                .ColumnSpacing(6),

                                Border(
                                    VStack(4,
                                        UiHelpers.InfoRow("Base Items Total", UiHelpers.Money(baseTotal, currency)),
                                        extraCost > 0m ? UiHelpers.InfoRow("Extra Cost Applied", UiHelpers.Money(allocation.EffectiveAppliedTotal, currency), BrandTheme.Info) : null,
                                        UiHelpers.InfoRow("Grand Total", UiHelpers.Money(grandTotal, currency), BrandTheme.PrimaryText),
                                        UiHelpers.InfoRow("Added to Supplier Due", UiHelpers.Money(addedToDue, currency), addedToDue > 0m ? BrandTheme.WarningSoftFg : BrandTheme.SuccessSoftFg)
                                    )
                                    .Padding(12)
                                )
                                .BackgroundColor(BrandTheme.SurfaceSubtle)
                                .StrokeThickness(0)
                                .StrokeShape(RoundRectangle().CornerRadius(BrandTheme.ControlRadius))
                            ),

                            new ShinyButton()
                                .Text(submitting ? "Receiving…" : $"Receive Stock · {currency} {grandTotal:N2}")
                                .Type(ButtonType.Primary)
                                .Appearance(ButtonAppearance.Filled)
                                .IsBusy(submitting)
                                .HeightRequest(48)
                                .HFill()
                                .OnClicked(SubmitReceiveAsync)
                        ),
                        padding: 16)
                )
            );

        VisualNode RenderRecentReceipts()
        {
            var compact = _tier == LayoutTier.Phone;
            IReadOnlyList<DataGridColumn> BuildReceiptCols()
            {
                var cols = new List<DataGridColumn>
                {
                    new()
                    {
                        Title = "Receipt #",
                        PropertyName = nameof(ReceiptRow.Number),
                        Width = new GridLength(1.15, GridUnitType.Star),
                        ValueGetter = x => ((ReceiptRow)x).Number
                    }
                };
                if (!compact)
                {
                    cols.Add(new()
                    {
                        Title = "Date",
                        PropertyName = nameof(ReceiptRow.At),
                        Width = new GridLength(1.15, GridUnitType.Star),
                        ValueGetter = x => ((ReceiptRow)x).At,
                        TextFormatter = v => v is DateTimeOffset dt ? dt.ToLocalTime().ToString("MMM d, HH:mm") : "—"
                    });
                }
                cols.Add(new()
                {
                    Title = "Supplier",
                    PropertyName = nameof(ReceiptRow.Supplier),
                    Width = new GridLength(1.6, GridUnitType.Star),
                    ValueGetter = x => ((ReceiptRow)x).Supplier
                });
                cols.Add(new()
                {
                    Title = "Total",
                    PropertyName = nameof(ReceiptRow.Total),
                    Width = new GridLength(1.05, GridUnitType.Star),
                    Alignment = DataGridCellAlignment.End,
                    ValueGetter = x => ((ReceiptRow)x).Total,
                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                });
                cols.Add(new()
                {
                    Title = "Paid",
                    PropertyName = nameof(ReceiptRow.Paid),
                    Width = new GridLength(1.05, GridUnitType.Star),
                    Alignment = DataGridCellAlignment.End,
                    ValueGetter = x => ((ReceiptRow)x).Paid,
                    TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—"
                });
                if (!compact)
                {
                    cols.Add(new()
                    {
                        Title = "Due",
                        PropertyName = nameof(ReceiptRow.Id),
                        Width = new GridLength(1.0, GridUnitType.Star),
                        Alignment = DataGridCellAlignment.End,
                        ValueGetter = x => Math.Max(0m, ((ReceiptRow)x).Total - ((ReceiptRow)x).Paid),
                        TextFormatter = v => v is decimal d ? UiHelpers.Money(d, currency) : "—",
                        CellStyle = x => x is ReceiptRow r
                            ? new DataGridCellStyle
                            {
                                TextColor = (r.Total - r.Paid) > 0m ? BrandTheme.Warning : BrandTheme.Success,
                                FontAttributes = (r.Total - r.Paid) > 0m ? FontAttributes.Bold : FontAttributes.None
                            }
                            : null
                    });
                }
                return cols;
            }

            return Grid("Auto,Auto,*", "*",
                Grid("Auto", "*,Auto",
                    Label($"Recent Receipts ({recentReceipts.Count})")
                        .TextColor(BrandTheme.TextPrimary)
                        .FontSize(15)
                        .FontAttributes(FontAttributes.Bold)
                        .VCenter()
                        .GridColumn(0),
                    new ShinyButton()
                        .Text(loadingReceipts ? "Refreshing…" : "Refresh")
                        .Type(ButtonType.Secondary)
                        .Appearance(ButtonAppearance.Outlined)
                        .IsBusy(loadingReceipts)
                        .HeightRequest(34)
                        .OnClicked(LoadRecentReceiptsAsync)
                        .GridColumn(1)
                ).GridRow(0),

                (error is not null ? (VisualNode)UiHelpers.ErrorBanner(error) : BoxView().HeightRequest(0))
                    .GridRow(1),

                new ShinyDataGrid<ReceiptRow>()
                    .ItemsSource(recentReceipts)
                    .Columns($"receiving:receipts:{_tier}:{currency}:{BrandTheme.IsDark}", BuildReceiptCols)
                    .SortMode(DataGridSortMode.Single)
                    .FilterMode(DataGridFilterMode.Toolbar)
                    .SelectionMode(DataGridSelectionMode.Single)
                    .Striped(true)
                    .Bordered(true)
                    .Dense(compact)
                    .IsLoading(loadingReceipts)
                    .EmptyText("No purchase receipts yet")
                    .GridRow(2)
            ).RowSpacing(10);
        }

        VisualNode RenderBody()
        {
            if (mode == "receipts")
            {
                return RenderRecentReceipts();
            }

            if (mode == "transfer")
            {
                return new StockTransferView()
                    .Tier(_tier)
                    .Options(options);
            }

            if (_tier != LayoutTier.Phone)
            {
                return Grid("*", "1*,1.15*",
                    RenderSearchPane().GridColumn(0),
                    RenderOrderPane().GridColumn(1)
                )
                .ColumnSpacing(16);
            }

            return Grid("Auto,*", "*",
                new ButtonGroup(
                [
                    new ShinyButton().Text("Find Items").HeightRequest(34),
                    new ShinyButton().Text($"Receipt ({lines.Count})").HeightRequest(34)
                ])
                .SelectionMode(ButtonGroupSelectionMode.Single)
                .SelectedIndex(phonePane == "order" ? 1 : 0)
                .OnSelectionChanged((_, e) => setPhonePane(e.SelectedIndex == 1 ? "order" : "items"))
                .GridRow(0),

                (phonePane == "order" ? RenderOrderPane() : RenderSearchPane())
                    .GridRow(1)
            )
            .RowSpacing(10);
        }

        var modeIndex = mode switch
        {
            "receipts" => 1,
            "transfer" => 2,
            _ => 0
        };

        return Grid("Auto,*", "*",
            HScrollView(
                new ButtonGroup(
                [
                    new ShinyButton().Text("Purchase Receiving").HeightRequest(36),
                    new ShinyButton().Text("Recent Receipts").HeightRequest(36),
                    new ShinyButton().Text("Stock Transfers").HeightRequest(36)
                ])
                .SelectionMode(ButtonGroupSelectionMode.Single)
                .SelectedIndex(modeIndex)
                .OnSelectionChanged((_, e) =>
                {
                    var next = e.SelectedIndex switch
                    {
                        1 => "receipts",
                        2 => "transfer",
                        _ => "receive"
                    };
                    if (next != mode) setMode(next);
                })
            )
            .HStart()
            .GridRow(0),

            RenderBody().GridRow(1)
        )
        .RowSpacing(12)
        .Padding(pad);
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
        .WidthRequest(30)
        .HeightRequest(30)
        .OnTapped(onTap);
}
